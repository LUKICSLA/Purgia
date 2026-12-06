using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>Windows restore points (System Protection must be on for the system drive)</summary>
public static class RestorePoints
{
    /// <summary>Creates a restore point; Windows makes at most one per 24 hours, the recent one then stays valid</summary>
    public static async Task<(bool Ok, string Message)> CreateAsync(string description, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return (false, "Restore points exist only on Windows.");
        if (!Admin.IsElevated) return (false, "No restore point - it needs administrator rights.");
        var script = $$"""
            $ErrorActionPreference = 'Stop'
            Checkpoint-Computer -Description {{PowerShellRunner.Quote(description)}} -RestorePointType APPLICATION_UNINSTALL -WarningVariable w -WarningAction SilentlyContinue
            if ($w) { 'RECENT' } else { 'OK' }
            """;
        var (code, output, err) = await PowerShellRunner.RunAsync(script, ct);
        if (code == 0 && output.Contains("RECENT")) return (true, "A restore point from the last 24 hours already exists (Windows creates at most one a day).");
        if (code == 0 && output.Contains("OK")) { Log.Write($"RESTORE POINT {description}"); return (true, "Restore point created."); }
        var first = err.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "unknown error";
        return (false, $"A restore point could not be created ({first}). Is System Protection turned on for the system drive?");
    }
}
