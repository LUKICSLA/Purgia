using System.ComponentModel;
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

        var columns = sep > 0 ? ColumnStarts(lines[sep - 1]) : [];
        foreach (var raw in lines.Skip(sep + 1))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) break;
            var t = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (t.Count < 5) continue;

            string source = t[^1];
            if (source is not ("winget" or "msstore")) continue;
            if (ByColumns(line, columns) is { } exact) { list.Add(exact); continue; }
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

    /// <summary>Where the columns begin; empty when a localized heading has more words and the columns cannot be told</summary>
    private static int[] ColumnStarts(string header)
    {
        var words = Enumerable.Range(0, header.Length).Where(i => header[i] != ' ' && (i == 0 || header[i - 1] == ' ')).ToArray();
        if (words.Length == 5) return words;
        // a heading of more words has one space inside, the columns are usually further apart
        var apart = words.Where(i => i == 0 || i > 1 && header[i - 2] == ' ').ToArray();
        return apart.Length == 5 ? apart : [];
    }

    /// <summary>Versions can contain spaces: "1.2 (build 4)". Null when the line does not fit the columns, wide characters shift it</summary>
    private static UpdateItem? ByColumns(string line, int[] starts)
    {
        if (starts.Length != 5 || line.Length <= starts[4] || starts.Skip(1).Any(s => line[s - 1] != ' ' || line[s] == ' ')) return null;
        string Cell(int i) => (i < 4 ? line[starts[i]..starts[i + 1]] : line[starts[i]..]).Trim();
        return Cell(1).Contains(' ') ? null
            : new UpdateItem { Name = Cell(0), Id = Cell(1), Version = Cell(2), Available = Cell(3), Source = Cell(4) };
    }

    /// <summary>Updates one package (installer asks for UAC). Cannot be cancelled: that would end the installer in the middle of its work</summary>
    public static async Task<int> UpgradeAsync(UpdateItem item, Action<string>? output)
    {
        LiveLog.Section($"Updating {item.Name} ({item.Version} → {item.Available})");
        Log.Write($"UPDATE {item.Id} {item.Version} -> {item.Available}");
        var (code, _) = await RunWingetAsync(
            $"upgrade --id \"{item.Id}\" --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
            output, CancellationToken.None);
        if (code == 0)
        {
            LiveLog.Done($"{item.Name}: updated to {item.Available}");
            ActivityStore.Count(ActivityCounter.ProgramsUpdated);
        }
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
        var r = await ProcessRunner.RunAsync(SystemExe.Winget(), args, ct, Encoding.UTF8,
            onOut: l =>
            {
                var line = l[(l.LastIndexOf('\r') + 1)..].Trim();
                // progress bars and spinner characters are not printed
                if (line.Length < 2 || line.Any(c => c is '█' or '▒')) return;
                output?.Invoke(line);
                LiveLog.Info(line);
            },
            onErr: l => { if (!string.IsNullOrWhiteSpace(l)) LiveLog.Warn(l.Trim()); });
        return (r.Code, r.Out);
    }
}
