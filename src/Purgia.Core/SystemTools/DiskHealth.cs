using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Purgia.Core.SystemTools;

public sealed class DiskHealthInfo
{
    public string Name { get; init; } = "";
    public string MediaType { get; init; } = "";
    public string BusType { get; init; } = "";
    public string HealthStatus { get; init; } = "";
    public string OperationalStatus { get; init; } = "";
    public long Size { get; init; }
    public int? Temperature { get; init; }
    public int? TemperatureMax { get; init; }
    public int? Wear { get; init; }
    public long? PowerOnHours { get; init; }
    public long? ReadErrors { get; init; }
    public long? WriteErrors { get; init; }

    public bool HasCounters => Temperature is not null || Wear is not null || PowerOnHours is not null;
}

/// <summary>Physical disk health via PowerShell (details need admin)</summary>
public static class DiskHealth
{
    private const string Script = """
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        $ErrorActionPreference = 'SilentlyContinue'
        $disks = Get-PhysicalDisk | ForEach-Object {
          $r = $_ | Get-StorageReliabilityCounter
          [pscustomobject]@{
            Name = $_.FriendlyName; MediaType = [string]$_.MediaType; BusType = [string]$_.BusType
            HealthStatus = [string]$_.HealthStatus; OperationalStatus = (($_.OperationalStatus | ForEach-Object { [string]$_ }) -join ', ')
            Size = [int64]$_.Size
            Temperature = $r.Temperature; TemperatureMax = $r.TemperatureMax; Wear = $r.Wear; PowerOnHours = $r.PowerOnHours
            ReadErrors = $r.ReadErrorsTotal; WriteErrors = $r.WriteErrorsTotal
          }
        }
        ConvertTo-Json -InputObject @($disks) -Depth 3 -Compress
        """;

    public static async Task<List<DiskHealthInfo>> QueryAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return new List<DiskHealthInfo>();

        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(Script));
        var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("PowerShell could not be started.");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        _ = p.StandardError.ReadToEndAsync(ct);
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }

        return Parse(await stdout);
    }

    /// <summary>Parses the JSON from PowerShell (array of objects)</summary>
    public static List<DiskHealthInfo> Parse(string json)
    {
        var list = new List<DiskHealthInfo>();
        json = json.Trim();
        if (json.Length == 0) return list;
        using var doc = JsonDocument.Parse(json);
        var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
        foreach (var e in items)
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            list.Add(new DiskHealthInfo
            {
                Name = Str(e, "Name"), MediaType = Str(e, "MediaType"), BusType = Str(e, "BusType"),
                HealthStatus = Str(e, "HealthStatus"), OperationalStatus = Str(e, "OperationalStatus"),
                Size = Num(e, "Size") ?? 0,
                Temperature = (int?)Num(e, "Temperature"), TemperatureMax = (int?)Num(e, "TemperatureMax"),
                Wear = (int?)Num(e, "Wear"), PowerOnHours = Num(e, "PowerOnHours"),
                ReadErrors = Num(e, "ReadErrors"), WriteErrors = Num(e, "WriteErrors"),
            });
        }
        return list;
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static long? Num(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l)) return l;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out l)) return l;
        return null;
    }
}
