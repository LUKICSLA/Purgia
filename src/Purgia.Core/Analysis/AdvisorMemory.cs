using System.Text.Json;
using Purgia.Core.Cleaning;
using Purgia.Core.Util;

namespace Purgia.Core.Analysis;

/// <summary>What Purgia knows about one cleanup category: how fast it fills up again after a cleanup</summary>
public sealed class CategoryMemory
{
    /// <summary>Last cleanup whose outcome is not known yet; null = nothing to watch</summary>
    public DateTime? CleanedUtc { get; set; }
    public long FreedBytes { get; set; }
    /// <summary>What stayed after that cleanup (files in use)</summary>
    public long LeftBytes { get; set; }

    public DateTime? OutcomeUtc { get; set; }
    /// <summary>The space was taken again within <see cref="AdvisorMemory.FastDays"/> days</summary>
    public bool CameBack { get; set; }
    public double CameBackDays { get; set; }
}

/// <summary>How the user reacted to one recommendation</summary>
public sealed class AdviceFeedback
{
    public int Accepted { get; set; }
    public int Dismissed { get; set; }
    public DateTime? HiddenUntilUtc { get; set; }
    public AdviceSeverity DismissedSeverity { get; set; }
}

/// <summary>Local memory of the recommendations; holds only category ids, sizes and dates</summary>
public sealed class AdvisorMemory
{
    /// <summary>A cache that is back within a week is not worth cleaning</summary>
    public const double FastDays = 7;
    private const double BackShare = 0.7;
    /// <summary>Smaller cleanups say nothing about the category</summary>
    private const long MinFreedBytes = 100L << 20;
    /// <summary>Habits change - an old observation is no longer used</summary>
    private const int OutcomeValidDays = 90;
    /// <summary>First, second and every further "Not now"</summary>
    private static readonly int[] HideDays = { 7, 30, 180 };

    public Dictionary<string, CategoryMemory> Categories { get; set; } = new();
    public Dictionary<string, AdviceFeedback> Feedback { get; set; } = new();

    /// <summary>A category was cleaned</summary>
    public void RecordClean(string id, long scannedBytes, long freedBytes, DateTime nowUtc)
    {
        Observe(id, scannedBytes, nowUtc); // the scan before this cleanup tells how the previous one ended
        if (freedBytes < MinFreedBytes)
        {
            // too little to learn from, but the size changed - stop watching the previous cleanup
            if (freedBytes > 0 && Categories.TryGetValue(id, out var m)) m.CleanedUtc = null;
            return;
        }
        if (!Categories.TryGetValue(id, out var c)) Categories[id] = c = new CategoryMemory();
        c.CleanedUtc = nowUtc;
        c.FreedBytes = freedBytes;
        c.LeftBytes = Math.Max(0, scannedBytes - freedBytes);
    }

    /// <summary>Current size of a category; true when it completed an observation</summary>
    public bool Observe(string id, long bytes, DateTime nowUtc)
    {
        if (!Categories.TryGetValue(id, out var c) || c.CleanedUtc is not { } cleaned || c.FreedBytes <= 0) return false;
        double days = Math.Max(0, (nowUtc - cleaned).TotalDays);
        bool back = bytes - c.LeftBytes >= c.FreedBytes * BackShare;
        if (days <= FastDays && !back) return false; // too early to say
        c.CleanedUtc = null;
        // full again, but first seen after more than a week: nobody knows whether it took two days or a month
        if (days > FastDays && back) return true;
        c.OutcomeUtc = nowUtc;
        c.CameBack = back;
        c.CameBackDays = back ? days : 0;
        return true;
    }

    /// <summary>Days in which the category filled up again after the last cleanup; null = it did not or is not known</summary>
    public double? CameBackIn(string id, DateTime nowUtc) =>
        Categories.TryGetValue(id, out var c) && c is { CameBack: true, OutcomeUtc: { } at } && (nowUtc - at).TotalDays <= OutcomeValidDays
            ? c.CameBackDays : null;

    public void Accept(string adviceId)
    {
        var f = Get(adviceId);
        f.Accepted++;
        f.Dismissed = 0;
        f.HiddenUntilUtc = null;
    }

