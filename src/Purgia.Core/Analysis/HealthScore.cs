using Purgia.Core.SystemTools;
using Purgia.Core.Util;

namespace Purgia.Core.Analysis;

public enum HealthLevel { Good, Warning, Bad, Unknown }

public enum HealthAction { None, Cleaner, Startup, DiskHealth, Updates, Analyzer }

public sealed record HealthItem(string Title, string Detail, HealthLevel Level, int Penalty, HealthAction Action = HealthAction.None, string ActionText = "");

/// <summary>Health check inputs; null = not available</summary>
public sealed record HealthInputs
{
    public string SystemDrive { get; init; } = "C:";
    public long SystemTotalBytes { get; init; }
    public long SystemFreeBytes { get; init; }
    public long? JunkBytes { get; init; }
    public int? StartupEnabled { get; init; }
    /// <summary>Worst disk state: 0 healthy, 1 warning, 2 unhealthy, 3 unknown</summary>
    public int? WorstDiskLevel { get; init; }
    /// <summary>What is wrong with that disk; empty = not known</summary>
    public string DiskProblem { get; init; } = "";
    public int? OutdatedApps { get; init; }
    public double? DaysUntilFull { get; init; }
    public IReadOnlyList<string> OtherLowDrives { get; init; } = Array.Empty<string>();
}

public sealed record HealthReport(int Score, string Grade, IReadOnlyList<HealthItem> Items);

/// <summary>PC health score 0-100 from space, junk, startup, disks and updates. The limits match <see cref="Advisor"/>:
/// whatever costs points also has a recommended step.</summary>
public static class HealthScore
{
    /// <summary>Score from the same measurement as the recommendations; cache that is not worth cleaning costs no points</summary>
    public static HealthReport Evaluate(AdviceInputs a, AdvisorMemory memory, DateTime nowUtc) => Evaluate(new HealthInputs
    {
        SystemDrive = a.SystemDrive,
        SystemTotalBytes = a.SystemTotalBytes,
        SystemFreeBytes = a.SystemFreeBytes,
        DaysUntilFull = a.DaysUntilFull,
        JunkBytes = Advisor.WorthCleaning(a, memory, nowUtc),
        StartupEnabled = a.StartupEnabled,
        WorstDiskLevel = a.WorstDiskLevel,
        DiskProblem = a.DiskProblem,
        OutdatedApps = a.OutdatedApps,
        OtherLowDrives = a.OtherLowDrives,
    });

