using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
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
    internal const string ParkedSuffix = ".purgia-moving", ReturningSuffix = ".purgia-returning";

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
        if (PathSafety.FinalPath(dst) is { } real && PathSafety.FinalPath(src) is { } from && PathSafety.IsSameOrUnder(real, from)
            || PathSafety.IsSameOrUnder(dst, src)) return "The target cannot be inside the folder.";
        if (Directory.Exists(Path.Combine(dst, Path.GetFileName(src))) || File.Exists(Path.Combine(dst, Path.GetFileName(src))))
            return $"“{Path.Combine(dst, Path.GetFileName(src))}” already exists.";
        if (Leftover(src) is { } left) return left;
        return null;
    }

    /// <summary>The rest of an earlier move is where the folder has to be put aside; found out before everything is copied</summary>
    private static string? Leftover(string folder) => Directory.Exists(folder + ParkedSuffix)
        ? $"“{folder + ParkedSuffix}” is left over from an earlier move. Check that nothing in it is missing in the folder, delete it and try again."
        : null;

    /// <summary>A program's own folder inside Program Files (not Program Files itself) may be moved</summary>
    public static bool IsProgramFolder(string path)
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

    /// <summary>Size and date of everything that was copied, by its path inside the folder</summary>
    private sealed class Copied : Dictionary<string, (long Length, DateTime Written)>
    {
        public Copied() : base(StringComparer.Ordinal) { }

        /// <summary>The first thing that was changed, added or deleted since it was copied, or null</summary>
        public string? ChangedIn(string folder, CancellationToken ct)
        {
            int seen = 0;
            foreach (var e in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false }))
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetRelativePath(folder, e.FullName);
                e.Refresh(); // the folder listing can be behind
                if (!TryGetValue(name, out var c) || c != State(e)) return name;
                seen++;
            }
            return seen == Count ? null : "a deleted file";
        }

        public static (long, DateTime) State(FileSystemInfo e) => e is FileInfo f ? (f.Length, f.LastWriteTimeUtc) : (-1, default);
    }

    private static IOException Changed(string name) =>
        new($"The folder changed while it was being copied ({name}) - close the programs that use it and try again. Nothing was changed.");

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
        var parked = source + ParkedSuffix;
        bool rights = IsProgramFolder(source);
        // programs run with administrator rights from there too: nobody else may be able to exchange them
        if (rights && OperatingSystem.IsWindows()) ProtectedPath.CreateFolder(Path.GetDirectoryName(target)!);
        using var journal = MoveJournal.Start(back: false, source, target);
        bool swapped = false;
        try
        {
            onLine?.Invoke("Copying…");
            long done = 0;
            var copied = new Copied();
            CopyTree(source, target, "", copied, rights, ref done, size, progress, ct);
            onLine?.Invoke("Checking the copy…");
            var (copiedSize, copiedFiles) = Measure(target, ct);
            if (copiedSize != size || copiedFiles != files)
                throw new IOException($"The copy does not match ({copiedFiles:N0} of {files:N0} files) - nothing was changed.");

            // swap: the rename fails if a program has files of the folder open
            try { Directory.Move(source, parked); }
            catch (IOException ex) { throw new IOException("The folder is in use - close the programs that use it and try again. Nothing was changed. (" + ex.Message + ")"); }
            try
            {
                // nobody can write to it any more: what changed since it was copied would be lost with the original
                if (copied.ChangedIn(parked, ct) is { } name) throw Changed(name);
                CreateJunction(source, target);
            }
            catch
            {
                try { Directory.Move(parked, source); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new IOException($"The folder could not be put back ({ex.Message}). Nothing is lost - rename “{parked}” to “{source}”.");
                }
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
        ActivityStore.Count(ActivityCounter.FoldersMoved);
        ActivityStore.Count(ActivityCounter.BytesMoved, size);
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
        if (Leftover(m.Target) is { } left) throw new InvalidOperationException(left);
        var (size, files) = Measure(m.Target, ct);
        var free = new DriveInfo(Path.GetPathRoot(m.Original)!).AvailableFreeSpace;
        if (free < size + (512L << 20)) throw new IOException($"Not enough space to move it back: needs {ByteSize.Format(size)}, free {ByteSize.Format(free)}.");

        var temp = m.Original + ReturningSuffix;
        var parked = m.Target + ParkedSuffix;
        // rights from a folder everybody can change are not worth keeping, Program Files gives its own
        bool rights = IsProgramFolder(m.Original) && ProtectedPath.IsProtectedFolder(Path.GetDirectoryName(PathSafety.Normalize(m.Target))!);
        using var journal = MoveJournal.Start(back: true, m.Original, m.Target);
        long done = 0;
        try
        {
            var copied = new Copied();
            CopyTree(m.Target, temp, "", copied, rights, ref done, size, progress, ct);
            var (s2, f2) = Measure(temp, ct);
            if (s2 != size || f2 != files) throw new IOException("The copy does not match - nothing was changed.");
            // the rename fails if a program has files of the folder open
            try { Directory.Move(m.Target, parked); }
            catch (IOException ex) { throw new IOException("The folder is in use - close the programs that use it and try again. Nothing was changed. (" + ex.Message + ")"); }
            try
            {
                if (copied.ChangedIn(parked, ct) is { } name) throw Changed(name);
                RemoveLink(m.Original);
                try { Directory.Move(temp, m.Original); }
                catch
                {
                    CreateJunction(m.Original, m.Target);
                    throw;
                }
            }
            catch
            {
                Directory.Move(parked, m.Target);
                throw;
            }
        }
        catch
        {
            TryDeleteTree(temp); // the data is still in the target
            throw;
        }
        TryDeleteTree(parked);
        if (Directory.Exists(parked)) LiveLog.Warn($"The copy on the other drive could not be removed completely - delete “{parked}” later.");
        Log.Write($"MOVED BACK {m.Target} -> {m.Original}");
    }

    /// <summary>Removes only the junction, which points nowhere at that moment</summary>
    private static void RemoveLink(string link)
    {
        if (OperatingSystem.IsWindows()) Directory.Delete(link, false);
        else File.Delete(link);
    }

    private static void CopyTree(string from, string to, string inside, Copied copied, bool rights, ref long done, long total, IProgress<(long, long)>? progress, CancellationToken ct)
    {
        var dir = Directory.CreateDirectory(to);
        var src = new DirectoryInfo(from);
        if (rights) CopyRights(src, dir, top: inside.Length == 0);
        foreach (var f in src.EnumerateFiles())
        {
            ct.ThrowIfCancellationRequested();
            var dest = Path.Combine(to, f.Name);
            f.Refresh(); // before the copy: a later change has to be noticed
            copied[Path.Combine(inside, f.Name)] = Copied.State(f);
            f.CopyTo(dest, false);
            if (rights) CopyRights(f, new FileInfo(dest), top: false);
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
            copied[Path.Combine(inside, d.Name)] = Copied.State(d);
            CopyTree(d.FullName, Path.Combine(to, d.Name), Path.Combine(inside, d.Name), copied, rights, ref done, total, progress, ct);
        }
        dir.LastWriteTimeUtc = src.LastWriteTimeUtc;
    }

    /// <summary>Who may read and change it. The top folder gets everything it had, also what came from Program Files;
    /// below it only what was set there itself (some programs let users write into one of their folders)</summary>
    private static void CopyRights(FileSystemInfo from, FileSystemInfo to, bool top)
    {
        if (!OperatingSystem.IsWindows()) return;
        FileSystemSecurity security = from is DirectoryInfo d ? d.GetAccessControl(AccessControlSections.Access) : ((FileInfo)from).GetAccessControl(AccessControlSections.Access);
        if (!top && !security.AreAccessRulesProtected && security.GetAccessRules(true, false, typeof(SecurityIdentifier)).Count == 0) return;
        FileSystemSecurity copy = from is DirectoryInfo ? new DirectorySecurity() : new FileSecurity();
        copy.SetSecurityDescriptorSddlForm(security.GetSecurityDescriptorSddlForm(AccessControlSections.Access), AccessControlSections.Access);
        if (top) copy.SetAccessRuleProtection(isProtected: true, preserveInheritance: true);
        if (to is DirectoryInfo folder) folder.SetAccessControl((DirectorySecurity)copy);
        else ((FileInfo)to).SetAccessControl((FileSecurity)copy);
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
