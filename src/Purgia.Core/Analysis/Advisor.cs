using Purgia.Core.Util;

namespace Purgia.Core.Analysis;

public enum AdviceSeverity { Info, Warning, Critical }

public enum AdviceAction { Cleaner, Analyzer, Tools, DownloadsTidy, Startup, DiskHealth, Updates }

/// <summary>One recommended step</summary>
/// <param name="Id">Stable id the feedback is remembered under</param>
/// <param name="Reason">Why Purgia recommends it, with the measured numbers</param>
/// <param name="Priority">Order among steps of the same severity</param>
public sealed record Advice(string Id, AdviceSeverity Severity, string Title, string Reason, AdviceAction Action, string ActionText,
    int Priority, long Bytes = 0, string? Target = null)
{
    public bool CanDismiss => Severity != AdviceSeverity.Critical;
}

/// <summary>Size of one cleanup category the user has ticked</summary>
public sealed record AdviceJunk(string Id, string Name, long Bytes, bool NeedsAdmin = false);

/// <summary>State of the PC; null = not known</summary>
public sealed record AdviceInputs
{
    public string SystemDrive { get; init; } = "C:";
    public long SystemTotalBytes { get; init; }
    public long SystemFreeBytes { get; init; }
    public double? DaysUntilFull { get; init; }
    public double? BytesPerDay { get; init; }
    public IReadOnlyList<AdviceJunk> Junk { get; init; } = Array.Empty<AdviceJunk>();
    /// <summary>Only when the Recycle Bin is ticked in Cleanup</summary>
    public long RecycleBinBytes { get; init; }
    public bool Elevated { get; init; }
    public long WindowsOldBytes { get; init; }
    public long HibernationBytes { get; init; }
    public long DownloadsBytes { get; init; }
    public long OldDownloadsBytes { get; init; }
    public string? DownloadsFolder { get; init; }
    public int? StartupEnabled { get; init; }
    /// <summary>Worst disk state: 0 healthy, 1 warning, 2 unhealthy, 3 unknown</summary>
    public int? WorstDiskLevel { get; init; }
    /// <summary>What is wrong with that disk; empty = not known</summary>
    public string DiskProblem { get; init; } = "";
    public int? OutdatedApps { get; init; }
    public IReadOnlyList<string> OtherLowDrives { get; init; } = Array.Empty<string>();
}

/// <param name="Items">Visible steps, the most important first</param>
/// <param name="Hidden">Steps hidden by "Not now"</param>
/// <param name="Note">What Purgia learned not to recommend; empty = nothing</param>
public sealed record AdviceReport(IReadOnlyList<Advice> Items, int Hidden, string Note);

/// <summary>Turns the state of the PC into a few ordered steps. Plain rules, so every step can say why;
/// the memory changes only the order and what is left out, never what is safe.</summary>
public static class Advisor
{
    /// <summary>Steps shown at once</summary>
    public const int MaxShown = 3;
    private const long GB = 1L << 30;

    /// <summary>What cleanup frees for longer than a few days, with the current rights</summary>
    public static long WorthCleaning(AdviceInputs i, AdvisorMemory memory, DateTime nowUtc) =>
        i.RecycleBinBytes + i.Junk.Where(j => (i.Elevated || !j.NeedsAdmin) && memory.CameBackIn(j.Id, nowUtc) is null).Sum(j => j.Bytes);

