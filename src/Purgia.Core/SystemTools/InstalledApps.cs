using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

public sealed class InstalledApp
{
    public required string Name { get; init; }
    public string Version { get; init; } = "";
    public string Publisher { get; init; } = "";
    public DateTime? InstallDate { get; init; }
    public long SizeBytes { get; init; }
    public string UninstallString { get; init; } = "";
    public string InstallLocation { get; init; } = "";
    public bool PerUser { get; init; }
    public bool Is32Bit { get; init; }
    public string QuietUninstallString { get; init; } = "";
    public string DisplayIcon { get; init; } = "";
    /// <summary>Uninstall key: HKCU/HKLM + path (Wow6432Node included)</summary>
    public RegistryHive Hive { get; init; } = RegistryHive.LocalMachine;
    public string KeyPath { get; init; } = "";
    public bool IsMsi { get; init; }

    public string KeyId => $"{(Hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM")}\\{KeyPath}";

    /// <summary>Exe of the uninstaller (msiexec for MSI)</summary>
    public string UninstallerPath => CommandLine.Split(UninstallString).File;

    /// <summary>The uninstaller is gone - the program can only be removed by force</summary>
    public bool UninstallerMissing => !IsMsi && UninstallerPath is { Length: > 0 } p && Path.IsPathRooted(p) && !File.Exists(p);
}

/// <summary>Installed programs (no system components or updates)</summary>
public static class InstalledApps
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UninstallWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    public static List<InstalledApp> List()
    {
        var list = new List<InstalledApp>();
        if (!OperatingSystem.IsWindows()) return list;
        Read(list, RegistryHive.CurrentUser, UninstallKey, perUser: true, is32: false);
        Read(list, RegistryHive.LocalMachine, UninstallKey, perUser: false, is32: false);
        Read(list, RegistryHive.LocalMachine, UninstallWow, perUser: false, is32: true);

        return list
            .GroupBy(a => (a.Name.ToLowerInvariant(), a.Version))
            .Select(g => g.OrderByDescending(a => a.SizeBytes).First())
            .OrderByDescending(a => a.SizeBytes)
            .ToList();
    }

    private static void Read(List<InstalledApp> list, RegistryHive hive, string path, bool perUser, bool is32)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64).OpenSubKey(path);
            if (root is null) return;
            foreach (var sub in root.GetSubKeyNames())
            {
                try
                {
                    using var k = root.OpenSubKey(sub);
                    if (k is null) continue;
                    string S(string n) => k.GetValue(n)?.ToString()?.Trim() ?? "";

                    var name = S("DisplayName");
                    if (name.Length == 0) continue;
                    if (S("SystemComponent") == "1") continue;
                    if (S("ParentKeyName").Length > 0) continue;
                    if (S("ReleaseType") is "Update" or "Hotfix" or "Security Update") continue;
                    var uninstall = S("UninstallString");
                    if (uninstall.Length == 0) continue;

                    long size = 0;
                    if (k.GetValue("EstimatedSize") is int kb && kb > 0) size = kb * 1024L;

                    DateTime? date = null;
                    if (DateTime.TryParseExact(S("InstallDate"), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                        date = d;

                    list.Add(new InstalledApp
                    {
                        Name = name, Version = S("DisplayVersion"), Publisher = S("Publisher"), InstallDate = date,
                        SizeBytes = size, UninstallString = uninstall, InstallLocation = S("InstallLocation").Trim('"'),
                        PerUser = perUser, Is32Bit = is32,
                        QuietUninstallString = S("QuietUninstallString"), DisplayIcon = S("DisplayIcon").Trim('"'),
                        Hive = hive, KeyPath = path + "\\" + sub,
                        IsMsi = S("WindowsInstaller") == "1" || uninstall.Contains("msiexec", StringComparison.OrdinalIgnoreCase),
                    });
                }
                catch { }
            }
        }
        catch { }
    }

    /// <summary>Runs the uninstaller</summary>
    public static void Uninstall(InstalledApp app)
    {
        var (file, args) = CommandLine.Split(app.UninstallString);
        Log.Write($"UNINSTALL {app.Name}: {app.UninstallString}");
        Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true })?.Dispose();
    }

    /// <summary>The uninstall entry still exists</summary>
    public static bool StillInstalled(InstalledApp app)
    {
        if (!OperatingSystem.IsWindows() || app.KeyPath.Length == 0) return false;
        try
        {
            using var k = RegistryKey.OpenBaseKey(app.Hive, RegistryView.Registry64).OpenSubKey(app.KeyPath);
            return k is not null;
        }
        catch { return true; }
    }
}
