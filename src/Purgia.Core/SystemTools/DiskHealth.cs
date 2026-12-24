using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

public sealed record DiskHealthInfo
{
    /// <summary>N of \\.\PhysicalDriveN</summary>
    public int? Number { get; init; }
    public string Name { get; init; } = "";
    public string MediaType { get; init; } = "";
    public string BusType { get; init; } = "";
    public string HealthStatus { get; init; } = "";
    public string OperationalStatus { get; init; } = "";
    public long Size { get; init; }
    public int? Temperature { get; init; }
    public int? TemperatureMax { get; init; }
    /// <summary>Used share of the rated life in %; null = the drive does not say</summary>
    public int? Wear { get; init; }
    public long? BytesWritten { get; init; }
    public long? PowerOnHours { get; init; }
    public long? ReadErrors { get; init; }
    public long? WriteErrors { get; init; }

    public string Serial { get; init; } = "";
    public string Firmware { get; init; } = "";
    /// <summary>PCIe generation and lanes now, and what the drive can do</summary>
    public int? PcieSpeed { get; init; }
    public int? PcieWidth { get; init; }
    public int? PcieMaxSpeed { get; init; }
    public int? PcieMaxWidth { get; init; }

    /// <summary>What the drive itself says; null = it could not be asked</summary>
    public SmartReading? Drive { get; init; }
    /// <summary>The worst first (<see cref="DiskFindings"/>)</summary>
    public IReadOnlyList<DiskFinding> Findings { get; init; } = Array.Empty<DiskFinding>();
    /// <summary>Usual amount written a day, from the history</summary>
    public double? BytesPerDay { get; init; }
    /// <summary>Until the rated life is used up at this pace</summary>
    public double? YearsLeft { get; init; }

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
          $link = @{}
          if ([string]$_.BusType -eq 'NVMe') {
            # the PCIe link belongs to the controller, the parent of the disk
            $id = (Get-CimInstance Win32_DiskDrive -Filter "Index=$($_.DeviceId)").PNPDeviceID
            $parent = (Get-PnpDeviceProperty -InstanceId $id -KeyName DEVPKEY_Device_Parent).Data
            if ($parent) {
              Get-PnpDeviceProperty -InstanceId $parent -KeyName DEVPKEY_PciDevice_CurrentLinkSpeed, DEVPKEY_PciDevice_CurrentLinkWidth, DEVPKEY_PciDevice_MaxLinkSpeed, DEVPKEY_PciDevice_MaxLinkWidth |
                ForEach-Object { $link[($_.KeyName -replace '^DEVPKEY_PciDevice_')] = $_.Data }
            }
          }
          $serial = if ($_.AdapterSerialNumber) { $_.AdapterSerialNumber } else { $_.SerialNumber }
          [pscustomobject]@{
            DeviceId = [string]$_.DeviceId; Name = $_.FriendlyName; MediaType = [string]$_.MediaType; BusType = [string]$_.BusType
            HealthStatus = [string]$_.HealthStatus; OperationalStatus = (($_.OperationalStatus | ForEach-Object { [string]$_ }) -join ', ')
            Size = [int64]$_.Size
            Temperature = $r.Temperature; TemperatureMax = $r.TemperatureMax; Wear = $r.Wear; PowerOnHours = $r.PowerOnHours
            Serial = ([string]$serial).Trim(); Firmware = ([string]$_.FirmwareVersion).Trim()
            PcieSpeed = $link.CurrentLinkSpeed; PcieWidth = $link.CurrentLinkWidth; PcieMaxSpeed = $link.MaxLinkSpeed; PcieMaxWidth = $link.MaxLinkWidth
            ReadErrors = $r.ReadErrorsTotal; WriteErrors = $r.WriteErrorsTotal
          }
        }
        ConvertTo-Json -InputObject @($disks) -Depth 3 -Compress
        """;

    public static async Task<List<DiskHealthInfo>> QueryAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return new List<DiskHealthInfo>();

        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(Script));
        var psi = new ProcessStartInfo(Util.SystemExe.Find("powershell.exe"), $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}")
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

        var disks = Parse(await stdout);
        disks = await Task.Run(() => disks.Select(d =>
        {
            ct.ThrowIfCancellationRequested();
            var own = d.Number is { } n ? SmartReader.Read(n, d.Name, d.BusType, d.MediaType == "HDD") : null;
            var r = Refine(d, own);
            Log.Write($"DISK {d.Number} {d.Name} ({d.BusType}): wear {r.Wear?.ToString() ?? "unknown"} %, Windows {d.Wear?.ToString() ?? "-"}, drive {own?.Wear?.ToString() ?? "-"} {own?.Source}");
            return r;
        }).ToList(), ct);
        disks = await Task.Run(() => DiskHistory.Record(disks, DateTime.UtcNow), ct);
        foreach (var d in disks)
            foreach (var f in d.Findings) Log.Write($"DISK {d.Number} {f.Level}: {f.Title}");
        return disks;
    }

    /// <summary>Prefers what the drive itself says over the counters of Windows</summary>
    public static DiskHealthInfo Refine(DiskHealthInfo d, SmartReading? own)
    {
        // Windows shows 0 also when a drive has no such value; only NVMe drives always have it
        int? windows = d.Wear is 0 && d.BusType != "NVMe" ? null : d.Wear;
        return d with
        {
            Wear = d.MediaType == "HDD" ? null : own?.Wear ?? windows,
            BytesWritten = own?.BytesWritten,
            Drive = own,
            Temperature = d.Temperature is > 0 ? d.Temperature : own?.Temperature ?? d.Temperature,
            PowerOnHours = d.PowerOnHours is > 0 ? d.PowerOnHours : own?.PowerOnHours ?? d.PowerOnHours,
        };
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
                Number = (int?)Num(e, "DeviceId"), Name = Str(e, "Name"), MediaType = Str(e, "MediaType"), BusType = Str(e, "BusType"),
                HealthStatus = Str(e, "HealthStatus"), OperationalStatus = Str(e, "OperationalStatus"),
                Size = Num(e, "Size") ?? 0, Serial = Str(e, "Serial"), Firmware = Str(e, "Firmware"),
                PcieSpeed = (int?)Num(e, "PcieSpeed"), PcieWidth = (int?)Num(e, "PcieWidth"), PcieMaxSpeed = (int?)Num(e, "PcieMaxSpeed"), PcieMaxWidth = (int?)Num(e, "PcieMaxWidth"),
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
