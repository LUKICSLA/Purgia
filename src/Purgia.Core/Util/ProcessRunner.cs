using System.Diagnostics;
using System.Text;

namespace Purgia.Core.Util;

/// <param name="Out">Everything the program printed</param>
/// <param name="Err">Everything it printed to the error output</param>
public sealed record ProcessResult(int Code, string Out, string Err)
{
    /// <summary>Both outputs in one text</summary>
    public string Text => (Out.TrimEnd() + "\n" + Err).Trim();
}

/// <summary>The one place that starts programs without a window. Both outputs are always read, otherwise a program that prints a lot
/// would wait forever</summary>
public static class ProcessRunner
{
    /// <summary>Starts a tool and waits for it; throws when it cannot be started</summary>
    /// <param name="file">"reg.exe" or a full path, see <see cref="SystemExe"/></param>
    /// <param name="encoding">Of the output; null = as Windows sets it</param>
    /// <param name="onOut">Every line of the output as it comes</param>
    /// <param name="killOnCancel">False for a tool that must finish what it started; waiting ends, the tool does not</param>
    public static async Task<ProcessResult> RunAsync(string file, string args, CancellationToken ct, Encoding? encoding = null, string? folder = null,
        Action<string>? onOut = null, Action<string>? onErr = null, bool killOnCancel = true)
    {
        ct.ThrowIfCancellationRequested();
        using var p = new Process { StartInfo = Hidden(file, args, encoding, folder) };
        var output = new StringBuilder();
        var errors = new StringBuilder();
        p.OutputDataReceived += (_, e) => Add(output, e.Data, onOut);
        p.ErrorDataReceived += (_, e) => Add(errors, e.Data, onErr);
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct); } // also waits for the rest of the output
        catch (OperationCanceledException)
        {
            if (killOnCancel) Kill(p);
            throw;
        }
        return new ProcessResult(p.ExitCode, output.ToString(), errors.ToString());
    }

    /// <summary>Short tools without a cancel button; never throws, -1 = not started or not finished in time</summary>
    public static ProcessResult Run(string file, string args, TimeSpan timeout)
    {
        try
        {
            using var limit = new CancellationTokenSource(timeout);
            return Task.Run(() => RunAsync(file, args, limit.Token)).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) { return new ProcessResult(-1, "", "Timed out."); }
        catch (Exception ex) { return new ProcessResult(-1, "", ex.Message); }
    }

    /// <summary>Start settings of a tool without a window whose output is read</summary>
    public static ProcessStartInfo Hidden(string file, string args, Encoding? encoding = null, string? folder = null) => new(SystemExe.Find(file), args)
    {
        UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder ?? "",
        RedirectStandardOutput = true, RedirectStandardError = true,
        StandardOutputEncoding = encoding, StandardErrorEncoding = encoding,
    };

    /// <summary>Opens a window, document or address the way Explorer does; throws when Windows cannot</summary>
    public static void Open(string target, string args = "") =>
        Process.Start(new ProcessStartInfo(SystemExe.Find(target), args) { UseShellExecute = true })?.Dispose();

    /// <summary>With everything the program started; it may have ended on its own meanwhile</summary>
    public static void Kill(Process p)
    {
        try { p.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or AggregateException) { }
    }

    private static void Add(StringBuilder text, string? line, Action<string>? onLine)
    {
        if (line is null) return;
        lock (text) text.AppendLine(line);
        onLine?.Invoke(line);
    }
}
