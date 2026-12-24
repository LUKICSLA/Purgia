using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Purgia.Core.Util;

namespace Purgia.Core.DiskTest;

public enum ScanMode
{
    /// <summary>Reads every sector into memory (uncached) – the most thorough</summary>
    Read,
    /// <summary>IOCTL_DISK_VERIFY: the drive checks the sectors itself without sending the data (faster, not supported by every drive)</summary>
    Verify,
}

/// <summary>Response time class of one block, like in Victoria / HD Tune</summary>
public enum BlockClass : byte
{
    NotScanned = 0,
    Under5ms = 1,
    Under20ms = 2,
    Under50ms = 3,
    Under150ms = 4,
    Under500ms = 5,
    Over500ms = 6,
    Error = 7,
}

public sealed class SurfaceScanOptions
{
    public ScanMode Mode { get; init; } = ScanMode.Read;
    /// <summary>Start of the scanned range on the disk (bytes)</summary>
    public long Offset { get; init; }
    /// <summary>Length of the range (bytes); 0 = to the end of the disk</summary>
    public long Length { get; init; }
    public int BlockSize { get; init; } = 1 << 20;
    /// <summary>Re-read unreadable blocks sector by sector to find the exact bad sectors</summary>
    public bool Pinpoint { get; init; } = true;
    /// <summary>Stop after this many unreadable blocks in a row – a dying disk should be backed up, not stressed</summary>
    public int MaxConsecutiveErrorBlocks { get; init; } = 64;
}

/// <summary>Unreadable run of sectors; offsets are disk bytes</summary>
public readonly record struct BadSector(long Offset, long Length, int ErrorCode)
{
    public string ErrorText => SurfaceScanner.ErrorName(ErrorCode);
}

/// <summary>A block that answered slowly (a sector the drive had to retry – often the first sign of wear)</summary>
public readonly record struct SlowBlock(long Offset, int Length, double Milliseconds);

/// <summary>Live state shared with the UI (read without locks; values are only approximate while running)</summary>
public sealed class SurfaceScanProgress
{
    /// <summary>One <see cref="BlockClass"/> per block of the range</summary>
    public byte[] Blocks { get; internal set; } = Array.Empty<byte>();
    public long RangeOffset { get; internal set; }
    public long RangeLength { get; internal set; }
    public int BlockSize { get; internal set; }
    public readonly long[] ClassCounts = new long[8];

    private long _bytesDone;
    private long _badSectors;
    public long BytesDone => Interlocked.Read(ref _bytesDone);
    public long BadSectorBytes => Interlocked.Read(ref _badSectors);
    internal void AddDone(long bytes) => Interlocked.Add(ref _bytesDone, bytes);
    internal void AddBad(long bytes) => Interlocked.Add(ref _badSectors, bytes);

    public volatile string Phase = "";
    /// <summary>Current read speed in MB/s</summary>
    public double CurrentMBps;
    public readonly Stopwatch Clock = new();

    private readonly List<double> _speeds = new();
    internal void AddSpeed(double mbps) { lock (_speeds) _speeds.Add(mbps); }
    /// <summary>Speed along the range (MB/s), one value per 1/400 of the range</summary>
    public double[] SpeedHistory() { lock (_speeds) return _speeds.ToArray(); }

    public double Fraction => RangeLength <= 0 ? 0 : Math.Clamp((double)BytesDone / RangeLength, 0, 1);

    public TimeSpan? Remaining
    {
        get
        {
            double f = Fraction;
            if (f < 0.002 || Clock.Elapsed.TotalSeconds < 3) return null;
            return TimeSpan.FromSeconds(Clock.Elapsed.TotalSeconds * (1 - f) / f);
        }
    }
}

public sealed class SurfaceScanResult
{
    public List<BadSector> BadSectors { get; } = new();
    public List<SlowBlock> SlowBlocks { get; } = new();
    public long[] ClassCounts { get; init; } = new long[8];
    public long BytesScanned { get; init; }
    public TimeSpan Elapsed { get; init; }
    public ScanMode ModeUsed { get; init; }
    public bool Completed { get; init; }
    /// <summary>Why the scan stopped early (disk disconnected, too many errors)</summary>
    public string? AbortReason { get; init; }
    public double AverageMBps => Elapsed.TotalSeconds <= 0 ? 0 : BytesScanned / 1e6 / Elapsed.TotalSeconds;
    public long ErrorBlocks => ClassCounts[(int)BlockClass.Error];
    public long SlowCount => ClassCounts[(int)BlockClass.Under500ms] + ClassCounts[(int)BlockClass.Over500ms];
}

