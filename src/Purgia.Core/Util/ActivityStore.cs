using System.Globalization;
using System.Text.Json;

namespace Purgia.Core.Util;

/// <summary>What is counted; the names are stored, do not rename them</summary>
public enum ActivityCounter { FilesDeleted, BytesFreed, Cleanups, FilesChecked, RegistryFixed, ProgramsRemoved, FilesRecovered, FilesErased, AppsSlept }

public sealed class ActivityData
{
    /// <summary>"yyyy-MM-dd" (local) -> kind -> amount</summary>
    public SortedDictionary<string, Dictionary<string, long>> Days { get; set; } = new(StringComparer.Ordinal);

    public long Get(DateOnly day, ActivityCounter kind) =>
        Days.TryGetValue(ActivityStore.Key(day), out var d) && d.TryGetValue(kind.ToString(), out var n) ? n : 0;

    internal void Add(string day, string kind, long amount)
    {
        if (!Days.TryGetValue(day, out var d)) Days[day] = d = new();
        d[kind] = d.GetValueOrDefault(kind) + amount;
    }
}

/// <summary>Daily counters of what Purgia did (Activity page). Numbers only, no names, only on this PC.
/// The window, the monitor and automatic cleanup are separate processes: each adds what it counted, none writes a total of its own.</summary>
public static class ActivityStore
{
    public const int KeepDays = 400;

    private static readonly object Gate = new();
    private static readonly ActivityData Pending = new();
    private static readonly Timer Saver = new(_ => Flush());
    private static readonly DateTime Started = DateTime.Now;
    private static long _checked;
    private static bool _enabled;

    public static string FilePath { get; set; } = Path.Combine(AppFolders.Data, "activity.json");

    /// <summary>Off until the app turns it on, so that tests and tools count nothing</summary>
    public static bool Enabled
    {
        get => _enabled;
        set
        {
            if (value && !_enabled) AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush();
            _enabled = value;
        }
    }

    internal static string Key(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static void Count(ActivityCounter kind, long amount = 1)
    {
        if (!Enabled || amount <= 0) return;
        lock (Gate) Pending.Add(Key(DateOnly.FromDateTime(DateTime.Now)), kind.ToString(), amount);
        Saver.Change(3000, Timeout.Infinite);
    }

    /// <summary>Files a scan has looked at; called for every folder from more threads, so it only adds a number</summary>
    public static void Checked(long files)
    {
        if (!Enabled || files <= 0) return;
        if (Interlocked.Add(ref _checked, files) == files) Saver.Change(3000, Timeout.Infinite); // the first since the last save
    }

    /// <summary>Everything stored, including what this process has just counted</summary>
    public static ActivityData Load()
    {
        Flush();
        return Locked(Read) ?? new();
    }

    /// <summary>Adds what was counted to the file</summary>
    public static void Flush()
    {
        if (!Enabled) return;
        lock (Gate)
        {
            if (Interlocked.Exchange(ref _checked, 0) is > 0 and var n) Pending.Add(Key(DateOnly.FromDateTime(DateTime.Now)), nameof(ActivityCounter.FilesChecked), n);
            bool first = !File.Exists(FilePath);
            if (Pending.Days.Count == 0 && !first) return;
            bool saved = Locked(() =>
            {
                var all = File.Exists(FilePath) ? Read() : FromLogs(Log.LogDirectory, Started);
                foreach (var (day, kinds) in Pending.Days)
                    foreach (var (kind, amount) in kinds) all.Add(day, kind, amount);
                Write(all);
                return true;
            });
            if (saved) Pending.Days.Clear(); // otherwise it is tried again with the next change
        }
    }

    private static ActivityData Read()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<ActivityData>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (JsonException) { /* corrupted file - start again */ }
        return new();
    }

