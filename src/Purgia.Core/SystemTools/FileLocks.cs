using System.Runtime.InteropServices;
using System.Text;

namespace Purgia.Core.SystemTools;

/// <summary>Application holding a file open</summary>
public sealed record LockingApp(int ProcessId, string Name, string? Service);

/// <summary>Which applications hold files open (Windows Restart Manager - the same source Windows uses for "file in use" dialogs)</summary>
public static class FileLocks
{
    /// <summary>Apps locking any of the files; empty when unknown or nothing locks them</summary>
    public static List<LockingApp> WhoLocks(IEnumerable<string> paths, int maxFiles = 1000)
    {
        var result = new Dictionary<int, LockingApp>();
        if (!OperatingSystem.IsWindows()) return new List<LockingApp>();
        var files = paths.Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase).Take(maxFiles).ToArray();
        if (files.Length == 0) return new List<LockingApp>();

        var key = new StringBuilder(Native.CCH_RM_SESSION_KEY + 1);
        if (Native.RmStartSession(out uint session, 0, key) != 0) return new List<LockingApp>();
        try
        {
            if (Native.RmRegisterResources(session, (uint)files.Length, files, 0, null, 0, null) != 0) return new List<LockingApp>();
            uint count = 0;
            Native.RM_PROCESS_INFO[]? info = null;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                int rc = Native.RmGetList(session, out uint needed, ref count, info, out _);
                if (rc == 0) break;
                if (rc != Native.ERROR_MORE_DATA) return new List<LockingApp>();
                count = needed;
                info = new Native.RM_PROCESS_INFO[needed];
            }
            if (info is null) return new List<LockingApp>();
            for (int i = 0; i < count && i < info.Length; i++)
            {
                var p = info[i];
                int pid = (int)p.Process.dwProcessId;
                if (pid == Environment.ProcessId) continue;
                var name = string.IsNullOrWhiteSpace(p.strAppName) ? ProcessName(pid) : p.strAppName;
                result.TryAdd(pid, new LockingApp(pid, name, string.IsNullOrWhiteSpace(p.strServiceShortName) ? null : p.strServiceShortName));
            }
        }
        finally { Native.RmEndSession(session); }
        return result.Values.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>"Chrome, Teams" - distinct app names</summary>
    public static string Describe(IEnumerable<LockingApp> apps) =>
        string.Join(", ", apps.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase));

    /// <summary>Process names of the locking apps (for closing them politely)</summary>
    public static List<string> ProcessNames(IEnumerable<LockingApp> apps)
    {
        var names = new List<string>();
        foreach (var a in apps.Where(a => a.Service is null))
        {
            var n = ProcessName(a.ProcessId);
            if (n.Length > 0 && !names.Contains(n, StringComparer.OrdinalIgnoreCase)) names.Add(n);
        }
        return names;
    }

    private static string ProcessName(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return p.ProcessName; }
        catch { return ""; }
    }

    private static class Native
    {
        public const int CCH_RM_SESSION_KEY = 32;
        public const int ERROR_MORE_DATA = 234;

        [StructLayout(LayoutKind.Sequential)]
        public struct RM_UNIQUE_PROCESS
        {
            public uint dwProcessId;
            public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct RM_PROCESS_INFO
        {
            public RM_UNIQUE_PROCESS Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
            public int ApplicationType;
            public uint AppStatus;
            public uint TSSessionId;
            [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        public static extern int RmStartSession(out uint session, int flags, StringBuilder key);

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        public static extern int RmRegisterResources(uint session, uint nFiles, string[] files, uint nApps, RM_UNIQUE_PROCESS[]? apps, uint nServices, string[]? services);

        [DllImport("rstrtmgr.dll")]
        public static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] RM_PROCESS_INFO[]? info, out uint rebootReasons);

        [DllImport("rstrtmgr.dll")]
        public static extern int RmEndSession(uint session);
    }
}
