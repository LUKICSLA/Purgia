using System.Runtime.InteropServices;
using Purgia.Core.Util;

namespace Purgia.Core.IO;

/// <summary>Result of a deletion</summary>
public sealed class DeleteResult
{
    private const int MaxErrors = 300;

    public long FilesDeleted;
    public long FilesFailed;
    public long DirsDeleted;
    public long BytesFreed;
    /// <summary>Those of <see cref="FilesDeleted"/> that were emptied from the Recycle Bin</summary>
    public long BinItems;
    /// <summary>Files for the statistics: what lay in the Recycle Bin was deleted (and counted) when it was moved there</summary>
    public long NewlyDeleted => FilesDeleted - BinItems;
    public List<string> Errors { get; } = new();
    /// <summary>Files skipped because another program had them open</summary>
    public List<string> LockedPaths { get; } = new();

    public void AddLocked(string path)
    {
        lock (LockedPaths)
        {
            if (LockedPaths.Count < 2000) LockedPaths.Add(path);
        }
    }

    public void AddError(string message)
    {
        lock (Errors)
        {
            if (Errors.Count < MaxErrors) Errors.Add(message);
        }
    }

    public void Merge(DeleteResult other)
    {
        FilesDeleted += other.FilesDeleted;
        FilesFailed += other.FilesFailed;
        DirsDeleted += other.DirsDeleted;
        BytesFreed += other.BytesFreed;
        BinItems += other.BinItems;
        foreach (var e in other.Errors) AddError(e);
        foreach (var p in other.LockedPaths) AddLocked(p);
    }
}

public static class Deleter
{
    /// <summary>When set, everything Purgia deletes is overwritten first with this method (Recycle Bin skipped)</summary>
    public static WipeMethod? SecureMethod { get; set; }

