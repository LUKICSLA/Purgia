using System.Buffers.Binary;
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

    // ------------------------------------------------------------------ reading file content

    /// <summary>Reads <paramref name="count"/> bytes at <paramref name="offset"/></summary>
    public byte[] ReadFileRange(DeletedFile file, long offset, int count)
    {
        if (offset >= file.Size || count <= 0) return Array.Empty<byte>();
        count = (int)Math.Min(count, file.Size - offset);
        if (file.IsResident)
        {
            var d = file.ResidentData!;
            if (offset >= d.Length) return Array.Empty<byte>();
            return d.AsSpan((int)offset, (int)Math.Min(count, d.Length - offset)).ToArray();
        }
        var result = new byte[count];
        int done = 0;
        long vcnByte = 0;
        foreach (var (lcn, len) in file.Runs)
        {
            long runBytes = len * ClusterSize;
            long runEnd = vcnByte + runBytes;
            long pos = offset + done;
            if (pos < runEnd)
            {
                long inRun = pos - vcnByte;
                int n = (int)Math.Min(count - done, runBytes - inRun);
                if (lcn >= 0) ReadRaw(ClusterOffset(lcn) + inRun, n).CopyTo(result, done);
                done += n;
                if (done >= count) break;
            }
            vcnByte = runEnd;
        }
        return done == count ? result : result.AsSpan(0, done).ToArray();
    }

    /// <summary>Start of a file (preview)</summary>
    /// <summary>Gives emptied Recycle Bin files ($Rxxxxxx) their original names and folders</summary>
    public int ApplyRecycleBinNames(List<DeletedFile> files) => RecycleBinNames.Apply(files, f => ReadContent(f, (int)f.Size));

    public byte[] ReadContent(DeletedFile file, int maxBytes)
    {
        if (file.Chance == RecoveryChance.Unsupported) return Array.Empty<byte>();
        return ReadFileRange(file, 0, (int)Math.Min(maxBytes, file.Size));
    }

    /// <summary>Writes the file to <paramref name="targetPath"/>; a cancelled or failed one is removed again</summary>
    /// <returns>Bytes missing at the end, because the disk no longer knows where they were</returns>
    public long Recover(DeletedFile file, string targetPath, CancellationToken ct)
    {
        if (file.Chance == RecoveryChance.Unsupported)
            throw new NotSupportedException("Compressed or encrypted files cannot be recovered.");

        long written = 0;
        using (var output = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
        {
            bool done = false;
            try
            {
                const int chunk = 1 << 20;
                while (written < file.Size)
                {
                    ct.ThrowIfCancellationRequested();
                    var data = ReadFileRange(file, written, (int)Math.Min(chunk, file.Size - written));
                    if (data.Length == 0) break;
                    output.Write(data);
                    written += data.Length;
                }
                if (written == 0 && file.Size > 0) throw new IOException("nothing of the content can be read");
                output.Flush();
                done = true;
            }
            finally
            {
                if (!done)
                {
                    output.Dispose();
                    try { File.Delete(targetPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        long missing = file.Size - written;
        Log.Write($"RECOVER {Source}{file.FullPath} -> {targetPath}" + (missing > 0 ? $" (incomplete, {missing} B missing)" : ""));
        return missing;
    }

    /// <summary>Structure check (JPEG, PNG CRC, ZIP...)</summary>
    public IntegrityState CheckIntegrity(DeletedFile file)
    {
        if (file.Chance is RecoveryChance.Unsupported or RecoveryChance.Overwritten) return file.Integrity = IntegrityState.Damaged;
        if (file.IsCarved && file.Chance == RecoveryChance.Excellent) return file.Integrity = IntegrityState.Valid;
        if (IsZeroed(file))
        {
            const string note = "The content is all zeros - the data was erased (on an SSD by TRIM)";
            if (file.Note?.Contains(note) != true) file.Note = file.Note is null ? note : file.Note + " · " + note;
            return file.Integrity = IntegrityState.Damaged;
        }
        var reader = new CarveReader((off, n) => ReadFileRange(file, off, n), 0, file.Size);
        return file.Integrity = CarveFormats.Verify(reader, file.Extension, file.Size);
    }

    /// <summary>Start, middle and end of the content are zeros - typical for files an SSD erased after deletion (TRIM)</summary>
    public bool IsZeroed(DeletedFile file)
    {
        if (file.IsResident || file.Size < 4096 || file.Chance == RecoveryChance.Unsupported) return false;
        int block = (int)Math.Min(65536, file.Size);
        foreach (long at in new[] { 0, file.Size / 2 / 4096 * 4096, Math.Max(0, file.Size - block) / 4096 * 4096 })
        {
            var data = ReadFileRange(file, at, (int)Math.Min(block, file.Size - at));
            if (data.Length == 0 || data.AsSpan().IndexOfAnyExcept((byte)0) >= 0) return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ secure overwrite

    /// <summary>Why wiping is unavailable, or null</summary>
    public string? WipeUnavailableReason =>
        IsImageFile ? "This is a disk image – secure overwrite works only on a live drive."
        : ParseSource(Source).Path.Length > 3 ? "This is a lost partition – Windows has no drive for it, so it cannot place data on it safely."
        : this is RawVolume ? "The drive has no readable file system (RAW) – Windows cannot place data on it safely."
        : !OperatingSystem.IsWindows() ? "Secure overwrite needs Windows."
        : null;

    /// <summary>Overwrites the still-free clusters of a deleted file; returns their count</summary>
    public long Wipe(DeletedFile file, CancellationToken ct)
    {
        if (WipeUnavailableReason is { } why) throw new NotSupportedException(why);
        if (file.IsResident) throw new NotSupportedException("The file is so small that NTFS stores it inside its MFT record – such data cannot be overwritten this way.");
        var (bits, clusters) = Defrag.Defragmenter.ReadVolumeBitmap(Source);
        bool Used(long c) => c >= clusters || (bits[c >> 3] & (1 << (int)(c & 7))) != 0;
        long wiped = 0, alreadyUsed = 0;
        foreach (var (lcn, len) in file.Runs)
        {
            if (lcn < 0) continue;
            long c = lcn, end = lcn + len;
            while (c < end)
            {
                ct.ThrowIfCancellationRequested();
                if (Used(c)) { c++; alreadyUsed++; continue; }
                long s = c;
                while (c < end && c - s < 16384 && !Used(c)) c++;
                try
                {
                    Defrag.Defragmenter.OverwriteFreeClusters(Source, s, c - s, ClusterSize, ct);
                    wiped += c - s;
                }
                catch (Defrag.Defragmenter.ClustersInUseException)
                {
                    alreadyUsed += c - s; // another file took them - the old data is gone anyway
                }
            }
        }
        file.Chance = RecoveryChance.Overwritten;
        file.OverwrittenShare = 1;
        file.Integrity = IntegrityState.Damaged;
        LiveLog.Done($"Securely overwritten · {file.FullPath} ({wiped:N0} clusters" + (alreadyUsed > 0 ? $", {alreadyUsed:N0} already used by other files" : "") + ")");
        return wiped;
    }

    // ------------------------------------------------------------------ data layout reconstruction

    /// <summary>Contiguous clusters</summary>
    protected static List<(long, long)> ContiguousLayout(long startLcn, long clusters) => new() { (startLcn, clusters) };

    /// <summary>Next free clusters, skipping allocated ones</summary>
    protected List<(long, long)>? FreeSkippingLayout(long startLcn, long clusters)
    {
        var runs = new List<(long, long)>();
        long need = clusters, c = startLcn;
        while (need > 0 && c < TotalClusters)
        {
            if (IsClusterUsed(c)) { c = NextFreeCluster(c); continue; }
            long s = c;
            while (c < TotalClusters && need > 0 && !IsClusterUsed(c)) { c++; need--; }
            runs.Add((s, c - s));
            if (runs.Count > 100_000) return null;
        }
        return need == 0 ? runs : null;
    }

    /// <summary>Picks the layout whose content has a valid structure</summary>
    protected (List<(long, long)> Runs, string? Note) ChooseLayout(long startLcn, long size, string ext, List<(long, long)>? chain)
    {
        long clusters = Math.Max(1, (size + ClusterSize - 1) / ClusterSize);
        var contiguous = ContiguousLayout(startLcn, clusters);
        var skipping = FreeSkippingLayout(startLcn, clusters);
        bool chainFree = chain is not null && AllFree(chain), contiguousFree = AllFree(contiguous);

        // free-only layouts are far more likely
        var candidates = new List<(List<(long, long)> Runs, string? Note)>();
        if (chain is not null && chainFree) candidates.Add((chain, chain.Count > 1 ? $"cluster chain with {chain.Count} fragments" : null));
        bool chainIsContiguous = chain is not null && chain.Count == 1 && chain[0] == contiguous[0];
        if (contiguousFree && !(chainFree && chainIsContiguous)) candidates.Add((contiguous, null));
        if (skipping is not null && skipping.Count > 1)
            candidates.Add((skipping, $"reassembled from {skipping.Count} fragments around allocated clusters"));
        if (!contiguousFree) candidates.Add((contiguous, null));
        if (chain is not null && !chainFree) candidates.Add((chain, null));
        if (candidates.Count == 1) return candidates[0];

        if (CarveFormats.CanVerify(ext))
        {
            foreach (var cand in candidates)
            {
                var probe = new DeletedFile { Name = "probe." + ext, Size = size, Runs = cand.Runs };
                if (CheckIntegrity(probe) == IntegrityState.Valid)
                    return (cand.Runs, cand.Note is null ? "layout verified by the file structure" : cand.Note + " (verified)");
            }
        }
        return candidates[0];
    }

    protected long NextFreeCluster(long lcn)
    {
        var b = Bitmap!;
        long idx = lcn >> 3;
        // whole bytes of allocated clusters can be skipped at once
        if ((lcn & 7) == 0)
            while (idx < b.Length && b[idx] == 0xFF) idx++;
        long c = Math.Max(lcn, idx << 3);
        while (c < TotalClusters && IsClusterUsed(c)) c++;
        return c;
    }

    protected static DateTime FromFileTime(long ft)
    {
        try { return ft > 0 ? DateTime.FromFileTimeUtc(ft) : DateTime.MinValue; }
        catch { return DateTime.MinValue; }
    }

    protected static ushort U16(byte[] b, int o) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o));
    protected static uint U32(byte[] b, int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));
    protected static long I64(byte[] b, int o) => BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(o));

    public void Dispose()
    {
        if (_ownsHandle)
        {
            Handle.Dispose();
            foreach (var h in _retiredHandles) h.Dispose();
        }
        GC.SuppressFinalize(this);
    }
}

/// <summary>The device now holds a different medium than when it was opened; retrying is pointless</summary>
public sealed class MediumChangedException(string message) : IOException(message);
