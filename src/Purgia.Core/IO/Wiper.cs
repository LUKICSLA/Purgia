using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;

namespace Purgia.Core.IO;

/// <summary>Live progress of an erase (read from the UI thread)</summary>
public sealed class WipeProgress
{
    private long _done;
    public long Done => Interlocked.Read(ref _done);
    public long Total { get; set; }
    public int Pass { get; set; }
    public int Passes { get; set; }
    public string Current { get; set; } = "";
    public bool Verifying { get; set; }
    public void Add(long bytes) => Interlocked.Add(ref _done, bytes);
    public double? Share => Total > 0 ? Math.Min(1, (double)Done / Total) : null;
}

public sealed class WipeResult
{
    public int Files { get; set; }
    public int Failed { get; set; }
    public long Bytes { get; set; }
    public bool VerifyFailed { get; set; }
    public List<string> Errors { get; } = new();
    /// <summary>Files whose content stays on the drive under another name (hard link)</summary>
    public int KeptElsewhere => Shared.Count;
    internal HashSet<(uint, ulong)> Shared { get; init; } = new();
}

/// <summary>Irreversible overwrite of files, folders, free space, partitions and whole disks</summary>
public static class Wiper
{
    private const int Buf = 1 << 20;
    private const int HeadTail = 16 * 1024;

    /// <summary>Bytes written (and read back) when erasing this much data</summary>
    public static long Planned(long length, WipeMethod m)
    {
        long per = m.HeadAndTailOnly ? Math.Min(length, 2L * HeadTail) : length;
        return per * m.Passes.Count + (m.Verify ? per : 0);
    }

    // ------------------------------------------------------------------ overwrite core

    /// <summary>Regions of a file of this length that the method overwrites</summary>
    public static List<(long Start, long Length)> Regions(long length, WipeMethod m)
    {
        if (length <= 0) return new();
        if (!m.HeadAndTailOnly || length <= 2 * HeadTail) return new() { (0, length) };
        return new() { (0, HeadTail), (length - HeadTail, HeadTail) };
    }

    /// <summary>Runs every pass over the regions through the writer; reads back the last pass when the method verifies. False = verification failed</summary>
    public static bool Overwrite(Action<long, byte[], int> write, Func<long, byte[], int, int>? read, Action flush, List<(long Start, long Length)> regions,
        WipeMethod m, WipeProgress? p, CancellationToken ct, int chunk = Buf)
    {
        var buffer = new byte[chunk];
        var check = m.Verify && read is not null ? new byte[chunk] : null;
        RandomStream? last = null;
        try
        {
            for (int i = 0; i < m.Passes.Count; i++)
            {
                var pass = m.Passes[i];
                if (p is not null) { p.Pass = i + 1; p.Passes = m.Passes.Count; p.Verifying = false; }
                last?.Dispose();
                last = pass.Kind == PassKind.Random ? new RandomStream() : null;
                foreach (var (start, length) in regions)
                    for (long done = 0; done < length;)
                    {
                        ct.ThrowIfCancellationRequested();
                        int n = (int)Math.Min(chunk, length - done);
                        pass.FillBuffer(buffer, n, start + done, last);
                        write(start + done, buffer, n);
                        done += n;
                        p?.Add(n);
                    }
                flush();
            }
            if (check is null || read is null) return true;

            // read back the last pass
            var final = m.Passes[^1];
            if (p is not null) p.Verifying = true;
            foreach (var (start, length) in regions)
                for (long done = 0; done < length;)
                {
                    ct.ThrowIfCancellationRequested();
                    int n = (int)Math.Min(chunk, length - done);
                    final.FillBuffer(buffer, n, start + done, last);
                    int got = read(start + done, check, n);
                    if (got != n || !buffer.AsSpan(0, n).SequenceEqual(check.AsSpan(0, n))) return false;
                    done += n;
                    p?.Add(n);
                }
            return true;
        }
        finally { last?.Dispose(); }
    }

