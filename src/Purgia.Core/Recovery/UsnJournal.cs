using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Purgia.Core.Recovery;

/// <summary>One NTFS change journal record</summary>
public readonly record struct UsnRecord(ulong FileRef, ulong ParentRef, long Usn, DateTime TimeUtc, uint Reason, uint Attributes, string Name)
{
    public bool IsDirectory => (Attributes & 0x10) != 0;
}

public enum UsnAction { Deleted, MovedToRecycleBin, EmptiedFromRecycleBin }

/// <summary>A deletion found in the journal</summary>
public sealed record UsnEvent(DateTime TimeUtc, UsnAction Action, string Name, string Folder, bool IsDirectory, ulong FileRef)
{
    public string FullPath => Folder.Length == 0 ? Name : Path.Combine(Folder, Name);
}

/// <summary>Deletion history from the NTFS change journal ($UsnJrnl) - names, folders and times of deleted files, even after the MFT records were reused</summary>
public static class UsnJournal
{
    public const uint ReasonDataOverwrite = 0x1, ReasonFileCreate = 0x100, ReasonFileDelete = 0x200;
    public const uint ReasonRenameOld = 0x1000, ReasonRenameNew = 0x2000, ReasonClose = 0x80000000;

    /// <summary>Parses USN_RECORD_V2 / V3 records (buffer without the leading next-USN)</summary>
    public static List<UsnRecord> ParseRecords(ReadOnlySpan<byte> buf)
    {
        var list = new List<UsnRecord>();
        int pos = 0;
        while (pos + 8 <= buf.Length)
        {
            int len = BinaryPrimitives.ReadInt32LittleEndian(buf[pos..]);
            if (len < 60 || pos + len > buf.Length) break;
            var r = buf.Slice(pos, len);
            int major = BinaryPrimitives.ReadUInt16LittleEndian(r[4..]);
            ulong file, parent;
            int o; // offset of Usn
            if (major == 2) { file = BinaryPrimitives.ReadUInt64LittleEndian(r[8..]); parent = BinaryPrimitives.ReadUInt64LittleEndian(r[16..]); o = 24; }
            else if (major == 3 && len >= 76) { file = BinaryPrimitives.ReadUInt64LittleEndian(r[8..]); parent = BinaryPrimitives.ReadUInt64LittleEndian(r[24..]); o = 40; }
            else { pos += len; continue; }
            long usn = BinaryPrimitives.ReadInt64LittleEndian(r[o..]);
            long ft = BinaryPrimitives.ReadInt64LittleEndian(r[(o + 8)..]);
            uint reason = BinaryPrimitives.ReadUInt32LittleEndian(r[(o + 16)..]);
            uint attrs = BinaryPrimitives.ReadUInt32LittleEndian(r[(o + 28)..]);
            int nameLen = BinaryPrimitives.ReadUInt16LittleEndian(r[(o + 32)..]);
            int nameOff = BinaryPrimitives.ReadUInt16LittleEndian(r[(o + 34)..]);
            string name = nameOff + nameLen <= len ? Encoding.Unicode.GetString(r.Slice(nameOff, nameLen)) : "";
            DateTime time = ft > 0 && ft < DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTimeUtc(ft) : DateTime.MinValue;
            list.Add(new UsnRecord(file, parent, usn, time, reason, attrs, name));
            pos += (len + 7) & ~7;
        }
        return list;
    }

    private static bool InRecycleBin(string? folder) =>
        folder is not null && folder.Contains("$Recycle.Bin", StringComparison.OrdinalIgnoreCase);

    /// <summary>Turns records into deletions; <paramref name="resolveLive"/> maps a folder reference to its current path</summary>
    public static List<UsnEvent> Build(IEnumerable<UsnRecord> records, Func<ulong, string?> resolveLive)
    {
        var dirs = new Dictionary<ulong, (string Name, ulong Parent)>();
        var oldNames = new Dictionary<ulong, (string Name, ulong Parent)>();
        var recycled = new Dictionary<ulong, (string Name, ulong Parent)>();
        var pending = new List<(UsnRecord R, UsnAction Action, string Name, ulong Parent)>();

        foreach (var r in records)
        {
            if (r.IsDirectory && r.Name.Length > 0) dirs[r.FileRef] = (r.Name, r.ParentRef); // records come in order - the last name wins
            // the old-name record carries only RENAME_OLD_NAME; the closing record accumulates all reasons
            if ((r.Reason & ReasonRenameOld) != 0 && (r.Reason & (ReasonRenameNew | ReasonClose)) == 0)
            {
                oldNames[r.FileRef] = (r.Name, r.ParentRef);
                continue;
            }

            if ((r.Reason & ReasonRenameNew) != 0 && (r.Reason & ReasonClose) != 0 && r.Name.StartsWith("$R", StringComparison.OrdinalIgnoreCase)
                && oldNames.TryGetValue(r.FileRef, out var old) && !old.Name.StartsWith("$R", StringComparison.OrdinalIgnoreCase))
            {
                // moved to the Recycle Bin: Explorer renames the file to $Rxxxxxx inside $Recycle.Bin
                recycled[r.FileRef] = old;
                pending.Add((r, UsnAction.MovedToRecycleBin, old.Name, old.Parent));
                continue;
            }

            if ((r.Reason & ReasonFileDelete) == 0 || (r.Reason & ReasonClose) == 0) continue;
            if (recycled.TryGetValue(r.FileRef, out var orig))
                pending.Add((r, UsnAction.EmptiedFromRecycleBin, orig.Name, orig.Parent));
            else if (r.Name.StartsWith("$I", StringComparison.OrdinalIgnoreCase) || r.Name.StartsWith("$R", StringComparison.OrdinalIgnoreCase))
                pending.Add((r, UsnAction.EmptiedFromRecycleBin, r.Name, r.ParentRef));
            else
                pending.Add((r, UsnAction.Deleted, r.Name, r.ParentRef));
        }

        var cache = new Dictionary<ulong, string?>();
        string? Resolve(ulong frn, int depth)
        {
            if (cache.TryGetValue(frn, out var c)) return c;
            string? path = resolveLive(frn);
            if (path is null && depth < 64 && dirs.TryGetValue(frn, out var d) && d.Parent != frn)
                path = Resolve(d.Parent, depth + 1) is { } parent ? Path.Combine(parent, d.Name) : null;
            cache[frn] = path;
            return path;
        }

        var events = new List<UsnEvent>();
        foreach (var (r, action, name, parent) in pending)
        {
            var folder = Resolve(parent, 0) ?? "";
            // the bin's own $I index files are noise unless nothing better is known
            if (action == UsnAction.EmptiedFromRecycleBin && name.StartsWith("$I", StringComparison.OrdinalIgnoreCase)) continue;
            if (action == UsnAction.Deleted && InRecycleBin(folder)) continue;
            events.Add(new UsnEvent(r.TimeUtc, action, name, folder, r.IsDirectory, r.FileRef));
        }
        return events.OrderByDescending(e => e.TimeUtc).ToList();
    }

