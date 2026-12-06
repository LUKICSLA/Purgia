using System.Diagnostics;
using System.Text.Json;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>Graphics card with its installed driver</summary>
public sealed record GpuInfo(string Name, string Vendor, string DriverVersion, DateTime? DriverDate, string PnpId)
{
    public bool IsLaptop => Name.Contains("Laptop", StringComparison.OrdinalIgnoreCase) || Name.Contains("Notebook", StringComparison.OrdinalIgnoreCase);
}

/// <summary>What the manufacturer offers for a graphics card</summary>
public sealed record VendorOffer(GpuInfo Gpu, string Installed, string? Latest, DateTime? Released, string? DownloadUrl, string? DetailsUrl, string PageUrl, string Tool, string Note)
{
    public bool UpdateAvailable => Latest is not null && DownloadUrl is not null && VendorDrivers.IsNewer(Latest, Installed);
}

/// <summary>Newer graphics drivers straight from the manufacturer. NVIDIA is asked through its official driver lookup;
/// AMD and Intel have no public lookup, so their official detection pages and tools are offered</summary>
public static class VendorDrivers
{
    public const string NvidiaPage = "https://www.nvidia.com/en-us/drivers/";
    public const string AmdPage = "https://www.amd.com/en/support/download/drivers.html";
    public const string IntelPage = "https://www.intel.com/content/www/us/en/support/detect.html";

    // GeForce desktop lookup; the answer lists every product the driver supports
    private const string NvidiaLookup = "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php" +
        "?func=DriverManualLookup&psid=120&pfid=929&osID=57&languageCode=1033&isWHQL=1&dch=1&sort1=0&numberOfResults=1";