/// <summary>
/// Read-only surface test of a whole physical disk or a part of it. Works below the file systems, so it covers every
/// partition (NTFS, FAT, exFAT, ReFS, ext4, Btrfs, XFS, APFS, HFS+, encrypted…) and unallocated space alike. Nothing is written.
/// </summary>
public static unsafe class SurfaceScanner
{
    private const int SpeedSlots = 400;
    private const int MaxSlowBlocks = 2000;
    private const int MaxBadUnitsPerBlock = 32;

    public static BlockClass Classify(double ms) => ms switch
    {
        < 5 => BlockClass.Under5ms,
        < 20 => BlockClass.Under20ms,
        < 50 => BlockClass.Under50ms,
        < 150 => BlockClass.Under150ms,
        < 500 => BlockClass.Under500ms,
        _ => BlockClass.Over500ms,
    };

    /// <summary>Runs the scan; returns also when cancelled (with <see cref="SurfaceScanResult.Completed"/> = false)</summary>
    public static SurfaceScanResult Run(DiskInfo disk, SurfaceScanOptions options, SurfaceScanProgress progress, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The surface test needs Windows.");

        int sector = Math.Max(512, disk.LogicalSectorSize);
        int unit = Math.Max(sector, disk.PhysicalSectorSize); // smallest piece re-read when pinpointing
        int block = Math.Max(unit, options.BlockSize / unit * unit);
        long start = options.Offset / sector * sector;
        long end = options.Length > 0 ? options.Offset + options.Length : disk.Size;
        end = Math.Min(disk.Size, (end + sector - 1) / sector * sector);
        if (end <= start) throw new ArgumentException("The range to scan is empty.");

        long blocks = (end - start + block - 1) / block;
        if (blocks > int.MaxValue) throw new ArgumentException("The range is too large for this block size.");
        progress.RangeOffset = start;
        progress.RangeLength = end - start;
        progress.BlockSize = block;
        progress.Blocks = new byte[blocks];
        Array.Clear(progress.ClassCounts);

        using var h = DiskTestNative.Open(disk.Path, DiskTestNative.GENERIC_READ, DiskTestNative.FILE_FLAG_NO_BUFFERING);
        if (h.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            if (err == 5) throw new UnauthorizedAccessException("Purgia must run as administrator to read the disk directly.");
            throw DiskTestNative.LastError();
        }

        var mode = options.Mode;
        var bad = new List<BadSector>();
        var slow = new List<SlowBlock>();
        string? abort = null;
        int consecutiveErrors = 0;
        long scanned = 0;

        byte* buffer = (byte*)NativeMemory.AlignedAlloc((nuint)block, 4096);
        var previousState = SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED); // no sleep in the middle of a long scan
        progress.Clock.Restart();
        try
        {
            LiveLog.Section($"Surface test of disk {disk.Number} ({disk.Model}): {ByteSize.Format(start)} – {ByteSize.Format(end)}, " +
                            $"{(mode == ScanMode.Read ? "read" : "verify")}, block {ByteSize.Format(block)}");
            long slotBytes = Math.Max(block, (end - start) / SpeedSlots);
            long slotStart = start, slotTicks = Stopwatch.GetTimestamp();
            long windowBytes = 0, windowTicks = Stopwatch.GetTimestamp();

            for (long i = 0; i < blocks; i++)
            {
                if (ct.IsCancellationRequested) break;
                long pos = start + i * block;
                int len = (int)Math.Min(block, end - pos);
                progress.Phase = $"{ByteSize.Format(pos)} of {ByteSize.Format(end)}";

                var (ok, ms, err) = Probe(h, mode, buffer, pos, len);
                if (!ok && mode == ScanMode.Verify && i == 0 && err is 1 or 50 or 87)
                {
                    LiveLog.Warn("This drive does not support the verify command – switching to read mode.");
                    mode = ScanMode.Read;
                    (ok, ms, err) = Probe(h, mode, buffer, pos, len);
                }
                if (!ok && IsFatal(err))
                {
                    abort = err is 87 ? $"The disk rejected the read ({ErrorName(err)})." : $"The disk stopped responding or was disconnected ({ErrorName(err)}).";
                    LiveLog.Add(LiveKind.Error, abort);
                    break;
                }
                if (!ok) (ok, ms, err) = Probe(h, mode, buffer, pos, len); // one retry: a single timeout is not yet a bad sector

                BlockClass cls;
                if (ok)
                {
                    cls = Classify(ms);
                    consecutiveErrors = 0;
                    if (cls >= BlockClass.Under500ms)
                    {
                        slow.Add(new SlowBlock(pos, len, ms));
                        if (slow.Count > MaxSlowBlocks * 2) Trim(slow);
                        LiveLog.Warn($"Slow block at {ByteSize.Format(pos)} (LBA {pos / sector:N0}): {ms:N0} ms");
                    }
                }
                else
                {
                    cls = BlockClass.Error;
                    consecutiveErrors++;
                    long before = bad.Count;
                    if (options.Pinpoint)
                    {
                        var used = mode;
                        bad.AddRange(PinpointBlock((p, l) => { var r = Probe(h, used, buffer, p, l); return (r.Ok, r.Error); }, pos, len, unit, ct));
                        if (ct.IsCancellationRequested && bad.Count == before)
                        {
                            // stopped before a single bad sector was found: the block stays untested
                            LiveLog.Warn($"Unreadable at {ByteSize.Format(pos)} (LBA {pos / sector:N0}): {ErrorName(err)} · stopped before the bad sectors were found");
                            break;
                        }
                    }
                    else bad.Add(new BadSector(pos, len, err));
                    if (bad.Count == before) bad.Add(new BadSector(pos, len, err)); // the retry inside succeeded - keep the block reported
                    long badBytes = 0;
                    for (int k = (int)before; k < bad.Count; k++) badBytes += bad[k].Length;
                    progress.AddBad(badBytes);
                    LiveLog.Add(LiveKind.Error, $"Unreadable at {ByteSize.Format(pos)} (LBA {pos / sector:N0}): {ErrorName(err)} · {ByteSize.Format(badBytes)} bad");
                    if (consecutiveErrors >= options.MaxConsecutiveErrorBlocks)
                    {
                        abort = $"{consecutiveErrors} unreadable blocks in a row – the disk is probably failing. Back up your data first; reading a failing disk further can make it worse.";
                        progress.Blocks[i] = (byte)cls;
                        progress.ClassCounts[(int)cls]++;
                        progress.AddDone(len);
                        scanned += len;
                        LiveLog.Add(LiveKind.Error, abort);
                        break;
                    }
                }
                progress.Blocks[i] = (byte)cls;
                progress.ClassCounts[(int)cls]++;
                progress.AddDone(len);
                scanned += len;

                // speed: short window for the live value, slots along the range for the graph
                windowBytes += len;
                long now = Stopwatch.GetTimestamp();
                double windowSec = (now - windowTicks) / (double)Stopwatch.Frequency;
                if (windowSec >= 0.5)
                {
                    progress.CurrentMBps = windowBytes / 1e6 / windowSec;
                    windowBytes = 0;
                    windowTicks = now;
                }
                if (pos + len - slotStart >= slotBytes || pos + len >= end)
                {
                    double sec = (now - slotTicks) / (double)Stopwatch.Frequency;
                    progress.AddSpeed(sec > 0 ? (pos + len - slotStart) / 1e6 / sec : 0);
                    slotStart = pos + len;
                    slotTicks = now;
                }
            }
        }
        finally
        {
            progress.Clock.Stop();
            SetThreadExecutionState(previousState == 0 ? ES_CONTINUOUS : previousState);
            NativeMemory.AlignedFree(buffer);
        }

