using System.Text.Json;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>Driver update offered by Windows Update (signed and tested for this hardware by Microsoft)</summary>
public sealed record DriverUpdate(string Id, string Title, string Manufacturer, string Model, string Class, DateTime? Date, long Size);

/// <summary>Driver installed on this PC</summary>
public sealed record InstalledDriver(string Device, string Class, string Manufacturer, string Version, DateTime? Date, bool Signed, string Inf)
{
    public double? AgeYears => Date is { } d ? (DateTime.UtcNow - d).TotalDays / 365.25 : null;
}

public sealed record DriverInstallResult(string Id, bool Succeeded, int ResultCode);

/// <summary>Driver updates only from Windows Update - no third-party driver databases, nothing unsigned</summary>
public static class DriverUpdates
{
    private const string SearchScript = """
        $ErrorActionPreference = 'Stop'
        $session = New-Object -ComObject Microsoft.Update.Session
        $searcher = $session.CreateUpdateSearcher()
        $searcher.ServerSelection = 2   # Windows Update online, also on PCs that use WSUS for other updates
        $result = $searcher.Search("IsInstalled=0 and Type='Driver' and IsHidden=0")
        $list = foreach ($u in $result.Updates) {
          [pscustomobject]@{
            Id = $u.Identity.UpdateID; Title = $u.Title; Manufacturer = [string]$u.DriverManufacturer; Model = [string]$u.DriverModel
            Class = [string]$u.DriverClass; Date = $(if ($u.DriverVerDate) { $u.DriverVerDate.ToString('o') } else { '' }); Size = [int64]$u.MaxDownloadSize
          }
        }
        ConvertTo-Json -InputObject @($list) -Compress
        """;

    private const string InstalledScript = """
        $ErrorActionPreference = 'Stop'
        $list = Get-CimInstance Win32_PnPSignedDriver | Where-Object { $_.DeviceName -and $_.DriverVersion } | ForEach-Object {
          [pscustomobject]@{
            Device = [string]$_.DeviceName; Class = [string]$_.DeviceClass; Manufacturer = [string]$_.Manufacturer; Version = [string]$_.DriverVersion
            Date = $(if ($_.DriverDate) { $_.DriverDate.ToString('o') } else { '' }); Signed = [bool]$_.IsSigned; Inf = [string]$_.InfName
          }
        }
        ConvertTo-Json -InputObject @($list) -Compress
        """;

    private static List<JsonElement> Items(string json)
    {
        json = json.Trim();
        if (json.Length == 0) return new List<JsonElement>();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement.Clone();
        return root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToList() : new List<JsonElement> { root };
    }

    private static string S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static DateTime? D(JsonElement e, string name) =>
        DateTime.TryParse(S(e, name), null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) && d.Year > 1980 ? d.ToUniversalTime() : null;

    public static List<DriverUpdate> ParseUpdates(string json) => Items(json)
        .Select(e => new DriverUpdate(S(e, "Id"), S(e, "Title"), S(e, "Manufacturer"), S(e, "Model"), S(e, "Class"), D(e, "Date"),
            e.TryGetProperty("Size", out var s) && s.TryGetInt64(out var n) ? n : 0))
        .Where(u => u.Id.Length > 0).ToList();

    public static List<InstalledDriver> ParseInstalled(string json) => Items(json)
        .Select(e => new InstalledDriver(S(e, "Device"), S(e, "Class"), S(e, "Manufacturer"), S(e, "Version"), D(e, "Date"),
            e.TryGetProperty("Signed", out var g) && g.ValueKind == JsonValueKind.True, S(e, "Inf")))
        .OrderBy(d => d.Class, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.Device, StringComparer.OrdinalIgnoreCase).ToList();

