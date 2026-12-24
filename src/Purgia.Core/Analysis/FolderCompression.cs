using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.Analysis;

/// <summary>Size of a folder now and after transparent compression</summary>
public sealed record CompressionEstimate(int Files, long Size, long OnDisk, long EstimatedOnDisk)
{
    public long Savings => Math.Max(0, OnDisk - EstimatedOnDisk);
    public bool AlreadyCompressed => OnDisk < Size * 0.9;
}

/// <summary>Windows transparent compression (compact /exe): files stay where they are and open normally, but take less space - ideal for games and programs</summary>
public static class FolderCompression
{
    public static readonly string[] Algorithms = { "XPRESS4K", "XPRESS8K", "XPRESS16K", "LZX" };

    /// <summary>Already compressed formats - compressing them again gains nothing</summary>
    private static readonly HashSet<string> Incompressible = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".avif", ".mp4", ".mkv", ".mov", ".avi", ".webm", ".mp3", ".aac", ".ogg", ".opus",
        ".flac", ".m4a", ".zip", ".7z", ".rar", ".gz", ".xz", ".bz2", ".zst", ".cab", ".msi", ".pak", ".vpk", ".bik", ".bk2", ".usm",
        ".docx", ".xlsx", ".pptx", ".pdf", ".epub", ".jar", ".apk", ".appx", ".msix", ".iso", ".wim", ".esd", ".dds",
    };

    /// <summary>Protected folders: Windows has its own Compact OS for them</summary>
    public static string? Refusal(string folder)
    {
        var full = Path.GetFullPath(folder).TrimEnd('\\', '/');
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (windows.Length > 0 && full.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) return "Use Compact OS for the Windows folder.";
        if (full.Length <= 3) return "Choose a folder, not a whole drive.";
        return null;
    }

    public static CompressionEstimate Estimate(string folder, CancellationToken ct, Action<string>? onFile = null)
    {
        int files = 0;
        long size = 0, onDisk = 0;
        double estimated = 0;
        var sample = new byte[64 * 1024];
        foreach (var f in SafeWalker.EnumerateFiles(folder, "*", true, ct))
        {
            ct.ThrowIfCancellationRequested();
            files++;
            size += f.Length;
            long disk = SizeOnDisk(f.Path, f.Length);
            onDisk += disk;
            if (f.Length < 4096 || Incompressible.Contains(Path.GetExtension(f.Name)))
            {
                estimated += disk;
                continue;
            }
            if ((files & 63) == 0) onFile?.Invoke(f.Path);
            estimated += f.Length * Ratio(f.Path, f.Length, sample);
        }
        return new CompressionEstimate(files, size, onDisk, (long)Math.Min(onDisk, estimated));
    }

    /// <summary>Compressed / original of a few samples (start, middle, end); 1 when unreadable</summary>
    private static double Ratio(string path, long length, byte[] buf)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.RandomAccess);
            long total = 0, packed = 0;
            foreach (long at in new[] { 0, length / 2, Math.Max(0, length - buf.Length) })
            {
                fs.Position = at;
                int n = fs.ReadAtLeast(buf, buf.Length, false);
                if (n == 0) continue;
                using var ms = new MemoryStream();
                // Deflate fastest is close to XPRESS / LZX on typical program and game data
                using (var z = new DeflateStream(ms, CompressionLevel.Fastest, true)) z.Write(buf, 0, n);
                total += n;
                packed += Math.Min(n, ms.Length);
            }
            return total == 0 ? 1 : Math.Clamp((double)packed / total, 0.05, 1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 1; }
    }

    /// <summary>Allocated size (smaller for compressed files)</summary>
    public static long SizeOnDisk(string path, long length)
    {
        if (!OperatingSystem.IsWindows()) return length;
        uint low = GetCompressedFileSize(path, out uint high);
        if (low == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0) return length;
        return ((long)high << 32) | low;
    }

    /// <summary>Compresses every file of the folder (recursively) with the algorithm</summary>
    public static Task<int> CompressAsync(string folder, string algorithm, Action<string>? onLine, CancellationToken ct) =>
        RunCompact(folder, $"/c /s /a /i /exe:{algorithm} *", onLine, ct);

    /// <summary>Removes both kinds of compression (compact /exe and classic NTFS)</summary>
    public static async Task<int> UncompressAsync(string folder, Action<string>? onLine, CancellationToken ct)
    {
        int a = await RunCompact(folder, "/u /s /a /i /exe *", onLine, ct);
        int b = await RunCompact(folder, "/u /s /a /i *", onLine, ct);
        return a != 0 ? a : b;
    }

    /// <summary>Compact OS state of Windows: true = system files compressed (checked on system files - compact's own message is localized)</summary>
    public static bool? CompactOsState()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
        long size = 0, disk = 0;
        foreach (var name in new[] { "ntoskrnl.exe", "shell32.dll", "mshtml.dll", "imageres.dll", "WindowsCodecs.dll" })
        {
            var path = Path.Combine(sys, name);
            try
            {
                var len = new FileInfo(path).Length;
                size += len;
                disk += SizeOnDisk(path, len);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return size == 0 ? null : disk < size * 0.85;
    }

    public static Task<int> SetCompactOsAsync(bool on, Action<string>? onLine, CancellationToken ct) =>
        RunCompact(Environment.GetFolderPath(Environment.SpecialFolder.Windows), on ? "/compactos:always" : "/compactos:never", onLine, ct);

    private static async Task<int> RunCompact(string folder, string args, Action<string>? onLine, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(SystemExe.Find("compact.exe"), args)
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.GetEncoding(OemCodePage()), StandardErrorEncoding = Encoding.GetEncoding(OemCodePage()),
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("compact.exe could not be started.");
        LiveLog.Info($"compact.exe {args} ({folder})");
        int shown = 0;
        void Line(string? l)
        {
            if (string.IsNullOrWhiteSpace(l)) return;
            // one line per file - show only a part so the log stays readable
            if (++shown <= 40 || l.Contains("ratio", StringComparison.OrdinalIgnoreCase) || l.Contains("total", StringComparison.OrdinalIgnoreCase)) onLine?.Invoke(l.Trim());
        }
        p.OutputDataReceived += (_, e) => Line(e.Data);
        p.ErrorDataReceived += (_, e) => Line(e.Data);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            try { p.Kill(); } catch { }
            throw;
        }
        Log.Write($"COMPACT {args} in {folder}: exit {p.ExitCode}");
        return p.ExitCode;
    }

    private static int OemCodePage()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
        }
        catch { return 437; }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetCompressedFileSizeW")]
    private static extern uint GetCompressedFileSize(string path, out uint high);
}
