using Microsoft.Win32;
using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

public enum InstallKind
{
    /// <summary>Not installed (a build from bin\)</summary>
    None,
    /// <summary>The extracted portable zip</summary>
    Portable,
    /// <summary>Setup.exe: %LocalAppData%\Purgia, the user can change it without administrator rights</summary>
    User,
    /// <summary>The .msi: Program Files, only an administrator can change it</summary>
    AllUsers,
}

/// <summary>Where this Purgia is installed, and the move from the user's folder to Program Files</summary>
public static class Installation
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Id = "Purgia";

    /// <summary>Folder with Update.exe and "current"; null when not installed</summary>
    public static string? Root { get; } = RootOf(AppContext.BaseDirectory);

    public static InstallKind Kind { get; } = KindOf(AppContext.BaseDirectory);

    public static InstallKind KindOf(string programFolder)
    {
        if (RootOf(programFolder) is not { } root) return InstallKind.None;
        if (ProtectedPath.IsProtectedFolder(root)) return InstallKind.AllUsers;
        return File.Exists(Path.Combine(root, ".portable")) ? InstallKind.Portable : InstallKind.User;
    }

    private static string? RootOf(string programFolder)
    {
        try
        {
            var root = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(programFolder));
            return root is not null && File.Exists(Path.Combine(root, "Update.exe")) ? root : null;
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Purgia.exe installed in Program Files, or null</summary>
    public static string? AllUsersExe()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var k = hklm.OpenSubKey($@"{UninstallKey}\MSI:{Id}");
            if (k?.GetValue("InstallLocation") is not string root || !Path.IsPathFullyQualified(root)) return null;
            var exe = Path.Combine(root, "current", "Purgia.exe");
            if (!File.Exists(exe)) return null;
            if (ProtectedPath.IsProtectedFolder(root, out var weak)) return exe;
            Log.Write($"INSTALL {root} is not protected, other programs can change {weak}");
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    /// <summary>Root of the copy Setup.exe installed for this user, or null. Versions up to 1.0.15 kept their logs, backups and history in the same folder</summary>
    public static string? UserCopy()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Id);
        return IsUserCopy(root) ? root : null;
    }

    internal static bool IsUserCopy(string root) =>
        File.Exists(Path.Combine(root, "current", "sq.version")) && File.Exists(Path.Combine(root, "current", "Purgia.exe"));

    /// <summary>Removes the program of the old copy and leaves the data next to it. False = it is still running, nothing was removed.
    /// Update.exe stays: the updater keeps its copy there for Program Files as well</summary>
    internal static bool RemoveProgram(string root)
    {
        var current = Path.Combine(root, "current");
        var old = Path.Combine(root, "current.old");
        if (!Directory.Exists(current) || (new DirectoryInfo(root).Attributes & FileAttributes.ReparsePoint) != 0) return false;
        if (Directory.Exists(old)) Directory.Delete(old, true);
        try { Directory.Move(current, old); } // all or nothing: fails while a program runs from it
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        Directory.Delete(old, true);
        foreach (var f in Directory.GetFiles(root, "Purgia*.exe")) TryDelete(f); // starters
        var packages = Path.Combine(root, "packages");
        if (Directory.Exists(packages))
            foreach (var f in Directory.GetFiles(packages, "*.nupkg")) TryDelete(f);
        return true;
    }

    /// <summary>First start from Program Files: takes over from the copy in the user's folder. Call without administrator rights -
    /// the old folder belongs to the user. True = the old copy was removed</summary>
    /// <param name="exe">This Purgia.exe</param>
    /// <param name="stopOld">Asks the monitor of the old copy to exit</param>
    public static bool TakeOver(string exe, AutoCleanRules rules, Action stopOld)
    {
        if (Kind != InstallKind.AllUsers || Admin.IsElevatedByUac || UserCopy() is not { } root) return false;
        // the daily task first: it must never point to a program that is gone
        AutoClean.MigrateLegacy(rules, exe);
        if (AutoClean.TaskState(exe) is not (AutoCleanTaskState.Missing or AutoCleanTaskState.Disabled)) AutoClean.Schedule(rules, exe);
        stopOld();
        bool removed = false;
        for (int i = 0; i < 20 && !(removed = RemoveProgram(root)); i++) Thread.Sleep(500);
        if (!removed) { Log.Write("INSTALL the copy in the user's folder is still running, it will be removed next time"); return false; }
        try { RemoveUninstallEntry(root); } catch (Exception ex) { Log.Write("ERROR old uninstall entry: " + ex.Message); }
        try { MoveShortcuts(root, exe); } catch (Exception ex) { Log.Write("ERROR old shortcuts: " + ex.Message); }
        Log.Write("INSTALL Purgia now runs from Program Files, the program in the user's folder was removed");
        return true;
    }

    private static void RemoveUninstallEntry(string root)
    {
        using var k = Registry.CurrentUser.OpenSubKey(UninstallKey, writable: true);
        using (var entry = k?.OpenSubKey(Id))
            if (entry?.GetValue("InstallLocation") is not string at || !Path.TrimEndingDirectorySeparator(at).Equals(root, StringComparison.OrdinalIgnoreCase)) return;
        k!.DeleteSubKeyTree(Id, throwOnMissingSubKey: false);
    }

    /// <summary>The installer made new shortcuts for all users: the old ones are removed, renamed and pinned ones lead to the new place</summary>
    private static void MoveShortcuts(string root, string exe)
    {
        if (Type.GetTypeFromProgID("WScript.Shell") is not { } type || Activator.CreateInstance(type) is not { } shell) return;
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        var quick = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Internet Explorer", "Quick Launch");
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var links = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6 };
        foreach (var (folder, deep) in new[] { (desktop, false), (programs, true), (quick, true) })
        {
            if (folder.Length == 0 || !Directory.Exists(folder)) continue;
            foreach (var file in deep ? Directory.EnumerateFiles(folder, "*.lnk", links).ToList() : Directory.EnumerateFiles(folder, "*.lnk").ToList())
                try
                {
                    dynamic link = ((dynamic)shell).CreateShortcut(file);
                    string target = link.TargetPath ?? "";
                    if (target.Length == 0 || !PathSafety.IsSameOrUnder(target, root)) continue;
                    if (folder != quick && Path.GetFileNameWithoutExtension(file) is "Purgia" or "Purgia Nightly") { TryDelete(file); continue; }
                    link.TargetPath = exe;
                    link.WorkingDirectory = Path.GetDirectoryName(exe);
                    link.IconLocation = exe + ",0";
                    link.Save();
                }
                catch (Exception ex) { Log.Write($"ERROR shortcut {file}: {ex.Message}"); }
        }
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