    public static async Task<List<DriverUpdate>> CheckAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return new List<DriverUpdate>();
        LiveLog.Section("Driver updates (Windows Update)");
        var (code, output, err) = await PowerShellRunner.RunAsync(SearchScript, ct);
        if (code != 0) throw new InvalidOperationException("Windows Update could not be searched: " + FirstLine(err));
        var list = ParseUpdates(output);
        LiveLog.Done($"Driver updates available: {list.Count}");
        return list;
    }

    public static async Task<List<InstalledDriver>> ListInstalledAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return new List<InstalledDriver>();
        var (code, output, err) = await PowerShellRunner.RunAsync(InstalledScript, ct);
        if (code != 0) throw new InvalidOperationException("Installed drivers could not be listed: " + FirstLine(err));
        return ParseInstalled(output);
    }

    /// <summary>Downloads and installs the selected updates through Windows Update (admin); optionally creates a restore point first</summary>
    public static async Task<(List<DriverInstallResult> Results, bool RebootRequired, string? RestorePoint)> InstallAsync(
        IReadOnlyCollection<string> ids, bool restorePoint, Action<string>? onLine, CancellationToken ct)
    {
        string? rp = null;
        if (restorePoint)
        {
            onLine?.Invoke("Creating a restore point…");
            var (rc, _, rerr) = await PowerShellRunner.RunAsync(
                "Checkpoint-Computer -Description 'Purgia - before driver updates' -RestorePointType MODIFY_SETTINGS -ErrorAction Stop", ct);
            rp = rc == 0 ? "Restore point created." : "A restore point could not be created (" + FirstLine(rerr) + ").";
            onLine?.Invoke(rp);
        }

        var idList = string.Join(",", ids.Select(PowerShellRunner.Quote));
        var script = $$"""
            $ErrorActionPreference = 'Stop'
            $ids = @({{idList}})
            $session = New-Object -ComObject Microsoft.Update.Session
            $searcher = $session.CreateUpdateSearcher()
            $searcher.ServerSelection = 2
            $result = $searcher.Search("IsInstalled=0 and Type='Driver' and IsHidden=0")
            $coll = New-Object -ComObject Microsoft.Update.UpdateColl
            foreach ($u in $result.Updates) { if ($ids -contains $u.Identity.UpdateID) { if (-not $u.EulaAccepted) { $u.AcceptEula() }; [void]$coll.Add($u) } }
            if ($coll.Count -eq 0) { ConvertTo-Json -InputObject @{ Results = @(); Reboot = $false } -Compress; exit 0 }
            Write-Output "Downloading $($coll.Count) driver(s)..."
            $dl = $session.CreateUpdateDownloader(); $dl.Updates = $coll; [void]$dl.Download()
            Write-Output "Installing..."
            $inst = $session.CreateUpdateInstaller(); $inst.Updates = $coll; $res = $inst.Install()
            $out = for ($k = 0; $k -lt $coll.Count; $k++) { [pscustomobject]@{ Id = $coll.Item($k).Identity.UpdateID; Code = [int]$res.GetUpdateResult($k).ResultCode } }
            ConvertTo-Json -InputObject @{ Results = @($out); Reboot = [bool]$res.RebootRequired } -Compress
            """;
        LiveLog.Section($"Installing {ids.Count} driver updates");
        var (code, output, err) = await PowerShellRunner.RunAsync(script, ct, onLine);
        if (code != 0) throw new InvalidOperationException("Windows Update could not install the drivers: " + FirstLine(err));
        var (results, reboot) = ParseInstallResult(output);
        foreach (var r in results) Log.Write($"DRIVER {r.Id}: result {r.ResultCode}");
        ActivityStore.Count(ActivityCounter.DriversInstalled, results.Count(r => r.Succeeded));
        return (results, reboot, rp);
    }

    /// <summary>Last JSON line of the install script; result code 2 = succeeded, 3 = succeeded with errors</summary>
    public static (List<DriverInstallResult> Results, bool Reboot) ParseInstallResult(string output)
    {
        var json = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith('{')) ?? "{}";
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        bool reboot = root.TryGetProperty("Reboot", out var r) && r.ValueKind == JsonValueKind.True;
        var list = new List<DriverInstallResult>();
        if (root.TryGetProperty("Results", out var arr))
        {
            var items = arr.ValueKind == JsonValueKind.Array ? arr.EnumerateArray().ToList() : new List<JsonElement> { arr };
            foreach (var e in items)
            {
                int c = e.TryGetProperty("Code", out var cv) && cv.TryGetInt32(out var n) ? n : 0;
                list.Add(new DriverInstallResult(S(e, "Id"), c is 2 or 3, c));
            }
        }
        return (list, reboot);
    }

    private static string FirstLine(string text) => text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "unknown error";
}
