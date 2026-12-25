using System.Text;
using Microsoft.Win32.SafeHandles;
using Purgia.Core.Util;

namespace Purgia.Core.Recovery;

/// <summary>Read-only volume for recovery (NTFS, FAT, exFAT or RAW); LCN counts from <see cref="DataOffset"/></summary>
public abstract partial class RecoveryVolume : IDisposable
{
    protected SafeFileHandle Handle;
    private readonly bool _ownsHandle;
    /// <summary>Device path for reopening after a media-changed / not-ready error; null for images</summary>
    private string? _devicePath;
    /// <summary>First sector at open time, to check that a reopened handle sees the same medium</summary>
    private byte[]? _bootSignature;
    /// <summary>Handles replaced by <see cref="TryReopen"/>, disposed with the volume</summary>
    private readonly List<SafeFileHandle> _retiredHandles = new();
    private readonly object _handleLock = new();

    protected RecoveryVolume(SafeFileHandle handle, string source, bool ownsHandle, bool isImageFile)
    {
        Handle = handle;
        _ownsHandle = ownsHandle;
        Source = source;
        IsImageFile = isImageFile;
    }

    public string Source { get; }
    /// <summary>Source is an image file</summary>
    public bool IsImageFile { get; }
    /// <summary>"NTFS", "FAT32", "exFAT", "RAW"...</summary>
    public abstract string FileSystem { get; }
    /// <summary>False = deep scan only (RAW)</summary>
    public virtual bool SupportsQuickScan => true;
    public int BytesPerSector { get; protected set; } = 512;
    public int ClusterSize { get; protected set; }
    /// <summary>Number of clusters in the data area</summary>
    public long TotalClusters { get; protected set; }
    /// <summary>Size of the whole volume in sectors</summary>
    public long TotalSectors { get; protected set; }
    /// <summary>Where the volume starts on the disk or image (a partition found by <see cref="PartitionFinder"/>)</summary>
    public long BaseOffset { get; private set; }

    /// <summary>Byte offset of cluster 0 of the data area</summary>
    public long DataOffset { get; protected set; }

    /// <summary>Bytes copied by <see cref="CreateImage"/></summary>
    public virtual long ImageLength => TotalSectors * BytesPerSector;

    /// <summary>1 bit per cluster, 1 = used; empty = unknown</summary>
    protected byte[]? Bitmap;

    protected abstract void LoadBitmap();

    /// <summary>Quick scan of file system metadata</summary>
    public abstract List<DeletedFile> Scan(RecoveryProgress progress, CancellationToken ct, int maxResults = 250_000);

    // ------------------------------------------------------------------ opening

    /// <summary>Source of a partition inside a disk or image: "path@offset"</summary>
    public static string PartitionSource(string diskOrImage, long offset) => $"{diskOrImage}@{offset}";

    /// <summary>Splits "path@offset"; offset 0 when there is none</summary>
    public static (string Path, long Offset) ParseSource(string source)
    {
        int at = source.LastIndexOf('@');
        if (at > 0 && long.TryParse(source.AsSpan(at + 1), out long off) && off >= 0) return (source[..at], off);
        return (source, 0);
    }

