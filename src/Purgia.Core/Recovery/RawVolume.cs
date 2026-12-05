using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Purgia.Core.Util;

namespace Purgia.Core.Recovery;

/// <summary>Unknown/damaged file system - deep scan only</summary>
public sealed class RawVolume : RecoveryVolume
{
    internal RawVolume(SafeFileHandle handle, string source, bool owns, bool isImageFile)
        : base(handle, source, owns, isImageFile) { }

    public override string FileSystem => "RAW";
    public override bool SupportsQuickScan => false;

    protected override void Init()
    {
        long length = (IsImageFile ? RandomAccess.GetLength(Handle) : DeviceLength()) - BaseOffset;
        BytesPerSector = 512;
        ClusterSize = 512; // files may start at any sector when the cluster size is unknown
        TotalSectors = length / BytesPerSector;
        TotalClusters = TotalSectors;
        DataOffset = 0;
        if (TotalClusters <= 0) throw new InvalidDataException("The size of the volume cannot be determined.");
    }

    protected override void LoadBitmap() => Bitmap ??= Array.Empty<byte>(); // unknown - every sector is examined

    public override List<DeletedFile> Scan(RecoveryProgress progress, CancellationToken ct, int maxResults = 250_000)
    {
        LiveLog.Warn($"{Source}: the file system is unknown or damaged – file names cannot be read. Use the deep scan.");
        return new List<DeletedFile>();
    }

    private long DeviceLength()
    {
        try
        {
            long len = RandomAccess.GetLength(Handle);
            if (len > 0) return len;
        }
        catch { }
        if (!OperatingSystem.IsWindows()) return 0;
        if (!DeviceIoControl(Handle, IOCTL_DISK_GET_LENGTH_INFO, IntPtr.Zero, 0, out long length, 8, out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return length;
    }

    private const uint IOCTL_DISK_GET_LENGTH_INFO = 0x0007405C;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, int inSize, out long outBuf, int outSize, out int returned, IntPtr overlapped);
}