    public static HealthReport Evaluate(HealthInputs i)
    {
        var items = new List<HealthItem>();

        // free space on the system drive
        double freeShare = i.SystemTotalBytes > 0 ? (double)i.SystemFreeBytes / i.SystemTotalBytes : 1;
        string freeText = $"{ByteSize.Format(i.SystemFreeBytes)} free ({freeShare:P0}) on {i.SystemDrive}";
        string filling = i.DaysUntilFull is < 30 and { } days ? $" At the current pace it will be full in about {Math.Max(1, days):0} {(days < 1.5 ? "day" : "days")}." : "";
        items.Add(freeShare switch
        {
            < 0.05 => new HealthItem("System drive almost full", freeText + "." + filling + " Windows updates and programs may fail.", HealthLevel.Bad, 30, HealthAction.Analyzer, "Find what takes space"),
            < 0.10 => new HealthItem("Little space on the system drive", freeText + "." + filling, HealthLevel.Bad, 20, HealthAction.Analyzer, "Find what takes space"),
            _ when i.DaysUntilFull < 7 => new HealthItem("The system drive is filling up fast", freeText + "." + filling, HealthLevel.Bad, 20, HealthAction.Analyzer, "Find what takes space"),
            _ when i.DaysUntilFull < 30 => new HealthItem("The system drive is filling up", freeText + "." + filling, HealthLevel.Warning, 8, HealthAction.Analyzer, "Find what takes space"),
            _ => new HealthItem("Enough free space", freeText + ".", HealthLevel.Good, 0),
        });

        // junk files
        if (i.JunkBytes is { } junk)
        {
            string t = $"Cache, temporary files and the Recycle Bin worth cleaning take {ByteSize.Format(junk)}.";
            items.Add(junk switch
            {
                >= 5L << 30 => new HealthItem("A lot of junk files", t, HealthLevel.Bad, 15, HealthAction.Cleaner, "Clean up"),
                >= 1L << 30 => new HealthItem("Junk files have piled up", t, HealthLevel.Warning, 8, HealthAction.Cleaner, "Clean up"),
                _ => new HealthItem("Almost no junk files", t, HealthLevel.Good, 0),
            });
        }

        // startup programs
        if (i.StartupEnabled is { } st)
        {
            string t = $"{st} {(st == 1 ? "program starts" : "programs start")} after you sign in.";
            items.Add(st switch
            {
                > 15 => new HealthItem("Too many startup programs", t + " Sign-in and boot are slower.", HealthLevel.Bad, 12, HealthAction.Startup, "Review startup"),
                > 8 => new HealthItem("Many startup programs", t, HealthLevel.Warning, 6, HealthAction.Startup, "Review startup"),
                _ => new HealthItem("Startup is lean", t, HealthLevel.Good, 0),
            });
        }

        // disks
        items.Add(i.WorstDiskLevel switch
        {
            2 => new HealthItem("A disk is failing", i.DiskProblem.Length > 0 ? i.DiskProblem : "Windows marks a physical disk as unhealthy. Back up important data now.", HealthLevel.Bad, 35, HealthAction.DiskHealth, "Show disk health"),
            1 => new HealthItem("A disk needs attention", i.DiskProblem.Length > 0 ? i.DiskProblem : "A disk reports a warning or high wear. Make sure you have a backup.", HealthLevel.Warning, 15, HealthAction.DiskHealth, "Show disk health"),
            0 => new HealthItem("Disks are healthy", "All physical disks report a healthy state.", HealthLevel.Good, 0),
            _ => new HealthItem("Disk state unknown", "Windows did not report the state of the disks.", HealthLevel.Unknown, 0, HealthAction.DiskHealth, "Show disk health"),
        });

        // outdated programs
        items.Add(i.OutdatedApps switch
        {
            null => new HealthItem("Programs not checked", "Check again asks winget for newer versions.", HealthLevel.Unknown, 0, HealthAction.Updates, "Check updates"),
            0 => new HealthItem("Programs are up to date", "winget found no outdated programs.", HealthLevel.Good, 0),
            > 10 => new HealthItem("Many outdated programs", $"{i.OutdatedApps} programs have a newer version. Old versions may contain security holes.", HealthLevel.Warning, 10, HealthAction.Updates, "Update"),
            < 3 => new HealthItem("Programs are almost up to date", $"{i.OutdatedApps} {(i.OutdatedApps == 1 ? "program has" : "programs have")} a newer version.", HealthLevel.Good, 0),
            _ => new HealthItem("Outdated programs", $"{i.OutdatedApps} programs have a newer version.", HealthLevel.Warning, 5, HealthAction.Updates, "Update"),
        });

        // other drives
        if (i.OtherLowDrives.Count > 0)
            items.Add(new HealthItem("Other drives are almost full", string.Join(", ", i.OtherLowDrives) + " – less than 10 % free.",
                HealthLevel.Warning, Math.Min(9, 3 * i.OtherLowDrives.Count), HealthAction.Analyzer, "Find what takes space"));

        int score = Math.Clamp(100 - items.Sum(x => x.Penalty), 0, 100);
        string grade = score switch { >= 90 => "Excellent", >= 75 => "Good", >= 50 => "Needs attention", _ => "Poor" };
        var ordered = items.OrderBy(x => x.Level switch { HealthLevel.Bad => 0, HealthLevel.Warning => 1, HealthLevel.Unknown => 2, _ => 3 })
                           .ThenByDescending(x => x.Penalty).ToList();
        return new HealthReport(score, grade, ordered);
    }

    /// <summary>Windows HealthStatus and what the drive says -> 0 healthy, 1 warning, 2 unhealthy, 3 unknown</summary>
    public static int DiskLevel(DiskHealthInfo d)
    {
        int found = d.Findings.Count == 0 ? 0 : (int)d.Findings.Max(f => f.Level);
        int windows = d.HealthStatus switch
        {
            "Healthy" => d.Wear >= 90 ? 1 : 0,
            "Warning" => 1,
            "Unhealthy" => 2,
            _ => found > 0 ? 0 : 3,
        };
        return Math.Max(windows, found);
    }

    /// <summary>"Samsung SSD 970: Spare cells are running out. Back up…"; empty = no problem</summary>
    public static string DiskProblemText(IEnumerable<DiskHealthInfo> disks) =>
        disks.SelectMany(d => d.Findings.Where(f => f.Level != DiskFindingLevel.Info).Select(f => (d.Name, Finding: f)))
            .OrderByDescending(x => x.Finding.Level).Select(x => $"{x.Name}: {x.Finding.Title}. {x.Finding.Text}").FirstOrDefault() ?? "";
}
