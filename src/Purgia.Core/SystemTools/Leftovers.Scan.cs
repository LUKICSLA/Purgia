using System.Text.Json;
using Microsoft.Win32;
using Purgia.Core.IO;
using Purgia.Core.RegistryCleaning;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

public static partial class Leftovers
{
    /// <summary>Everything the program left behind: folders, shortcuts, registry, services, tasks</summary>
    public static async Task<List<Leftover>> ScanAsync(LeftoverTarget t, IReadOnlyCollection<string> others, Action<string>? onLine, CancellationToken ct, ScanDepth depth = ScanDepth.Fast)
    {
        onLine?.Invoke("Looking for leftover folders");
        var roots = DefaultRoots();
        var folders = await Task.Run(() => FindFolders(t, roots, others, ct), ct);
        if (depth == ScanDepth.Deep)
        {
            onLine?.Invoke("Deep scan: looking deeper for folders");
            folders.AddRange(await Task.Run(() => FindFoldersDeep(t, roots, others, folders, ct), ct));
        }
        var all = new List<Leftover>(folders);

        // traced files (shortcuts and single files)
        foreach (var item in t.Trace?.Items ?? new())
            if (item.Kind == LeftoverKind.File && File.Exists(item.Path) && !folders.Any(f => PathSafety.IsSameOrUnder(item.Path, f.Path)))
                all.Add(Traced(t, item));

        if (OperatingSystem.IsWindows())
        {
            onLine?.Invoke("Looking for shortcuts");
            all.AddRange(await Task.Run(() => FindShortcuts(t, folders, ct), ct));
            onLine?.Invoke("Looking in the registry");
            all.AddRange(await Guarded(() => FindRegistry(t, folders), "registry", ct));
            onLine?.Invoke("Looking for services and scheduled tasks");
            all.AddRange(await Guarded(() => FindServices(folders), "services", ct));
            all.AddRange(await Guarded(() => FindTracedServices(t), "tracked services", ct));
            all.AddRange(await FindTasksAsync(t, folders, ct));
            if (depth == ScanDepth.Deep)
            {
                onLine?.Invoke("Deep scan: searching the whole registry for references to the program");
                var refs = ReferencePaths(t, folders, roots.Select(r => SafeNormalize(r.Path)).Where(p => p.Length > 0).ToList(), others);
                all.AddRange(await Guarded(() => FindRegistryDeep(t, refs, ct), "deep registry", ct));
            }
        }

        var unique = all.GroupBy(l => l.Id).Select(g => g.OrderBy(l => l.Confidence).First()).ToList();
        // a key or value inside a key that is removed anyway is not listed separately
        var keyPaths = unique.Where(l => l.Kind == LeftoverKind.RegistryKey).Select(l => l.Path).ToList();
        unique.RemoveAll(l => (l.Kind == LeftoverKind.RegistryKey && keyPaths.Any(k => l.Path.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase)))
                              || (l.Kind == LeftoverKind.RegistryValue && keyPaths.Any(k => l.Path.Equals(k, StringComparison.OrdinalIgnoreCase) || l.Path.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase))));
        Log.Write($"LEFTOVERS {t.Name}: {unique.Count} found");
        return unique.OrderBy(l => l.Confidence).ThenBy(l => l.Kind).ThenBy(l => l.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>One part of the scan that hits a protected place must not stop the others</summary>
    private static async Task<List<Leftover>> Guarded(Func<List<Leftover>> find, string what, CancellationToken ct)
    {
        try { return await Task.Run(find, ct); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Log.Write($"LEFTOVERS {what} partly skipped: {ex.Message}");
            return new List<Leftover>();
        }
    }

    private static readonly (RegistryHive Hive, string Prefix, string Software)[] SoftwareRoots =
    {
        (RegistryHive.CurrentUser, "HKCU", @"Software"),
        (RegistryHive.LocalMachine, "HKLM", @"SOFTWARE"),
        (RegistryHive.LocalMachine, "HKLM", @"SOFTWARE\WOW6432Node"),
    };

    private static RegistryKey? Open(string fullKey)
    {
        int sep = fullKey.IndexOf('\\');
        if (sep < 0) return null;
        var hive = fullKey[..sep].Equals("HKCU", StringComparison.OrdinalIgnoreCase) ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
        try { return RegistryKey.OpenBaseKey(hive, RegistryView.Registry64).OpenSubKey(fullKey[(sep + 1)..]); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    private static bool KeyExists(string fullKey) { using var k = Open(fullKey); return k is not null; }

    /// <summary>Opens a subkey for reading; keys the user may not read count as missing</summary>
    internal static RegistryKey? Sub(RegistryKey? parent, string name)
    {
        if (parent is null) return null;
        try { return parent.OpenSubKey(name); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException) { return null; }
    }

    private static List<Leftover> FindRegistry(LeftoverTarget t, List<Leftover> folders)
    {
        var result = new List<Leftover>();
        var keys = NameKeys(t.Name, t.Publisher);
        var pubKey = PublisherKey(t.Publisher);

        if (t.UninstallKey.Length > 0 && KeyExists(t.UninstallKey))
            result.Add(new Leftover { Kind = LeftoverKind.RegistryKey, Path = t.UninstallKey, Confidence = LeftoverConfidence.High, Reason = "Uninstall entry" });

        foreach (var (_, prefix, software) in SoftwareRoots)
        {
            using var sw = Open($"{prefix}\\{software}");
            if (sw is null) continue;
            foreach (var name in SafeSubKeys(sw))
            {
                if (RegistrySkip.Contains(name)) continue;
                var n = Normalize(name);
                var full = $"{prefix}\\{software}\\{name}";
                if (keys.Contains(n))
                    result.Add(new Leftover { Kind = LeftoverKind.RegistryKey, Path = full, Confidence = LeftoverConfidence.Medium, Reason = "Settings named like the program" });
                else if (pubKey.Length > 0 && n == pubKey)
                {
                    using var pk = Sub(sw, name);
                    if (pk is null) continue;
                    var subs = SafeSubKeys(pk);
                    var mine = subs.Where(s => keys.Contains(Normalize(s))).ToList();
                    if (mine.Count == 0) continue;
                    if (mine.Count == subs.Count && pk.ValueCount == 0)
                        result.Add(new Leftover { Kind = LeftoverKind.RegistryKey, Path = full, Confidence = LeftoverConfidence.Medium, Reason = "Publisher settings holding only this program" });
                    else
                        foreach (var m in mine)
                            result.Add(new Leftover { Kind = LeftoverKind.RegistryKey, Path = $"{full}\\{m}", Confidence = LeftoverConfidence.Medium, Reason = "Settings named like the program" });
                }
            }
        }

        // App Paths and Run entries pointing into the program's folders
        LeftoverConfidence? Owner(string? command)
        {
            var path = RegistryCleaner.ExtractPath(command);
            if (path is null) return null;
            return folders.FirstOrDefault(f => PathSafety.IsSameOrUnder(path, f.Path))?.Confidence;
        }
        foreach (var (prefix, appPaths) in new[] { ("HKCU", @"Software\Microsoft\Windows\CurrentVersion\App Paths"), ("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths") })
        {
            using var ap = Open($"{prefix}\\{appPaths}");
            if (ap is null) continue;
            foreach (var name in SafeSubKeys(ap))
            {
                using var k = Sub(ap, name);
                if (Owner(k?.GetValue("")?.ToString()) is { } c)
                    result.Add(new Leftover { Kind = LeftoverKind.RegistryKey, Path = $"{prefix}\\{appPaths}\\{name}", Confidence = c, Reason = "App path of the program" });
            }
        }
        foreach (var run in new[] { @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run" })
        {
            using var k = Open(run);
            if (k is null) continue;
            foreach (var v in k.GetValueNames())
                if (Owner(k.GetValue(v)?.ToString()) is { } c)
                    result.Add(new Leftover { Kind = LeftoverKind.RegistryValue, Path = run, ValueName = v, Confidence = c, Reason = "Starts the program at sign-in" });
        }

        // traced keys and values
        foreach (var item in t.Trace?.Items ?? new())
        {
            if (item.Kind == LeftoverKind.RegistryKey && KeyExists(item.Path))
                result.Add(Traced(t, item));
            else if (item.Kind == LeftoverKind.RegistryValue)
            {
                using var k = Open(item.Path);
                if (k?.GetValue(item.ValueName) is not null)
                    result.Add(Traced(t, item));
            }
        }

        // a key inside another found key is removed with it
        var keyItems = result.Where(r => r.Kind == LeftoverKind.RegistryKey).ToList();
        result.RemoveAll(r => r.Kind == LeftoverKind.RegistryKey && keyItems.Any(o => o != r && r.Path.StartsWith(o.Path + "\\", StringComparison.OrdinalIgnoreCase)));
        return result;
    }

    private static List<string> SafeSubKeys(RegistryKey k)
    {
        try { return k.GetSubKeyNames().ToList(); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return new(); }
    }

    private static List<Leftover> FindServices(List<Leftover> folders)
    {
        var result = new List<Leftover>();
        using var services = Open(@"HKLM\SYSTEM\CurrentControlSet\Services");
        if (services is null || folders.Count == 0) return result;
        foreach (var name in SafeSubKeys(services))
        {
            using var k = Sub(services, name);
            var path = RegistryCleaner.ExtractPath(k?.GetValue("ImagePath")?.ToString());
            if (path is null) continue;
            var owner = folders.FirstOrDefault(f => PathSafety.IsSameOrUnder(path, f.Path));
            if (owner is not null)
                result.Add(new Leftover { Kind = LeftoverKind.Service, Path = name, Confidence = owner.Confidence, Reason = $"Service of the program ({k?.GetValue("DisplayName") ?? name})" });
        }
        return result;
    }

    /// <summary>Services the installation added, wherever their files are</summary>
    private static List<Leftover> FindTracedServices(LeftoverTarget t)
    {
        var result = new List<Leftover>();
        foreach (var item in t.Trace?.Items ?? new())
        {
            if (item.Kind != LeftoverKind.Service || item.Path.Length == 0 || item.Path.Contains('\\')) continue;
            using var k = Open($@"HKLM\SYSTEM\CurrentControlSet\Services\{item.Path}");
            if (k is not null) result.Add(TracedService(t, item, k.GetValue("ImagePath")?.ToString() ?? ""));
        }
        return result;
    }

    /// <summary>A service is not backed up, and one with its file in Windows can be a driver other programs use too: the user decides</summary>
    internal static Leftover TracedService(LeftoverTarget t, TraceItem item, string imagePath)
    {
        var image = Environment.ExpandEnvironmentVariables(imagePath).Trim('"', ' ');
        if (image.StartsWith(@"\??\", StringComparison.Ordinal)) image = image[4..];
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        bool inWindows = image.Length == 0 || image.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase) || image.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase)
            || windows.Length > 0 && image.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase);
        return inWindows
            ? new Leftover { Kind = item.Kind, Path = item.Path, Confidence = LeftoverConfidence.Medium, Reason = "Service added by the installation (tracked), its file is in the Windows folder" }
            : Traced(t, item);
    }

    private const string TasksScript = """
        $ErrorActionPreference = 'SilentlyContinue'
        $t = Get-ScheduledTask | Where-Object { $_.TaskPath -notlike '\Microsoft\*' } | ForEach-Object {
          [pscustomobject]@{ Path = $_.TaskPath; Name = $_.TaskName; Exe = [string](($_.Actions | Select-Object -First 1).Execute) }
        }
        ConvertTo-Json -InputObject @($t) -Compress
        """;

    /// <summary>Non-Microsoft scheduled tasks: (path + name, exe)</summary>
    public static async Task<List<(string Id, string Exe)>> ListTasksAsync(CancellationToken ct)
    {
        var list = new List<(string, string)>();
        if (!OperatingSystem.IsWindows()) return list;
        var (_, output, _) = await PowerShellRunner.RunAsync(TasksScript, ct);
        var json = output.Trim();
        if (json.Length == 0) return list;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
            foreach (var e in items)
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                string S(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                if (S("Name").Length > 0) list.Add((S("Path") + S("Name"), Environment.ExpandEnvironmentVariables(S("Exe").Trim('"'))));
            }
        }
        catch (JsonException) { }
        return list;
    }

    private static async Task<List<Leftover>> FindTasksAsync(LeftoverTarget t, List<Leftover> folders, CancellationToken ct)
    {
        var result = new List<Leftover>();
        var traced = (t.Trace?.Items ?? new()).Where(i => i.Kind == LeftoverKind.Task).Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (folders.Count == 0 && traced.Count == 0) return result;
        foreach (var (id, exe) in await ListTasksAsync(ct))
        {
            var owner = exe.Length == 0 ? null : folders.FirstOrDefault(f => PathSafety.IsSameOrUnder(exe, f.Path));
            if (owner is not null)
                result.Add(new Leftover { Kind = LeftoverKind.Task, Path = id, Confidence = owner.Confidence, Reason = "Scheduled task of the program" });
            else if (traced.Contains(id))
                result.Add(Traced(t, new TraceItem { Kind = LeftoverKind.Task, Path = id }));
        }
        return result;
    }
}
