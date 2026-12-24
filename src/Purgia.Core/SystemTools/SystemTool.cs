using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using System.Text;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

public static class Admin
{
    public static bool IsElevated
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }
    }

    /// <summary>Administrator only after the UAC prompt: the same user also has processes without these rights.
    /// False without UAC and for the built-in administrator, where everything runs with full rights</summary>
    public static bool IsElevatedByUac
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var id = WindowsIdentity.GetCurrent();
            return GetTokenInformation(id.Token, 18 /* TokenElevationType */, out int type, sizeof(int), out _) && type == 2 /* full */;
        }
    }

    [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int what, out int value, int size, out int needed);

    /// <summary>Runs this Purgia as administrator with an argument and waits for it; the exit code, or null when UAC was declined</summary>
    public static async Task<int?> RunElevatedAsync(string arguments)
    {
        if (Environment.ProcessPath is not { } exe) return null;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = true, Verb = "runas" });
            if (p is null) return null;
            await p.WaitForExitAsync();
            return p.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { return null; } // cancelled in UAC
    }

    /// <summary>Restarts elevated; false if UAC declined</summary>
    public static bool RestartElevated()
    {
        var exe = Environment.ProcessPath;
        if (exe is null) return false;
        try
        {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false; // cancelled in UAC
        }
    }
}

public enum ToolAction
{
    /// <summary>Runs a command and shows its output</summary>
    RunCommand,
    /// <summary>Opens a program/link (GUI) and does not wait</summary>
    Launch,
}

public sealed class SystemTool
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required ToolAction Action { get; init; }
    public bool RequiresAdmin { get; init; }
    public string? Warning { get; init; }

    /// <summary>Commands (exe, arguments) executed in order</summary>
    public List<(string File, string Args)> Commands { get; init; } = new();
    /// <summary>Commands that run afterwards in any case, also when the tool was cancelled or failed</summary>
    public List<(string File, string Args)> Finally { get; init; } = new();
    /// <summary>Removes what a cancelled tool leaves behind</summary>
    public Action? CleanUp { get; init; }
}