    private static readonly string[] NoiseParts =
    {
        @"\Windows\", @"\ProgramData\", @"\AppData\", @"\$Extend", @"\System Volume Information", @"\Program Files",
        @"\$WinREAgent", @"\Recovery\", @"\.git\", @"\node_modules\", @"\obj\", @"\bin\Debug\", @"\bin\Release\",
    };

    /// <summary>System, temporary and app-data churn</summary>
    public static bool IsNoise(UsnEvent e)
    {
        var p = e.Folder + "\\";
        if (e.Folder.Length == 0) return false;
        foreach (var n in NoiseParts) if (p.Contains(n, StringComparison.OrdinalIgnoreCase)) return true;
        var name = e.Name;
        return name.StartsWith("~$") || name.StartsWith(".~") || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".part", StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ Windows

    /// <summary>Reads the whole journal of the drive (admin)</summary>
    public static List<UsnEvent> ReadDeletions(string drive, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        drive = drive[..2];
        using var vol = Native.CreateFile(@"\\.\" + drive, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (vol.IsInvalid)
        {
            int e = Marshal.GetLastWin32Error();
            throw e == 5 ? new UnauthorizedAccessException("Purgia must run as administrator to read the change journal.") : new Win32Exception(e);
        }

        var q = new byte[80];
        if (!Native.DeviceIoControl(vol, Native.FSCTL_QUERY_USN_JOURNAL, null, 0, q, q.Length, out _, IntPtr.Zero))
        {
            int e = Marshal.GetLastWin32Error();
            throw e is 1179 or 1178
                ? new InvalidOperationException($"The change journal is turned off on {drive} - Windows keeps it on system drives by default.")
                : new Win32Exception(e);
        }
        ulong journalId = BinaryPrimitives.ReadUInt64LittleEndian(q);
        long firstUsn = BinaryPrimitives.ReadInt64LittleEndian(q.AsSpan(8));

        var records = new List<UsnRecord>();
        var input = new byte[40];
        var output = new byte[1 << 20];
        long start = firstUsn;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            BinaryPrimitives.WriteInt64LittleEndian(input, start);
            BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(8), 0xFFFFFFFF); // all reasons
            BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(32), journalId);
            if (!Native.DeviceIoControl(vol, Native.FSCTL_READ_USN_JOURNAL, input, input.Length, output, output.Length, out int got, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (got <= 8) break;
            long next = BinaryPrimitives.ReadInt64LittleEndian(output);
            foreach (var r in ParseRecords(output.AsSpan(8, got - 8)))
                // keep only what Build needs - the journal has millions of records
                if (r.IsDirectory || (r.Reason & (ReasonFileDelete | ReasonRenameOld | ReasonRenameNew)) != 0) records.Add(r);
            if (next <= start) break;
            start = next;
        }

        var cache = new Dictionary<ulong, string?>();
        string? Live(ulong frn)
        {
            if (cache.TryGetValue(frn, out var c)) return c;
            var desc = new Native.FILE_ID_DESCRIPTOR { dwSize = 24, Type = 0, FileId = (long)frn };
            using var h = Native.OpenFileById(vol, ref desc, 0x80, 7, IntPtr.Zero, 0x02000000);
            string? path = null;
            if (!h.IsInvalid)
            {
                var sb = new StringBuilder(1024);
                int n = Native.GetFinalPathNameByHandle(h, sb, sb.Capacity, 0);
                if (n > 0 && n < sb.Capacity)
                {
                    path = sb.ToString();
                    if (path.StartsWith(@"\\?\")) path = path[4..];
                }
            }
            return cache[frn] = path;
        }
        return Build(records, Live);
    }

    private static class Native
    {
        public const uint FSCTL_QUERY_USN_JOURNAL = 0x000900F4;
        public const uint FSCTL_READ_USN_JOURNAL = 0x000900BB;

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        public struct FILE_ID_DESCRIPTOR
        {
            [FieldOffset(0)] public int dwSize;
            [FieldOffset(4)] public int Type;
            [FieldOffset(8)] public long FileId;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[]? inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern SafeFileHandle OpenFileById(SafeFileHandle volumeHint, ref FILE_ID_DESCRIPTOR id, uint access, uint share, IntPtr sec, uint flags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetFinalPathNameByHandleW")]
        public static extern int GetFinalPathNameByHandle(SafeFileHandle h, StringBuilder path, int len, int flags);
    }
}
