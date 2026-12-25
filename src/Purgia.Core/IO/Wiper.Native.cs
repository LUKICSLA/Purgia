using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Purgia.Core.IO;

public static partial class Wiper
{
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
            using var h = CreateFile(path, 0xC0000000, 7, IntPtr.Zero, 3, 0x02000000 /* folders too */, IntPtr.Zero);
            if (h.IsInvalid) return;
            short none = 0;
            DeviceIoControl(h, FSCTL_SET_COMPRESSION, ref none, 2, IntPtr.Zero, 0, out _, IntPtr.Zero);
        }

        /// <summary>Compressed with "compact /exe"; such a file has no attribute that would tell</summary>
        public static bool IsPacked(string path)
        {
            try { return WofIsExternalFile(path, out bool external, out _, IntPtr.Zero, IntPtr.Zero) == 0 && external; }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; } // before Windows 8.1
        }

        [DllImport("wofapi.dll", CharSet = CharSet.Unicode)]
        private static extern int WofIsExternalFile(string path, [MarshalAs(UnmanagedType.Bool)] out bool external, out uint provider, IntPtr info, IntPtr infoSize);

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
