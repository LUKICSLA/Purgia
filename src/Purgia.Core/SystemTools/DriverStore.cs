using System.Diagnostics;
using System.Text.Json;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>Third-party driver package in the Driver Store (oemNN.inf)</summary>
public sealed record StorePackage(string Inf, string OriginalPath, string Provider, string Class, string Version, DateTime? Date, bool BootCritical)
{
    public string OriginalName => Path.GetFileName(OriginalPath.Replace('\\', '/'));
    public string Folder => OriginalPath.Length == 0 ? "" : Path.GetDirectoryName(OriginalPath) ?? "";
}

/// <summary>Device that uses a package; Present = connected now</summary>
public sealed record StoreDevice(string InstanceId, string Name, bool Present, string Inf);

public enum StoreReason { OlderVersion, DeviceDisconnected, NotUsed }

/// <summary>Package that can be removed; Recommended = safe to pre-select</summary>
public sealed record StoreCandidate(StorePackage Package, StoreReason Reason, string Detail, bool Recommended, List<StoreDevice> GhostDevices, long Size);

/// <summary>Old and unused drivers in the Driver Store - older versions of a driver, drivers of devices that are no longer connected,
/// drivers no device uses. Removal goes through pnputil without /force, so Windows itself refuses a driver that is in use</summary>
public static class DriverStore
{
    // classes whose packages attach to devices in ways the device list does not show - only older versions are offered
    private static readonly HashSet<string> ExtensionClasses = new(StringComparer.OrdinalIgnoreCase) { "Extension", "Extensions", "SoftwareComponent", "Software components" };

    private const string ScanScript = """
        $ErrorActionPreference = 'Stop'
        $pk = Get-WindowsDriver -Online | ForEach-Object {
          $d = $_.Date
          [pscustomobject]@{
            Inf = [string]$_.Driver; Original = [string]$_.OriginalFileName; Provider = [string]$_.ProviderName; Class = [string]$_.ClassName
            Version = [string]$_.Version; Boot = [bool]$_.BootCritical
            Date = $(if ($d -is [datetime]) { $d.ToString('o') } elseif ($d) { ([datetime]$d).ToString('o') } else { '' })
          }
        }
        $ErrorActionPreference = 'Continue'
        $all = @(Get-PnpDevice -ErrorAction SilentlyContinue)
        $byId = @{}
        foreach ($x in $all) { $byId[$x.InstanceId] = $x }
        $dv = $all | Get-PnpDeviceProperty -KeyName 'DEVPKEY_Device_DriverInfPath' -ErrorAction SilentlyContinue |
          Where-Object { $_.Data -like 'oem*.inf' } | ForEach-Object {
            $x = $byId[$_.InstanceId]
            $present = if ($null -ne $x.Present) { [bool]$x.Present } else { $x.Status -ne 'Unknown' }
            [pscustomobject]@{ Id = [string]$_.InstanceId; Name = [string]$x.FriendlyName; Present = $present; Inf = [string]$_.Data }
          }
        ConvertTo-Json -InputObject @{ Packages = @($pk); Devices = @($dv) } -Compress -Depth 4
        """;

