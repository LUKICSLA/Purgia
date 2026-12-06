using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Purgia.Core.Util;

namespace Purgia.Core.IO;

/// <summary>A folder Purgia moved; the original path is a junction pointing to <see cref="Target"/></summary>
public sealed class MovedFolder
{
    public string Original { get; set; } = "";
    public string Target { get; set; } = "";
    public long Size { get; set; }
    public DateTime MovedUtc { get; set; }
}

/// <summary>Moves a big folder to another drive and leaves a junction in its place - programs keep using the old path</summary>
public static class FolderMover
{
    /// <summary>Why the move is not allowed, or null</summary>
    public static string? Refusal(string source, string targetParent, bool allowSameDrive = false)
    {
        string src, dst;
        try { src = PathSafety.Normalize(source); dst = PathSafety.Normalize(targetParent); }
        catch { return "The path is not valid."; }
        if (!Directory.Exists(src)) return "The folder does not exist.";
        if (new DirectoryInfo(src).LinkTarget is not null || (File.GetAttributes(src) & FileAttributes.ReparsePoint) != 0)
            return "The folder is already a link to another place.";
        if (PathSafety.IsProtectedDirectory(src) || PathSafety.IsInSystemArea(src) && !IsProgramFolder(src))
            return "System and profile folders (Windows, Users, Documents...) cannot be moved this way.";
        if (!allowSameDrive && string.Equals(Path.GetPathRoot(src), Path.GetPathRoot(dst), StringComparison.OrdinalIgnoreCase))
            return "Choose a different drive than the one the folder is on.";
        if (PathSafety.IsSameOrUnder(dst, src)) return "The target cannot be inside the folder.";
        if (Directory.Exists(Path.Combine(dst, Path.GetFileName(src))) || File.Exists(Path.Combine(dst, Path.GetFileName(src))))
            return $"“{Path.Combine(dst, Path.GetFileName(src))}” already exists.";
        return null;
    }

    /// <summary>A program's own folder inside Program Files (not Program Files itself) may be moved</summary>
    private static bool IsProgramFolder(string path)
    {
        foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
            if (pf.Length > 0 && PathSafety.IsSameOrUnder(path, pf) && !string.Equals(PathSafety.Normalize(path), PathSafety.Normalize(pf), StringComparison.OrdinalIgnoreCase)
                && !path.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public static (long Size, int Files) Measure(string folder, CancellationToken ct)
    {
        long size = 0;
        int files = 0;
        foreach (var f in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false }))
        {
            ct.ThrowIfCancellationRequested();
            size += new FileInfo(f).Length;
            files++;
        }
        return (size, files);
    }

    /// <summary>Copy, verify, swap the original for a junction, delete the original; any failure before the swap leaves everything as it was</summary>
    public static MovedFolder Move(string source, string targetParent, IProgress<(long Done, long Total)>? progress, Action<string>? onLine, CancellationToken ct,
        bool allowSameDrive = false)
    {
        source = PathSafety.Normalize(source);
        if (Refusal(source, targetParent, allowSameDrive) is { } why) throw new InvalidOperationException(why);
        var target = Path.Combine(PathSafety.Normalize(targetParent), Path.GetFileName(source));
        var (size, files) = Measure(source, ct);
        var free = new DriveInfo(Path.GetPathRoot(target)!).AvailableFreeSpace;
        if (free < size + (512L << 20)) throw new IOException($"Not enough space on the target drive: needs {ByteSize.Format(size)}, free {ByteSize.Format(free)}.");

        LiveLog.Section($"Moving {source} → {target} ({ByteSize.Format(size)}, {files:N0} files)");
        var parked = source + ".purgia-moving";
        bool swapped = false;
        try
        {
            onLine?.Invoke("Copying…");
            long done = 0;
            CopyTree(source, target, ref done, size, progress, ct);
            onLine?.Invoke("Checking the copy…");
            var (copiedSize, copiedFiles) = Measure(target, ct);
            if (copiedSize != size || copiedFiles != files)
                throw new IOException($"The copy does not match ({copiedFiles:N0} of {files:N0} files) - nothing was changed.");

            // swap: the rename fails if a program has files of the folder open
            try { Directory.Move(source, parked); }
            catch (IOException ex) { throw new IOException("The folder is in use - close the programs that use it and try again. Nothing was changed. (" + ex.Message + ")"); }
            try { CreateJunction(source, target); }
            catch
            {
                Directory.Move(parked, source);
                throw;
            }
            swapped = true;
        }
        catch
        {
            if (!swapped) TryDeleteTree(target); // the partial copy
            throw;
        }

        onLine?.Invoke("Removing the original…");
        try { DeleteTree(parked); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LiveLog.Warn($"The original could not be removed completely ({ex.Message}) - delete “{parked}” later.");
        }
        Log.Write($"MOVED {source} -> {target} ({size} B)");
        LiveLog.Done($"Moved {ByteSize.Format(size)} to {target}; {source} now points there");
        return new MovedFolder { Original = source, Target = target, Size = size, MovedUtc = DateTime.UtcNow };
    }

