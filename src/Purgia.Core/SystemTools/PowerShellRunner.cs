using System.Diagnostics;
using System.Text;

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
        var psi = new ProcessStartInfo(Util.SystemExe.Find("powershell.exe"), $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        using var p = new Process { StartInfo = psi };
        var sbOut = new StringBuilder();
        var sbErr = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data is null) return; lock (sbOut) sbOut.AppendLine(e.Data); onLine?.Invoke(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data is null) return; lock (sbErr) sbErr.AppendLine(e.Data); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
        p.WaitForExit(); // read the rest of the output
        return (p.ExitCode, sbOut.ToString(), sbErr.ToString());
    }

    /// <summary>Single-quoted PowerShell string</summary>
    public static string Quote(string s) => "'" + s.Replace("'", "''") + "'";
}
