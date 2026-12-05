using System.Diagnostics;
using Microsoft.Win32;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

public enum StartupSource
{
    UserRun,
    MachineRun,
    MachineRun32,
    UserStartupFolder,
    CommonStartupFolder,
}

public sealed class StartupItem
{
    public required string Name { get; init; }
    public required string Command { get; init; }
    public required StartupSource Source { get; init; }
    public required bool Enabled { get; set; }
    public string? FilePath { get; init; }
    public bool FileExists { get; init; }
    public string Publisher { get; init; } = "";

    /// <summary>StartupApproved value name</summary>
    public required string ApprovedValueName { get; init; }

    public bool RequiresAdmin => Source is StartupSource.MachineRun or StartupSource.MachineRun32 or StartupSource.CommonStartupFolder;

    public string SourceText => Source switch
    {
        StartupSource.UserRun => "Registry – current user",
        StartupSource.MachineRun => "Registry – all users",
        StartupSource.MachineRun32 => "Registry – all users (32-bit)",
        StartupSource.UserStartupFolder => "Startup folder",
        StartupSource.CommonStartupFolder => "Startup folder (all users)",
        _ => Source.ToString(),
    };
}

/// <summary>Startup entries; toggled like Task Manager, never deleted</summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunKey32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    public static List<StartupItem> List()
    {
        var list = new List<StartupItem>();
        if (!OperatingSystem.IsWindows()) return list;

        ReadRun(list, RegistryHive.CurrentUser, RunKey, StartupSource.UserRun);
        ReadRun(list, RegistryHive.LocalMachine, RunKey, StartupSource.MachineRun);
        ReadRun(list, RegistryHive.LocalMachine, RunKey32, StartupSource.MachineRun32);
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), StartupSource.UserStartupFolder);
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), StartupSource.CommonStartupFolder);

        return list.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static void ReadRun(List<StartupItem> list, RegistryHive hive, string path, StartupSource source)
    {
        try
        {
            using var key = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64).OpenSubKey(path);
            if (key is null) return;
            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrEmpty(name)) continue;
                var cmd = key.GetValue(name, "", RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? "";
                var (file, _) = CommandLine.Split(cmd);
                list.Add(Make(name, cmd, source, file, name));
            }
        }
        catch { }
    }

    private static void ReadFolder(List<StartupItem> list, string folder, StartupSource source)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(folder))
            {
                var fileName = Path.GetFileName(f);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(Make(Path.GetFileNameWithoutExtension(f), f, source, f, fileName));
            }
        }
        catch { }
    }

    private static StartupItem Make(string name, string cmd, StartupSource source, string file, string approvedName)
    {
        bool exists = false;
        string publisher = "";
        try
        {
            exists = File.Exists(file) || !Path.IsPathFullyQualified(file); // relative ones (e.g. rundll32) are treated as existing
            if (File.Exists(file) && !file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                publisher = FileVersionInfo.GetVersionInfo(file).CompanyName ?? "";
        }
        catch { }

        return new StartupItem
        {
            Name = name, Command = cmd, Source = source, FilePath = file, FileExists = exists, Publisher = publisher.Trim(),
            ApprovedValueName = approvedName, Enabled = ReadEnabled(source, approvedName),
        };
    }

    private static (RegistryHive Hive, string Key) ApprovedLocation(StartupSource s) => s switch
    {
        StartupSource.UserRun => (RegistryHive.CurrentUser, $@"{Approved}\Run"),
        StartupSource.MachineRun => (RegistryHive.LocalMachine, $@"{Approved}\Run"),
        StartupSource.MachineRun32 => (RegistryHive.LocalMachine, $@"{Approved}\Run32"),
        StartupSource.UserStartupFolder => (RegistryHive.CurrentUser, $@"{Approved}\StartupFolder"),
        _ => (RegistryHive.LocalMachine, $@"{Approved}\StartupFolder"),
    };

    private static bool ReadEnabled(StartupSource source, string valueName)
    {
        try
        {
            var (hive, path) = ApprovedLocation(source);
            using var key = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64).OpenSubKey(path);
            if (key?.GetValue(valueName) is byte[] data && data.Length > 0)
                return IsEnabledFlag(data[0]);
        }
        catch { }
        return true; // no record = enabled
    }

    /// <summary>StartupApproved: even = enabled, odd = disabled</summary>
    public static bool IsEnabledFlag(byte b) => (b & 1) == 0;

    /// <summary>StartupApproved value: flag + FILETIME</summary>
    public static byte[] BuildApprovedValue(bool enabled, DateTime nowUtc)
    {
        var data = new byte[12];
        data[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled) BitConverter.GetBytes(nowUtc.ToFileTimeUtc()).CopyTo(data, 4);
        return data;
    }

    public static void SetEnabled(StartupItem item, bool enabled)
    {
        var (hive, path) = ApprovedLocation(item.Source);
        using var key = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64).CreateSubKey(path, writable: true)
                        ?? throw new IOException("Could not open StartupApproved.");
        key.SetValue(item.ApprovedValueName, BuildApprovedValue(enabled, DateTime.UtcNow), RegistryValueKind.Binary);
        item.Enabled = enabled;
        Log.Write($"STARTUP {(enabled ? "enabled" : "disabled")}: {item.Name} ({item.SourceText})");
    }
}