    private static void Write(ActivityData data)
    {
        var oldest = Key(DateOnly.FromDateTime(DateTime.Now).AddDays(-KeepDays));
        foreach (var day in data.Days.Keys.Where(d => string.CompareOrdinal(d, oldest) < 0).ToList()) data.Days.Remove(day);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(data));
        File.Move(tmp, FilePath, overwrite: true);
    }

    /// <summary>One Purgia process at a time</summary>
    private static T? Locked<T>(Func<T> work)
    {
        try
        {
            using var mutex = new Mutex(false, "Purgia.Activity");
            bool mine;
            try { mine = mutex.WaitOne(5000); }
            catch (AbandonedMutexException) { mine = true; } // another process ended while writing; the file is replaced at once
            if (!mine) return default;
            try { return work(); }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception ex)
        {
            Log.Write("ACTIVITY " + ex.Message);
            return default;
        }
    }

    // ------------------------------------------------------------------ days before the counters existed

    /// <summary>Counts what the logs remember, so that the first look at the page is not empty</summary>
    /// <param name="before">What this process logs is counted directly</param>
    public static ActivityData FromLogs(string folder, DateTime before)
    {
        var data = new ActivityData();
        try
        {
            if (!Directory.Exists(folder)) return data;
            foreach (var file in Directory.EnumerateFiles(folder, "purgia_*.log"))
            {
                try { ReadLog(file, before, data); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* in use - the others are enough */ }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return data;
    }

    private static void ReadLog(string file, DateTime before, ActivityData data)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        if (name.Length < 17 || !DateTime.TryParseExact(name.AsSpan(7, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return;
        var last = TimeSpan.Zero;
        var lastCleanup = DateTime.MinValue;

        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); // the monitor may be writing to it
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            // "HH:mm:ss TEXT"; an error text goes on over more lines without a time
            if (line.Length < 13 || line[2] != ':' || line[5] != ':' || line[8] != ' '
                || !TimeSpan.TryParseExact(line.AsSpan(0, 8), @"hh\:mm\:ss", CultureInfo.InvariantCulture, out var time)) continue;
            if (last - time > TimeSpan.FromHours(12)) day = day.AddDays(1); // past midnight, not the end of summer time
            last = time;
            var at = day + time;
            if (at >= before) return;

            void Add(ActivityCounter kind, long n) { if (n > 0) data.Add(Key(DateOnly.FromDateTime(at)), kind.ToString(), n); }
            void Cleanup()
            {
                // a cleanup logs a line for every category
                if (at - lastCleanup > TimeSpan.FromMinutes(1)) Add(ActivityCounter.Cleanups, 1);
                lastCleanup = at;
            }

            var text = line.AsSpan(9);
            if (text.StartsWith("DEL ") || text.StartsWith("DELETED ")) Add(ActivityCounter.FilesDeleted, 1);
            else if (text.StartsWith("BIN ")) { if (!text.EndsWith("Recycle Bin emptied")) Add(ActivityCounter.FilesDeleted, 1); }
            else if (text.StartsWith("REG ")) Add(ActivityCounter.RegistryFixed, 1);
            else if (text.StartsWith("RECOVER ")) Add(ActivityCounter.FilesRecovered, 1);
            else if (text.StartsWith("SHRED ") && !text.StartsWith("SHRED folder ")) Add(ActivityCounter.FilesErased, 1);
            else if (text.StartsWith("SLEEP ") && text.EndsWith(" items off") && !text.EndsWith(": 0 items off")) Add(ActivityCounter.AppsSlept, 1);
            else if (text.StartsWith("=== Deleting ") && !text.StartsWith("=== Deleting 0 ")) Cleanup();
            else if (text.StartsWith("--- freed ") && text.IndexOf(", deleted ") is > 10 and var end)
            {
                long bytes = ParseSize(text[10..end]);
                Add(ActivityCounter.BytesFreed, bytes);
                if (bytes > 0) Cleanup();
            }
        }
    }

    /// <summary>"1.20 GB" or "1,20 GB" as <see cref="ByteSize.Format"/> writes it</summary>
    internal static long ParseSize(ReadOnlySpan<char> text)
    {
        int space = text.LastIndexOf(' ');
        if (space <= 0 || !double.TryParse(text[..space].ToString().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return 0;
        int power = Array.IndexOf(new[] { "B", "KB", "MB", "GB", "TB", "PB" }, text[(space + 1)..].ToString());
        return power < 0 ? 0 : (long)(v * Math.Pow(1024, power));
    }
}

/// <param name="From">First day of the column</param>
public sealed record ActivityColumn(DateOnly From, DateOnly To, long Value);

/// <summary>Columns and axis of the charts</summary>
public static class ActivityChart
{
    /// <summary>The last days one by one, or the last months when <paramref name="months"/> is more than 0</summary>
    public static List<ActivityColumn> Columns(ActivityData data, ActivityCounter kind, DateOnly today, int days, int months = 0)
    {
        var list = new List<ActivityColumn>();
        if (months > 0)
        {
            var first = new DateOnly(today.Year, today.Month, 1);
            for (int m = months - 1; m >= 0; m--)
            {
                var from = first.AddMonths(-m);
                var to = m == 0 ? today : from.AddMonths(1).AddDays(-1);
                long sum = 0;
                for (var d = from; d <= to; d = d.AddDays(1)) sum += data.Get(d, kind);
                list.Add(new(from, to, sum));
            }
            return list;
        }
        for (int i = days - 1; i >= 0; i--) list.Add(new(today.AddDays(-i), today.AddDays(-i), data.Get(today.AddDays(-i), kind)));
        return list;
    }

    /// <summary>Distance of round grid lines, at most 4 above zero; sizes are round in their unit</summary>
    public static long Step(long max, bool bytes)
    {
        if (max <= 4) return 1;
        double unit = 1, scale = bytes ? 1024 : 1000;
        while (max / unit >= scale) unit *= scale;
        double raw = max / unit / 4;
        foreach (var s in new[] { 0.25, 0.5, 1, 2, 2.5, 5, 10, 20, 25, 50, 100, 200, 250, 500 })
            if (s >= raw && s * unit >= 1 && s * unit == Math.Floor(s * unit)) return (long)(s * unit);
        return (long)Math.Ceiling(raw * unit);
    }
}
