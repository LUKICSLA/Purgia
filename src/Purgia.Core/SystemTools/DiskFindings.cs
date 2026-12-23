using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

public enum DiskFindingLevel { Info, Warning, Bad }

/// <param name="Text">What it is and what to do about it</param>
public sealed record DiskFinding(string Id, DiskFindingLevel Level, string Title, string Text);

/// <summary>Turns the counters of a drive into sentences. What is getting worse matters more than a number that has been there for years.</summary>
public static class DiskFindings
{
    public static DiskHealthInfo Evaluate(DiskHealthInfo d, DiskRecord history, DateTime nowUtc)
    {
        var list = new List<DiskFinding>();
        void Add(string id, DiskFindingLevel level, string title, string text) => list.Add(new DiskFinding(id, level, title, text));
        const DiskFindingLevel info = DiskFindingLevel.Info, warning = DiskFindingLevel.Warning, bad = DiskFindingLevel.Bad;
        const string backup = "Back up your data now and plan a new drive.";
        var own = d.Drive;
        bool hdd = d.MediaType == "HDD";

        (long Amount, double Days)? Grew(string key) => history.Growth(key, nowUtc) is { Amount: > 0 } g ? g : null;
        static string Span((long Amount, double Days) g) => $"{g.Amount:N0} more in {(g.Days < 1.5 ? "a day" : $"{g.Days:0} days")}";
        bool Settled(string key) => history.Growth(key, nowUtc) is { Amount: 0, Days: >= 25 };

        if (d.HealthStatus == "Unhealthy") Add("windows", bad, "Windows marks the drive as unhealthy", backup);
        else if (d.HealthStatus == "Warning") Add("windows", warning, "Windows reports a warning", "Make sure you have a backup.");

        if (own is not null)
        {
            if (own.Failing) Add("failing", bad, "The drive predicts its own failure", backup);
            if (own.SelfTestFailed) Add("selftest", bad, "The last self-test found a fault", backup);
            if ((own.CriticalWarning & 8) != 0) Add("readonly", bad, "The drive has switched to read-only", "It can no longer be written to. Copy your data elsewhere now.");
            if ((own.CriticalWarning & 4) != 0) Add("unreliable", bad, "The drive reports that it is no longer reliable", backup);
            if ((own.CriticalWarning & 1) != 0 || own.Spare < own.SpareLimit) Add("spare", bad, $"Spare cells are running out ({own.Spare} % left)", backup);
            if ((own.CriticalWarning & 2) != 0) Add("hotnow", warning, "The drive is too hot right now", "Check the airflow in the PC or add a heatsink.");
            if ((own.CriticalWarning & 16) != 0) Add("cachebackup", warning, "The power-loss protection of the drive does not work", "Data being written during a power cut may be lost.");

            if (own.Pending is > 0 and { } p)
                Add("pending", Grew(DiskSample.Pending) is not null ? bad : warning, $"{Count(p, "sector")} cannot be read"
                    + (Grew(DiskSample.Pending) is { } g ? $" ({Span(g)})" : ""), "Back up your data, then run a Surface test to see which files are affected.");
            if (own.Uncorrectable is > 0 and { } u)
            {
                var grew = Grew(DiskSample.Uncorrectable);
                Add("uncorrectable", grew is not null ? bad : Settled(DiskSample.Uncorrectable) ? info : warning, $"{Count(u, "read error")} could not be repaired"
                    + (grew is { } g ? $" ({Span(g)})" : ""), grew is null && Settled(DiskSample.Uncorrectable) ? "The number has not changed for weeks." : "Make sure you have a backup.");
            }
            // SSDs replace blocks as a matter of course, their wear and spare cells say more
            if (hdd && own.Reallocated is > 0 and { } r)
            {
                var grew = Grew(DiskSample.Reallocated);
                Add("reallocated", grew is not null ? r >= 100 ? bad : warning : r >= 10 && !Settled(DiskSample.Reallocated) ? warning : info,
                    $"{Count(r, "bad sector")} replaced" + (grew is { } g ? $" ({Span(g)})" : ""),
                    grew is null ? "The drive used its spare sectors. Watch whether the number grows." : "A growing number means the drive is failing. Back up your data.");
            }
            // the counter never goes back, so only new errors matter
            if (Grew(DiskSample.Cable) is { } c)
                Add("cable", warning, $"Damaged transfers over the SATA cable ({Span(c)})", "Usually it is the cable, not the drive. Reconnect or replace it.");

            if (Grew(DiskSample.Hot) is { Amount: >= 10 } h)
                Add("heat", info, $"The drive was too hot for {Span(h).Replace(" more in", " minutes in")}", "It slows down to protect itself. A heatsink or better airflow helps.");
            else if (history.Growth(DiskSample.Hot, nowUtc) is null && own.HotMinutes >= 60)
                Add("heat", info, $"The drive has been too hot for {Hours(own.HotMinutes.Value)} in total", "It slows down to protect itself. A heatsink or better airflow helps.");
            if (Grew(DiskSample.Unsafe) is { Amount: >= 5 } s)
                Add("power", info, $"Power was cut unexpectedly ({Span(s)})", "Check the power supply and shut Windows down properly.");
            if (!hdd && own.SataSpeed < own.SataMaxSpeed)
                Add("link", info, $"Connected at {SataText(own.SataSpeed)} instead of {SataText(own.SataMaxSpeed)}", "Another SATA port or a new cable may make the drive faster.");
        }
        if (d.Wear >= 90)
            Add("wear", warning, d.Wear >= 100 ? "The rated life of the drive is used up" : "The drive is close to the end of its rated life",
                "It may work for a long time yet, but keep a backup and plan a new drive.");
        if (d.PcieWidth < d.PcieMaxWidth || d.PcieSpeed < d.PcieMaxSpeed)
            Add("link", info, $"Connected as {PcieText(d.PcieSpeed, d.PcieWidth)}, the drive can do {PcieText(d.PcieMaxSpeed, d.PcieMaxWidth)}", "Another M.2 slot may make it faster, if the PC has one.");

        // the pace needs a few days, the first one says little
        double? perDay = history.Growth(DiskSample.Written, nowUtc) is { Days: >= 3 } w ? w.Amount / w.Days : null;
        // whole percents: below 3 % the estimate would be a guess
        double? years = perDay > 0 && d.Wear is >= 3 and < 100 && d.BytesWritten is > 0 and { } b
            ? b * (100.0 - d.Wear.Value) / d.Wear.Value / perDay.Value / 365 : null;
        return d with { Findings = list.OrderByDescending(f => f.Level).ToList(), BytesPerDay = perDay, YearsLeft = years };
    }

    private static string Count(long n, string what) => $"{n:N0} {what}{(n == 1 ? "" : "s")}";
    public static string Hours(long minutes) => minutes < 120 ? $"{minutes:N0} min" : $"{minutes / 60:N0} h";
    public static string SataText(int? generation) => generation switch { 1 => "1.5 Gb/s", 2 => "3 Gb/s", 3 => "6 Gb/s", _ => "?" };
    public static string PcieText(int? speed, int? width) => $"PCIe {speed}.0 ×{width}";
}