    public static AdviceReport Evaluate(AdviceInputs i, AdvisorMemory memory, DateTime nowUtc)
    {
        var all = new List<Advice>();

        // cleanup: count only what stays free for a while and what can be deleted with the current rights
        long refills = 0, admin = 0;
        var refillNames = new List<(string Name, long Bytes)>();
        foreach (var j in i.Junk)
        {
            if (j.NeedsAdmin && !i.Elevated) admin += j.Bytes;
            else if (memory.CameBackIn(j.Id, nowUtc) is not null) { refills += j.Bytes; refillNames.Add((j.Name, j.Bytes)); }
        }
        long gain = WorthCleaning(i, memory, nowUtc);
        string gainText = $"Cleanup can free about {ByteSize.Format(gain)}"
            + (i.RecycleBinBytes >= GB / 10 ? $", {ByteSize.Format(i.RecycleBinBytes)} of it in the Recycle Bin" : "")
            + (admin >= GB / 2 ? $"; another {ByteSize.Format(admin)} needs administrator rights" : "") + ".";

        // a disk that is dying comes before everything else
        if (i.WorstDiskLevel == 2)
            all.Add(new Advice("disk", AdviceSeverity.Critical, "Back up your data – a disk is failing",
                i.DiskProblem.Length > 0 ? i.DiskProblem : "Windows marks a physical disk as unhealthy. Copy important files elsewhere before anything else.", AdviceAction.DiskHealth, "Show disk health", 100));
        else if (i.WorstDiskLevel == 1)
            all.Add(new Advice("disk", AdviceSeverity.Warning, "A disk needs attention",
                i.DiskProblem.Length > 0 ? i.DiskProblem : "A disk reports a warning or high wear. Make sure you have a backup.", AdviceAction.DiskHealth, "Show disk health", 90));

        // space on the system drive
        double share = i.SystemTotalBytes > 0 ? (double)i.SystemFreeBytes / i.SystemTotalBytes : 1;
        AdviceSeverity? space = share < 0.05 || i.DaysUntilFull < 7 ? AdviceSeverity.Critical
            : share < 0.10 || i.DaysUntilFull < 30 ? AdviceSeverity.Warning : null;
        if (space is { } sev)
        {
            string title = i.DaysUntilFull < 30 ? $"{i.SystemDrive} will be full in {Days(i.DaysUntilFull.Value)}" : $"{i.SystemDrive} is almost full";
            string reason = $"{ByteSize.Format(i.SystemFreeBytes)} free ({share:P0})"
                + (i.BytesPerDay is < 0 and { } d && i.DaysUntilFull < 30 ? $", {ByteSize.Format((long)-d)} less every day" : "") + ". ";
            all.Add(gain >= GB
                ? new Advice("space", sev, title, reason + gainText, AdviceAction.Cleaner, "Review cleanup", 80, gain)
                : new Advice("space", sev, title, reason + "Cleaning cache would not help much – find out what takes the space.",
                    AdviceAction.Analyzer, "Find what takes space", 80, 0, i.SystemDrive + "\\"));
        }
        else if (gain >= GB)
            all.Add(new Advice("junk", AdviceSeverity.Info, "Clean up cache and temporary files", gainText, AdviceAction.Cleaner, "Review cleanup", 40, gain));

        // bigger things cleanup does not touch
        if (i.WindowsOldBytes >= (space is null ? 5 * GB : GB))
            all.Add(new Advice("windowsold", space is null ? AdviceSeverity.Info : AdviceSeverity.Warning, "Remove the previous Windows installation",
                $"Windows.old takes at least {ByteSize.Format(i.WindowsOldBytes)}. Without it you can't go back to the previous version of Windows.",
                AdviceAction.Tools, "Open System tools", 60, i.WindowsOldBytes));
        if (i.OldDownloadsBytes >= 5 * GB || (space is not null && i.DownloadsBytes >= GB))
            all.Add(new Advice("downloads", AdviceSeverity.Info, "Go through the Downloads folder",
                $"It holds {ByteSize.Format(i.DownloadsBytes)}, {ByteSize.Format(i.OldDownloadsBytes)} of it older than 90 days.",
                AdviceAction.DownloadsTidy, "Review downloads", 50, i.DownloadsBytes, i.DownloadsFolder));
        if (space is not null && i.HibernationBytes >= 2 * GB)
            all.Add(new Advice("hibernation", AdviceSeverity.Info, "Turn off hibernation if you don't use it",
                $"hiberfil.sys takes {ByteSize.Format(i.HibernationBytes)}. Fast Startup is turned off with it.", AdviceAction.Tools, "Open System tools", 20, i.HibernationBytes));

        foreach (var d in i.OtherLowDrives)
            all.Add(new Advice("drive:" + d, AdviceSeverity.Warning, $"{d} is almost full", "Less than 10 % of the drive is free.",
                AdviceAction.Analyzer, "Find what takes space", 55, 0, d + "\\"));

        // speed and updates
        if (i.StartupEnabled is > 8 and { } st)
            all.Add(new Advice("startup", st > 15 ? AdviceSeverity.Warning : AdviceSeverity.Info, "Start fewer programs after sign-in",
                $"{st} programs start by themselves" + (st > 15 ? " and slow the sign-in down." : ". Turn off those you don't need right away."),
                AdviceAction.Startup, "Review startup", 45));
        if (i.OutdatedApps is >= 3 and { } od)
            all.Add(new Advice("updates", od > 10 ? AdviceSeverity.Warning : AdviceSeverity.Info, "Update your programs",
                $"{od} programs have a newer version. Old versions may contain security holes.", AdviceAction.Updates, "Show updates", 35));

        var visible = all.Where(a => !memory.IsHidden(a.Id, a.Severity, nowUtc))
            .OrderByDescending(a => a.Severity)
            .ThenByDescending(a => a.Priority + Preference(memory, a.Id))
            .ToList();

        string note = refills < GB / 2 ? ""
            : $"Not counted: {ByteSize.Format(refills)} in {string.Join(", ", refillNames.OrderByDescending(x => x.Bytes).Take(3).Select(x => x.Name.Replace(" – cache", "")))}"
              + (refillNames.Count > 3 ? $" and {refillNames.Count - 3} more" : "") + " – it came back within days after the last cleanup.";
        return new AdviceReport(visible, all.Count - visible.Count, note);
    }

    /// <summary>Steps the user takes move up, steps put off move down</summary>
    private static int Preference(AdvisorMemory memory, string id) =>
        memory.Feedback.TryGetValue(id, out var f) ? Math.Min(f.Accepted, 3) * 4 - Math.Min(f.Dismissed, 3) * 12 : 0;

    private static string Days(double days) => days < 1.5 ? "about a day" : $"about {days:0} days";
}
