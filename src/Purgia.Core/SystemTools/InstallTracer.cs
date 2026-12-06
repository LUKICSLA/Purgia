using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

public sealed class TraceItem
{
    public LeftoverKind Kind { get; set; }
    public string Path { get; set; } = "";
    public string? ValueName { get; set; }
}

/// <summary>What an installation added, recorded by comparing the PC before and after it</summary>
public sealed class InstallTrace
{
    public string Name { get; set; } = "";
    public string Installer { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public List<TraceItem> Items { get; set; } = new();
    /// <summary>Uninstall keys the installation created ("HKLM\..."), used to match the installed program</summary>
    public List<string> UninstallKeys { get; set; } = new();
    public string File { get; set; } = "";

    public int Count(LeftoverKind k) => Items.Count(i => i.Kind == k);
}

/// <summary>Install with tracking: snapshot, run the installer, snapshot again, keep the difference</summary>
public static class InstallTracer
{
    public sealed class Snapshot
    {
        public HashSet<string> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>"key|value" of Run entries</summary>
        public HashSet<string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Services { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Tasks { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> UninstallKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Purgia", "traces");

    // folders that change all the time, never part of an installation
    private static readonly HashSet<string> Busy = new(StringComparer.OrdinalIgnoreCase) { "Temp", "Purgia", "CrashDumps", "D3DSCache", "Packages" };

    private const string UninstallPath = @"Microsoft\Windows\CurrentVersion\Uninstall";
    private static readonly string[] RunKeys =
    {
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
        @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
    };

    /// <summary>Folders two levels deep in the program roots, shortcuts, registry Software two levels deep, services, tasks</summary>
    public static async Task<Snapshot> TakeAsync(CancellationToken ct)
    {
        var s = new Snapshot();
        await Task.Run(() =>
        {
            foreach (var root in Leftovers.DefaultRoots())
                foreach (var d1 in Dirs(root.Path))
                {
                    ct.ThrowIfCancellationRequested();
                    if (Busy.Contains(Path.GetFileName(d1))) continue;
                    s.Folders.Add(d1);
                    foreach (var d2 in Dirs(d1)) s.Folders.Add(d2);
                }
            foreach (var dir in ShortcutDirs())
            {
                try
                {
                    foreach (var f in Directory.EnumerateFileSystemEntries(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }))
                        if (Directory.Exists(f)) s.Folders.Add(f); else s.Files.Add(f);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            if (!OperatingSystem.IsWindows()) return;

            foreach (var (prefix, software) in new[] { ("HKCU", "Software"), ("HKLM", "SOFTWARE"), ("HKLM", @"SOFTWARE\WOW6432Node") })
            {
                using var sw = Open($"{prefix}\\{software}");
                if (sw is null) continue;
                foreach (var k1 in SubKeys(sw))
                {
                    if (k1.Equals("Classes", StringComparison.OrdinalIgnoreCase) || k1.Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase)) continue;
                    var full1 = $"{prefix}\\{software}\\{k1}";
                    s.Keys.Add(full1);
                    using var sk = Leftovers.Sub(sw, k1);
                    if (sk is not null) foreach (var k2 in SubKeys(sk)) s.Keys.Add($"{full1}\\{k2}");
                }
                using var un = Open($"{prefix}\\{software}\\{UninstallPath}");
                if (un is not null) foreach (var k in SubKeys(un)) s.UninstallKeys.Add($"{prefix}\\{software}\\{UninstallPath}\\{k}");
            }
            foreach (var run in RunKeys)
            {
                using var k = Open(run);
                if (k is not null) foreach (var v in k.GetValueNames()) s.Values.Add($"{run}|{v}");
            }
            using var services = Open(@"HKLM\SYSTEM\CurrentControlSet\Services");
            if (services is not null) foreach (var name in SubKeys(services)) s.Services.Add(name);
        }, ct);
        foreach (var (id, _) in await Leftovers.ListTasksAsync(ct)) s.Tasks.Add(id);
        return s;
    }

    /// <summary>What appeared between the two snapshots (only the top-most new folders and keys)</summary>
    public static InstallTrace Diff(Snapshot before, Snapshot after, string name, string installer)
    {
        var t = new InstallTrace { Name = name, Installer = installer, CreatedUtc = DateTime.UtcNow };
        static IEnumerable<string> TopMost(IEnumerable<string> added) =>
            added.OrderBy(p => p.Length).Aggregate(new List<string>(), (acc, p) =>
            {
                if (!acc.Any(a => p.StartsWith(a + "\\", StringComparison.OrdinalIgnoreCase) || p.StartsWith(a + "/", StringComparison.OrdinalIgnoreCase))) acc.Add(p);
                return acc;
            });

        var newFolders = TopMost(after.Folders.Except(before.Folders, StringComparer.OrdinalIgnoreCase)).ToList();
        t.Items.AddRange(newFolders.Select(p => new TraceItem { Kind = LeftoverKind.Folder, Path = p }));
        t.Items.AddRange(after.Files.Except(before.Files, StringComparer.OrdinalIgnoreCase)
            .Where(f => !newFolders.Any(d => f.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase) || f.StartsWith(d + "/", StringComparison.OrdinalIgnoreCase)))
            .Select(p => new TraceItem { Kind = LeftoverKind.File, Path = p }));
        t.Items.AddRange(TopMost(after.Keys.Except(before.Keys, StringComparer.OrdinalIgnoreCase)).Select(p => new TraceItem { Kind = LeftoverKind.RegistryKey, Path = p }));
        foreach (var v in after.Values.Except(before.Values, StringComparer.OrdinalIgnoreCase))
        {
            int bar = v.LastIndexOf('|');
            t.Items.Add(new TraceItem { Kind = LeftoverKind.RegistryValue, Path = v[..bar], ValueName = v[(bar + 1)..] });
        }
        t.Items.AddRange(after.Services.Except(before.Services, StringComparer.OrdinalIgnoreCase).Select(p => new TraceItem { Kind = LeftoverKind.Service, Path = p }));
        t.Items.AddRange(after.Tasks.Except(before.Tasks, StringComparer.OrdinalIgnoreCase).Select(p => new TraceItem { Kind = LeftoverKind.Task, Path = p }));
        t.UninstallKeys = after.UninstallKeys.Except(before.UninstallKeys, StringComparer.OrdinalIgnoreCase).ToList();
        return t;
    }

    public static void Save(InstallTrace trace)
    {
        Directory.CreateDirectory(Folder);
        if (trace.File.Length == 0)
        {
            var safe = string.Concat(trace.Name.Select(c => char.IsLetterOrDigit(c) ? c : '_')).Trim('_');
            trace.File = Path.Combine(Folder, $"{(safe.Length == 0 ? "install" : safe)}_{trace.CreatedUtc:yyyyMMdd_HHmmss}.json");
        }
        System.IO.File.WriteAllText(trace.File, JsonSerializer.Serialize(trace, new JsonSerializerOptions { WriteIndented = true }));
        Log.Write($"TRACE saved {trace.File}: {trace.Items.Count} items");
    }

    public static List<InstallTrace> LoadAll()
    {
        var list = new List<InstallTrace>();
        if (!Directory.Exists(Folder)) return list;
        foreach (var f in Directory.GetFiles(Folder, "*.json"))
        {
            try
            {
                var t = JsonSerializer.Deserialize<InstallTrace>(System.IO.File.ReadAllText(f));
                if (t is null) continue;
                t.File = f;
                list.Add(t);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        }
        return list.OrderByDescending(t => t.CreatedUtc).ToList();
    }

    public static void Delete(InstallTrace trace)
    {
        try { if (System.IO.File.Exists(trace.File)) System.IO.File.Delete(trace.File); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The trace that created this program's uninstall entry</summary>
    public static InstallTrace? Match(IEnumerable<InstallTrace> traces, InstalledApp app) =>
        traces.FirstOrDefault(t => t.UninstallKeys.Any(k => k.Equals(app.KeyId, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Runs the installer and waits until it and the processes it started have finished</summary>
    public static async Task RunInstallerAsync(string installer, Action<string>? onLine, CancellationToken ct)
    {
        var psi = installer.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)
            ? new ProcessStartInfo("msiexec.exe", $"/i \"{installer}\"") { UseShellExecute = true }
            : new ProcessStartInfo(installer) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(installer) ?? "" };
        Log.Write($"TRACE install {installer}");
        var started = DateTime.Now;
        using var p = Process.Start(psi);
        onLine?.Invoke("Waiting for the installer to finish");
        if (p is not null) await p.WaitForExitAsync(ct);
        await AppUninstaller.WaitForSetupProcessesAsync(started, ct);
    }

    private static IEnumerable<string> ShortcutDirs() => new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
    }.Where(d => d.Length > 0 && Directory.Exists(d));

    private static IEnumerable<string> Dirs(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : Array.Empty<string>(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    private static RegistryKey? Open(string fullKey)
    {
        int sep = fullKey.IndexOf('\\');
        var hive = fullKey[..sep].Equals("HKCU", StringComparison.OrdinalIgnoreCase) ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
        try { return RegistryKey.OpenBaseKey(hive, RegistryView.Registry64).OpenSubKey(fullKey[(sep + 1)..]); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    private static IEnumerable<string> SubKeys(RegistryKey k)
    {
        try { return k.GetSubKeyNames(); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return Array.Empty<string>(); }
    }
}