    private static FileStream OpenForOverwrite(string path) => new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.WriteThrough);

    /// <summary>Overwrites parts of a file; the read-back comes from the drive, not from the Windows file cache</summary>
    /// <param name="fs">Closed while reading back</param>
    private static bool OverwriteFile(ref FileStream fs, List<(long, long)> regions, WipeMethod m, WipeProgress? p, CancellationToken ct)
    {
        var file = fs;
        var path = fs.Name;
        UncachedReader? raw = null;
        bool ok;
        try
        {
            ok = Overwrite(
                (pos, b, n) => { file.Position = pos; file.Write(b, 0, n); },
                (pos, b, n) =>
                {
                    if (raw is null) { file.Dispose(); raw = new UncachedReader(path); }
                    return raw.Read(pos, b, n);
                },
                () => file.Flush(flushToDisk: true), regions, m, p, ct);
        }
        finally { raw?.Dispose(); }
        if (raw is not null) fs = OpenForOverwrite(path);
        return ok;
    }

    /// <summary>Reads around the file cache; that needs whole sectors and an aligned buffer</summary>
    private sealed unsafe class UncachedReader : IDisposable
    {
        private const int Align = 4096, Size = Buf + 2 * Align;
        private const FileOptions NoBuffering = (FileOptions)0x20000000;
        private readonly SafeFileHandle _handle;
        private readonly void* _buffer = NativeMemory.AlignedAlloc(Size, Align);

        public UncachedReader(string path)
        {
            try { _handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.None, OperatingSystem.IsWindows() ? NoBuffering : FileOptions.None); }
            catch { NativeMemory.AlignedFree(_buffer); throw; }
        }

        public int Read(long pos, byte[] target, int count)
        {
            long start = pos / Align * Align;
            int skip = (int)(pos - start), want = (skip + count + Align - 1) / Align * Align, got = 0;
            while (got < want)
            {
                int n = RandomAccess.Read(_handle, new Span<byte>((byte*)_buffer + got, want - got), start + got);
                got += n;
                if (n == 0 || n % Align != 0) break; // end of the file
            }
            int usable = Math.Clamp(got - skip, 0, count);
            new ReadOnlySpan<byte>((byte*)_buffer + skip, usable).CopyTo(target);
            return usable;
        }

        public void Dispose()
        {
            _handle.Dispose();
            NativeMemory.AlignedFree(_buffer);
        }
    }

    // ------------------------------------------------------------------ files and folders

    /// <summary>Overwrites a file (also its alternate streams and the slack of its last cluster), renames it several times, then deletes it.
    /// Of a file with more names (hard links) only this name is removed; the data is overwritten with the last one.</summary>
    public static bool WipeFile(string path, WipeMethod m, WipeProgress? p, CancellationToken ct, out string? error, bool checkSafety = true, int renames = 3) =>
        WipeFile(path, m, p, ct, out error, checkSafety, renames, null);

    private static bool WipeFile(string path, WipeMethod m, WipeProgress? p, CancellationToken ct, out string? error, bool checkSafety, int renames, HashSet<(uint, ulong)>? shared)
    {
        error = null;
        try
        {
            if (checkSafety && !PathSafety.CanUserDelete(path, false, out var reason)) { error = $"{path}: {reason}"; return false; }
            var attr = File.GetAttributes(path);
            var id = HardLinks.FileId(path);
            if ((attr & FileAttributes.ReparsePoint) == 0 && id is { Links: > 1 } other)
            {
                if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
                File.Delete(path);
                shared?.Add((other.Volume, other.Index));
                Log.Write($"DEL  {path} (hard link, the other name keeps the data)");
                return true;
            }
            if ((attr & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0)
                File.SetAttributes(path, attr & ~(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System));
            if ((attr & FileAttributes.ReparsePoint) != 0) { File.Delete(path); return true; } // a link: its target is not ours
            if (p is not null) p.Current = path;

            bool ok = true;
            if (OperatingSystem.IsWindows())
            {
                // compressed data would be written to new clusters - decompress in place first
                if ((attr & FileAttributes.Compressed) != 0) Native.Decompress(path);
                foreach (var stream in Native.AlternateStreams(path)) ok &= WipeStream(path + stream, m, p, ct, slack: false);
            }
            ok &= WipeStream(path, m, p, ct, slack: true);
            if (id is { } last) shared?.Remove((last.Volume, last.Index));

            // hide the name: rename to random names of the same length, old timestamps
            var dir = Path.GetDirectoryName(path)!;
            var current = path;
            int nameLength = Math.Max(8, Path.GetFileName(path).Length);
            for (int i = 0; i < renames; i++)
            {
                var next = Path.Combine(dir, RandomName(nameLength));
                if (File.Exists(next)) continue;
                File.Move(current, next);
                current = next;
            }
            var old = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            try { File.SetCreationTimeUtc(current, old); File.SetLastWriteTimeUtc(current, old); File.SetLastAccessTimeUtc(current, old); } catch (IOException) { }
            File.Delete(current);
            Log.Write($"SHRED {path}");
            ActivityStore.Count(ActivityCounter.FilesErased);
            if (!ok) error = $"{path}: the read-back did not match - the drive may remap writes (SSD or a failing disk)";
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex))
        {
            error = $"{path}: {ex.Message}";
            return false;
        }
    }

    private static bool WipeStream(string path, WipeMethod m, WipeProgress? p, CancellationToken ct, bool slack)
    {
        var fs = OpenForOverwrite(path);
        try
        {
            long length = fs.Length;
            var regions = Regions(length, m);
            // slack of the last cluster (only for files that are surely outside the MFT record)
            long cluster = OperatingSystem.IsWindows() ? Native.ClusterSize(path) : 4096;
            if (slack && !m.HeadAndTailOnly && length > cluster && length % cluster != 0)
            {
                long rounded = (length + cluster - 1) / cluster * cluster;
                fs.SetLength(rounded);
                regions = new() { (0, rounded) };
            }
            bool ok = OverwriteFile(ref fs, regions, m, p, ct);
            fs.SetLength(0);
            fs.Flush(flushToDisk: true);
            return ok;
        }
        finally { fs.Dispose(); }
    }

    private static string RandomName(int length)
    {
        const string chars = "abcdefghijklmnopqrstuvwxyz0123456789";
        var b = RandomNumberGenerator.GetBytes(length);
        return new string(b.Select(x => chars[x % chars.Length]).ToArray());
    }

    /// <summary>Erases every file of a folder tree, then removes the folders under random names; links are unlinked, never followed</summary>
    public static WipeResult WipeFolder(string dir, WipeMethod m, WipeProgress? p, CancellationToken ct, bool checkSafety = true) =>
        WipeFolder(dir, m, p, ct, checkSafety, new());

    private static WipeResult WipeFolder(string dir, WipeMethod m, WipeProgress? p, CancellationToken ct, bool checkSafety, HashSet<(uint, ulong)> shared)
    {
        var r = new WipeResult { Shared = shared };
        if (checkSafety && !PathSafety.CanUserDelete(dir, true, out var reason)) { r.Failed++; r.Errors.Add($"{dir}: {reason}"); return r; }
        if (!Directory.Exists(dir)) return r;
        if (SafeWalker.IsReparseDirectory(dir)) { try { Directory.Delete(dir, false); } catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { r.Errors.Add(ex.Message); } return r; }

        foreach (var f in SafeWalker.EnumerateFiles(dir, "*", true, ct))
        {
            if (WipeFile(f.Path, m, p, ct, out var err, false, 3, shared)) { r.Files++; r.Bytes += f.Length; }
            else { r.Failed++; if (err is not null) r.Errors.Add(err); }
            if (err is not null && err.Contains("read-back")) { r.VerifyFailed = true; r.Errors.Add(err); }
        }
        // links inside: remove the link only
        var dirs = new List<string>();
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            dirs.Add(d);
            foreach (var e in SafeWalker.ReadDirectory(d))
            {
                if (SafeWalker.IsReparsePoint(e.Attributes))
                {
                    try { if (e.IsDirectory) Directory.Delete(e.Path, false); else File.Delete(e.Path); } catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { }
                }
                else if (e.IsDirectory) stack.Push(e.Path);
            }
        }
        foreach (var d in dirs.OrderByDescending(x => x.Length))
        {
            try
            {
                if (Directory.EnumerateFileSystemEntries(d).Any()) continue;
                var parent = Path.GetDirectoryName(d)!;
                var renamed = Path.Combine(parent, RandomName(Math.Max(8, Path.GetFileName(d).Length)));
                Directory.Move(d, renamed);
                Directory.Delete(renamed);
            }
            catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { r.Errors.Add($"{d}: {ex.Message}"); }
        }
        Log.Write($"SHRED folder {dir}: {r.Files} files");
        return r;
    }

    /// <summary>Files and folders in one go</summary>
    public static WipeResult WipePaths(IEnumerable<string> paths, WipeMethod m, WipeProgress? p, CancellationToken ct)
    {
        var r = new WipeResult();
        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(path))
            {
                var fr = WipeFolder(path, m, p, ct, true, r.Shared);
                r.Files += fr.Files; r.Failed += fr.Failed; r.Bytes += fr.Bytes; r.VerifyFailed |= fr.VerifyFailed; r.Errors.AddRange(fr.Errors);
            }
            else if (File.Exists(path))
            {
                long len = new FileInfo(path).Length;
                if (WipeFile(path, m, p, ct, out var err, true, 3, r.Shared)) { r.Files++; r.Bytes += len; }
                else r.Failed++;
                if (err is not null) { r.Errors.Add(err); if (err.Contains("read-back")) r.VerifyFailed = true; }
            }
        }
        return r;
    }

    /// <summary>Total bytes of files under the paths (for progress)</summary>
    public static long SizeOf(IEnumerable<string> paths, CancellationToken ct = default)
    {
        long total = 0;
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) total += SafeWalker.MeasureTree(path, ct).Bytes;
            else if (File.Exists(path)) total += new FileInfo(path).Length;
        }
        return total;
    }

    // ------------------------------------------------------------------ free space

    /// <summary>Fills the free space of a drive with the passes (files of up to 1 GB), then deletes them; deleted files cannot be recovered afterwards</summary>
    public static WipeResult WipeFreeSpace(string driveRoot, WipeMethod m, WipeProgress? p, CancellationToken ct)
    {
        var r = new WipeResult();
        var folder = Path.Combine(driveRoot, "PurgiaWipe_" + RandomName(8));
        Directory.CreateDirectory(folder);
        var files = new List<(string Path, long Length)>();
        try
        {
            if (p is not null) { p.Total = Planned(new DriveInfo(driveRoot).AvailableFreeSpace, m); p.Current = driveRoot; }
            // first pass creates the files until the disk is full
            var first = m.Passes[0];
            var rnd = first.Kind == PassKind.Random ? new RandomStream() : null;
            var buffer = new byte[Buf];
            bool full = false;
            if (p is not null) { p.Pass = 1; p.Passes = m.Passes.Count; }
            while (!full)
            {
                ct.ThrowIfCancellationRequested();
                var file = Path.Combine(folder, $"{files.Count:D5}.tmp");
                long written = 0;
                try
                {
                    using var fs = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
                    while (written < (1L << 30))
                    {
                        ct.ThrowIfCancellationRequested();
                        first.FillBuffer(buffer, Buf, written, rnd);
                        try { fs.Write(buffer, 0, Buf); }
                        catch (IOException)
                        {
                            // last bits: smaller writes
                            full = true;
                            for (int size = Buf / 2; size >= 512; size /= 2)
                                try { fs.Write(buffer, 0, size); written += size; p?.Add(size); } catch (IOException) { }
                            break;
                        }
                        written += Buf;
                        p?.Add(Buf);
                    }
                    fs.Flush(flushToDisk: true);
                }
                catch (IOException) { full = true; } // no more space we may use
                if (written > 0) files.Add((file, written));
                if (written == 0) full = true;
            }
            rnd?.Dispose();

            // the other passes overwrite the same files in place
            if (m.Passes.Count > 1 || m.Verify)
            {
                var rest = new WipeMethod(m.Id, m.Name, m.Passes.Skip(1).ToList(), m.Verify, m.Note);
                foreach (var (path, length) in files)
                {
                    // a single verified pass: read back what the first pass wrote is not possible for random - rewrite and verify
                    var again = rest.Passes.Count == 0 ? new WipeMethod(m.Id, m.Name, new[] { first }, true, m.Note) : rest;
                    var fs = OpenForOverwrite(path);
                    try { if (!OverwriteFile(ref fs, new() { (0, length) }, again, p, ct)) r.VerifyFailed = true; }
                    finally { fs.Dispose(); }
                }
            }
            r.Bytes = files.Sum(f => f.Length);
            Log.Write($"WIPE free space {driveRoot}: {r.Bytes} B, {m.Display}");
        }
        finally
        {
            foreach (var (path, _) in files) { try { File.Delete(path); } catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { } }
            try { Directory.Delete(folder, true); } catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { }
        }
        return r;
    }

    // ------------------------------------------------------------------ partitions and disks

    /// <summary>Why a drive letter must not be erased (Windows, page file, Purgia itself), or null</summary>
    public static string? VolumeRefusal(char letter)
    {
        var root = $"{char.ToUpperInvariant(letter)}:\\";
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (windows.Length > 0 && windows.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return "Windows runs from this drive.";
        var exe = Environment.ProcessPath ?? "";
        if (exe.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return "Purgia runs from this drive.";
        foreach (var f in new[] { "pagefile.sys", "swapfile.sys", "hiberfil.sys" })
            if (File.Exists(Path.Combine(root, f))) return $"Windows uses {f} on this drive.";
        return null;
    }

    /// <summary>Tells one volume from another that got the same letter; empty = cannot be read</summary>
    public static string VolumeId(char letter)
    {
        var root = $"{char.ToUpperInvariant(letter)}:\\";
        if (!OperatingSystem.IsWindows() || !Native.GetVolumeInformation(root, null, 0, out uint serial, out _, out _, null, 0)) return "";
        try { var d = new DriveInfo(root); return $"{serial:X8} {d.DriveFormat} {d.TotalSize}"; }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { return ""; }
    }

    /// <summary>Overwrites a whole partition; it is left without a file system (format it afterwards)</summary>
    /// <param name="id">What <see cref="VolumeId"/> said when the user chose the partition</param>
    public static bool WipeVolume(char letter, string id, WipeMethod m, WipeProgress? p, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (VolumeRefusal(letter) is { } why) throw new InvalidOperationException(why);
        if (id.Length == 0 || VolumeId(letter) != id)
            throw new InvalidOperationException($"{letter}: is not the partition you chose any more - drives were changed in the meantime. Nothing was erased, choose the partition again.");
        using var h = Native.OpenDevice($@"\\.\{char.ToUpperInvariant(letter)}:");
        if (!Native.Fsctl(h, Native.FSCTL_LOCK_VOLUME))
            throw new IOException("The drive is in use - close every program and window that uses it, then try again.");
        try
        {
            Native.Fsctl(h, Native.FSCTL_DISMOUNT_VOLUME);
            Native.Fsctl(h, Native.FSCTL_ALLOW_EXTENDED_DASD_IO);
            long length = Native.DeviceLength(h);
            Log.Write($"WIPE partition {letter}: {length} B, {m.Display}");
            return WipeDevice(h, length, m, p, ct);
        }
        finally { Native.Fsctl(h, Native.FSCTL_UNLOCK_VOLUME); }
    }

    private static bool WipeDevice(SafeFileHandle h, long length, WipeMethod m, WipeProgress? p, CancellationToken ct)
    {
        if (p is not null) p.Total = Planned(length, m);
        // whole-device regions; sector aligned because length and chunk are multiples of 4096 (the tail is written in 512-byte steps)
        long aligned = length / 4096 * 4096;
        var regions = new List<(long, long)> { (0, aligned) };
        if (length > aligned) regions.Add((aligned, length - aligned));
        return Overwrite(
            (pos, b, n) => RandomAccess.Write(h, b.AsSpan(0, n), pos),
            (pos, b, n) => RandomAccess.Read(h, b.AsSpan(0, n), pos),
            () => Native.FlushFileBuffers(h), regions, m, p, ct);
    }

    public sealed record DiskInfo(int Number, string Name, long Size, string Bus, bool IsSystem, bool IsBoot, string Media, List<string> Letters, string Serial = "")
    {
        /// <summary>The same physical disk with the same drive letters; Windows gives the number of a removed disk to another one</summary>
        public bool IsSameAs(DiskInfo o) => Number == o.Number && Name == o.Name && Size == o.Size && Bus == o.Bus && Serial == o.Serial
                                            && Letters.Order().SequenceEqual(o.Letters.Order());

        public string Display => $"Disk {Number}: {Name} ({ByteSize.Format(Size)}{(Media.Length > 0 && Media != "Unspecified" ? ", " + Media : "")}{(Bus.Length > 0 ? ", " + Bus : "")})" +
                                 (Letters.Count > 0 ? " - " + string.Join(", ", Letters.Select(l => l + ":")) : "");
        public bool IsSsd => Media.Equals("SSD", StringComparison.OrdinalIgnoreCase) || Bus.Equals("NVMe", StringComparison.OrdinalIgnoreCase);
    }

    private const string DisksScript = """
        $ErrorActionPreference = 'SilentlyContinue'
        $pds = @(Get-PhysicalDisk)
        $list = Get-Disk | ForEach-Object {
          $d = $_
          $pd = $pds | Where-Object { [string]$_.DeviceId -eq [string]$d.Number } | Select-Object -First 1
          [pscustomobject]@{
            Number = [int]$d.Number; Name = [string]$d.FriendlyName; Size = [int64]$d.Size; Bus = [string]$d.BusType
            IsSystem = [bool]$d.IsSystem; IsBoot = [bool]$d.IsBoot; Media = [string]$pd.MediaType
            Serial = "$($d.SerialNumber) $($d.UniqueId)".Trim()
            Letters = @(Get-Partition -DiskNumber $d.Number | Where-Object { $_.DriveLetter } | ForEach-Object { [string]$_.DriveLetter })
          }
        }
        ConvertTo-Json -InputObject @($list) -Compress -Depth 3
        """;

    public static async Task<List<DiskInfo>> ListDisksAsync(CancellationToken ct)
    {
        var list = new List<DiskInfo>();
        if (!OperatingSystem.IsWindows()) return list;
        var (_, output, _) = await PowerShellRunner.RunAsync(DisksScript, ct);
        return ParseDisks(output);
    }

    public static List<DiskInfo> ParseDisks(string json)
    {
        var list = new List<DiskInfo>();
        json = json.Trim();
        if (json.Length == 0) return list;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
            foreach (var e in items)
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                string S(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                bool B(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
                long L(string n) => e.TryGetProperty(n, out var v) && v.TryGetInt64(out var x) ? x : 0;
                var letters = new List<string>();
                if (e.TryGetProperty("Letters", out var ls))
                {
                    if (ls.ValueKind == JsonValueKind.Array) letters.AddRange(ls.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));
                    else if (ls.ValueKind == JsonValueKind.String) letters.Add(ls.GetString()!);
                }
                list.Add(new DiskInfo((int)L("Number"), S("Name"), L("Size"), S("Bus"), B("IsSystem"), B("IsBoot"), S("Media"), letters, S("Serial")));
            }
        }
        catch (JsonException) { }
        return list.OrderBy(d => d.Number).ToList();
    }

    /// <summary>Why a disk must not be erased, or null</summary>
    public static string? DiskRefusal(DiskInfo d)
    {
        if (d.IsSystem || d.IsBoot) return "Windows starts from this disk.";
        foreach (var l in d.Letters)
            if (l.Length > 0 && VolumeRefusal(l[0]) is { } why) return $"{l}: {why}";
        return null;
    }

    /// <summary>Removes every partition, then overwrites the whole disk</summary>
    public static async Task<bool> WipeDiskAsync(DiskInfo d, WipeMethod m, WipeProgress? p, Action<string>? onLine, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        // the list may be old: a disk plugged in since then can have this number
        onLine?.Invoke($"Checking disk {d.Number}");
        var now = (await ListDisksAsync(ct)).FirstOrDefault(x => x.Number == d.Number);
        if (now is null || !now.IsSameAs(d))
            throw new InvalidOperationException($"Disk {d.Number} is not the disk you chose any more - drives were changed in the meantime. Nothing was erased, choose the disk again.");
        if (DiskRefusal(now) is { } why) throw new InvalidOperationException(why);
        onLine?.Invoke($"Removing the partitions of disk {d.Number}");
        // a disk that was never initialized has nothing to remove - that error is fine
        await PowerShellRunner.RunAsync($"Clear-Disk -Number {d.Number} -RemoveData -RemoveOEM -Confirm:$false -ErrorAction SilentlyContinue", ct);
        using var h = Native.OpenDevice($@"\\.\PhysicalDrive{d.Number}");
        long length = Native.DeviceLength(h);
        Log.Write($"WIPE disk {d.Number} ({d.Name}): {length} B, {m.Display}");
        onLine?.Invoke($"Overwriting disk {d.Number}");
        return await Task.Run(() => WipeDevice(h, length, m, p, ct), ct);
    }

    /// <summary>Makes an erased disk usable again: GPT, one partition, quick format</summary>
    public static async Task<(bool Ok, string Error)> PrepareDiskAsync(int number, string fileSystem, string label, CancellationToken ct)
    {
        var script = $"""
            $ErrorActionPreference = 'Stop'
            Initialize-Disk -Number {number} -PartitionStyle GPT -ErrorAction SilentlyContinue
            New-Partition -DiskNumber {number} -UseMaximumSize -AssignDriveLetter | Format-Volume -FileSystem {fileSystem} -NewFileSystemLabel {PowerShellRunner.Quote(label)} -Confirm:$false | Out-Null
            'OK'
            """;
        var (code, output, err) = await PowerShellRunner.RunAsync(script, ct);
        return (code == 0 && output.Contains("OK"), err.Trim());
    }

    /// <summary>Quick-formats an erased partition again</summary>
    public static async Task<(bool Ok, string Error)> FormatVolumeAsync(char letter, string fileSystem, string label, CancellationToken ct)
    {
        var script = $"""
            $ErrorActionPreference = 'Stop'
            Format-Volume -DriveLetter {char.ToUpperInvariant(letter)} -FileSystem {fileSystem} -NewFileSystemLabel {PowerShellRunner.Quote(label)} -Force -Confirm:$false | Out-Null
            'OK'
            """;
        var (code, output, err) = await PowerShellRunner.RunAsync(script, ct);
        return (code == 0 && output.Contains("OK"), err.Trim());
    }

    /// <summary>SSD: tell the drive which blocks are free, so their old copies are erased by the drive itself</summary>
    public static async Task<bool> RetrimAsync(char letter, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var (code, _, _) = await PowerShellRunner.RunAsync($"Optimize-Volume -DriveLetter {char.ToUpperInvariant(letter)} -ReTrim -ErrorAction Stop", ct);
        return code == 0;
    }

    public static bool? IsSsd(string path)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        return root is { Length: >= 2 } && root[1] == ':' ? Defrag.Defragmenter.IsSsd(root) : null;
    }

    // ------------------------------------------------------------------ native

    private static class Native
    {
        public const uint FSCTL_LOCK_VOLUME = 0x00090018, FSCTL_UNLOCK_VOLUME = 0x0009001C, FSCTL_DISMOUNT_VOLUME = 0x00090020, FSCTL_ALLOW_EXTENDED_DASD_IO = 0x00090083;
        private const uint IOCTL_DISK_GET_LENGTH_INFO = 0x0007405C, FSCTL_SET_COMPRESSION = 0x0009C040;

        public static SafeFileHandle OpenDevice(string path)
        {
            var h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x80000000 /* write through */, IntPtr.Zero);
            if (h.IsInvalid) throw new IOException($"{path} could not be opened ({new Win32Exception(Marshal.GetLastWin32Error()).Message}). Administrator rights are needed.");
            return h;
        }

        public static bool Fsctl(SafeFileHandle h, uint code) => DeviceIoControl(h, code, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);

        public static long DeviceLength(SafeFileHandle h)
        {
            if (!DeviceIoControl(h, IOCTL_DISK_GET_LENGTH_INFO, IntPtr.Zero, 0, out long length, 8, out _, IntPtr.Zero))
                throw new IOException("The size of the drive could not be read.");
            return length;
        }

        public static void Decompress(string path)
        {
            using var h = CreateFile(path, 0xC0000000, 0, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h.IsInvalid) return;
            short none = 0;
            DeviceIoControl(h, FSCTL_SET_COMPRESSION, ref none, 2, IntPtr.Zero, 0, out _, IntPtr.Zero);
        }

        public static long ClusterSize(string path)
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return root is not null && GetDiskFreeSpace(root, out uint spc, out uint bps, out _, out _) && spc * bps > 0 ? spc * (long)bps : 4096;
        }

        /// <summary>":name:$DATA" of every named stream</summary>
        public static List<string> AlternateStreams(string path)
        {
            var list = new List<string>();
            var h = FindFirstStreamW(path, 0, out var data, 0);
            if (h == new IntPtr(-1)) return list;
            try
            {
                do
                {
                    if (data.cStreamName.Length > 0 && data.cStreamName != "::$DATA") list.Add(data.cStreamName);
                } while (FindNextStreamW(h, out data));
            }
            finally { FindClose(h); }
            return list;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WIN32_FIND_STREAM_DATA
        {
            public long StreamSize;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)] public string cStreamName;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, int inSize, IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, int inSize, out long outBuf, int outSize, out int returned, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref short inBuf, int inSize, IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool FlushFileBuffers(SafeFileHandle h);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetDiskFreeSpaceW")]
        private static extern bool GetDiskFreeSpace(string root, out uint sectorsPerCluster, out uint bytesPerSector, out uint freeClusters, out uint totalClusters);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetVolumeInformationW")]
        public static extern bool GetVolumeInformation(string root, char[]? label, int labelSize, out uint serial, out uint maxName, out uint flags, char[]? format, int formatSize);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr FindFirstStreamW(string fileName, int infoLevel, out WIN32_FIND_STREAM_DATA data, int flags);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool FindNextStreamW(IntPtr h, out WIN32_FIND_STREAM_DATA data);
        [DllImport("kernel32.dll")]
        private static extern bool FindClose(IntPtr h);
    }
}
