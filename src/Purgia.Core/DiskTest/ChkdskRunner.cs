using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Purgia.Core.Util;

namespace Purgia.Core.DiskTest;

public sealed record ChkdskResult(int ExitCode, bool Scheduled, string Summary, IReadOnlyList<string> Output);

/// <summary>Runs Windows chkdsk on a volume: read-only check, or /r (repair + find bad sectors and move data away from them)</summary>
public static partial class ChkdskRunner
{
    public static bool Supports(string? fileSystem) => fileSystem is "NTFS" or "FAT" or "FAT32" or "exFAT";

    public static bool IsSystemDrive(string drive) =>
        string.Equals(Path.GetPathRoot(Environment.SystemDirectory)?[..2], drive[..2], StringComparison.OrdinalIgnoreCase);

    /// <param name="drive">"D:"</param>
    /// <param name="repair">false = read-only check, true = /r (and /x on other than the system drive)</param>
    /// <param name="onLine">every output line; progress lines contain '%'</param>
    public static async Task<ChkdskResult> RunAsync(string drive, bool repair, Action<string>? onLine, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        drive = drive[..2].ToUpperInvariant();
        bool system = IsSystemDrive(drive);
        // /x dismounts the volume first – open files on it become invalid (the user confirmed that); the system drive is checked at restart instead
        string args = repair ? (system ? $"{drive} /r" : $"{drive} /r /x") : drive;

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding oem;
        try { oem = Encoding.GetEncoding((int)DiskTestNative.GetOEMCP()); }
        catch { oem = Encoding.Default; }

        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "chkdsk.exe"), args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = oem, StandardErrorEncoding = oem,
        };
        LiveLog.Section($"chkdsk {args}");
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("chkdsk could not be started.");
        _ = p.StandardError.ReadToEndAsync(ct);

        var lines = new List<string>();
        bool scheduled = false;
        var current = new StringBuilder();
        var buf = new char[256];
        try
        {
            while (true)
            {
                int n = await p.StandardOutput.ReadAsync(buf.AsMemory(), ct);
                if (n <= 0) break;
                for (int i = 0; i < n; i++)
                {
                    char c = buf[i];
                    if (c is '\r' or '\n' or '\b')
                    {
                        Flush();
                        continue;
                    }
                    current.Append(c);
                }
                // a question waits without a line end: "(Y/N)", "(A/N)", "(J/N)"… – answer yes in the system language
                if (current.Length > 0 && YesNoPrompt().Match(current.ToString()) is { Success: true } m)
                {
                    var prompt = current.ToString().Trim();
                    Flush();
                    // repair: the only questions are "dismount?" / "check at the next restart?" → yes; read-only check: never agree to anything
                    var answer = repair ? m.Groups[1].Value : m.Groups[2].Value;
                    if (repair) scheduled = true;
                    await p.StandardInput.WriteLineAsync(answer);
                    await p.StandardInput.FlushAsync(ct);
                    LiveLog.Info($"chkdsk asked “{prompt}” – answered {answer}");
                }
            }
            Flush();
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // never kill chkdsk while it repairs - a half-finished repair is worse than waiting
            if (!repair) { try { p.Kill(true); } catch { } }
            throw;
        }

        int code = p.ExitCode;
        string summary = scheduled
            ? $"{drive} is in use – chkdsk /r will run the next time Windows starts (it can take hours on a large hard drive)."
            : code switch
            {
                0 => $"{drive}: no errors found.",
                1 => $"{drive}: errors were found and fixed.",
                2 => repair ? $"{drive}: clean-up was done." : $"{drive}: chkdsk suggests a clean-up – run the repair.",
                3 => repair ? $"{drive}: the check could not finish or some errors could not be fixed." : $"{drive}: errors found – run the repair (chkdsk /r).",
                _ => $"{drive}: chkdsk ended with code {code}.",
            };
        LiveLog.Add(code == 0 || scheduled ? LiveKind.Done : LiveKind.Warning, summary);
        return new ChkdskResult(code, scheduled, summary, lines);

        void Flush()
        {
            var line = current.ToString().Trim();
            current.Clear();
            if (line.Length == 0) return;
            if (!line.Contains('%'))
            {
                lines.Add(line);
                LiveLog.Scan(line);
            }
            onLine?.Invoke(line);
        }
    }

    [GeneratedRegex(@"\((\p{L})/(\p{L})\)\s*\??\s*$")]
    private static partial Regex YesNoPrompt();
}
