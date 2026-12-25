using System.Runtime.InteropServices;
using Purgia.Core.Recovery;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;

namespace Purgia.Core.IO;

public delegate bool NameTest(ReadOnlySpan<char> name);

/// <summary>Where a file lies on the disk, in clusters; empty for tiny files stored in the table itself</summary>
public struct FileLayout
{
    /// <summary>Pieces that do not follow each other</summary>
    public int Fragments { get; private set; }
    public long Clusters { get; private set; }
    /// <summary>Lowest cluster</summary>
    public long Start { get; private set; }
    /// <summary>First cluster after the highest piece</summary>
    public long End { get; private set; }
    private long _next;

    internal void Add(long lcn, long length)
    {
        if (Clusters == 0 || lcn != _next) Fragments++;
        Start = Clusters == 0 ? lcn : Math.Min(Start, lcn);
        End = Math.Max(End, lcn + length);
        Clusters += length;
        _next = lcn + length;
    }
}

/// <summary>
/// All files and folders of an NTFS drive, read in one go from its file table ($MFT) instead of folder by folder.
/// Holds what a normal walk would see: links and mount points are marked and never followed, NTFS's own files are left out.
/// Needs administrator rights; read-only. Without it every caller falls back to <see cref="SafeWalker"/>
/// </summary>
public sealed partial class MftIndex
{
    private const int RootRecord = 5, FirstUserRecord = 24;
    private const int ChunkBytes = 4 << 20;
    private const long MaxRecords = 60_000_000;
    /// <summary>Files compressed by Windows (Compact OS, Compression page); Windows hides this tag and shows a normal file</summary>
    private const uint WofTag = 0x80000017;
    /// <summary>Cloud files: 0x9000?01A, the ? differs</summary>
    private const uint CloudTag = 0x9000001A, CloudTagMask = 0xFFFF0FFF;

    [Flags]
    private enum Rec : byte { None = 0, InUse = 1, Directory = 2, Link = 4, Cloud = 8 }

    // per MFT record
    private readonly Rec[] _rec;
    private readonly long[] _size, _written;
    private readonly uint[] _attributes;
    private FileLayout[]? _layout;
    // per name (a hard-linked file has several)
    private readonly List<int> _nameRecord = new(), _nameParent = new(), _nameStart = new();
    private readonly List<byte> _nameLength = new();
    private readonly List<char> _chars = new();
    // names sorted by parent: names of record r are _order[_first[r].._first[r + 1]]
    private int[] _first = [], _order = [];
    private int[] _nameOf = [];
    /// <summary>Folder on the drive the index starts at ("C:\"), prefix of all paths</summary>
    private string _drive = "";

    private MftIndex(int records)
    {
        _rec = new Rec[records];
        _size = new long[records];
        _written = new long[records];
        _attributes = new uint[records];
    }

    /// <summary>In-use files (each once, also when hard-linked) and folders</summary>
    public long FileCount { get; private set; }
    public long DirectoryCount { get; private set; }
    /// <summary>Records that could not be read (written at that very moment, or damaged)</summary>
    public long BadRecords { get; private set; }

    /// <summary>For the progress line</summary>
    public static string Status(long done, long all) => $"Reading the file table of the drive ({100 * done / Math.Max(1, all)} %)";

    // ------------------------------------------------------------------ one operation, more searches

    [ThreadStatic] private static Dictionary<string, MftIndex?>? _shared;

    /// <summary>Until disposed, searches started on this thread read the table of a drive only once. Keep it to one operation: the table does not
    /// see what changes meanwhile</summary>
    public static IDisposable Share()
    {
        if (_shared is not null) return new Scope(false);
        _shared = new(StringComparer.OrdinalIgnoreCase);
        return new Scope(true);
    }

    /// <summary>With a ready index of the drive (tests on images)</summary>
    public static IDisposable Share(MftIndex ready, string root)
    {
        _shared = new(StringComparer.OrdinalIgnoreCase) { [Path.GetPathRoot(root)!] = ready };
        return new Scope(true);
    }

