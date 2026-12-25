using System.Text.Json;
using Microsoft.Win32;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

public enum BackgroundKind { Startup, Task, Service, Process }

/// <summary>Something that runs in the background on behalf of an application</summary>
public sealed record BackgroundItem(BackgroundKind Kind, string Name, string Id, string Exe, bool Active, long Memory = 0);

/// <summary>An application with its background items</summary>
public sealed class BackgroundApp
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public List<BackgroundItem> Items { get; } = new();
    /// <summary>Security software and hardware drivers - sleeping them could leave the PC unprotected or a device without its helper</summary>
    public bool Protected { get; set; }
    public bool Sleeping { get; set; }

    public int Startup => Items.Count(i => i.Kind == BackgroundKind.Startup && i.Active);
    public int Tasks => Items.Count(i => i.Kind == BackgroundKind.Task && i.Active);
    public int Services => Items.Count(i => i.Kind == BackgroundKind.Service && i.Active);
    public long Memory => Items.Where(i => i.Kind == BackgroundKind.Process).Sum(i => i.Memory);
    public bool Running => Items.Any(i => i.Kind == BackgroundKind.Process);
    public bool HasWork => Items.Any(i => i.Kind != BackgroundKind.Process && i.Active);
}

/// <summary>What was changed when an app was put to sleep - so it can be woken exactly as it was</summary>
public sealed class SleepingApp
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime SinceUtc { get; set; }
    /// <summary>Its auto-start services are set to start on demand as well</summary>
    public bool IncludeServices { get; set; } = true;
    public List<SleepChange> Changes { get; set; } = new();
}

public sealed class SleepChange
{
    public BackgroundKind Kind { get; set; }
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Service: "auto" or "delayed-auto"; others: "enabled"</summary>
    public string Previous { get; set; } = "enabled";
}

/// <summary>Performance optimizer: puts background apps to sleep - no startup entries, scheduled tasks or auto-start services until you open the app yourself</summary>
public static class AppSleep
{
    private static readonly string[] ProtectedWords =
    {
        "defender", "antivirus", "anti-virus", "security", "firewall", "kaspersky", "eset", "avast", "avg", "bitdefender", "norton", "mcafee",
        "malwarebytes", "sophos", "trend micro", "webroot", "f-secure", "panda", "comodo", "gdata", "g data",
        "nvidia", "amd", "radeon", "intel", "realtek", "synaptics", "elan", "dolby", "waves", "conexant", "nahimic", "bluetooth", "thunderbolt",
        "purgia",
    };

    private static readonly HashSet<string> VendorFolders = new(StringComparer.OrdinalIgnoreCase) { "Microsoft", "Google", "Common Files", "Packages" };