public static class SystemToolCatalog
{
    public static List<SystemTool> Build()
    {
        var sysDrive = (Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\").TrimEnd('\\');
        return new List<SystemTool>
        {
            new()
            {
                Id = "dism.analyze", Name = "Analyze component store (WinSxS)",
                Description = "Finds out how much space WinSxS takes and whether a cleanup is worth it.",
                Action = ToolAction.RunCommand, RequiresAdmin = true,
                Commands = { ("dism.exe", "/Online /Cleanup-Image /AnalyzeComponentStore") },
            },
            new()
            {
                Id = "dism.cleanup", Name = "Clean up component store",
                Description = "Removes superseded versions of system components (safe, may take several minutes).",
                Action = ToolAction.RunCommand, RequiresAdmin = true,
                Commands = { ("dism.exe", "/Online /Cleanup-Image /StartComponentCleanup") },
            },
            new()
            {
                Id = "dism.resetbase", Name = "Clean up components permanently (ResetBase)",
                Description = "Frees the most space, but installed updates can no longer be uninstalled.",
                Warning = "Irreversible: after this operation existing updates can no longer be uninstalled.",
                Action = ToolAction.RunCommand, RequiresAdmin = true,
                Commands = { ("dism.exe", "/Online /Cleanup-Image /StartComponentCleanup /ResetBase") },
            },
            new()
            {
                Id = "wu.deep", Name = "Deep Windows Update cleanup",
                Description = @"Stops the Windows Update and BITS services, empties SoftwareDistribution\Download and starts the services again.",
                Action = ToolAction.RunCommand, RequiresAdmin = true,
                Commands =
                {
                    ("net.exe", "stop wuauserv /y"),
                    ("net.exe", "stop bits /y"),
                    ("cmd.exe", $"/c rd /s /q \"{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution", "Download")}\" & md \"{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution", "Download")}\""),
                },
                Finally = { ("net.exe", "start bits"), ("net.exe", "start wuauserv") },
            },
            new()
            {
                Id = "hiber.off", Name = "Turn off hibernation (deletes hiberfil.sys)",
                Description = "Frees several GB (size ~ 40 % of RAM). Also turns off Fast Startup.",
                Warning = "Hibernation and Fast Startup will stop working.",
                Action = ToolAction.RunCommand, RequiresAdmin = true,
                Commands = { ("powercfg.exe", "/hibernate off") },
            },
            new()
            {
                Id = "hiber.on", Name = "Turn on hibernation",
                Description = "Restores hiberfil.sys and Fast Startup.",
                Action = ToolAction.RunCommand, RequiresAdmin = true,
                Commands = { ("powercfg.exe", "/hibernate on") },
            },
            new()
            {
                Id = "vss.list", Name = "Space used by restore points",
                Description = "Shows how much space System Protection (shadow copies) uses.",
                Action = ToolAction.RunCommand, RequiresAdmin = true,
                Commands = { ("vssadmin.exe", "list shadowstorage") },
            },
            new()
            {
                Id = "vss.gui", Name = "Manage restore points",
                Description = "Opens System Protection, where you can limit or delete restore points.",
                Action = ToolAction.Launch,
                Commands = { ("SystemPropertiesProtection.exe", "") },
            },
            new()
            {
                Id = "defrag", Name = $"Optimize drive {sysDrive} (TRIM / defrag)",
                Description = "Sends TRIM on SSDs, defragments HDDs.",
                Action = ToolAction.RunCommand, RequiresAdmin = true,
                Commands = { ("defrag.exe", $"{sysDrive} /O /U /V") },
            },
            new()
            {
                Id = "cipher", Name = $"Wipe free space on drive {sysDrive}",
                Description = "Overwrites unused space three times (cipher /w) so that deleted files cannot be recovered. Existing files stay untouched.",
                Warning = "Takes a long time (tens of minutes to hours) and temporarily fills the disk. Pointless on SSDs – TRIM removes deleted data automatically.",
                Action = ToolAction.RunCommand,
                Commands = { ("cipher.exe", $"/w:{sysDrive}\\") },
                CleanUp = () => RemoveCipherFiles(sysDrive + "\\"),
            },
            new()
            {
                Id = "repair.file", Name = "Repair a damaged photo or document",
                Description = "Cut-off JPEG and PNG photos (e.g. from a broken memory card) and DOCX, XLSX, PPTX, ODT or ZIP files that no longer open. The repaired copy is saved next to the original.",
                Action = ToolAction.RunCommand,
            },
            new()
            {
                Id = "locks.file", Name = "Which app is locking a file?",
                Description = "Shows the programs that keep a file open – the cause of “file in use” errors when deleting, moving or renaming – and can close them politely.",
                Action = ToolAction.RunCommand,
            },
            new()
            {
                Id = "locks.folder", Name = "Which apps are locking files in a folder?",
                Description = "The same for every file in a folder (up to 5,000 files) – e.g. when a folder or USB drive cannot be deleted or ejected.",
                Action = ToolAction.RunCommand,
            },
            new()
            {
                Id = "dns.flush", Name = "Flush DNS cache",
                Description = "Fixes pages not loading after a DNS change.",
                Action = ToolAction.RunCommand,
                Commands = { ("ipconfig.exe", "/flushdns") },
            },
            new()
            {
                Id = "cleanmgr", Name = "Windows Disk Cleanup (including Windows.old)",
                Description = "The classic Windows tool – can also remove the previous Windows installation.",
                Action = ToolAction.Launch,
                Commands = { ("cleanmgr.exe", $"/d {sysDrive.TrimEnd(':')}") },
            },
            new()
            {
                Id = "storagesense", Name = "Storage Sense settings",
                Description = "Automatic Windows cleanup (Storage Sense).",
                Action = ToolAction.Launch,
                Commands = { ("ms-settings:storagesense", "") },
            },
            new()
            {
                Id = "apps", Name = "Installed apps",
                Description = "Uninstall programs you do not use – that often frees the most space.",
                Action = ToolAction.Launch,
                Commands = { ("ms-settings:appsfeatures", "") },
            },
        };
    }

    /// <summary>Runs the tool and streams the output lines</summary>
    public static async Task<int> RunAsync(SystemTool tool, Action<string> output, CancellationToken ct)
    {
        if (tool.Action == ToolAction.Launch)
        {
            foreach (var (file, args) in tool.Commands)
            {
                Process.Start(new ProcessStartInfo(Util.SystemExe.Find(file), args) { UseShellExecute = true })?.Dispose();
                output($"Started: {file} {args}".TrimEnd());
            }
            return 0;
        }

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding enc;
        try { enc = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
        catch { enc = Encoding.UTF8; }

        int last = 0;
        try
        {
            foreach (var (file, args) in tool.Commands) last = await RunCommandAsync(file, args, enc, output, ct);
        }
        finally
        {
            foreach (var (file, args) in tool.Finally) last = await RunCommandAsync(file, args, enc, output, CancellationToken.None);
            tool.CleanUp?.Invoke();
            Log.Flush();
        }
        return last;
    }

    /// <summary>A cancelled "cipher /w" leaves its files on the drive, which stays full</summary>
    internal static void RemoveCipherFiles(string driveRoot)
    {
        var folder = Path.Combine(driveRoot, "EFSTMPWP");
        try
        {
            if (!Directory.Exists(folder) || IO.SafeWalker.IsReparseDirectory(folder)) return;
            foreach (var f in Directory.GetFiles(folder, "*.tmp")) File.Delete(f);
            Directory.Delete(folder); // not when there is something else in it
            Log.Write($"TOOL removed the temporary files in {folder}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"TOOL {folder} stays: {ex.Message}"); }
    }

    private static async Task<int> RunCommandAsync(string file, string args, Encoding enc, Action<string> output, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        output($"> {file} {args}");
        Log.Write($"TOOL {file} {args}");

        var psi = new ProcessStartInfo(Util.SystemExe.Find(file), args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = enc,
            StandardErrorEncoding = enc,
        };
        using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            output(e.Data.TrimEnd());
            LiveLog.Info(e.Data.Trim());
        };
        p.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            output("! " + e.Data.TrimEnd());
            LiveLog.Warn(e.Data.Trim());
        };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        int code = p.ExitCode;
        output($"(exit code {code})");
        if (code == 0) LiveLog.Done($"{Path.GetFileName(file)} – done");
        else LiveLog.Warn($"{Path.GetFileName(file)} – exit code {code}");
        output("");
        return code;
    }
}
