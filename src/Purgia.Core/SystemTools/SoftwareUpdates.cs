using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

public sealed class UpdateItem
{
    public required string Name { get; init; }
    public required string Id { get; init; }
    public string Version { get; init; } = "";
    public string Available { get; init; } = "";
    public string Source { get; init; } = "";

    /// <summary>Id truncated by winget - cannot update by Id</summary>
    public bool IdTruncated => Id.EndsWith('…') || Id.EndsWith("...");
}

public sealed class UpdateCheckResult
{
    public List<UpdateItem> Items { get; init; } = new();
    public bool UsedPowerShellModule { get; init; }
    public string? Error { get; init; }
}

/// <summary>Updates via winget (PowerShell module or parsed text)</summary>
public static class SoftwareUpdates
{
    private const string ModuleScript = """
        try { Import-Module Microsoft.WinGet.Client -ErrorAction Stop } catch { exit 3 }
        $ErrorActionPreference = 'Stop'
        $list = Get-WinGetPackage | Where-Object { $_.IsUpdateAvailable } | ForEach-Object {
          [pscustomobject]@{
            Name = $_.Name; Id = $_.Id; Version = [string]$_.InstalledVersion
            Available = [string]($_.AvailableVersions | Select-Object -First 1); Source = [string]$_.Source
          }
        }
        ConvertTo-Json -InputObject @($list) -Compress
        """;

    public static async Task<UpdateCheckResult> CheckAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return new UpdateCheckResult { Error = "Windows only." };

        LiveLog.Section("Checking for updates (winget)");
        try
        {
            var (code, output, _) = await PowerShellRunner.RunAsync(ModuleScript, ct);
            if (code == 0)
            {
                var items = ParseJson(output);
                LiveLog.Done($"Updates found: {items.Count} (PowerShell module WinGet)");
                return new UpdateCheckResult { Items = items, UsedPowerShellModule = true };
            }
            LiveLog.Info("The Microsoft.WinGet.Client module is not installed – falling back to winget output.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LiveLog.Warn("PowerShell: " + ex.Message);
        }

        try
        {
            var (code, text) = await RunWingetAsync("upgrade --accept-source-agreements --disable-interactivity", null, ct);
            var items = ParseTable(text);
            LiveLog.Done($"Updates found: {items.Count}");
            return new UpdateCheckResult { Items = items };
        }
        catch (Win32Exception)
        {
            return new UpdateCheckResult { Error = "winget is not installed. Install “App Installer” from the Microsoft Store." };
        }
    }

    public static List<UpdateItem> ParseJson(string json)
    {
        var list = new List<UpdateItem>();
        json = json.Trim();
        if (json.Length == 0) return list;
        using var doc = JsonDocument.Parse(json);
        var arr = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
        foreach (var e in arr)
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            string S(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            var id = S("Id");
            if (id.Length == 0) continue;
            list.Add(new UpdateItem { Name = S("Name"), Id = id, Version = S("Version"), Available = S("Available"), Source = S("Source") });
        }
        return list;
    }

    /// <summary>Parses the winget table from the right (headers are localized)</summary>
    public static List<UpdateItem> ParseTable(string text)
    {
        var list = new List<UpdateItem>();
        var lines = text.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Contains('\r') ? l[(l.LastIndexOf('\r') + 1)..] : l)
            .ToList();

        int sep = lines.FindIndex(l => l.Trim().Length > 10 && l.Trim().All(c => c == '-'));
        if (sep < 0) return list;

        foreach (var raw in lines.Skip(sep + 1))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) break;
            var t = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (t.Count < 5) continue;

            string source = t[^1];
            if (source is not ("winget" or "msstore")) continue;
            string available = t[^2];
            int idx = t.Count - 3;
            string version = t[idx];
            if (idx - 1 >= 0 && t[idx - 1] is "<" or ">") { version = t[idx - 1] + " " + version; idx--; }
            if (idx - 1 < 1) continue;
            string id = t[idx - 1];
            string name = string.Join(' ', t.Take(idx - 1));
            list.Add(new UpdateItem { Name = name, Id = id, Version = version, Available = available, Source = source });
        }
        return list;
    }

    /// <summary>Updates one package (installer asks for UAC)</summary>
    public static async Task<int> UpgradeAsync(UpdateItem item, Action<string>? output, CancellationToken ct)
    {
        LiveLog.Section($"Updating {item.Name} ({item.Version} → {item.Available})");
        Log.Write($"UPDATE {item.Id} {item.Version} -> {item.Available}");
        var (code, _) = await RunWingetAsync(
            $"upgrade --id \"{item.Id}\" --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
            output, ct);
        if (code == 0) LiveLog.Done($"{item.Name}: updated to {item.Available}");
        else LiveLog.Warn($"{item.Name}: winget exited with code 0x{code:X8}");
        Log.Flush();
        return code;
    }

    /// <summary>Installs Microsoft.WinGet.Client for the user; as administrator for everybody, because modules in the user's folder are not loaded then</summary>
    public static async Task<(bool Ok, string Message)> InstallModuleAsync(CancellationToken ct)
    {
        LiveLog.Section("Installing PowerShell module Microsoft.WinGet.Client");
        var scope = Admin.IsElevated ? "AllUsers" : "CurrentUser";
        var script = $$"""
            $ErrorActionPreference = 'Stop'
            if (-not (Get-PackageProvider -ListAvailable -Name NuGet -ErrorAction SilentlyContinue)) {
              Install-PackageProvider -Name NuGet -MinimumVersion 2.8.5.201 -Force -Scope {{scope}} | Out-Null
            }
            Install-Module -Name Microsoft.WinGet.Client -Scope {{scope}} -Force -AllowClobber -Repository PSGallery
            'OK'
            """;
        var (code, output, err) = await PowerShellRunner.RunAsync(script, ct, l => { if (!string.IsNullOrWhiteSpace(l)) LiveLog.Info(l.Trim()); });
        bool ok = code == 0 && output.Contains("OK");
        if (ok) LiveLog.Done("Module installed");
        else LiveLog.Warn("Module installation failed");
        return (ok, ok ? "The module was installed." : err.Trim());
    }

    private static async Task<(int Code, string Text)> RunWingetAsync(string args, Action<string>? output, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("winget.exe", args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        using var p = new Process { StartInfo = psi };
        var sb = new StringBuilder();
        p.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (sb) sb.AppendLine(e.Data);
            var line = e.Data.Contains('\r') ? e.Data[(e.Data.LastIndexOf('\r') + 1)..] : e.Data;
            line = line.Trim();
            // progress bars and spinner characters are not printed
            if (line.Length < 2 || line.Any(c => c is '█' or '▒') || line is "-" or "\\" or "|" or "/") return;
            output?.Invoke(line);
            LiveLog.Info(line);
        };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) LiveLog.Warn(e.Data.Trim()); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
        p.WaitForExit();
        return (p.ExitCode, sb.ToString());
    }
}
