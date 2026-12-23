using System.Text.Json;
using System.Text.Json.Serialization;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>Counters of one drive on one day; a value the drive did not give is missing</summary>
public sealed class DiskSample
{
    public const string Written = "written", Wear = "wear", Reallocated = "reallocated", Pending = "pending", Uncorrectable = "uncorrectable",
        Cable = "cable", Unsafe = "unsafe", Hot = "hot";

    public DateTime Utc { get; set; }
    public Dictionary<string, long> Values { get; set; } = new();

    public static DiskSample From(DiskHealthInfo d, DateTime nowUtc)
    {
        var s = new DiskSample { Utc = nowUtc };
        void Add(string key, long? v) { if (v is { } x) s.Values[key] = x; }
        Add(Written, d.BytesWritten);
        Add(Wear, d.Wear);
        Add(Reallocated, d.Drive?.Reallocated);
        Add(Pending, d.Drive?.Pending);
        Add(Uncorrectable, d.Drive?.Uncorrectable);
        Add(Cable, d.Drive?.CableErrors);
        Add(Unsafe, d.Drive?.UnsafeShutdowns);
        Add(Hot, d.Drive?.HotMinutes);
        return s;
    }
}

public sealed class DiskRecord
{
    /// <summary>Oldest first, one a day</summary>
    public List<DiskSample> Samples { get; set; } = new();
    /// <summary>Finding -> when the monitor told about it</summary>
    public Dictionary<string, DateTime> Notified { get; set; } = new();

    public void Add(DiskSample s)
    {
        if (s.Values.Count == 0) return;
        if (Samples.Count > 0 && Samples[^1].Utc.Date == s.Utc.Date)
        {
            // without admin rights a SATA drive says less - keep what an earlier reading of the day knew
            foreach (var (k, v) in Samples[^1].Values) s.Values.TryAdd(k, v);
            Samples.RemoveAt(Samples.Count - 1);
        }
        Samples.Add(s);
        Samples.RemoveAll(x => x.Utc < s.Utc.AddDays(-DiskHistory.KeepDays));
    }

    /// <summary>How much a counter rose within the last days and over how many; null = nothing older to compare with</summary>
    public (long Amount, double Days)? Growth(string key, DateTime nowUtc, int days = 30)
    {
        var known = Samples.Where(s => s.Values.ContainsKey(key) && s.Utc >= nowUtc.AddDays(-days - 1)).ToList();
        if (known.Count < 2) return null;
        long rise = known[^1].Values[key] - known[0].Values[key];
        return rise < 0 ? null : (rise, (known[^1].Utc - known[0].Utc).TotalDays); // a counter that dropped was reset
    }
}

/// <summary>Daily counters of the drives. Only on this PC, so that Purgia can tell what is getting worse.</summary>
public static class DiskHistory
{
    public const int KeepDays = 400;
    private static readonly object Gate = new();

    public static string FilePath { get; set; } = Path.Combine(AppFolders.Settings, "disk-history.json");

    private static string Key(DiskHealthInfo d) => $"{d.Name}|{(d.Serial.Length > 0 ? d.Serial : d.Size.ToString(System.Globalization.CultureInfo.InvariantCulture))}";

    public static Dictionary<string, DiskRecord> Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Dictionary<string, DiskRecord>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { /* corrupted file - start again */ }
        return new();
    }

    /// <summary>Adds today's sample and works out the findings</summary>
    public static List<DiskHealthInfo> Record(IReadOnlyList<DiskHealthInfo> disks, DateTime nowUtc)
    {
        var all = Change(a =>
        {
            foreach (var d in disks) Of(a, d).Add(DiskSample.From(d, nowUtc));
        });
        return disks.Select(d => DiskFindings.Evaluate(d, Of(all, d), nowUtc)).ToList();
    }

    /// <summary>Warnings the user was not told about in the last 30 days; they are marked as told</summary>
    public static List<(DiskHealthInfo Disk, DiskFinding Finding)> TakeNew(IReadOnlyList<DiskHealthInfo> disks, DateTime nowUtc)
    {
        var news = new List<(DiskHealthInfo, DiskFinding)>();
        Change(a =>
        {
            foreach (var d in disks)
            {
                var told = Of(a, d).Notified;
                foreach (var f in d.Findings.Where(f => f.Level != DiskFindingLevel.Info))
                {
                    var id = $"{f.Id}/{f.Level}"; // told again when it gets worse
                    if (told.TryGetValue(id, out var when) && nowUtc - when < TimeSpan.FromDays(30)) continue;
                    told[id] = nowUtc;
                    news.Add((d, f));
                }
            }
        });
        return news;
    }

    private static DiskRecord Of(Dictionary<string, DiskRecord> all, DiskHealthInfo d) =>
        all.TryGetValue(Key(d), out var r) ? r : all[Key(d)] = new DiskRecord();

    private static Dictionary<string, DiskRecord> Change(Action<Dictionary<string, DiskRecord>> change)
    {
        lock (Gate)
        {
            var all = Load();
            change(all);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var tmp = $"{FilePath}.{Environment.ProcessId}.tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(all));
                File.Move(tmp, FilePath, overwrite: true);
            }
            catch (Exception ex) { Log.Write("DISK history: " + ex.Message); }
            return all;
        }
    }
}