    public static (List<StorePackage> Packages, List<StoreDevice> Devices) Parse(string json)
    {
        var line = json.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith('{')) ?? "{}";
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        static List<JsonElement> Arr(JsonElement r, string n) =>
            !r.TryGetProperty(n, out var a) ? new() : a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().ToList() : a.ValueKind == JsonValueKind.Object ? new() { a } : new();
        static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        static bool B(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
        var packages = Arr(root, "Packages").Select(e => new StorePackage(S(e, "Inf"), S(e, "Original"), S(e, "Provider"), S(e, "Class"), S(e, "Version"),
                DateTime.TryParse(S(e, "Date"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) && d.Year > 1980 ? d : null, B(e, "Boot")))
            .Where(p => p.Inf.StartsWith("oem", StringComparison.OrdinalIgnoreCase)).ToList();
        var devices = Arr(root, "Devices").Select(e => new StoreDevice(S(e, "Id"), S(e, "Name"), B(e, "Present"), S(e, "Inf")))
            .Where(d => d.InstanceId.Length > 0).ToList();
        return (packages, devices);
    }

    private static Version ParseVersion(string v) => Version.TryParse(v, out var x) ? x : new Version(0, 0);

    /// <summary>Decides which packages can go; pure, so it can be tested</summary>
    public static List<StoreCandidate> Analyze(IReadOnlyList<StorePackage> packages, IReadOnlyList<StoreDevice> devices, Func<StorePackage, long> size)
    {
        var byInf = devices.GroupBy(d => d.Inf, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var newest = packages
            .GroupBy(p => (p.OriginalName.ToLowerInvariant(), p.Provider.ToLowerInvariant(), p.Class.ToLowerInvariant()))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(p => ParseVersion(p.Version)).ThenByDescending(p => p.Date ?? DateTime.MinValue).First());
        var list = new List<StoreCandidate>();
        foreach (var p in packages)
        {
            var users = byInf.TryGetValue(p.Inf, out var u) ? u : new List<StoreDevice>();
            if (users.Any(d => d.Present)) continue; // in use
            var top = newest[(p.OriginalName.ToLowerInvariant(), p.Provider.ToLowerInvariant(), p.Class.ToLowerInvariant())];
            var boot = p.BootCritical ? " Needed to start Windows on some hardware - remove only if you are sure." : "";
            if (!ReferenceEquals(top, p) && !string.Equals(top.Inf, p.Inf, StringComparison.OrdinalIgnoreCase)
                && (ParseVersion(top.Version) > ParseVersion(p.Version) || (top.Date ?? DateTime.MinValue) > (p.Date ?? DateTime.MinValue)))
            {
                list.Add(new StoreCandidate(p, StoreReason.OlderVersion, $"Older version - {top.Version} is installed ({top.Inf}).{boot}", !p.BootCritical, users, size(p)));
                continue;
            }
            if (ExtensionClasses.Contains(p.Class)) continue;
            if (users.Count > 0)
            {
                var names = string.Join(", ", users.Select(d => d.Name.Length > 0 ? d.Name : d.InstanceId).Distinct().Take(3));
                list.Add(new StoreCandidate(p, StoreReason.DeviceDisconnected,
                    $"Only for devices that are not connected: {names}. Windows installs a driver again when the device is plugged in.{boot}", false, users, size(p)));
            }
            else
                list.Add(new StoreCandidate(p, StoreReason.NotUsed,
                    $"No device uses it - kept for a device that may be connected later (printer, phone, adapter).{boot}", false, users, size(p)));
        }
        return list.OrderBy(c => c.Reason).ThenByDescending(c => c.Size).ToList();
    }

    public static long FolderSize(StorePackage p)
    {
        try
        {
            if (p.Folder.Length == 0 || !Directory.Exists(p.Folder)) return 0;
            return new DirectoryInfo(p.Folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>Needs administrator rights (DISM)</summary>
    public static async Task<List<StoreCandidate>> ScanAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return new List<StoreCandidate>();
        if (!Admin.IsElevated) throw new UnauthorizedAccessException("Reading the Driver Store needs administrator rights.");
        LiveLog.Section("Driver Store");
        var (code, output, err) = await PowerShellRunner.RunAsync(ScanScript, ct);
        if (code != 0 && !output.Contains("Packages")) throw new InvalidOperationException("The Driver Store could not be read: " + err.Split('\n').FirstOrDefault()?.Trim());
        var (packages, devices) = Parse(output);
        var list = await Task.Run(() => Analyze(packages, devices, FolderSize), ct);
        LiveLog.Done($"Driver packages: {packages.Count}, can be removed: {list.Count}");
        return list;
    }

    private static async Task<(int Code, string Output)> PnpUtil(string args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("pnputil could not be started.");
        var outTask = p.StandardOutput.ReadToEndAsync(ct);
        var errTask = p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        return (p.ExitCode, (await outTask + await errTask).Trim());
    }

    private static string LastLine(string s) => s.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";

    /// <summary>Optionally exports the package, removes entries of disconnected devices that use it, then deletes it (never forced)</summary>
    public static async Task<(bool Ok, bool Reboot, string Message)> RemoveAsync(StoreCandidate c, string? backupDir, CancellationToken ct)
    {
        var inf = c.Package.Inf;
        if (!System.Text.RegularExpressions.Regex.IsMatch(inf, @"^oem\d+\.inf$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return (false, false, "Not a third-party driver package.");
        if (backupDir is not null)
        {
            var target = Path.Combine(backupDir, Path.GetFileNameWithoutExtension(c.Package.OriginalName) + "_" + c.Package.Version + "_" + Path.GetFileNameWithoutExtension(inf));
            Directory.CreateDirectory(target);
            var (ec, eo) = await PnpUtil($"/export-driver {inf} \"{target}\"", ct);
            if (ec != 0) return (false, false, "Backup failed - nothing removed: " + LastLine(eo));
        }
        foreach (var d in c.GhostDevices.Where(d => !d.Present))
        {
            var (dc, _) = await PnpUtil($"/remove-device \"{d.InstanceId}\"", ct);
            Log.Write($"DRIVERSTORE remove device {d.InstanceId}: {dc}");
        }
        var (code, output) = await PnpUtil($"/delete-driver {inf}", ct);
        bool ok = code is 0 or 3010;
        Log.Write($"DRIVERSTORE delete {inf} ({c.Package.OriginalName} {c.Package.Version}, {c.Package.Provider}): {code}");
        return (ok, code == 3010, ok ? "" : (LastLine(output) is { Length: > 0 } l ? l : $"pnputil error {code}"));
    }
}
