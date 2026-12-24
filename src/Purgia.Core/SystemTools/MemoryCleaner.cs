using Purgia.Core.SystemTools;

namespace Purgia.Core.Memory;

/// <summary>
/// RAM cleaning on the mark-and-sweep principle. MARK: every process that must not be touched (Purgia itself, the kernel,
/// system and critical processes, services, the foreground window, busy, allocating and debugged processes) is protected;
/// the rest above 30 MB is a candidate. SWEEP: the working set of the confirmed candidates is trimmed (EmptyWorkingSet) -
/// their pages move to the standby / modified lists or the page file and Windows loads them back on demand.
/// Memory contents are never read or written, and nothing is cleaned without <see cref="MemoryCleanOptions.Confirmed"/>.
/// Thread-safe: scans and sweeps are serialized, the UI reads snapshots
/// </summary>
public sealed partial class MemoryCleaner
{
    /// <summary>Seconds between two scans, used for the leak detection windows</summary>
    public const int ScanIntervalSeconds = 2;

    private const int TrimTimeoutMs = 4000;     // watchdog for one process
    private const int SweepLimitSeconds = 45;   // watchdog for a whole cleaning
    private const int CooldownSeconds = 10;     // minimum pause between two cleanings
    private const int ProcessCooldownSeconds = 30;
    private const long SmallBytes = 30L << 20;

    private static readonly HashSet<string> Critical = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost",
        "dwm", "fontdrvhost", "explorer", "memcompression", "memory compression", "audiodg", "sihost", "ctfmon",
        "taskhostw", "runtimebroker", "searchhost", "searchindexer", "startmenuexperiencehost", "shellexperiencehost",
        "msmpeng", "nissrv", "securityhealthservice", "securityhealthsystray", "vmmem", "wudfhost", "spoolsv",
        "lsm", "conhost", "dllhost", "wmiprvse", "sgrmbroker", "textinputhost", "applicationframehost",
    };

    private readonly object _sync = new();
    private readonly Dictionary<int, ProcData> _procs = new();
    private readonly HashSet<string> _quarantine = new();
    private readonly int _me = Environment.ProcessId;
    private DateTime _lastCleanUtc = DateTime.MinValue;

    public MemoryCleaner()
    {
        IsAdmin = Admin.IsElevated;
        // needed for the modified / standby list commands; only an elevated token holds it
        PrivilegeOk = IsAdmin && MemoryNative.EnablePrivilege("SeProfileSingleProcessPrivilege");
        // needed to flush the system file cache
        QuotaPrivilegeOk = IsAdmin && MemoryNative.EnablePrivilege("SeIncreaseQuotaPrivilege");
    }

    /// <summary>Log lines of every step (called from the thread that does the work)</summary>
    public Action<string> Log { get; set; } = _ => { };

    public bool IsAdmin { get; }
    public bool PrivilegeOk { get; }

    public bool QuotaPrivilegeOk { get; }

    /// <summary>The modified / standby list commands and emptying all working sets can run</summary>
    public bool CanUseSystemLists => IsAdmin && PrivilegeOk;

    /// <summary>The system file cache can be flushed</summary>
    public bool CanFlushFileCache => IsAdmin && QuotaPrivilegeOk;

    /// <summary>Identical memory pages can be combined (Windows 10+)</summary>
    public bool CanCombinePages => CanUseSystemLists && OperatingSystem.IsWindowsVersionAtLeast(10);

    /// <summary>The registry cache can be flushed (Windows 8.1+)</summary>
    public bool CanFlushRegistry => IsAdmin && OperatingSystem.IsWindowsVersionAtLeast(6, 3);

    /// <summary>Memory Guard: skips busy, allocating and debugged processes, checks the process identity and a per-process cooldown</summary>
    public bool GuardEnabled { get; set; } = true;

    public static string Key(int pid, DateTime start) => pid + ":" + start.Ticks;

    public static MemoryStatus GetStatus() => MemoryNative.GetStatus();

    /// <summary>0 = OK, 1 = high (RAM or commit 85 % or more), 2 = critical (RAM 95 % or commit 93 % or more)</summary>
    public static int PressureLevel(uint loadPercent, double commitPercent) =>
        loadPercent >= 95 || commitPercent >= 93 ? 2 : loadPercent >= 85 || commitPercent >= 85 ? 1 : 0;

    public List<ProcSnapshot> Snapshot()
    {
        lock (_sync) return _procs.Values.Select(ToSnapshot).ToList();
    }

    private static ProcSnapshot ToSnapshot(ProcData p) => new(p.Pid, p.Name, p.Start, p.WorkingSet, p.Private, p.Cpu, p.CpuKnown, p.Handles,
        p.State, p.Reason, p.Warning, p.Category, p.Hard, p.Foreground, p.Seen, p.LastActive);
}