    public void Dismiss(string adviceId, AdviceSeverity severity, DateTime nowUtc)
    {
        if (severity == AdviceSeverity.Critical) return; // serious problems cannot be silenced
        var f = Get(adviceId);
        f.Dismissed++;
        f.DismissedSeverity = severity;
        f.HiddenUntilUtc = nowUtc.AddDays(HideDays[Math.Min(f.Dismissed, HideDays.Length) - 1]);
    }

    /// <summary>Hidden by "Not now"; comes back early when the problem got more serious</summary>
    public bool IsHidden(string adviceId, AdviceSeverity severity, DateTime nowUtc) =>
        severity != AdviceSeverity.Critical && Feedback.TryGetValue(adviceId, out var f)
        && f.HiddenUntilUtc is { } until && nowUtc < until && severity <= f.DismissedSeverity;

    public void ShowHidden()
    {
        foreach (var f in Feedback.Values) { f.HiddenUntilUtc = null; f.Dismissed = 0; }
    }

    private AdviceFeedback Get(string id)
    {
        if (!Feedback.TryGetValue(id, out var f)) Feedback[id] = f = new AdviceFeedback();
        return f;
    }
}

/// <summary>advisor.json next to the settings. A separate file: the window, the monitor and automatic cleanup are separate processes
/// and each rewrites settings.json as a whole.</summary>
public static class AdvisorStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly object Gate = new();

    public static string FilePath { get; set; } = Path.Combine(SettingsStore.Folder, "advisor.json");

    /// <summary>Learn from cleanups (Settings)</summary>
    public static bool Learn { get; set; } = true;

    public static AdvisorMemory Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<AdvisorMemory>(File.ReadAllText(FilePath), Json) is { } m)
            {
                m.Categories ??= new();
                m.Feedback ??= new();
                return m;
            }
        }
        catch { /* corrupted file - start again */ }
        return new AdvisorMemory();
    }

    /// <summary>Reads, changes and writes the memory; safe against other Purgia processes. Never throws - learning must not break a cleanup.</summary>
    public static AdvisorMemory Update(Action<AdvisorMemory> change)
    {
        lock (Gate)
        {
            Mutex? mutex = null;
            bool owned = false;
            try
            {
                try
                {
                    mutex = new Mutex(false, @"Local\Purgia.Advisor");
                    try { owned = mutex.WaitOne(TimeSpan.FromSeconds(2)); }
                    catch (AbandonedMutexException) { owned = true; }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException) { }

                var m = Load();
                change(m);
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(m, Json));
                File.Move(tmp, FilePath, overwrite: true);
                return m;
            }
            catch (Exception ex)
            {
                Log.Write("ADVISOR " + ex.Message);
                return Load();
            }
            finally
            {
                if (owned) mutex!.ReleaseMutex();
                mutex?.Dispose();
            }
        }
    }

    /// <summary>Called after every cleanup of a category (Cleanup page, automatic cleanup, monitor)</summary>
    public static void OnCleaned(CategoryScanResult scan, IO.DeleteResult result)
    {
        if (!Learn || scan.Category.Kind != CategoryKind.Files) return;
        Update(m => m.RecordClean(scan.Category.Id, scan.TotalBytes, result.BytesFreed, DateTime.UtcNow));
    }

    /// <summary>Current sizes from an analysis</summary>
    public static AdvisorMemory Observe(IReadOnlyCollection<(string Id, long Bytes)> sizes)
    {
        if (!Learn) return Load();
        var now = DateTime.UtcNow;
        // most analyses complete nothing - then the file is not rewritten
        var probe = Load();
        bool changed = false;
        foreach (var (id, bytes) in sizes) changed |= probe.Observe(id, bytes, now);
        return changed ? Update(m => { foreach (var (id, bytes) in sizes) m.Observe(id, bytes, now); }) : probe;
    }

    public static void Forget()
    {
        lock (Gate)
        {
            try { File.Delete(FilePath); }
            catch (Exception ex) { Log.Write("ADVISOR " + ex.Message); }
        }
    }
}
