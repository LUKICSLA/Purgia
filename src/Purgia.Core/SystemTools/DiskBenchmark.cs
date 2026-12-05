using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

public sealed record BenchmarkResult(double SeqWriteMBps, double SeqReadMBps, double RandomReadIops, double RandomReadMBps, long TestBytes, bool Uncached)
{
    /// <summary>A rough classification from the measured speeds</summary>
    public string Verdict => SeqReadMBps switch
    {
        >= 2500 => "NVMe SSD speed (PCIe 4.0 or faster)",
        >= 1200 => "NVMe SSD speed",
        >= 350 => "SATA SSD speed",
        >= 80 when RandomReadIops >= 2000 => "SSD / fast flash drive",
        >= 80 => "Hard disk (HDD) speed",
        >= 20 => "Slow drive – a USB 2.0 stick, an SD card or a disk with problems",
        _ => "Very slow – check the cable, port or the disk's health",
    };
}

public sealed class BenchmarkProgress
{
    public volatile string Phase = "";
    public double Fraction;
}

/// <summary>Uncached sequential and 4 KB random speed test</summary>
public static class DiskBenchmark
{
    private const FileOptions NoBuffering = (FileOptions)0x20000000;
    private const int Block = 1 << 20;
    private const int Small = 4096;

    public static unsafe BenchmarkResult Run(string folder, long testBytes, BenchmarkProgress progress, CancellationToken ct)
    {
        testBytes = Math.Max(16L << 20, testBytes / Block * Block);
        var path = Path.Combine(folder, $"~purgia-speedtest-{Guid.NewGuid():N}.tmp");
        LiveLog.Section($"Disk speed test: {folder} ({ByteSize.Format(testBytes)})");
        void* mem = NativeMemory.AlignedAlloc(Block, 4096);
        try
        {
            var buf = new Span<byte>(mem, Block);
            new Random(42).NextBytes(buf); // incompressible data (some SSDs compress zeros)
            bool uncached = true;

            // ---- sequential write
            progress.Phase = "Sequential write";
            SafeFileHandle h;
            try { h = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, NoBuffering | FileOptions.WriteThrough, testBytes); }
            catch (Exception ex) when (ex is IOException or ArgumentException)
            {
                try { File.Delete(path); } catch { }
                uncached = false; // the file system does not support unbuffered I/O - measure buffered
                h = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, FileOptions.WriteThrough, testBytes);
            }
            double write;
            using (h)
            {
                var sw = Stopwatch.StartNew();
                for (long pos = 0; pos < testBytes; pos += Block)
                {
                    ct.ThrowIfCancellationRequested();
                    RandomAccess.Write(h, buf, pos);
                    progress.Fraction = 0.4 * pos / testBytes;
                }
                RandomAccess.FlushToDisk(h);
                write = testBytes / 1048576.0 / sw.Elapsed.TotalSeconds;
            }
            LiveLog.Info($"Sequential write: {write:N0} MB/s");

            // ---- sequential read
            progress.Phase = "Sequential read";
            double read;
            using (var r = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, uncached ? NoBuffering : FileOptions.None))
            {
                var sw = Stopwatch.StartNew();
                for (long pos = 0; pos < testBytes; pos += Block)
                {
                    ct.ThrowIfCancellationRequested();
                    RandomAccess.Read(r, buf, pos);
                    progress.Fraction = 0.4 + 0.3 * pos / testBytes;
                }
                read = testBytes / 1048576.0 / sw.Elapsed.TotalSeconds;
            }
            LiveLog.Info($"Sequential read: {read:N0} MB/s");

            // ---- random 4 KB reads (queue depth 1), about 3 seconds
            progress.Phase = "Random 4 KB read";
            double iops;
            using (var r = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, uncached ? NoBuffering | FileOptions.RandomAccess : FileOptions.RandomAccess))
            {
                var small = buf[..Small];
                var rnd = new Random(7);
                long slots = testBytes / Small;
                int ops = 0;
                var sw = Stopwatch.StartNew();
                while (sw.Elapsed.TotalSeconds < 3 && ops < 200_000)
                {
                    ct.ThrowIfCancellationRequested();
                    RandomAccess.Read(r, small, rnd.NextInt64(slots) * Small);
                    ops++;
                    if ((ops & 255) == 0) progress.Fraction = 0.7 + 0.3 * Math.Min(1, sw.Elapsed.TotalSeconds / 3);
                }
                iops = ops / sw.Elapsed.TotalSeconds;
            }
            LiveLog.Info($"Random 4 KB read: {iops:N0} IOPS ({iops * Small / 1048576.0:N1} MB/s)");
            progress.Fraction = 1;
            var result = new BenchmarkResult(write, read, iops, iops * Small / 1048576.0, testBytes, uncached);
            LiveLog.Done($"Speed test done · {result.Verdict}");
            return result;
        }
        finally
        {
            NativeMemory.AlignedFree(mem);
            try { File.Delete(path); } catch { }
        }
    }
}