    /// <summary>Copies the folder back and removes the junction</summary>
    public static void MoveBack(MovedFolder m, IProgress<(long Done, long Total)>? progress, CancellationToken ct)
    {
        var link = new DirectoryInfo(m.Original);
        if (!link.Exists || link.LinkTarget is null && (link.Attributes & FileAttributes.ReparsePoint) == 0)
            throw new InvalidOperationException($"“{m.Original}” is not a link any more - nothing to move back.");
        if (!Directory.Exists(m.Target)) throw new DirectoryNotFoundException($"The moved folder “{m.Target}” is missing (is the drive connected?).");
        var (size, files) = Measure(m.Target, ct);
        var free = new DriveInfo(Path.GetPathRoot(m.Original)!).AvailableFreeSpace;
        if (free < size + (512L << 20)) throw new IOException($"Not enough space to move it back: needs {ByteSize.Format(size)}, free {ByteSize.Format(free)}.");

        var temp = m.Original + ".purgia-returning";
        long done = 0;
        try
        {
            CopyTree(m.Target, temp, ref done, size, progress, ct);
            var (s2, f2) = Measure(temp, ct);
            if (s2 != size || f2 != files) throw new IOException("The copy does not match - nothing was changed.");
            Directory.Delete(m.Original, false); // removes only the junction
            Directory.Move(temp, m.Original);
        }
        catch
        {
            if (Directory.Exists(temp) && Directory.Exists(m.Original)) TryDeleteTree(temp);
            throw;
        }
        TryDeleteTree(m.Target);
        Log.Write($"MOVED BACK {m.Target} -> {m.Original}");
    }

    private static void CopyTree(string from, string to, ref long done, long total, IProgress<(long, long)>? progress, CancellationToken ct)
    {
        var dir = Directory.CreateDirectory(to);
        var src = new DirectoryInfo(from);
        foreach (var f in src.EnumerateFiles())
        {
            ct.ThrowIfCancellationRequested();
            var dest = Path.Combine(to, f.Name);
            f.CopyTo(dest, false);
            File.SetLastWriteTimeUtc(dest, f.LastWriteTimeUtc);
            File.SetCreationTimeUtc(dest, f.CreationTimeUtc);
            File.SetAttributes(dest, f.Attributes & ~FileAttributes.ReparsePoint);
            done += f.Length;
            progress?.Report((done, total));
        }
        foreach (var d in src.EnumerateDirectories())
        {
            if ((d.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"“{d.FullName}” is a link - folders with links inside cannot be moved safely.");
            CopyTree(d.FullName, Path.Combine(to, d.Name), ref done, total, progress, ct);
        }
        dir.LastWriteTimeUtc = src.LastWriteTimeUtc;
    }

    /// <summary>Recursive delete that also removes read-only files</summary>
    private static void DeleteTree(string path)
    {
        foreach (var f in Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
        {
            var a = File.GetAttributes(f);
            if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, a & ~FileAttributes.ReadOnly);
        }
        Directory.Delete(path, true);
    }

    private static void TryDeleteTree(string path)
    {
        try { if (Directory.Exists(path)) DeleteTree(path); } catch { }
    }

    // ------------------------------------------------------------------ junction

    /// <summary>NTFS junction (works without admin rights); a symbolic link on other systems</summary>
    public static void CreateJunction(string link, string target)
    {
        target = Path.GetFullPath(target);
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }
        Directory.CreateDirectory(link);
        try
        {
            using var h = CreateFile(link, 0x40000000 /* GENERIC_WRITE */, 0, IntPtr.Zero, 3, 0x02000000 | 0x00200000 /* BACKUP_SEMANTICS | OPEN_REPARSE_POINT */, IntPtr.Zero);
            if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            var subst = Encoding.Unicode.GetBytes(@"\??\" + target);
            var print = Encoding.Unicode.GetBytes(target);
            int pathBytes = subst.Length + 2 + print.Length + 2;
            var buf = new byte[8 + 8 + pathBytes];
            BitConverter.GetBytes(0xA0000003u).CopyTo(buf, 0);              // IO_REPARSE_TAG_MOUNT_POINT
            BitConverter.GetBytes((ushort)(8 + pathBytes)).CopyTo(buf, 4);  // ReparseDataLength
            BitConverter.GetBytes((ushort)0).CopyTo(buf, 8);                // SubstituteNameOffset
            BitConverter.GetBytes((ushort)subst.Length).CopyTo(buf, 10);
            BitConverter.GetBytes((ushort)(subst.Length + 2)).CopyTo(buf, 12); // PrintNameOffset
            BitConverter.GetBytes((ushort)print.Length).CopyTo(buf, 14);
            subst.CopyTo(buf, 16);
            print.CopyTo(buf, 16 + subst.Length + 2);
            if (!DeviceIoControl(h, 0x000900A4 /* FSCTL_SET_REPARSE_POINT */, buf, buf.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch
        {
            try { Directory.Delete(link); } catch { }
            throw;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inSize, IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);
}
