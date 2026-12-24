using Microsoft.Win32;

namespace Purgia.Core.RegistryCleaning;

/// <summary>Conservative registry cleaner: only provably broken paths; backs up keys first</summary>
public static partial class RegistryCleaner
{
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UninstallWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnce = @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string RunWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnceWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string AppPaths = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
    private const string AppPathsWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths";
    private const string MuiCache = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";
    private const string CompatStore = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store";
    private const string CompatLayers = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
    private const string SharedDlls = @"SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs";
    private const string SharedDllsWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\SharedDLLs";
    private const string InstallerFolders = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\Folders";
    private const string HtmlHelp = @"SOFTWARE\Microsoft\Windows\HTML Help";
    private const string Help = @"SOFTWARE\Microsoft\Windows\Help";
    private const string HtmlHelpWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\HTML Help";
    private const string HelpWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\Help";
    private const string Explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer";

    private static readonly RegistryHive HKCU = RegistryHive.CurrentUser;
    private static readonly RegistryHive HKLM = RegistryHive.LocalMachine;

    public static string BackupDirectory { get; } = Path.Combine(Util.AppFolders.Data, "registry-backups");

    // ================================================================== Catalog

    public static List<RegCategory> Categories() => new()
    {
        new()
        {
            Id = "reg.uninstall", Name = "Orphaned uninstall entries",
            Description = "Programs in the “Installed apps” list whose uninstaller and folder no longer exist. Windows Installer (MSI) entries and system components are not checked.",
            TouchesLocalMachine = true,
            Roots = new[] { (HKCU, Uninstall), (HKLM, Uninstall), (HKLM, UninstallWow) },
            Scan = ct => ScanUninstall(ct),
        },
        new()
        {
            Id = "reg.run", Name = "Startup – missing programs",
            Description = "Run/RunOnce entries that start a file that no longer exists.",
            TouchesLocalMachine = true,
            Roots = new[] { (HKCU, Run), (HKCU, RunOnce), (HKLM, Run), (HKLM, RunOnce), (HKLM, RunWow), (HKLM, RunOnceWow) },
            Scan = ct => ScanValuesWithCommand("reg.run", "Startup – missing programs",
                new[] { (HKCU, Run), (HKCU, RunOnce), (HKLM, Run), (HKLM, RunOnce), (HKLM, RunWow), (HKLM, RunOnceWow) }, ct),
        },
        new()
        {
            Id = "reg.apppaths", Name = "App Paths",
            Description = "Program registrations for the Run command (Win+R) whose .exe no longer exists.",
            TouchesLocalMachine = true,
            Roots = new[] { (HKCU, AppPaths), (HKLM, AppPaths), (HKLM, AppPathsWow) },
            Scan = ct => ScanAppPaths(ct),
        },
        new()
        {
            Id = "reg.muicache", Name = "MUICache – names of removed programs",
            Description = "Windows remembers display names of programs that were run. Entries for files that no longer exist are useless.",
            Roots = new[] { (HKCU, MuiCache) },
            Scan = ct => ScanMuiCache(ct),
        },
        new()
        {
            Id = "reg.appcompat", Name = "Program compatibility entries",
            Description = "Compatibility Assistant and “Run in compatibility mode” settings for programs that no longer exist.",
            TouchesLocalMachine = true,
            Roots = new[] { (HKCU, CompatStore), (HKCU, CompatLayers), (HKLM, CompatLayers) },
            Scan = ct => ScanValueNamesAsPaths("reg.appcompat", "Program compatibility entries",
                new[] { (HKCU, CompatStore), (HKCU, CompatLayers), (HKLM, CompatLayers) }, directories: false, ct),
        },
        new()
        {
            Id = "reg.shareddlls", Name = "Shared DLLs – missing files",
            Description = "Shared library counters (SharedDLLs) for files that no longer exist.",
            TouchesLocalMachine = true,
            Roots = new[] { (HKLM, SharedDlls), (HKLM, SharedDllsWow) },
            Scan = ct => ScanValueNamesAsPaths("reg.shareddlls", "Shared DLLs – missing files",
                new[] { (HKLM, SharedDlls), (HKLM, SharedDllsWow) }, directories: false, ct),
        },
        new()
        {
            Id = "reg.help", Name = "Help files – missing",
            Description = "Registrations of .chm/.hlp files that no longer exist.",
            TouchesLocalMachine = true,
            Roots = new[] { (HKLM, HtmlHelp), (HKLM, Help), (HKLM, HtmlHelpWow), (HKLM, HelpWow) },
            Scan = ct => ScanHelp(ct),
        },
        new()
        {
            Id = "reg.installerfolders", Name = "Windows Installer folders – missing",
            Description = "Records of folders created by MSI installers that no longer exist.",
            DefaultEnabled = false, TouchesLocalMachine = true,
            Roots = new[] { (HKLM, InstallerFolders) },
            Scan = ct => ScanValueNamesAsPaths("reg.installerfolders", "Windows Installer folders – missing",
                new[] { (HKLM, InstallerFolders) }, directories: true, ct),
        },
        new()
        {
            Id = "reg.mru", Name = "Privacy – Run, address bar and dialog history",
            Description = "Clears the lists of recently typed commands (Win+R), Explorer paths, recent documents and last files in Open/Save dialogs.",
            DefaultEnabled = false,
            Roots = new[]
            {
                (HKCU, $@"{Explorer}\RunMRU"), (HKCU, $@"{Explorer}\TypedPaths"), (HKCU, $@"{Explorer}\RecentDocs"),
                (HKCU, $@"{Explorer}\ComDlg32\OpenSavePidlMRU"), (HKCU, $@"{Explorer}\ComDlg32\LastVisitedPidlMRU"),
            },
            Scan = ct => ScanMru(ct),
        },
    };
}
