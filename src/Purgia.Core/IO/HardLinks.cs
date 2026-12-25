using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Purgia.Core.Util;

namespace Purgia.Core.IO;

/// <summary>Deduplication without deleting: duplicates become hard links to one copy (NTFS) - every path keeps working</summary>
public static class HardLinks
{
    /// <summary>Volume serial + file index; null on error</summary>
    public static (uint Volume, ulong Index, uint Links)? FileId(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            var s = new byte[256];
            if (Native.statx(-100 /* AT_FDCWD */, path, 0x100 /* do not follow links */, 0x7FF, s) != 0) return null;
            return (BitConverter.ToUInt32(s, 136) << 20 | BitConverter.ToUInt32(s, 140), BitConverter.ToUInt64(s, 32), BitConverter.ToUInt32(s, 16));
        }
        using var h = Native.CreateFile(path, 0, 7, IntPtr.Zero, 3, Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        if (h.IsInvalid || !Native.GetFileInformationByHandle(h, out var info)) return null;
        return (info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow, info.NumberOfLinks);
    }

    /// <summary>Both paths point to the same data (already hard-linked)</summary>
    public static bool SameFile(string a, string b) => FileId(a) is { } x && FileId(b) is { } y && x.Volume == y.Volume && x.Index == y.Index;

    /// <summary>The data belongs to other files too - overwriting it would destroy them</summary>
    public static bool HasOtherNames(string path) => FileId(path) is { Links: > 1 };

    /// <summary>One file reached by two paths (junction, mapped drive) - deleting one deletes both</summary>
    public static bool IsSamePlace(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase) || SameFile(a, b) && !HasOtherNames(a);

    /// <summary>At least one of the paths still holds the same content as <paramref name="path"/>, so that file may be deleted</summary>
    public static bool HasOtherCopy(string path, IEnumerable<string> others, CancellationToken ct = default)
    {
        foreach (var other in others)
            try
            {
                if (!File.Exists(other) || IsSamePlace(path, other)) continue;
                if (ContentEquals(path, other, ct)) return true;
            }
            catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { }
        return false;
    }

    public static void Create(string link, string existing)
    {
        if (OperatingSystem.IsWindows())
        {
            if (Native.CreateHardLink(link, existing, IntPtr.Zero)) return;
            int err = Marshal.GetLastWin32Error();
            throw err switch
            {
                1 or 50 => new IOException("The drive does not support hard links (NTFS is needed)."),
                1142 => new IOException("The file already has the maximum number of hard links (1023)."),
                17 => new IOException("Hard links cannot cross drives."),
                _ => new IOException(new Win32Exception(err).Message),
            };
        }
        if (Native.link(existing, link) != 0) throw new IOException($"link() failed (errno {Marshal.GetLastPInvokeError()}).");
    }

    /// <summary>Byte-for-byte comparison</summary>
    public static bool ContentEquals(string a, string b, CancellationToken ct = default)
    {
        using var fa = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
        using var fb = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
        if (fa.Length != fb.Length) return false;
        var ba = new byte[1 << 20];
        var bb = new byte[1 << 20];
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int na = fa.ReadAtLeast(ba, ba.Length, false);
            int nb = fb.ReadAtLeast(bb, bb.Length, false);
            if (na != nb || !ba.AsSpan(0, na).SequenceEqual(bb.AsSpan(0, nb))) return false;
            if (na == 0) return true;
        }
    }

    /// <summary>Replaces <paramref name="duplicate"/> with a hard link to <paramref name="keep"/>; returns bytes freed (0 if already linked)</summary>
    public static long ReplaceWithLink(string keep, string duplicate, CancellationToken ct = default)
    {
        keep = Path.GetFullPath(keep);
        duplicate = Path.GetFullPath(duplicate);
        if (!string.Equals(Path.GetPathRoot(keep), Path.GetPathRoot(duplicate), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Hard links cannot cross drives - both copies must be on the same drive.");
        if (string.Equals(keep, duplicate, StringComparison.OrdinalIgnoreCase)) return 0;
        if (SameFile(keep, duplicate)) return 0;
        long size = new FileInfo(duplicate).Length;
        if (!ContentEquals(keep, duplicate, ct)) throw new IOException("The files are no longer identical - nothing was changed.");

        var tag = Guid.NewGuid().ToString("N")[..8];
        var tmp = duplicate + ".purgia-link-" + tag;
        var bak = duplicate + ".purgia-bak-" + tag;
        Create(tmp, keep);
        try
        {
            File.Move(duplicate, bak);
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
        try
        {
            File.Move(tmp, duplicate);
        }
        catch
        {
            File.Move(bak, duplicate); // put the original back
            TryDelete(tmp);
            throw;
        }
        try
        {
            var attr = File.GetAttributes(bak);
            if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(bak, attr & ~FileAttributes.ReadOnly);
            File.Delete(bak);
        }
        catch
        {
            // the old copy is locked - undo so nothing is left half done
            File.Delete(duplicate);
            File.Move(bak, duplicate);
            throw;
        }
        Log.Write($"HARDLINK {duplicate} -> {keep}");
        ActivityStore.Count(ActivityCounter.DuplicatesLinked);
        return size;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }

    private static class Native
    {
        public const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

        [StructLayout(LayoutKind.Sequential)]
        public struct BY_HANDLE_FILE_INFORMATION
        {
            public uint FileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateHardLinkW")]
        public static extern bool CreateHardLink(string newLink, string existing, IntPtr sec);

        [DllImport("libc", SetLastError = true)]
        public static extern int link(string existing, string newPath);

        [DllImport("libc", SetLastError = true)]
        public static extern int statx(int dir, string path, int flags, uint mask, byte[] result);
    }
}
