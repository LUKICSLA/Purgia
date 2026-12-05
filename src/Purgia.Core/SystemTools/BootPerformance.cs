using System.Text.Json;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

public sealed record BootRecord(DateTime TimeUtc, double BootSeconds, double MainPathSeconds, double PostBootSeconds);

/// <summary>Item that slowed the boot (measured by Windows)</summary>
public sealed record BootSlowdown(string Kind, string Name, string FriendlyName, double DelaySeconds, int Count, DateTime LastUtc);

public sealed record BootReport(List<BootRecord> Boots, List<BootSlowdown> Slowdowns, string? Error);

/// <summary>Boot durations and culprits from the Diagnostics-Performance log (admin)</summary>
public static class BootPerformance
{
    private const string Script = """
        $ErrorActionPreference = 'Stop'
        try {
          $ev = Get-WinEvent -FilterHashtable @{ LogName = 'Microsoft-Windows-Diagnostics-Performance/Operational'; Id = 100,101,102,103 } -MaxEvents 400
        } catch { if ($_.FullyQualifiedErrorId -like 'NoMatchingEventsFound*') { $ev = @() } else { throw } }
        $out = foreach ($e in $ev) {
          $x = [xml]$e.ToXml()
          $d = @{}
          foreach ($n in $x.Event.EventData.Data) { $d[$n.Name] = $n.'#text' }
          [pscustomobject]@{
            Id = $e.Id; Time = $e.TimeCreated.ToUniversalTime().ToString('o')
            BootTime = $d['BootTime']; MainPathBootTime = $d['MainPathBootTime']; BootPostBootTime = $d['BootPostBootTime']
            Name = $d['Name']; FriendlyName = $d['FriendlyName']; DegradationTime = $d['DegradationTime']
          }
        }
        ConvertTo-Json -InputObject @($out) -Depth 3 -Compress
        """;

    public static async Task<BootReport> QueryAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return new BootReport(new(), new(), "Windows only.");
        var (code, output, err) = await PowerShellRunner.RunAsync(Script, ct);
        if (code != 0)
            return new BootReport(new(), new(), err.Contains("Access", StringComparison.OrdinalIgnoreCase) || err.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
                ? "Reading the boot performance log needs administrator rights."
                : "The boot performance log could not be read: " + err.Trim().Split('\n')[0]);
        return Parse(output);
    }

    public static BootReport Parse(string json)
    {
        var boots = new List<BootRecord>();
        var raw = new List<(string Kind, string Name, string Friendly, double Delay, DateTime Time)>();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "[]" : json);
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                int id = e.GetProperty("Id").GetInt32();
                var time = DateTime.Parse(e.GetProperty("Time").GetString()!, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime();
                double Ms(string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0;
                string S(string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                if (id == 100) boots.Add(new BootRecord(time, Ms("BootTime") / 1000, Ms("MainPathBootTime") / 1000, Ms("BootPostBootTime") / 1000));
                else
                {
                    string kind = id switch { 101 => "Application", 102 => "Driver", _ => "Service" };
                    raw.Add((kind, S("Name"), S("FriendlyName"), Ms("DegradationTime") / 1000, time));
                }
            }
        }
        catch (Exception ex) { return new BootReport(boots, new(), "Unexpected output: " + ex.Message); }

        var slow = raw.Where(r => r.Name.Length > 0)
            .GroupBy(r => (r.Kind, r.Name.ToLowerInvariant()))
            .Select(g => new BootSlowdown(g.Key.Kind, g.First().Name, g.Select(x => x.Friendly).FirstOrDefault(f => f.Length > 0) ?? "",
                g.Average(x => x.Delay), g.Count(), g.Max(x => x.Time)))
            .OrderByDescending(s => s.DelaySeconds * Math.Min(s.Count, 5))
            .ToList();
        boots = boots.OrderByDescending(b => b.TimeUtc).ToList();
        LiveLog.Info($"Boot log: {boots.Count} boots, {slow.Count} programs/drivers/services reported as slowing the boot");
        return new BootReport(boots, slow, null);
    }
}