    /// <summary>Deletes a file permanently; locked files are skipped</summary>
    /// <param name="allowed">Where the file may really lie. Folders of the user can be exchanged for a link at any moment, so with administrator rights
    /// the place of the opened file is checked and the same open file is deleted</param>
    public static bool TryDeleteFile(string path, long size, DeleteResult result, PathFilter? allowed = null)
    {
        if (allowed is not null && OperatingSystem.IsWindows() && SystemTools.Admin.IsElevated)
        {
            if (SecureMethod is null) return DeleteOpened(path, size, result, allowed);
            if (PathSafety.RealPath(path) is { } real && !allowed.Contains(real)) { Elsewhere(path, result); return false; }
        }
        if (SecureMethod is { } m)
        {
            if (Wiper.WipeFile(path, m, null, CancellationToken.None, out var error, checkSafety: false, renames: 1))
            {
                result.FilesDeleted++;
                result.BytesFreed += size;
                return true;
            }
            if (!File.Exists(path)) return false;
            result.FilesFailed++;
            result.AddError(error ?? $"In use: {path}");
            result.AddLocked(path);
            LiveLog.Warn($"In use, skipped  {path}");
            return false;
        }
        try
        {
            File.Delete(path);
            result.FilesDeleted++;
            result.BytesFreed += size;
            Log.Write($"DEL  {path}");
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // it may be a read-only file
            try
            {
                var attr = File.GetAttributes(path);
                if ((attr & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
                    File.Delete(path);
                    result.FilesDeleted++;
                    result.BytesFreed += size;
                    Log.Write($"DEL  {path} (read-only)");
                    return true;
                }
            }
            catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { }

            result.FilesFailed++;
            result.AddError($"Access denied: {path}");
            LiveLog.Warn($"Access denied  {path}");
            return false;
        }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex))
        {
            if (!File.Exists(path)) return false; // already deleted by someone else
            result.FilesFailed++;
            result.AddError($"In use: {path}");
            result.AddLocked(path);
            LiveLog.Warn($"In use, skipped  {path}");
            return false;
        }
    }

    private static void Elsewhere(string path, DeleteResult result)
    {
        result.FilesFailed++;
        result.AddError($"The folder now leads somewhere else, skipped: {path}");
    }

    private static bool DeleteOpened(string path, long size, DeleteResult result, PathFilter allowed)
    {
        const int sharing = 32, locked = 33, denied = 5, pending = 303;
        int error;
        using (var h = PathSafety.OpenToDelete(path))
        {
            if (h.IsInvalid) error = Marshal.GetLastWin32Error();
            else if (PathSafety.PathOf(h) is not { } real || !allowed.Contains(real)) { Elsewhere(path, result); return false; }
            else error = NativeMethods.Delete(h);
        }
        if (error == 0)
        {
            result.FilesDeleted++;
            result.BytesFreed += size;
            Log.Write($"DEL  {path}");
            return true;
        }
        if (error is 2 or 3 or pending) return false; // already deleted by someone else
        result.FilesFailed++;
        if (error is sharing or locked or not denied)
        {
            result.AddError($"In use: {path}");
            result.AddLocked(path);
            LiveLog.Warn($"In use, skipped  {path}");
        }
        else
        {
            result.AddError($"Access denied: {path}");
            LiveLog.Warn($"Access denied  {path}");
        }
        return false;
    }

    /// <summary>Removes empty subfolders bottom-up (root only if <paramref name="includeRoot"/>, optional age limit)</summary>
    public static void RemoveEmptyDirectories(string root, bool includeRoot, DeleteResult result,
        DateTime? olderThanUtc = null, CancellationToken ct = default, PathFilter? excluded = null)
    {
        if (!Directory.Exists(root) || SafeWalker.IsReparseDirectory(root)) return;

        // order: deepest first
        var dirs = SafeWalker.EnumerateDirectories(root, ct, excluded)
            .OrderByDescending(d => d.Path.Length)
            .ToList();

        foreach (var d in dirs)
        {
            ct.ThrowIfCancellationRequested();
            TryRemoveEmptyDir(d.Path, d.LastWriteUtc, olderThanUtc, result);
        }

        if (includeRoot)
        {
            DateTime lw;
            try { lw = Directory.GetLastWriteTimeUtc(root); } catch { return; }
            TryRemoveEmptyDir(root, lw, olderThanUtc, result);
        }
    }

    private static void TryRemoveEmptyDir(string dir, DateTime lastWriteUtc, DateTime? olderThanUtc, DeleteResult result)
    {
        if (PathSafety.IsProtectedDirectory(dir)) return;
        if (olderThanUtc is { } limit && lastWriteUtc > limit) return;
        try
        {
            if (olderThanUtc is { } since && Directory.GetCreationTimeUtc(dir) > since) return;
            if (Directory.EnumerateFileSystemEntries(dir).Any()) return;
            Directory.Delete(dir, recursive: false);
            result.DirsDeleted++;
            Log.Write($"RMD  {dir}");
        }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { }
    }

    /// <summary>Deletes a folder tree; reparse points are unlinked, never followed</summary>
    public static void DeleteDirectoryTree(string dir, DeleteResult result, CancellationToken ct = default)
    {
        if (PathSafety.IsProtectedDirectory(dir))
        {
            result.AddError($"Protected folder is not deleted: {dir}");
            return;
        }
        if (!Directory.Exists(dir)) return;
        if (Reparse.IsLinkedDirectory(dir))
        {
            // deletes only the link itself, not the target
            try { Directory.Delete(dir, false); result.DirsDeleted++; } catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { result.AddError($"{dir}: {ex.Message}"); }
            return;
        }

        var folders = new List<string>();
        foreach (var (f, kind) in SafeWalker.EnumerateForDeletion(dir, folders, ct))
        {
            if (!f.IsDirectory && kind != ReparseKind.Link) TryDeleteFile(f.Path, Reparse.IsDownloaded(f.Attributes) ? f.Length : 0, result);
            else // unlink it, without deleting the target
                try { if (f.IsDirectory) Directory.Delete(f.Path, false); else File.Delete(f.Path); }
                catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { }
        }

        foreach (var d in folders.OrderByDescending(d => d.Length))
        {
            ct.ThrowIfCancellationRequested();
            TryRemoveEmptyDir(d, default, null, result);
        }
    }

    // ---------------------------------------------------------------- Recycle Bin

    /// <summary>An item given to <see cref="SendToRecycleBin"/> still takes up its space until the bin is emptied.
    /// Not with secure deletion, and not on memory cards, USB sticks and network drives, which have no Recycle Bin.</summary>
    public static bool StaysInRecycleBin(string path)
    {
        if (SecureMethod is not null) return false;
        try { return Path.GetPathRoot(Path.GetFullPath(path)) is { Length: > 0 } root && new DriveInfo(root).DriveType == DriveType.Fixed; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return false; } // \\server\share
    }

    public const string CancelledText = "The operation was cancelled.";

    /// <summary>Moves files/folders to the Recycle Bin (Windows)</summary>
    public static bool SendToRecycleBin(IReadOnlyList<string> paths, out string? error)
    {
        error = null;
        if (paths.Count == 0) return true;
        if (SecureMethod is { } m)
        {
            // secure deletion is on: overwrite instead - a copy in the Recycle Bin would defeat it
            var errors = new List<string>();
            foreach (var p in paths)
            {
                if (Directory.Exists(p))
                {
                    if (PathSafety.IsProtectedDirectory(p)) { errors.Add($"Protected folder: {p}"); continue; }
                    var r = Wiper.WipeFolder(p, m, null, CancellationToken.None, checkSafety: false);
                    errors.AddRange(r.Errors.Take(3));
                    if (Directory.Exists(p)) errors.Add($"Not fully removed: {p}");
                }
                else if (File.Exists(p) && !Wiper.WipeFile(p, m, null, CancellationToken.None, out var err, checkSafety: false, renames: 1))
                    errors.Add(err ?? p);
            }
            error = errors.Count > 0 ? string.Join("; ", errors.Take(5)) : null;
            return errors.Count == 0;
        }
        if (!OperatingSystem.IsWindows())
        {
            error = "The Recycle Bin is only available on Windows.";
            return false;
        }

        // Shell API needs an STA thread
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
        {
            bool ok = false;
            string? err = null;
            var t = new Thread(() => ok = SendToRecycleBinCore(paths, out err)) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            error = err;
            return ok;
        }
        return SendToRecycleBinCore(paths, out error);
    }

    private static bool SendToRecycleBinCore(IReadOnlyList<string> paths, out string? error)
    {
        error = null;

        const int batch = 200;
        for (int i = 0; i < paths.Count; i += batch)
        {
            var chunk = paths.Skip(i).Take(batch).ToList();
            var from = string.Join('\0', chunk) + "\0\0";
            var op = new NativeMethods.SHFILEOPSTRUCT
            {
                hwnd = IntPtr.Zero,
                wFunc = NativeMethods.FO_DELETE,
                pFrom = from,
                pTo = null,
                fFlags = NativeMethods.FOF_ALLOWUNDO | NativeMethods.FOF_NOCONFIRMATION |
                         NativeMethods.FOF_SILENT | NativeMethods.FOF_NOERRORUI |
                         NativeMethods.FOF_WANTNUKEWARNING,
            };
            int rc = NativeMethods.SHFileOperation(ref op);
            if (rc != 0 || op.fAnyOperationsAborted)
            {
                error = rc is 0x4C7 or 0x75 ? CancelledText // the user said no to deleting for good
                    : rc == 0 ? "in use or access denied" : $"SHFileOperation error 0x{rc:X}";
                return false;
            }
            foreach (var p in chunk) Log.Write($"BIN  {p}");
        }
        return true;
    }

    /// <param name="drive">Drive root ("D:\\"), null = all drives</param>
    public static (long Bytes, long Items) QueryRecycleBin(string? drive = null)
    {
        if (!OperatingSystem.IsWindows()) return (0, 0);
        var info = new NativeMethods.SHQUERYRBINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.SHQUERYRBINFO>() };
        int hr = NativeMethods.SHQueryRecycleBin(drive, ref info);
        return hr == 0 ? (info.i64Size, info.i64NumItems) : (0, 0);
    }

    /// <param name="drive">Drive root ("D:\\"), null = all drives</param>
    public static bool EmptyRecycleBin(out string? error, string? drive = null)
    {
        error = null;
        if (!OperatingSystem.IsWindows()) { error = "Windows only."; return false; }
        int hr = NativeMethods.SHEmptyRecycleBin(IntPtr.Zero, drive,
            NativeMethods.SHERB_NOCONFIRMATION | NativeMethods.SHERB_NOPROGRESSUI | NativeMethods.SHERB_NOSOUND);
        // E_UNEXPECTED = Recycle Bin already empty
        if (hr == 0 || unchecked((uint)hr) == 0x8000FFFF) { Log.Write("BIN  Recycle Bin emptied"); return true; }
        error = $"Error 0x{hr:X8}";
        return false;
    }

    private static class NativeMethods
    {
        public const uint FO_DELETE = 0x0003;
        public const ushort FOF_SILENT = 0x0004;
        public const ushort FOF_NOCONFIRMATION = 0x0010;
        public const ushort FOF_ALLOWUNDO = 0x0040;
        public const ushort FOF_NOERRORUI = 0x0400;
        public const ushort FOF_WANTNUKEWARNING = 0x4000;

        public const uint SHERB_NOCONFIRMATION = 0x00000001;
        public const uint SHERB_NOPROGRESSUI = 0x00000002;
        public const uint SHERB_NOSOUND = 0x00000004;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SHQUERYRBINFO
        {
            public uint cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        /// <summary>Deletes an opened file, also a read-only one; 0 or the error</summary>
        public static int Delete(Microsoft.Win32.SafeHandles.SafeFileHandle h)
        {
            uint flags = 0x1 | 0x2 | 0x10; // delete, POSIX semantics (gone at once), ignore read-only
            if (SetFileInformationByHandle(h, 21 /* FileDispositionInfoEx */, ref flags, sizeof(uint))) return 0;
            int error = Marshal.GetLastWin32Error();
            if (error is not (1 or 50 or 87)) return error;
            flags = 1; // FAT, exFAT and network drives know only the older way
            if (SetFileInformationByHandle(h, 4 /* FileDispositionInfo */, ref flags, 1)) return 0;
            error = Marshal.GetLastWin32Error();
            return error == 5 && DeleteReadOnly(h) ? 0 : error;
        }

        /// <summary>The older way refuses read-only files. The same open file is changed, not whatever has its name now</summary>
        private static bool DeleteReadOnly(Microsoft.Win32.SafeHandles.SafeFileHandle h)
        {
            const uint readOnly = 0x1, normal = 0x80;
            uint size = (uint)Marshal.SizeOf<BasicInfo>();
            if (!GetFileInformationByHandleEx(h, 0 /* FileBasicInfo */, out var info, size) || (info.Attributes & readOnly) == 0) return false;
            using var change = ReOpenFile(h, 0x100 /* write attributes */, 7, 0x00200000 /* OPEN_REPARSE_POINT */);
            if (change.IsInvalid) return false;
            var writable = new BasicInfo { Attributes = (info.Attributes & ~readOnly) is var a and not 0 ? a : normal }; // times of 0 stay as they are
            if (!SetFileInformationByHandle(change, 0, ref writable, size)) return false;
            uint delete = 1;
            if (SetFileInformationByHandle(h, 4, ref delete, 1)) return true;
            SetFileInformationByHandle(change, 0, ref info, size); // it stays, so as it was
            return false;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicInfo
        {
            public long Created, Accessed, Written, Changed;
            public uint Attributes;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, int infoClass, ref BasicInfo info, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle h, int infoClass, out BasicInfo info, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern Microsoft.Win32.SafeHandles.SafeFileHandle ReOpenFile(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint access, uint share, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, int infoClass, ref uint info, uint size);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);
    }
}