    private const string GpuScript = """
        $ErrorActionPreference = 'Stop'
        $list = Get-CimInstance Win32_VideoController | Where-Object { $_.PNPDeviceID -like 'PCI\*' } | ForEach-Object {
          [pscustomobject]@{
            Name = [string]$_.Name; Version = [string]$_.DriverVersion; Pnp = [string]$_.PNPDeviceID
            Date = $(if ($_.DriverDate) { $_.DriverDate.ToString('o') } else { '' })
          }
        }
        ConvertTo-Json -InputObject @($list) -Compress
        """;

    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Purgia");
        return c;
    });

    public static string VendorOf(string pnpId, string name)
    {
        var p = pnpId.ToUpperInvariant();
        if (p.Contains("VEN_10DE")) return "NVIDIA";
        if (p.Contains("VEN_1002") || p.Contains("VEN_1022")) return "AMD";
        if (p.Contains("VEN_8086")) return "Intel";
        if (name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return "NVIDIA";
        if (name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase)) return "AMD";
        if (name.Contains("Intel", StringComparison.OrdinalIgnoreCase)) return "Intel";
        return "";
    }

    public static List<GpuInfo> ParseGpus(string json)
    {
        var list = new List<GpuInfo>();
        json = json.Trim();
        if (json.Length == 0) return list;
        using var doc = JsonDocument.Parse(json);
        var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
        foreach (var e in items)
        {
            string S(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            DateTime? date = DateTime.TryParse(S("Date"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) && d.Year > 1980 ? d : null;
            var name = S("Name");
            if (name.Length == 0) continue;
            list.Add(new GpuInfo(name, VendorOf(S("Pnp"), name), S("Version"), date, S("Pnp")));
        }
        return list;
    }

    /// <summary>Windows driver version -> NVIDIA version: 32.0.15.6094 -> 560.94</summary>
    public static string? NvidiaVersion(string windowsVersion)
    {
        var p = windowsVersion.Split('.');
        if (p.Length < 4 || !p[2].All(char.IsDigit) || !p[3].All(char.IsDigit) || p[2].Length == 0 || p[3].Length == 0) return null;
        var digits = p[2] + p[3].PadLeft(4, '0');
        if (digits.Length < 5) return null;
        var last = digits[^5..];
        return $"{int.Parse(last[..3])}.{last[3..]}";
    }

    /// <summary>true when a is a higher version than b (both dotted numbers)</summary>
    public static bool IsNewer(string a, string b) =>
        Version.TryParse(Pad(a), out var va) && Version.TryParse(Pad(b), out var vb) && va > vb;

    private static string Pad(string v) => v.Count(c => c == '.') == 0 ? v + ".0" : v;

    /// <summary>"NVIDIA GeForce RTX 4070 Laptop GPU" -> "geforce rtx 4070"</summary>
    public static string NormalizeName(string name)
    {
        var n = name.Replace("(TM)", "", StringComparison.OrdinalIgnoreCase).Replace("(R)", "", StringComparison.OrdinalIgnoreCase);
        foreach (var w in new[] { "NVIDIA", "Laptop GPU", "Notebook GPU", "Laptop", "Notebook", "GPU" })
            n = n.Replace(w, " ", StringComparison.OrdinalIgnoreCase);
        return string.Join(' ', n.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
    }

    public sealed record NvidiaDriver(string Version, DateTime? Released, string DownloadUrl, string DetailsUrl, string Name, HashSet<string> Products);

    public static NvidiaDriver? ParseNvidia(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("IDS", out var ids) || ids.ValueKind != JsonValueKind.Array || ids.GetArrayLength() == 0) return null;
        if (!ids[0].TryGetProperty("downloadInfo", out var info)) return null;
        string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? Uri.UnescapeDataString(v.GetString() ?? "") : "";
        var version = S(info, "Version");
        var url = S(info, "DownloadURL");
        if (version.Length == 0 || url.Length == 0) return null;
        DateTime? released = DateTime.TryParseExact(S(info, "ReleaseDateTime"), "ddd MMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var r) ? r : null;
        var products = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (info.TryGetProperty("series", out var series) && series.ValueKind == JsonValueKind.Array)
            foreach (var s in series.EnumerateArray())
                if (s.TryGetProperty("products", out var prods) && prods.ValueKind == JsonValueKind.Array)
                    foreach (var p in prods.EnumerateArray())
                        if (S(p, "productName") is { Length: > 0 } pn) products.Add(NormalizeName(pn));
        return new NvidiaDriver(version, released, url, S(info, "DetailsURL"), S(info, "Name"), products);
    }

    /// <summary>Whether the driver supports the card; an empty product list is trusted</summary>
    public static bool Supports(NvidiaDriver d, GpuInfo gpu)
    {
        if (d.Products.Count == 0) return gpu.Name.Contains("GeForce", StringComparison.OrdinalIgnoreCase);
        var n = NormalizeName(gpu.Name);
        return d.Products.Contains(n) || d.Products.Contains(n.Replace(" super", "")) || d.Products.Contains(n.Replace(" ti", ""));
    }

    public static async Task<List<GpuInfo>> ListGpusAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return new List<GpuInfo>();
        var (code, output, err) = await PowerShellRunner.RunAsync(GpuScript, ct);
        if (code != 0) throw new InvalidOperationException("Graphics cards could not be listed: " + err.Split('\n').FirstOrDefault()?.Trim());
        return ParseGpus(output);
    }

    /// <summary>Asks the manufacturers (only NVIDIA has a public lookup) - runs only when the user clicks Check</summary>
    public static async Task<List<VendorOffer>> CheckAsync(CancellationToken ct)
    {
        var gpus = await ListGpusAsync(ct);
        var offers = new List<VendorOffer>();
        NvidiaDriver? nv = null;
        string? nvError = null;
        if (gpus.Any(g => g.Vendor == "NVIDIA"))
        {
            LiveLog.Section("NVIDIA driver lookup");
            try
            {
                nv = ParseNvidia(await Http.Value.GetStringAsync(NvidiaLookup, ct));
                if (nv is null) nvError = "NVIDIA did not return a driver.";
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                if (ct.IsCancellationRequested) throw;
                nvError = "NVIDIA could not be reached: " + ex.Message;
            }
        }
        foreach (var g in gpus)
        {
            switch (g.Vendor)
            {
                case "NVIDIA":
                {
                    var installed = NvidiaVersion(g.DriverVersion) ?? g.DriverVersion;
                    if (nv is null)
                        offers.Add(new VendorOffer(g, installed, null, null, null, null, NvidiaPage, "NVIDIA App", nvError ?? ""));
                    else if (!Supports(nv, g))
                        offers.Add(new VendorOffer(g, installed, null, null, null, null, NvidiaPage, "NVIDIA App",
                            "Not a current GeForce card (professional or older) - look it up on NVIDIA's driver page."));
                    else
                    {
                        var url = g.IsLaptop ? await LaptopUrlAsync(nv.DownloadUrl, ct) : nv.DownloadUrl;
                        var newer = IsNewer(nv.Version, installed);
                        offers.Add(new VendorOffer(g, installed, nv.Version, nv.Released, url, nv.DetailsUrl, NvidiaPage, "NVIDIA App",
                            newer ? nv.Name + " " + nv.Version : "Up to date"));
                    }
                    break;
                }
                case "AMD":
                    offers.Add(new VendorOffer(g, g.DriverVersion, null, null, null, null, AmdPage, "AMD Software: Adrenalin Edition",
                        "AMD has no public lookup - its page detects the card and offers the newest driver."));
                    break;
                case "Intel":
                    offers.Add(new VendorOffer(g, g.DriverVersion, null, null, null, null, IntelPage, "Intel Driver & Support Assistant",
                        "Intel has no public lookup - its assistant detects the hardware and offers the newest drivers."));
                    break;
            }
        }
        LiveLog.Done($"Graphics cards checked: {offers.Count}");
        return offers;
    }

    /// <summary>Laptop GPUs get the notebook package when NVIDIA publishes one</summary>
    private static async Task<string> LaptopUrlAsync(string desktopUrl, CancellationToken ct)
    {
        if (!desktopUrl.Contains("-desktop-", StringComparison.Ordinal)) return desktopUrl;
        var nb = desktopUrl.Replace("-desktop-", "-notebook-", StringComparison.Ordinal);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, nb);
            using var res = await Http.Value.SendAsync(req, ct);
            return res.IsSuccessStatusCode ? nb : desktopUrl;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return desktopUrl; }
    }

    /// <summary>Only official download servers over https</summary>
    public static bool IsOfficialDownload(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
        (u.Host.Equals("download.nvidia.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".download.nvidia.com", StringComparison.OrdinalIgnoreCase)) &&
        u.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>Downloads the installer into %TEMP%\Purgia\drivers; progress 0-1</summary>
    public static async Task<string> DownloadAsync(string url, Action<double, long>? progress, CancellationToken ct)
    {
        if (!IsOfficialDownload(url)) throw new InvalidOperationException("Not an official NVIDIA download address.");
        var dir = Path.Combine(Path.GetTempPath(), "Purgia", "drivers");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, Path.GetFileName(new Uri(url).AbsolutePath));
        var part = file + ".part";
        try
        {
            using (var res = await Http.Value.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                res.EnsureSuccessStatusCode();
                long total = res.Content.Headers.ContentLength ?? 0;
                await using var src = await res.Content.ReadAsStreamAsync(ct);
                await using var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
                var buf = new byte[1 << 20];
                long done = 0;
                int n;
                var sw = Stopwatch.StartNew();
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    if (sw.ElapsedMilliseconds > 250) { progress?.Invoke(total > 0 ? (double)done / total : 0, done); sw.Restart(); }
                }
                progress?.Invoke(1, done);
            }
        }
        catch
        {
            try { File.Delete(part); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
        File.Move(part, file, overwrite: true);
        Log.Write($"VENDOR download {url} -> {file}");
        return file;
    }

    /// <summary>Valid Authenticode signature whose signer is the expected company</summary>
    public static async Task<(bool Ok, string Signer)> VerifySignatureAsync(string file, string company, CancellationToken ct)
    {
        var script = $$"""
            $s = Get-AuthenticodeSignature -LiteralPath {{PowerShellRunner.Quote(file)}}
            "$($s.Status)|$($s.SignerCertificate.Subject)"
            """;
        var (code, output, _) = await PowerShellRunner.RunAsync(script, ct);
        var line = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Contains('|')) ?? "";
        var parts = line.Split('|', 2);
        bool ok = code == 0 && parts.Length == 2 && parts[0] == "Valid" && parts[1].Contains("O=" + company, StringComparison.OrdinalIgnoreCase);
        return (ok, parts.Length == 2 ? parts[1] : "");
    }
}