    private sealed class Scope(bool owner) : IDisposable
    {
        public void Dispose() { if (owner) _shared = null; }
    }

    /// <summary>Settings › Disk scanning</summary>
    public static bool Enabled { get; set; } = true;

    // ------------------------------------------------------------------ opening

    /// <summary>Is it worth it? The whole table has to be read, so a small folder is faster the normal way</summary>
    public static bool IsWorthIt(string root)
    {
        try
        {
            var full = PathSafety.Normalize(root);
            var rel = Path.GetRelativePath(Path.GetPathRoot(full)!, full);
            return rel == "." || rel.Count(c => c == Path.DirectorySeparatorChar) < 2; // C:\, C:\Users, C:\Users\me
        }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex) || ex is NotSupportedException) { return false; }
    }

    /// <summary>Index of the drive the folder is on, or null when it can't be used – then the folder is walked the normal way</summary>
    /// <param name="folder">Record of the folder</param>
    /// <param name="always">Also for a small folder</param>
    /// <param name="withLayout">Also where the files lie on the disk (defragmentation)</param>
    public static MftIndex? TryOpen(string root, out int folder, Action<long, long>? progress, CancellationToken ct,
        bool always = false, bool withLayout = false)
    {
        folder = -1;
        string drive = "";
        try
        {
            var full = PathSafety.Normalize(root);
            drive = Path.GetPathRoot(full)!;
            if (_shared is { } shared && !withLayout && shared.TryGetValue(drive, out var ready))
            {
                if (ready?.FindFolder(full) is not { } known) return null;
                folder = known;
                return ready;
            }
            if (!Enabled || !OperatingSystem.IsWindows() || !Admin.IsElevated || !always && !IsWorthIt(root)) return null;
            _shared?.TryAdd(drive, null); // a drive that failed is not tried again
            if (drive.Length != 3 || drive[1] != ':' || LocalDrives.Get().FirstOrDefault(d => d.Name.Equals(drive, StringComparison.OrdinalIgnoreCase)) is not { Ready: true, Format: "NTFS" })
                return null;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            FlushVolume(drive[..2]);
            var index = Open(drive[..2], drive, progress, ct, withLayout);
            if (index.FindFolder(full) is not { } record) { LiveLog.Info("The folder is behind a link – reading it the normal way"); return null; }
            if (index.BadRecords > 100 + index.FileCount / 1000 || !index.Agrees(full, record))
            {
                Log.Write($"MFT {drive}: {index.BadRecords} unreadable records or folders missing, not used");
                return null;
            }
            LiveLog.Info($"File table of {drive[..2]} read in {sw.Elapsed.TotalSeconds:0.0} s: {index.FileCount:N0} files, {index.DirectoryCount:N0} folders");
            Log.Write($"MFT {drive}: {index.FileCount} files, {index.DirectoryCount} folders, {index.BadRecords} unreadable records, {sw.ElapsedMilliseconds} ms");
            ActivityStore.Checked(index.FileCount);
            folder = record;
            if (_shared is not null) _shared[drive] = index;
            return index;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // any surprise on the disk means the slower but always correct way
            Log.Write($"MFT {root}: {ex.GetType().Name}: {ex.Message}");
            LiveLog.Info("The file table can't be read directly – reading folder by folder");
            return null;
        }
    }

    /// <summary>Reads a drive ("C:") or an image</summary>
    /// <param name="mountedAt">Path the root folder of the volume has in Windows</param>
    public static MftIndex Open(string driveOrImage, string mountedAt, Action<long, long>? progress = null, CancellationToken ct = default, bool withLayout = false)
    {
        using var volume = NtfsVolume.Open(driveOrImage);
        if (volume.RecordCount is <= FirstUserRecord or > MaxRecords) throw new InvalidDataException($"Unusual number of MFT records: {volume.RecordCount}");
        long covered = volume.MftRuns.Sum(r => r.Length) * volume.ClusterSize;
        if (covered < volume.RecordCount * volume.RecordSize) throw new InvalidDataException("The MFT is too fragmented to be read directly.");
        var index = new MftIndex((int)volume.RecordCount) { _drive = mountedAt };
        if (withLayout) index._layout = new FileLayout[(int)volume.RecordCount];
        index.Read(volume, progress, ct);
        index.Sort();
        index.DecideCloudFiles();
        return index;
    }

    /// <summary>Changes of the last seconds are still only in memory; without this deleted files would come back in the next analysis</summary>
    private static void FlushVolume(string drive)
    {
        try
        {
            using var h = File.OpenHandle(@"\\.\" + drive, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            FlushFileBuffers(h);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"MFT {drive}: not flushed: {ex.Message}"); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushFileBuffers(Microsoft.Win32.SafeHandles.SafeFileHandle handle);

    /// <summary>Last check before the index is trusted: the folders Windows shows here have to be in it</summary>
    private bool Agrees(string path, int folder)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in Children(folder)) names.Add(Name(n).ToString());
        int seen = 0, missing = 0;
        foreach (var e in SafeWalker.ReadDirectory(path))
        {
            seen++;
            if (!names.Contains(e.Name)) missing++;
        }
        return missing <= Math.Max(2, seen / 20); // a few may have been created since
    }

    // ------------------------------------------------------------------ questions (n = a name from Children)

    /// <summary>Everything directly in a folder</summary>
    public ReadOnlySpan<int> Children(int folder) => _order.AsSpan(_first[folder], _first[folder + 1] - _first[folder]);

    public ReadOnlySpan<char> Name(int n) => CollectionsMarshal.AsSpan(_chars).Slice(_nameStart[n], _nameLength[n]);
    public int Record(int n) => _nameRecord[n];
    public bool IsDirectory(int n) => (_rec[_nameRecord[n]] & Rec.Directory) != 0;
    /// <summary>Junction, symbolic link, mount point, online-only file… – never followed or counted</summary>
    public bool IsLink(int n) => (_rec[_nameRecord[n]] & Rec.Link) != 0;
    public long Size(int n) => _size[_nameRecord[n]];

    public DateTime WrittenUtc(int n)
    {
        long t = _written[_nameRecord[n]];
        return t <= 0 || t > DateTime.MaxValue.ToFileTimeUtc() ? DateTime.MinValue : DateTime.FromFileTimeUtc(t);
    }

    /// <summary>Where the file lies; only when the index was opened with the layout</summary>
    public FileLayout Layout(int n) => _layout is { } l ? l[_nameRecord[n]] : throw new InvalidOperationException("The index has no layout.");

    /// <summary>Entry as a folder listing would give it; null = a cloud file that is gone meanwhile</summary>
    public FsEntry? Entry(int n, string path)
    {
        var rec = _rec[_nameRecord[n]];
        bool isDirectory = (rec & Rec.Directory) != 0;
        var attributes = (FileAttributes)_attributes[_nameRecord[n]] | (isDirectory ? FileAttributes.Directory : 0) | ((rec & Rec.Link) != 0 ? FileAttributes.ReparsePoint : 0);
        if ((rec & Rec.Cloud) != 0)
        {
            // only Windows knows whether it is stored on this PC
            try { attributes = File.GetAttributes(path); }
            catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { return null; }
        }
        return new FsEntry(path, Name(n).ToString(), isDirectory, isDirectory ? 0 : Size(n), WrittenUtc(n), attributes);
    }

    /// <summary>Totals of a folder, the same as <see cref="SafeWalker.MeasureTree"/></summary>
    public (long Bytes, long Files, DateTime NewestUtc) Measure(int folder, string path, CancellationToken ct)
    {
        long bytes = 0, files = 0;
        var newest = DateTime.MinValue;
        bool skipping = ScanTuning.SkippedDirectories.Count > 0; // paths are needed only for these
        var stack = new Stack<(int Record, string Path)>();
        stack.Push((folder, path));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (record, at) = stack.Pop();
            foreach (var n in Children(record))
            {
                if (IsLink(n)) continue;
                if (IsDirectory(n))
                {
                    var sub = skipping ? System.IO.Path.Join(at, Name(n)) : "";
                    if (!skipping || !ScanTuning.IsSkipped(sub)) stack.Push((Record(n), sub));
                    continue;
                }
                bytes += Size(n);
                files++;
                var written = WrittenUtc(n);
                if (written > newest) newest = written;
            }
        }
        return (bytes, files, newest);
    }

    /// <summary>Record of a folder; null when it does not exist or a link leads to it</summary>
    public int? FindFolder(string path)
    {
        var rel = Path.GetRelativePath(_drive, path);
        int current = RootRecord;
        if (rel == ".") return current;
        foreach (var part in rel.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            int found = -1;
            foreach (var n in Children(current))
            {
                if (!IsDirectory(n) || IsLink(n) || !Name(n).Equals(part, StringComparison.OrdinalIgnoreCase)) continue;
                found = Record(n);
                if (Name(n).SequenceEqual(part)) break; // case-sensitive folders may hold both
            }
            if (found < 0) return null;
            current = found;
        }
        return current;
    }

    public FileAttributes Attributes(int n) => (FileAttributes)_attributes[_nameRecord[n]];

    /// <summary>Full path</summary>
    public string PathOf(int n)
    {
        var parts = new List<string> { Name(n).ToString() };
        for (int p = _nameParent[n]; p != RootRecord; p = _nameParent[_nameOf[p]])
        {
            if (_nameOf[p] < 0 || parts.Count > 1024) throw new IOException("Damaged path in the MFT.");
            parts.Add(Name(_nameOf[p]).ToString());
        }
        parts.Reverse();
        return Path.Combine(_drive, string.Join(Path.DirectorySeparatorChar, parts));
    }

    /// <summary>Files of at least the given size below a folder, the same ones <see cref="SafeWalker.EnumerateFiles"/> would return</summary>
    /// <param name="enter">Folders (name, path) that may be entered; asked once per folder</param>
    /// <param name="named">Test of the file name</param>
    public IEnumerable<FsEntry> Files(int folder, long minBytes, Func<string, string, bool>? enter = null, CancellationToken ct = default, NameTest? named = null)
    {
        foreach (var n in Names(folder, n => _size[_nameRecord[n]] >= minBytes && (named is null || named(Name(n))), enter, ct))
            yield return new FsEntry(PathOf(n), Name(n).ToString(), false, Size(n), WrittenUtc(n), (FileAttributes)_attributes[_nameRecord[n]]);
    }

    /// <summary>Names of files below a folder that pass the test (it is asked before the folder is known)</summary>
    public IEnumerable<int> Names(int folder, Func<int, bool> test, Func<string, string, bool>? enter, CancellationToken ct)
    {
        // 0 = unknown, 1 = inside and open, 2 = outside or closed; only folders above big enough files are ever looked at
        var state = new byte[_rec.Length];
        state[folder] = 1;
        var chain = new List<int>();
        bool Inside(int dir)
        {
            chain.Clear();
            int d = dir;
            while (state[d] == 0)
            {
                chain.Add(d);
                if (d == RootRecord || _nameOf[d] < 0 || chain.Count > 1024) { state[d] = 2; break; }
                d = _nameParent[_nameOf[d]];
            }
            bool open = state[d] == 1;
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                int c = chain[i];
                if (open && (IsLink(_nameOf[c]) || enter is not null && !enter(Name(_nameOf[c]).ToString(), PathOf(_nameOf[c])))) open = false;
                state[c] = open ? (byte)1 : (byte)2;
            }
            return open;
        }

        for (int i = 0; i < _order.Length; i++)
        {
            if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            int n = _order[i], rec = _nameRecord[n];
            if ((_rec[rec] & (Rec.Directory | Rec.Link)) != 0 || !test(n) || !Inside(_nameParent[n])) continue;
            yield return n;
        }
    }
}
