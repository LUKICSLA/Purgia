using System.Text;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>Runs a PowerShell script (no window, UTF-8)</summary>
public static class PowerShellRunner
{
    public static async Task<(int Code, string Out, string Err)> RunAsync(string script, CancellationToken ct, Action<string>? onLine = null)
    {
        var full = "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n$ProgressPreference = 'SilentlyContinue'\n" + script;
        // PowerShell looks for modules in Documents first, and any program of the user can put one there;
        // with administrator rights only the folders of Windows and Program Files count
        if (Admin.IsElevated)
            full = "$env:PSModulePath = \"$env:ProgramFiles\\WindowsPowerShell\\Modules;$env:SystemRoot\\System32\\WindowsPowerShell\\v1.0\\Modules\"\n" + full;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        var (code, output, err) = await ProcessRunner.RunAsync("powershell.exe",
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}", ct, Encoding.UTF8, onOut: onLine);
        return (code, output, err);
    }

    /// <summary>Single-quoted PowerShell string</summary>
    public static string Quote(string s) => "'" + s.Replace("'", "''") + "'";
}
