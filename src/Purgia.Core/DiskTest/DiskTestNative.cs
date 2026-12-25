using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Purgia.Core.DiskTest;

/// <summary>Win32 calls of the surface test (disks, partitions, volumes, raw reads)</summary>
internal static class DiskTestNative
{
    public const uint GENERIC_READ = 0x80000000;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint FILE_SHARE_READ_WRITE = 0x3;
    public const uint OPEN_EXISTING = 3;
    public const uint FILE_FLAG_NO_BUFFERING = 0x20000000;
    public const uint FILE_FLAG_WRITE_THROUGH = 0x80000000;

    public const uint IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x000700A0;
    public const uint IOCTL_DISK_GET_DRIVE_LAYOUT_EX = 0x00070050;
    public const uint IOCTL_DISK_VERIFY = 0x00070014;
    public const uint IOCTL_DISK_UPDATE_PROPERTIES = 0x00070140;
    public const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    public const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;
    public const uint FSCTL_LOOKUP_STREAM_FROM_CLUSTER = 0x000901FC;
    public const uint FSCTL_GET_VOLUME_BITMAP = 0x0009006F;
    public const uint FSCTL_ALLOW_EXTENDED_DASD_IO = 0x00090083;

    public const int ERROR_FILE_NOT_FOUND = 2;
    public const int ERROR_INSUFFICIENT_BUFFER = 122;
    public const int ERROR_MORE_DATA = 234;
    public const int ERROR_NO_MORE_FILES = 18;

    /// <summary>Opens a device or volume; access 0 = only queries (no admin needed)</summary>
    public static SafeFileHandle Open(string path, uint access, uint flags = 0) =>
        CreateFile(path, access, FILE_SHARE_READ_WRITE, IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);

    /// <summary>DeviceIoControl into a growing buffer; null when the call fails</summary>
    public static byte[]? Query(SafeFileHandle h, uint code, byte[]? input = null, int initial = 4096, int max = 4 << 20)
    {
        for (int size = initial; size <= max; size *= 4)
        {
            var output = new byte[size];
            if (DeviceIoControl(h, code, input, input?.Length ?? 0, output, size, out int returned, IntPtr.Zero))
                return returned == size ? output : output.AsSpan(0, returned).ToArray();
            int err = Marshal.GetLastWin32Error();
            if (err is not (ERROR_INSUFFICIENT_BUFFER or ERROR_MORE_DATA)) return null;
        }
        return null;
    }

    /// <summary>STORAGE_PROPERTY_QUERY for a standard property</summary>
    public static byte[]? StorageProperty(SafeFileHandle h, int propertyId)
    {
        var q = new byte[12];
        BitConverter.TryWriteBytes(q.AsSpan(0), propertyId);
        return Query(h, IOCTL_STORAGE_QUERY_PROPERTY, q, 1024, 64 * 1024);
    }

    public static Win32Exception LastError() => new(Marshal.GetLastWin32Error());

    // ------------------------------------------------------------------ volumes

    /// <summary>All volume GUID paths ("\\?\Volume{…}\"), also those without a drive letter</summary>
    public static List<string> VolumeNames()
    {
        var list = new List<string>();
        var sb = new StringBuilder(260);
        var h = FindFirstVolume(sb, sb.Capacity);
        if (h == new IntPtr(-1)) return list;
        try
        {
            do list.Add(sb.ToString());
            while (FindNextVolume(h, sb, sb.Capacity));
        }
        finally { FindVolumeClose(h); }
        return list;
    }

    /// <summary>Mount points of a volume ("C:\", "D:\Mount\Data\")</summary>
    public static List<string> VolumePaths(string volumeName)
    {
        var buf = new char[1024];
        if (!GetVolumePathNamesForVolumeName(volumeName, buf, buf.Length, out int len)) return new List<string>();
        return new string(buf, 0, Math.Max(0, len)).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    /// <summary>File system name and label of a mounted volume</summary>
    public static (string? FileSystem, string? Label) VolumeInformation(string root)
    {
        var label = new StringBuilder(261);
        var fs = new StringBuilder(261);
        return GetVolumeInformation(root, label, label.Capacity, out _, out _, out _, fs, fs.Capacity)
            ? (fs.ToString(), label.Length == 0 ? null : label.ToString())
            : (null, null);
    }

    public static bool ClusterSize(string root, out int clusterSize)
    {
        clusterSize = 0;
        if (!GetDiskFreeSpace(root, out uint spc, out uint bps, out _, out _)) return false;
        clusterSize = (int)(spc * bps);
        return clusterSize > 0;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[]? inBuf, int inSize, byte[]? outBuf, int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "FindFirstVolumeW")]
    private static extern IntPtr FindFirstVolume(StringBuilder name, int length);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "FindNextVolumeW")]
    private static extern bool FindNextVolume(IntPtr h, StringBuilder name, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FindVolumeClose(IntPtr h);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetVolumePathNamesForVolumeNameW")]
    private static extern bool GetVolumePathNamesForVolumeName(string volumeName, [Out] char[] buffer, int length, out int returned);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetVolumeInformationW")]
    private static extern bool GetVolumeInformation(string root, StringBuilder label, int labelSize, out uint serial, out uint maxComponent, out uint flags, StringBuilder fs, int fsSize);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetDiskFreeSpaceW")]
    private static extern bool GetDiskFreeSpace(string root, out uint sectorsPerCluster, out uint bytesPerSector, out uint freeClusters, out uint totalClusters);

    [DllImport("kernel32.dll")]
    public static extern uint GetOEMCP();
}
