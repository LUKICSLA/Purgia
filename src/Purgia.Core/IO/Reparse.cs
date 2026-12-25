using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Purgia.Core.IO;

/// <summary>What the "reparse point" attribute of a file or folder stands for</summary>
public enum ReparseKind
{
    None,
    /// <summary>Symbolic link or junction: the content belongs to another place</summary>
    Link,
    /// <summary>In a OneDrive, Dropbox or iCloud folder; the content is here once it is downloaded</summary>
    Cloud,
    /// <summary>Windows keeps the content somewhere else (e.g. deduplication), or it could not be found out</summary>
    Other,
}

public static class Reparse
{
    // online-only or only partly downloaded: opening or reading it asks the cloud for the content
    private const FileAttributes Recall = (FileAttributes)(0x00040000 | 0x00400000) | FileAttributes.Offline;

    /// <summary>Tests: stands in for Windows</summary>
    internal static Func<string, uint?>? TestTag { get; set; }

    public static ReparseKind KindOf(string path, FileAttributes attributes)
    {
        if (!SafeWalker.IsReparsePoint(attributes)) return ReparseKind.None;
        if (TestTag?.Invoke(path) is { } test) return FromTag(test);
        if (!OperatingSystem.IsWindows()) return ReparseKind.Link;
        return ReadTag(path) is { } tag ? FromTag(tag) : ReparseKind.Other;
    }

    internal static ReparseKind FromTag(uint tag) =>
        (tag & 0xFFFF0FFF) == 0x9000001A ? ReparseKind.Cloud  // IO_REPARSE_TAG_CLOUD, _1 to _F
        : (tag & 0x20000000) != 0 ? ReparseKind.Link          // "name surrogate": it stands for another file or folder
        : ReparseKind.Other;

    /// <summary>The whole content of the cloud file is on this PC</summary>
    public static bool IsDownloaded(FileAttributes attributes) => (attributes & Recall) == 0;

    /// <summary>A folder that is only looked at and unlinked, never entered</summary>
    public static bool IsLinkedDirectory(string path)
    {
        try { return KindOf(path, File.GetAttributes(path)) is ReparseKind.Link or ReparseKind.Other; }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { return false; }
    }

    private static uint? ReadTag(string path)
    {
        using var h = FindFirstFile(PathSafety.LongName(Path.GetFullPath(path)), out var data);
        return h.IsInvalid ? null : data.Reserved0;
    }

    private sealed class FindHandle() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => FindClose(handle);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FindData
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint SizeHigh, SizeLow, Reserved0, Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string ShortName;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "FindFirstFileW")]
    private static extern FindHandle FindFirstFile(string name, out FindData data);

    [DllImport("kernel32.dll")]
    private static extern bool FindClose(IntPtr handle);
}
