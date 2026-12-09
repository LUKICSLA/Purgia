using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Purgia.Core.Memory;

/// <summary>System memory figures (GlobalMemoryStatusEx)</summary>
public readonly record struct MemoryStatus(uint LoadPercent, ulong TotalPhys, ulong AvailPhys, ulong CommitLimit, ulong CommitAvail)
{
    public ulong UsedPhys => TotalPhys - AvailPhys;

    /// <summary>Share of the commit limit (RAM + page file) that is promised to processes</summary>
    public double CommitPercent => CommitLimit == 0 ? 0 : 100.0 * (CommitLimit - CommitAvail) / CommitLimit;

    /// <summary>0 = OK, 1 = high, 2 = critical (overflow risk)</summary>
    public int PressureLevel => MemoryCleaner.PressureLevel(LoadPercent, CommitPercent);
}

/// <summary>Windows API used by the memory cleaner. Nothing here reads or writes the memory of other processes</summary>
internal static class MemoryNative
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;   // commit limit
        public ulong ullAvailPageFile;   // commit still available
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public long Luid;
        public uint Attributes;
    }

    public const uint ProcessQueryInformation = 0x0400;
    public const uint ProcessSetQuota = 0x0100;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EmptyWorkingSet(IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CheckRemoteDebuggerPresent(IntPtr process, [MarshalAs(UnmanagedType.Bool)] out bool present);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(int infoClass, IntPtr info, int length);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_COMBINE_INFORMATION_EX
    {
        public IntPtr Handle;
        public UIntPtr PagesCombined;
        public uint Flags;
    }

    [DllImport("ntdll.dll", EntryPoint = "NtSetSystemInformation")]
    private static extern int NtSetSystemCombine(int infoClass, ref MEMORY_COMBINE_INFORMATION_EX info, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSystemFileCacheSize(IntPtr minimum, IntPtr maximum, uint flags);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, ref int info, int length, out int returned);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValue(string? system, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, [MarshalAs(UnmanagedType.Bool)] bool disableAll,
        ref TOKEN_PRIVILEGES newState, int length, IntPtr previous, IntPtr returnLength);

    public static MemoryStatus GetStatus()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!OperatingSystem.IsWindows() || !GlobalMemoryStatusEx(ref m)) return default;
        return new MemoryStatus(m.dwMemoryLoad, m.ullTotalPhys, m.ullAvailPhys, m.ullTotalPageFile, m.ullAvailPageFile);
    }

    /// <summary>Enables a privilege in the token of this process (works only when it is elevated)</summary>
    public static bool EnablePrivilege(string name)
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var me = Process.GetCurrentProcess();
        if (!OpenProcessToken(me.Handle, 0x28 /* ADJUST_PRIVILEGES | QUERY */, out var token)) return false;
        try
        {
            var tp = new TOKEN_PRIVILEGES { PrivilegeCount = 1, Attributes = 2 /* SE_PRIVILEGE_ENABLED */ };
            if (!LookupPrivilegeValue(null, name, out tp.Luid)) return false;
            if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)) return false;
            return Marshal.GetLastWin32Error() == 0; // ERROR_NOT_ALL_ASSIGNED = the account does not hold it
        }
        finally { CloseHandle(token); }
    }

    // SystemMemoryListInformation (80) commands
    public const int EmptyWorkingSets = 2, FlushModifiedList = 3, PurgeStandbyList = 4, PurgeLowPriorityStandbyList = 5;

    /// <summary>SystemMemoryListInformation (80): one of the commands above. Returns an NTSTATUS</summary>
    public static int MemoryListCommand(int command)
    {
        var p = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(p, command);
            return NtSetSystemInformation(80, p, 4);
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    /// <summary>Drops the system file cache (min = max = -1 flushes it). Returns 0 or a Win32 error; needs SeIncreaseQuotaPrivilege</summary>
    public static int FlushFileCache() =>
        SetSystemFileCacheSize(new IntPtr(-1), new IntPtr(-1), 0) ? 0 : Marshal.GetLastWin32Error();

    /// <summary>SystemCombinePhysicalMemoryInformation (130, Windows 10+): merges identical memory pages. Returns an NTSTATUS</summary>
    public static int CombineMemoryPages(out long pagesCombined)
    {
        var info = new MEMORY_COMBINE_INFORMATION_EX();
        int st = NtSetSystemCombine(130, ref info, Marshal.SizeOf<MEMORY_COMBINE_INFORMATION_EX>());
        pagesCombined = (long)info.PagesCombined.ToUInt64();
        return st;
    }

    /// <summary>SystemRegistryReconciliationInformation (155, Windows 8.1+): writes the registry cache to disk. Returns an NTSTATUS</summary>
    public static int FlushRegistryCache() => NtSetSystemInformation(155, IntPtr.Zero, 0);

    /// <summary>ProcessBreakOnTermination (29): Windows marked the process critical - ending it causes a blue screen</summary>
    public static bool IsCriticalProcess(int pid)
    {
        var h = OpenProcess(ProcessQueryInformation, false, pid);
        if (h == IntPtr.Zero) return false;
        try
        {
            int v = 0;
            return NtQueryInformationProcess(h, 29, ref v, 4, out _) == 0 && v != 0;
        }
        finally { CloseHandle(h); }
    }

    public static bool IsDebugged(int pid)
    {
        var h = OpenProcess(ProcessQueryInformation, false, pid);
        if (h == IntPtr.Zero) return false;
        try { return CheckRemoteDebuggerPresent(h, out var d) && d; }
        finally { CloseHandle(h); }
    }

    public static int ForegroundPid()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        return (int)pid;
    }
}