        Trim(slow);
        bool completed = abort is null && !ct.IsCancellationRequested;
        var result = new SurfaceScanResult
        {
            ClassCounts = (long[])progress.ClassCounts.Clone(),
            BytesScanned = scanned,
            Elapsed = progress.Clock.Elapsed,
            ModeUsed = mode,
            Completed = completed,
            AbortReason = abort,
        };
        result.BadSectors.AddRange(Merge(bad));
        result.SlowBlocks.AddRange(slow.OrderBy(s => s.Offset));

        var summary = $"{ByteSize.Format(scanned)} in {result.Elapsed:hh\\:mm\\:ss} · {result.AverageMBps:N0} MB/s · " +
                      $"bad: {ByteSize.Format(result.BadSectors.Sum(b => b.Length))} · slow blocks: {result.SlowCount:N0}";
        if (result.BadSectors.Count == 0 && completed) LiveLog.Done("Surface test finished – no bad sectors. " + summary);
        else if (completed) LiveLog.Warn("Surface test finished with problems. " + summary);
        else LiveLog.Info("Surface test stopped. " + summary);
        return result;
    }

    /// <summary>Reads or verifies one range and measures how long the drive took</summary>
    private static (bool Ok, double Ms, int Error) Probe(SafeFileHandle h, ScanMode mode, byte* buffer, long pos, int len)
    {
        long t0 = Stopwatch.GetTimestamp();
        int err = 0;
        if (mode == ScanMode.Verify)
        {
            var input = new byte[16]; // VERIFY_INFORMATION { LARGE_INTEGER StartingOffset; DWORD Length; }
            BitConverter.TryWriteBytes(input.AsSpan(0), pos);
            BitConverter.TryWriteBytes(input.AsSpan(8), len);
            if (!DiskTestNative.DeviceIoControl(h, DiskTestNative.IOCTL_DISK_VERIFY, input, input.Length, null, 0, out _, IntPtr.Zero))
                err = Marshal.GetLastWin32Error();
        }
        else
        {
            try
            {
                var span = new Span<byte>(buffer, len);
                int got = 0;
                while (got < len)
                {
                    int r = RandomAccess.Read(h, span[got..], pos + got);
                    if (r <= 0) { err = 38; break; } // ERROR_HANDLE_EOF
                    got += r;
                }
            }
            catch (IOException ex) { err = Win32Code(ex); }
            catch (UnauthorizedAccessException) { err = 5; }
        }
        double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        return (err == 0, ms, err);
    }

    /// <summary>Splits an unreadable block in halves until single sectors, so readable parts are not reported as bad</summary>
    /// <remarks>When cancelled, only what was really unreadable is returned</remarks>
    internal static List<BadSector> PinpointBlock(Func<long, int, (bool Ok, int Error)> probe, long pos, int len, int unit, CancellationToken ct)
    {
        int badUnits = 0;
        var stack = new Stack<(long Pos, int Len)>();
        stack.Push((pos, len));
        var found = new List<BadSector>();
        while (stack.Count > 0 && !ct.IsCancellationRequested)
        {
            var (p, l) = stack.Pop();
            if (badUnits >= MaxBadUnitsPerBlock)
            {
                // budget used up: report the untested rest as one run, without stressing the drive further
                found.Add(new BadSector(p, l, 0));
                continue;
            }
            var (ok, err) = probe(p, l);
            if (ok) continue;
            if (l <= unit)
            {
                found.Add(new BadSector(p, l, err));
                badUnits++;
                continue;
            }
            int half = l / 2 / unit * unit;
            if (half == 0) half = unit;
            // push the second half first so the first one is tested first (keeps reads moving forward)
            stack.Push((p + half, l - half));
            stack.Push((p, half));
        }
        return found.OrderBy(f => f.Offset).ToList();
    }

    /// <summary>Joins adjacent bad runs</summary>
    public static List<BadSector> Merge(IEnumerable<BadSector> runs)
    {
        var list = new List<BadSector>();
        foreach (var r in runs.OrderBy(r => r.Offset))
        {
            if (list.Count > 0 && list[^1].Offset + list[^1].Length >= r.Offset)
            {
                var last = list[^1];
                long endPos = Math.Max(last.Offset + last.Length, r.Offset + r.Length);
                list[^1] = new BadSector(last.Offset, endPos - last.Offset, last.ErrorCode != 0 ? last.ErrorCode : r.ErrorCode);
            }
            else list.Add(r);
        }
        return list;
    }

    private static void Trim(List<SlowBlock> slow)
    {
        if (slow.Count <= MaxSlowBlocks) return;
        var keep = slow.OrderByDescending(s => s.Milliseconds).Take(MaxSlowBlocks).ToList();
        slow.Clear();
        slow.AddRange(keep);
    }

    private static int Win32Code(Exception ex) => (ex.HResult & unchecked((int)0xFFFF0000)) == unchecked((int)0x80070000) ? ex.HResult & 0xFFFF : 1117;

    /// <summary>Errors after which reading on makes no sense</summary>
    private static bool IsFatal(int err) => err is 21 or 55 or 87 or 433 or 1167 or 6;

    public static string ErrorName(int code) => code switch
    {
        0 => "not tested further (too many bad sectors in the block)",
        5 => "access denied",
        6 => "handle no longer valid",
        21 => "device not ready",
        23 => "data error (CRC)",
        25 => "seek error",
        27 => "sector not found",
        30 => "read fault",
        38 => "end of disk",
        55 => "device no longer exists",
        87 => "invalid parameter",
        433 => "device does not exist",
        483 => "device hardware error",
        1117 => "I/O device error",
        1167 => "device not connected",
        _ => $"error {code}",
    };

    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
