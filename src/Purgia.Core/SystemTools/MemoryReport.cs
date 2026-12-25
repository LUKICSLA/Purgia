using System.Text;
using Purgia.Core.Util;

namespace Purgia.Core.Memory;

/// <summary>Memory cleaning in words: what is chosen, what the safety checks say and how it ended</summary>
public static class MemoryReport
{
    /// <summary>"working sets, standby list" or "nothing"</summary>
    public static string Describe(MemoryCleanOptions o)
    {
        var data = new List<string>();
        if (o.WorkingSets) data.Add("working sets");
        if (o.OwnMemory) data.Add("Purgia itself");
        if (o.ModifiedList) data.Add("modified list");
        if (o.FullStandbyList) data.Add("whole standby list");
        else if (o.StandbyList) data.Add("standby list");
        if (o.AllWorkingSets) data.Add("all working sets");
        if (o.FileCache) data.Add("file cache");
        if (o.CombinePages) data.Add("page combining");
        if (o.RegistryCache) data.Add("registry cache");
        return data.Count > 0 ? string.Join(", ", data) : "nothing";
    }

    public static bool IsBlocked(IEnumerable<PreflightItem> checks) => checks.Any(c => c.Level == PreflightLevel.Blocked);

    /// <summary>Text of the first confirmation, or the reason why nothing is cleaned</summary>
    public static string Question(string selection, IReadOnlyCollection<PreflightItem> checks, MemoryCleanOptions o)
    {
        var text = new StringBuilder(selection).Append("\n\nSafety checks:\n");
        foreach (var c in checks)
            text.Append(c.Level switch { PreflightLevel.Blocked => "[BLOCKED] ", PreflightLevel.Warning => "[WARNING] ", _ => "[OK] " }).Append(c.Text).Append('\n');
        if (IsBlocked(checks)) return text.Append("\nCleaning is blocked by the safety checks above.").ToString();
        text.Append("\nNo files or application data are deleted. The selected processes only release memory from their working set.");
        if (o.Deep)
            text.Append("\n\nDeep cleaning: afterwards Windows and applications load their data and the file cache from disk again, so the PC can be slower for a minute or two.");
        return text.Append("\n\nContinue to the final confirmation?").ToString();
    }

    /// <param name="gain">Change of the free RAM in bytes</param>
    public static string Result(SweepResult r, long gain) =>
        (r.Cancelled ? "Cancelled, the rest was skipped: " : "Done: ") + $"{ByteSize.Format(r.FreedBytes + r.OwnFreed)} cleaned in {r.Trimmed} {(r.Trimmed == 1 ? "process" : "processes")}, " +
        $"free RAM {(gain >= 0 ? "+" : "-")}{ByteSize.Format(Math.Abs(gain))}.";

    /// <summary>For the log file</summary>
    public static string LogLine(SweepResult r, long gain) =>
        $"MEMORY clean{(r.Cancelled ? " (cancelled)" : "")}: {r.Trimmed} processes, working sets {r.FreedBytes >> 20} MB, own {r.OwnFreed >> 20} MB, " +
        $"modified list {r.ModifiedInfo}, standby list {r.StandbyInfo}" +
        string.Concat(r.DeepResults.Select(d => $", {d.Name.ToLowerInvariant()} {d.Result}")) + $", free RAM {gain >> 20:+#;-#;0} MB";
}
