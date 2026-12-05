using System.Text.Json;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

public sealed class StartupTask
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public string State { get; set; } = "";
    public string Author { get; init; } = "";
    public string Command { get; init; } = "";
    public string Trigger { get; init; } = "";

    public bool Enabled => !State.Equals("Disabled", StringComparison.OrdinalIgnoreCase);

    public string TriggerText => string.Join(", ", Trigger.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(t => t switch { "Logon" => "at sign-in", "Boot" => "at startup", _ => t }));
}

/// <summary>Non-Microsoft logon/boot tasks (others need admin)</summary>
public static class StartupTasks
{
    private const string ListScript = """
        $ErrorActionPreference = 'SilentlyContinue'
        $tasks = Get-ScheduledTask | Where-Object {
          $_.TaskPath -notlike '\Microsoft\*' -and
          ($_.Triggers | Where-Object { $_.CimClass.CimClassName -in 'MSFT_TaskLogonTrigger','MSFT_TaskBootTrigger' })
        } | ForEach-Object {
          $a = $_.Actions | Select-Object -First 1
          [pscustomobject]@{
            Name = $_.TaskName; Path = $_.TaskPath; State = [string]$_.State; Author = [string]$_.Author
            Command = ((([string]$a.Execute) + ' ' + ([string]$a.Arguments)).Trim())
            Trigger = (($_.Triggers | Where-Object { $_.CimClass.CimClassName -in 'MSFT_TaskLogonTrigger','MSFT_TaskBootTrigger' } |
                        ForEach-Object { $_.CimClass.CimClassName -replace 'MSFT_Task','' -replace 'Trigger','' } | Select-Object -Unique) -join ',')
          }
        }
        ConvertTo-Json -InputObject @($tasks) -Compress
        """;

    public static async Task<List<StartupTask>> ListAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return new List<StartupTask>();
        var (_, output, _) = await PowerShellRunner.RunAsync(ListScript, ct);
        return Parse(output);
    }

    public static List<StartupTask> Parse(string json)
    {
        var list = new List<StartupTask>();
        json = json.Trim();
        if (json.Length == 0) return list;
        using var doc = JsonDocument.Parse(json);
        var arr = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
        foreach (var e in arr)
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            string S(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            var name = S("Name");
            if (name.Length == 0) continue;
            list.Add(new StartupTask
            {
                Name = name, Path = S("Path"), State = S("State"), Author = S("Author"), Command = S("Command"), Trigger = S("Trigger"),
            });
        }
        return list.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static async Task<(bool Ok, string Error)> SetEnabledAsync(StartupTask task, bool enabled, CancellationToken ct)
    {
        var cmd = enabled ? "Enable-ScheduledTask" : "Disable-ScheduledTask";
        var script = $"$ErrorActionPreference = 'Stop'\n{cmd} -TaskName {PowerShellRunner.Quote(task.Name)} -TaskPath {PowerShellRunner.Quote(task.Path)} | Out-Null\n'OK'";
        var (code, output, err) = await PowerShellRunner.RunAsync(script, ct);
        bool ok = code == 0 && output.Contains("OK");
        if (ok)
        {
            task.State = enabled ? "Ready" : "Disabled";
            Log.Write($"TASK {(enabled ? "enabled" : "disabled")}: {task.Path}{task.Name}");
        }
        return (ok, err.Trim());
    }
}