    /// <summary>Opens a drive (admin), a physical disk partition ("\\.\PhysicalDrive1@offset") or an image</summary>
    public static RecoveryVolume Open(string driveOrImage)
    {
        var (path, baseOffset) = ParseSource(driveOrImage);
        bool isDrive = path.Length is 2 or 3 && path[1] == ':';
        if (isDrive) path = @"\\.\" + path[..2];
        bool isImage = !isDrive && !path.StartsWith(@"\\.\");

        SafeFileHandle h;
        try
        {
            h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (UnauthorizedAccessException)
        {
            throw new UnauthorizedAccessException("Purgia must run as administrator to read the disk directly.");
        }

        try
        {
            var boot = new byte[512];
            int n = 0;
            while (n < 512)
            {
                int r = RandomAccess.Read(h, boot.AsSpan(n), baseOffset + n);
                if (r <= 0) break;
                n += r;
            }
            if (n < 512) throw new InvalidDataException("The volume is empty or cannot be read.");

            RecoveryVolume v;
            var oem = Encoding.ASCII.GetString(boot, 3, 8);
            if (oem == "NTFS    ") v = new NtfsVolume(h, driveOrImage, true, isImage);
            else if (oem == "EXFAT   ") v = new FatVolume(h, driveOrImage, true, isImage, boot);
            else if (FatVolume.LooksLikeFat(boot)) v = new FatVolume(h, driveOrImage, true, isImage, boot);
            else v = new RawVolume(h, driveOrImage, true, isImage);
            v.BaseOffset = baseOffset;
            if (!isImage) { v._devicePath = path; v._bootSignature = boot; }
            try { v.Init(); }
            catch (Exception ex) when (v is not RawVolume && ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or ArithmeticException)
            {
                // known boot sector but damaged structures -> RAW
                LiveLog.Warn($"{v.FileSystem} structures are damaged ({ex.Message}) – only the deep scan is possible.");
                v = new RawVolume(h, driveOrImage, true, isImage) { BaseOffset = baseOffset };
                if (!isImage) { v._devicePath = path; v._bootSignature = boot; }
                v.Init();
            }
            return v;
        }
        catch
        {
            h.Dispose();
            throw;
        }
    }

    protected abstract void Init();

    // ------------------------------------------------------------------ low-level reading

    /// <summary>Sector-aligned read at an absolute offset</summary>
    protected internal byte[] ReadRaw(long offset, int length)
    {
        // damaged structures can point anywhere; there is nothing to read then
        if (offset < 0 || offset > long.MaxValue - BaseOffset - length - (1 << 20)) return new byte[length];
        int sector = Math.Max(512, BytesPerSector);
        long alignedStart = offset / sector * sector;
        int prefix = (int)(offset - alignedStart);
        int alignedLen = (prefix + length + sector - 1) / sector * sector;
        var buf = new byte[alignedLen];
        int read = 0;
        while (read < alignedLen)
        {
            int n = ReadWithRetry(buf.AsSpan(read), BaseOffset + alignedStart + read);
            if (n <= 0) break;
            read += n;
        }
        if (prefix == 0 && alignedLen == length) return buf;
        var result = new byte[length];
        Array.Copy(buf, prefix, result, 0, Math.Min(length, Math.Max(0, read - prefix)));
        return result;
    }

    private PatientReader? _around;

    /// <summary>Like <see cref="ReadRaw"/>, but places the disk cannot read are zeros: a bad sector in a folder must not end the whole scan</summary>
    protected byte[] ReadAround(long offset, int length) => (_around ??= new PatientReader(ReadRaw)).Read(offset, length, CancellationToken.None);

    /// <summary>What <see cref="ReadAround"/> could not read so far</summary>
    protected long UnreadableBytes => _around?.Unreadable ?? 0;

    protected void WarnUnreadable()
    {
        if (UnreadableBytes > 0)
            LiveLog.Warn($"The disk could not read {ByteSize.Format(UnreadableBytes)} of the file system, so some deleted files may be missing in the list. The disk may be failing, make a drive image first.");
    }

    private const int ReadRetries = 3;

    /// <summary>One read; transient device errors (media changed after a USB reset, not ready...) are retried, the handle reopened if needed</summary>
    /// <param name="imaging">A bad sector is not waited for here: ImageRescue tries it again itself, and there can be thousands</param>
    private int ReadWithRetry(Span<byte> buffer, long position, bool imaging = false)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return RandomAccess.Read(Handle, buffer, position);
            }
            catch (IOException ex) when (attempt < ReadRetries && IsTransientDeviceError(ex) && !(imaging && Win32Error(ex) == ErrorIoDevice))
            {
                LiveLog.Warn($"Read at {position:N0} failed ({ex.Message.Trim()}) – retry {attempt + 1}/{ReadRetries}");
                Thread.Sleep(300 * (attempt + 1));
                // media changed / not ready usually means the device was reset: the old handle may be dead
                if (attempt >= 1 || Win32Error(ex) == ErrorMediaChanged) TryReopen();
            }
        }
    }

    private const int ErrorNotReady = 21, ErrorMediaChanged = 1110, ErrorIoDevice = 1117, ErrorDeviceNotConnected = 1167, ErrorNoMediaInDrive = 1112, ErrorDeviceGone = 55, ErrorNoSuchDevice = 433;

    protected static int Win32Error(Exception ex) => (ex.HResult & 0xFFFF0000) == 0x80070000 ? ex.HResult & 0xFFFF : 0;

    /// <summary>Errors after which the same read often succeeds (device reset, verify pending)</summary>
    protected static bool IsTransientDeviceError(Exception ex) =>
        Win32Error(ex) is ErrorMediaChanged or ErrorNotReady or ErrorIoDevice or ErrorDeviceNotConnected or ErrorNoMediaInDrive;

    /// <summary>Opens the device again and swaps the handle if it still holds the same volume</summary>
    private void TryReopen()
    {
        if (_devicePath is null) return;
        lock (_handleLock)
        {
            SafeFileHandle h;
            try { h = File.OpenHandle(_devicePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LiveLog.Warn($"Cannot reopen {_devicePath}: {ex.Message.Trim()}");
                return;
            }
            if (_bootSignature is not null)
            {
                var boot = new byte[512];
                int n;
                try { n = RandomAccess.Read(h, boot, BaseOffset); }
                catch (IOException) { h.Dispose(); return; }
                if (n < 512 || !boot.AsSpan().SequenceEqual(_bootSignature))
                {
                    h.Dispose();
                    throw new MediumChangedException($"A different medium is now in {_devicePath} – the scan cannot continue.");
                }
            }
            _retiredHandles.Add(Handle);
            Handle = h;
            LiveLog.Info($"Reopened {_devicePath} after a device reset");
        }
    }

    protected long ClusterOffset(long lcn) => DataOffset + lcn * ClusterSize;

    protected byte[] ReadClusters(long lcn, int count) => ReadRaw(ClusterOffset(lcn), count * ClusterSize);

    protected bool IsClusterUsed(long lcn)
    {
        var b = Bitmap!;
        long idx = lcn >> 3;
        return idx < b.Length && (b[idx] & (1 << (int)(lcn & 7))) != 0;
    }

    protected bool AllFree(IEnumerable<(long Lcn, long Length)> runs)
    {
        foreach (var (lcn, len) in runs)
        {
            if (lcn < 0) continue;
            for (long c = 0; c < len; c++)
                if (lcn + c >= TotalClusters || IsClusterUsed(lcn + c)) return false;
        }
        return true;
    }

    /// <summary>Recovery chance from the bitmap</summary>
    protected void Evaluate(DeletedFile f)
    {
        if (f.IsResident || f.Chance == RecoveryChance.Unsupported) { f.OverwrittenShare = 0; return; }
        long total = 0, used = 0;
        foreach (var (lcn, len) in f.Runs)
        {
            if (lcn < 0) continue;
            long inside = Math.Clamp(TotalClusters - lcn, 0, len); // what lies behind the end of the volume is lost
            total += len;
            used += len - inside;
            for (long c = 0; c < inside; c++)
                if (IsClusterUsed(lcn + c)) used++;
        }
        if (total == 0 && f.Size > 0) { f.OverwrittenShare = 1; f.Chance = RecoveryChance.Overwritten; return; }
        f.OverwrittenShare = total == 0 ? 0 : (double)used / total;
        f.Chance = used == 0 ? RecoveryChance.Excellent : used == total ? RecoveryChance.Overwritten : RecoveryChance.Partial;
    }
}

/// <summary>The device now holds a different medium than when it was opened; retrying is pointless</summary>
public sealed class MediumChangedException(string message) : IOException(message);
