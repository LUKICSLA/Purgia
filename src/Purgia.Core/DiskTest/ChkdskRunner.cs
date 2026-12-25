using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Purgia.Core.Util;

namespace Purgia.Core.DiskTest;

public sealed record ChkdskResult(int ExitCode, bool Scheduled, string Summary, IReadOnlyList<string> Output);

/// <summary>Runs Windows chkdsk on a volume: read-only check, or /r (repair + find bad sectors and move data away from them)</summary>
public static partial class ChkdskRunner
{
    public static bool Supports(string? fileSystem) => fileSystem is "NTFS" or "FAT" or "FAT32" or "exFAT";

    private static readonly HashSet<string> Repairing = new();

    /// <summary>A repair goes on, also after the user stopped waiting for it</summary>
    public static bool IsRepairing(string drive)
    {
        lock (Repairing) return Repairing.Contains(drive[..2].ToUpperInvariant());
    }

    /// <summary>What Windows runs before it starts. It tells in any language whether chkdsk only planned the check</summary>
    private static string[] AtNextStart()
    {
        if (!OperatingSystem.IsWindows()) return [];
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager");
            return k?.GetValue("BootExecute") as string[] ?? [];
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return []; }
    }

    /// <summary>chkdsk also asks other questions, such as whether to save lost chains of a FAT drive as files</summary>
    internal static bool IsPlanned(string drive, string[] before, string[] after) =>
        !before.SequenceEqual(after) || after.Any(l => l.TrimEnd().EndsWith($@"\??\{drive}", StringComparison.OrdinalIgnoreCase));

    public static bool IsSystemDrive(string drive) =>
        string.Equals(Path.GetPathRoot(Environment.SystemDirectory)?[..2], drive[..2], StringComparison.OrdinalIgnoreCase);

    /// <param name="drive">"D:"</param>
    /// <param name="repair">false = read-only check, true = /r (and /x on other than the system drive)</param>
    /// <param name="onLine">every output line; progress lines contain '%'</param>
    /// <param name="ct">Stops a check. A repair goes on without the caller, because half of a repair is worse than waiting (<see cref="IsRepairing"/>)</param>
    public static async Task<ChkdskResult> RunAsync(string drive, bool repair, Action<string>? onLine, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        drive = drive[..2].ToUpperInvariant();
        if (!repair) return await RunCoreAsync(drive, false, onLine, ct);
        lock (Repairing)
            if (!Repairing.Add(drive)) throw new InvalidOperationException($"chkdsk is still repairing {drive}.");
        return await RepairAsync(drive, onLine).WaitAsync(ct);
    }

    private static async Task<ChkdskResult> RepairAsync(string drive, Action<string>? onLine)
    {
        try { return await RunCoreAsync(drive, true, onLine, CancellationToken.None); }
        finally { lock (Repairing) Repairing.Remove(drive); }
    }

    private static async Task<ChkdskResult> RunCoreAsync(string drive, bool repair, Action<string>? onLine, CancellationToken ct)
    {
        bool system = IsSystemDrive(drive);
        // /x dismounts the volume first – open files on it become invalid (the user confirmed that); the system drive is checked at restart instead
        string args = repair ? (system ? $"{drive} /r" : $"{drive} /r /x") : drive;

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding oem;
        try { oem = Encoding.GetEncoding((int)DiskTestNative.GetOEMCP()); }
        catch { oem = Encoding.Default; }

        var psi = ProcessRunner.Hidden("chkdsk.exe", args, oem);
        psi.RedirectStandardInput = true;
        LiveLog.Section($"chkdsk {args}");
        var planned = AtNextStart();
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("chkdsk could not be started.");
        _ = p.StandardError.ReadToEndAsync(ct);

        var lines = new List<string>();
        bool asked = false;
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
                    // repair: "dismount?", "check at the next restart?" and "save lost chains as files?" → yes; read-only check: never agree to anything
                    var answer = repair ? m.Groups[1].Value : m.Groups[2].Value;
                    asked = true;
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
            try { p.Kill(true); } catch { } // only a read-only check can be cancelled
            throw;
        }

        int code = p.ExitCode;
        bool scheduled = repair && asked && (system || IsPlanned(drive, planned, AtNextStart()));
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
        if (!scheduled && code is >= 0 and <= 3) ActivityStore.Count(ActivityCounter.DiskTests);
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