    private static readonly System.Text.RegularExpressions.Regex ProtectedRegex = new(
        @"\b(" + string.Join("|", ProtectedWords.Select(System.Text.RegularExpressions.Regex.Escape)) + @")\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Display name from a group key: Microsoft\OneDrive -> OneDrive</summary>
    public static string NameOf(string key) => key.Split('\\').Last();

    /// <summary>Antivirus and hardware helpers stay awake</summary>
    public static bool IsProtected(string text) => ProtectedRegex.IsMatch(text);

    private const string ListScript = """
        $ErrorActionPreference = 'SilentlyContinue'
        $win = $env:WINDIR
        $tasks = Get-ScheduledTask | Where-Object { $_.TaskPath -notlike '\Microsoft\*' } | ForEach-Object {
          $a = $_.Actions | Select-Object -First 1
          [pscustomobject]@{ Kind = 'Task'; Name = $_.TaskName; Id = $_.TaskPath + '|' + $_.TaskName; State = [string]$_.State; Exe = [string]$a.Execute; Mem = 0 }
        }
        $svcs = Get-CimInstance Win32_Service | Where-Object { $_.StartMode -eq 'Auto' -and $_.PathName -and $_.PathName -notlike "*$win\*" } | ForEach-Object {
          [pscustomobject]@{ Kind = 'Service'; Name = [string]$_.DisplayName; Id = [string]$_.Name; State = [string]$_.State; Exe = [string]$_.PathName; Mem = 0 }
        }
        $procs = Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -and $_.ExecutablePath -notlike "$win\*" } | ForEach-Object {
          [pscustomobject]@{ Kind = 'Process'; Name = [string]$_.Name; Id = [string]$_.ProcessId; State = 'Running'; Exe = [string]$_.ExecutablePath; Mem = [int64]$_.WorkingSetSize }
        }
        ConvertTo-Json -InputObject @(@($tasks) + @($svcs) + @($procs)) -Compress
        """;

    /// <summary>Executable from a command line: "C:\x y\a.exe" -arg, C:\x\a.exe /arg, %ProgramFiles%\a.exe</summary>
    public static string ExeOf(string command)
    {
        var c = Environment.ExpandEnvironmentVariables(command.Trim());
        if (c.StartsWith('"'))
        {
            int end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : c.Trim('"');
        }
        int exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? c[..(exe + 4)] : c.Split(' ')[0];
    }

    /// <summary>Folder an app is installed in, used to group its items: the first folder below Program Files / AppData, else the exe name</summary>
    public static string AppKey(string exe, IEnumerable<string> roots)
    {
        var path = exe.Replace('/', '\\').Trim();
        foreach (var root in roots.Where(r => r.Length > 0).Select(r => r.Replace('/', '\\').TrimEnd('\\') + "\\").OrderByDescending(r => r.Length))
        {
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            var parts = path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            // Store apps: WindowsApps\Publisher.App_1.2.3_x64__id\app.exe
            if (parts[0].Equals("WindowsApps", StringComparison.OrdinalIgnoreCase) && parts.Length >= 3) return parts[1].Split('_')[0];
            // shared vendor folders hold unrelated apps: Microsoft\OneDrive, Google\Chrome, Common Files\X
            if (VendorFolders.Contains(parts[0]) && parts.Length >= 3) return parts[0] + "\\" + parts[1];
            return parts[0];
        }
        var file = path.Split('\\').Last();
        return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
    }

    public static IEnumerable<string> DefaultRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(local, "Programs"),
            local,
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        };
    }

    public static List<BackgroundItem> ParseItems(string json)
    {
        var list = new List<BackgroundItem>();
        json = json.Trim();
        if (json.Length == 0) return list;
        using var doc = JsonDocument.Parse(json);
        var arr = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
        foreach (var e in arr)
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            string S(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            if (!Enum.TryParse<BackgroundKind>(S("Kind"), out var kind)) continue;
            var exe = ExeOf(S("Exe"));
            if (exe.Length == 0) continue;
            long mem = e.TryGetProperty("Mem", out var m) && m.TryGetInt64(out var n) ? n : 0;
            bool active = kind switch
            {
                BackgroundKind.Task => !S("State").Equals("Disabled", StringComparison.OrdinalIgnoreCase),
                _ => true,
            };
            list.Add(new BackgroundItem(kind, S("Name"), S("Id"), exe, active, mem));
        }
        return list;
    }

    /// <summary>Groups items by app; apps without anything that starts by itself are left out</summary>
    public static List<BackgroundApp> Group(IEnumerable<BackgroundItem> items, IEnumerable<string> roots, IEnumerable<SleepingApp> sleeping)
    {
        var rootList = roots.ToList();
        var asleep = sleeping.Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var apps = new Dictionary<string, BackgroundApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var key = AppKey(item.Exe, rootList);
            if (!apps.TryGetValue(key, out var app))
            {
                apps[key] = app = new BackgroundApp
                {
                    Key = key, Name = NameOf(key), Sleeping = asleep.Contains(key),
                };
            }
            app.Protected |= IsProtected(key + " " + item.Exe + " " + item.Name); // one protected service is enough
            app.Items.Add(item);
        }
        return apps.Values.Where(a => a.HasWork || a.Sleeping)
            .OrderByDescending(a => a.Sleeping).ThenByDescending(a => a.Memory).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>All background apps of this PC</summary>
    public static async Task<List<BackgroundApp>> ListAsync(IEnumerable<SleepingApp> sleeping, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return new List<BackgroundApp>();
        var (_, output, _) = await PowerShellRunner.RunAsync(ListScript, ct);
        var items = ParseItems(output);
        foreach (var s in StartupManager.List())
            if (s.FileExists && s.FilePath is { } path)
                items.Add(new BackgroundItem(BackgroundKind.Startup, s.Name, $"{s.Source}|{s.ApprovedValueName}", path, s.Enabled));
        return Group(items, DefaultRoots(), sleeping);
    }

    /// <summary>Disables everything the app starts by itself; returns the record for waking it up</summary>
    /// <param name="onRecord">Called just before each item is switched off, with the item already in the record. Save it there:
    /// if Purgia ends in the middle, Wake up can still bring everything back.</param>
    public static async Task<SleepingApp> SleepAsync(BackgroundApp app, bool includeServices, bool stopServices, Action<string>? onLine, CancellationToken ct,
        Action<SleepingApp>? onRecord = null)
    {
        var record = new SleepingApp { Key = app.Key, Name = app.Name, SinceUtc = DateTime.UtcNow, IncludeServices = includeServices };
        await SleepCoreAsync(app, record, stopServices, onLine, ct, onRecord);
        return record;
    }

    /// <summary>Switches the app's active items off and records them; returns how many were switched off</summary>
    private static async Task<int> SleepCoreAsync(BackgroundApp app, SleepingApp record, bool stopServices, Action<string>? onLine, CancellationToken ct,
        Action<SleepingApp>? onRecord = null)
    {
        int off = 0;
        var startup = StartupManager.List();
        foreach (var item in app.Items.Where(i => i.Active))
        {
            // stopped only between two items and without an exception: what is already off must stay in the record, or Wake up could not bring it back
            if (ct.IsCancellationRequested) break;
            int before = off;
            SleepChange? added = null;
            void Record(string previous)
            {
                added = Add(record, item, previous);
                if (added is not null) onRecord?.Invoke(record);
            }
            try
            {
                switch (item.Kind)
                {
                    case BackgroundKind.Startup:
                        var s = startup.FirstOrDefault(x => $"{x.Source}|{x.ApprovedValueName}" == item.Id);
                        if (s is null || !s.Enabled) break;
                        Record("enabled");
                        StartupManager.SetEnabled(s, false);
                        off++;
                        onLine?.Invoke($"Startup entry off: {item.Name}");
                        break;
                    case BackgroundKind.Task:
                        var (path, name) = SplitTask(item.Id);
                        Record("enabled");
                        var (ok, err) = await StartupTasks.SetEnabledAsync(new StartupTask { Name = name, Path = path }, false, CancellationToken.None);
                        if (ok) { off++; onLine?.Invoke($"Scheduled task off: {name}"); }
                        else onLine?.Invoke($"Task {name}: {(err.Length > 0 ? err : "could not be disabled")}");
                        break;
                    case BackgroundKind.Service when record.IncludeServices:
                        var previous = IsDelayed(item.Id) ? "delayed-auto" : "auto";
                        Record(previous);
                        if (await Sc($"config \"{item.Id}\" start= demand", CancellationToken.None) == 0)
                        {
                            off++;
                            onLine?.Invoke($"Service set to start on demand: {item.Name}");
                            if (stopServices) await Sc($"stop \"{item.Id}\"", CancellationToken.None);
                        }
                        else onLine?.Invoke($"Service {item.Name}: needs administrator rights");
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
            {
                onLine?.Invoke($"{item.Name}: {ex.Message}");
            }
            if (off == before && added is not null) record.Changes.Remove(added); // it is still on
        }
        Log.Write($"SLEEP {app.Name}: {off} items off");
        if (off > 0) ActivityStore.Count(ActivityCounter.AppsSlept);
        return off;
    }

    /// <summary>Restores everything exactly as it was before the app was put to sleep</summary>
    public static async Task<int> WakeAsync(SleepingApp record, Action<string>? onLine, CancellationToken ct)
    {
        int restored = 0;
        var startup = StartupManager.List();
        foreach (var c in record.Changes)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                switch (c.Kind)
                {
                    case BackgroundKind.Startup:
                        var s = startup.FirstOrDefault(x => $"{x.Source}|{x.ApprovedValueName}" == c.Id);
                        if (s is not null) { StartupManager.SetEnabled(s, true); restored++; }
                        break;
                    case BackgroundKind.Task:
                        var (path, name) = SplitTask(c.Id);
                        if ((await StartupTasks.SetEnabledAsync(new StartupTask { Name = name, Path = path }, true, ct)).Ok) restored++;
                        break;
                    case BackgroundKind.Service:
                        if (await Sc($"config \"{c.Id}\" start= {(c.Previous == "delayed-auto" ? "delayed-auto" : "auto")}", ct) == 0)
                        {
                            await Sc($"start \"{c.Id}\"", ct);
                            restored++;
                        }
                        else onLine?.Invoke($"Service {c.Name}: needs administrator rights");
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException)
            {
                onLine?.Invoke($"{c.Name}: {ex.Message}");
            }
        }
        Log.Write($"WAKE {record.Name}: {restored} of {record.Changes.Count} restored");
        return restored;
    }

    /// <summary>Apps often switch their background items back on when they run - this puts them to sleep again; returns items switched off</summary>
    public static async Task<int> KeepAsleepAsync(List<SleepingApp> sleeping, CancellationToken ct)
    {
        if (sleeping.Count == 0 || !OperatingSystem.IsWindows()) return 0;
        var apps = await ListAsync(sleeping, ct);
        int again = 0;
        foreach (var record in sleeping)
        {
            var app = apps.FirstOrDefault(a => a.Key.Equals(record.Key, StringComparison.OrdinalIgnoreCase));
            if (app is null || !NeedsSleep(app, record)) continue;
            int off = await SleepCoreAsync(app, record, stopServices: false, null, ct);
            if (off > 0) Log.Write($"SLEEP again {record.Name}: it switched {off} items back on");
            again += off;
        }
        return again;
    }

    /// <summary>A sleeping app has something on again that sleep would switch off</summary>
    public static bool NeedsSleep(BackgroundApp app, SleepingApp record) =>
        app.Items.Any(i => i.Active && (i.Kind is BackgroundKind.Startup or BackgroundKind.Task || (i.Kind == BackgroundKind.Service && record.IncludeServices)));

    /// <summary>Null = the item is in the record already</summary>
    private static SleepChange? Add(SleepingApp record, BackgroundItem item, string previous)
    {
        if (record.Changes.Any(c => c.Kind == item.Kind && c.Id == item.Id)) return null;
        var change = new SleepChange { Kind = item.Kind, Id = item.Id, Name = item.Name, Previous = previous };
        record.Changes.Add(change);
        return change;
    }

    private static (string Path, string Name) SplitTask(string id)
    {
        int bar = id.LastIndexOf('|');
        return bar > 0 ? (id[..bar], id[(bar + 1)..]) : ("\\", id);
    }

    private static bool IsDelayed(string service)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{service}");
            return key?.GetValue("DelayedAutostart") is int v && v == 1;
        }
        catch { return false; }
    }

    private static async Task<int> Sc(string args, CancellationToken ct) =>
        (await ProcessRunner.RunAsync("sc.exe", args, ct, killOnCancel: false)).Code;
}
