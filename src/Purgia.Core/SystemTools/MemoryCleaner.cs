using System.Diagnostics;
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
public sealed class MemoryCleaner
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

    // ------------------------------------------------------------ MARK

    /// <summary>Reads all processes and classifies them (protected / candidate / small, warnings)</summary>
    public void Scan()
    {
        lock (_sync) ScanCore();
    }

    private void ScanCore()
    {
        var seen = new HashSet<int>();
        int fg = MemoryNative.ForegroundPid();
        var nowUtc = DateTime.UtcNow;

        foreach (var p in Process.GetProcesses())
        {
            try
            {
                int id = p.Id;
                seen.Add(id);
                var start = DateTime.MinValue;
                try { start = p.StartTime; } catch (Exception ex) when (IsProcessError(ex)) { }
                if (!_procs.TryGetValue(id, out var pi) || (start != DateTime.MinValue && pi.Start != start))
                {
                    pi = new ProcData { Pid = id, Start = start, Seen = DateTime.Now };
                    _procs[id] = pi;
                }
                pi.Name = p.ProcessName;
                pi.Category = ProcessCategories.Of(pi.Name);
                try { pi.WorkingSet = p.WorkingSet64; pi.Private = p.PrivateMemorySize64; }
                catch (Exception ex) when (IsProcessError(ex)) { continue; }
                try { pi.Handles = p.HandleCount; } catch (Exception ex) when (IsProcessError(ex)) { }

                try
                {
                    var cpu = p.TotalProcessorTime;
                    if (pi.HasCpu)
                    {
                        double dt = (nowUtc - pi.LastTimeUtc).TotalSeconds;
                        if (dt > 0) pi.Cpu = (cpu - pi.LastCpu).TotalSeconds / dt / Environment.ProcessorCount * 100.0;
                        if (pi.Cpu >= 0.5) { pi.IdleTicks = 0; pi.LastActive = DateTime.Now; }
                        else pi.IdleTicks++;
                    }
                    pi.LastCpu = cpu;
                    pi.LastTimeUtc = nowUtc;
                    pi.HasCpu = true;
                    pi.CpuKnown = true;
                }
                catch (Exception ex) when (IsProcessError(ex)) { pi.CpuKnown = false; }

                pi.History.Add(pi.Private);
                if (pi.History.Count > 90) pi.History.RemoveAt(0);

                try { pi.HasWindow = p.MainWindowHandle != IntPtr.Zero; pi.Hung = pi.HasWindow && !p.Responding; }
                catch (Exception ex) when (IsProcessError(ex)) { }
                try { pi.Session = p.SessionId; } catch (Exception ex) when (IsProcessError(ex)) { }
                pi.Foreground = fg == id;
                if (pi.Foreground) pi.LastActive = DateTime.Now;

                // blue-screen safety: processes Windows flagged as critical (checked once per process)
                if (!pi.CritChecked && pi.Session != 0 && id != _me)
                {
                    pi.IsCritical = MemoryNative.IsCriticalProcess(id);
                    pi.CritChecked = true;
                }

                Classify(pi);
                if (GuardEnabled && pi.State == ProcState.Candidate && MemoryNative.IsDebugged(id))
                {
                    pi.State = ProcState.Protected;
                    pi.Reason = "debugger attached";
                }
            }
            catch (Exception ex) when (IsProcessError(ex)) { }
            finally { p.Dispose(); }
        }

        foreach (var dead in _procs.Keys.Where(k => !seen.Contains(k)).ToList()) _procs.Remove(dead);
    }

    private static bool IsProcessError(Exception ex) =>
        ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or ArgumentException;

    private void Classify(ProcData pi)
    {
        pi.Reason = "";
        pi.Warning = "";
        pi.Hard = false;
        long grow = pi.History.Count >= 2 ? pi.History[^1] - pi.History[^2] : 0;

        // hard protections: never trimmed, never ended - whatever the settings
        if (pi.Pid == _me) { pi.Reason = "Purgia itself"; pi.Hard = true; }
        else if (pi.Pid <= 4) { pi.Reason = "kernel / system"; pi.Hard = true; }
        else if (Critical.Contains(pi.Name)) { pi.Reason = "system process"; pi.Hard = true; }
        else if (pi.IsCritical) { pi.Reason = "critical process (blue-screen risk)"; pi.Hard = true; }
        else if (pi.Session == 0) { pi.Reason = "service (session 0)"; pi.Hard = true; }
        // soft protections: based on activity, Memory Guard can relax them
        else if (_quarantine.Contains(pi.Key)) pi.Reason = "quarantined (access error / stuck)";
        else if (pi.Foreground) pi.Reason = "active window";
        else if (!pi.CpuKnown) pi.Reason = "no access";
        else if (GuardEnabled && (pi.Cpu >= 1.5 || pi.IdleTicks < 3)) pi.Reason = "busy (CPU)";
        else if (GuardEnabled && grow > 4L << 20) pi.Reason = "allocating memory now";

        pi.State = pi.Reason.Length > 0 ? ProcState.Protected : pi.WorkingSet < SmallBytes ? ProcState.Small : ProcState.Candidate;

        // suspicious states: memory leak, stuck application, handle overflow, stale data
        var leak = DetectLeak(pi.History, 30, 40, 3) ?? DetectLeak(pi.History, 90, 100, 8);
        if (leak is not null) pi.Warning = leak;
        else if (pi.Hung) pi.Warning = "Not responding (stuck application)";
        else if (pi.Handles >= 20000) pi.Warning = $"Possible handle overflow: {pi.Handles:N0} open handles";
        else if (pi.IdleTicks >= 150 && pi.WorkingSet >= 150L << 20 && !pi.HasWindow && pi.State == ProcState.Candidate)
            pi.Warning = "Idle data (inactive for 5+ minutes)";
    }

    /// <summary>
    /// Private memory grew by at least <paramref name="minGrowthMb"/> over the last <paramref name="window"/> samples,
    /// rose in at least 60 % of the steps and fell at most <paramref name="maxDown"/> times; null = no leak
    /// </summary>
    public static string? DetectLeak(IReadOnlyList<long> history, int window, long minGrowthMb, int maxDown)
    {
        int n = history.Count;
        if (n < window) return null;
        int s = n - window, up = 0, down = 0;
        for (int i = s + 1; i < n; i++)
        {
            if (history[i] > history[i - 1]) up++;
            else if (history[i] < history[i - 1]) down++;
        }
        long growth = history[n - 1] - history[s];
        if (growth >= minGrowthMb << 20 && down <= maxDown && up >= window * 6 / 10)
            return $"Possible memory leak: +{growth >> 20} MB in {(window - 1) * ScanIntervalSeconds} s without release";
        return null;
    }

    /// <summary>Sum of the working sets of all candidates - an upper estimate of what a full cleaning frees</summary>
    public long EstimateReclaimable()
    {
        lock (_sync) return _procs.Values.Where(p => p.State == ProcState.Candidate).Sum(p => p.WorkingSet);
    }

    // ------------------------------------------------------------ pre-flight checks

    /// <summary>Safety checks before every cleaning; a Blocked item stops it. <paramref name="only"/> = the selected process keys</summary>
    public List<PreflightItem> Preflight(MemoryCleanOptions o, IReadOnlySet<string> only)
    {
        lock (_sync) return PreflightCore(o, only);
    }

    private List<PreflightItem> PreflightCore(MemoryCleanOptions o, IReadOnlySet<string> only)
    {
        var l = new List<PreflightItem>();
        var m = MemoryNative.GetStatus();
        double commit = m.CommitPercent;

        double since = (DateTime.UtcNow - _lastCleanUtc).TotalSeconds;
        l.Add(since < CooldownSeconds
            ? new PreflightItem(PreflightLevel.Blocked, $"Cooldown: wait {(int)(CooldownSeconds - since) + 1} s before the next cleaning.")
            : new PreflightItem(PreflightLevel.Ok, "Cooldown elapsed."));

        l.Add(commit >= 93 ? new PreflightItem(PreflightLevel.Blocked, $"Commit charge is {commit:F0} %: the page file is almost full (system overflow risk).")
            : commit >= 85 ? new PreflightItem(PreflightLevel.Warning, $"Commit charge is high ({commit:F0} %).")
            : new PreflightItem(PreflightLevel.Ok, $"Commit charge {commit:F0} %: healthy."));

        if (m.CommitAvail < 512UL << 20)
            l.Add(new PreflightItem(PreflightLevel.Blocked, $"Only {m.CommitAvail >> 20} MB of commit headroom left (overflow risk)."));

        if (o.ModifiedList && commit >= 80)
            l.Add(new PreflightItem(PreflightLevel.Blocked, "Flushing the modified list writes pages to the page file; it is blocked above 80 % commit."));
        if (o.AllWorkingSets && commit >= 80)
            l.Add(new PreflightItem(PreflightLevel.Blocked, "Emptying all working sets moves pages to the page file; it is blocked above 80 % commit."));

        if (o.WorkingSets)
        {
            int valid = 0, prot = 0;
            long bytes = 0;
            foreach (var p in _procs.Values.Where(p => only.Contains(p.Key)))
            {
                if (p.State == ProcState.Protected) prot++;
                else { valid++; bytes += p.WorkingSet; }
            }
            l.Add(valid == 0
                ? new PreflightItem(PreflightLevel.Blocked, "No valid (unprotected) application is selected.")
                : new PreflightItem(PreflightLevel.Ok, $"{valid} application(s) selected, about {bytes >> 20} MB of working set."));
            if (prot > 0)
                l.Add(new PreflightItem(PreflightLevel.Warning, $"{prot} selected process(es) are protected now and will be skipped."));
        }

        if ((o.ModifiedList || o.StandbyList) && !CanUseSystemLists)
            l.Add(new PreflightItem(PreflightLevel.Warning, "Modified / standby list operations need administrator rights and will be skipped."));
        if (o.Deep)
        {
            if (!IsAdmin)
                l.Add(new PreflightItem(PreflightLevel.Warning, "Deep cleaning needs administrator rights and will be skipped."));
            if (o.AllWorkingSets)
                l.Add(new PreflightItem(PreflightLevel.Warning, "All working sets are emptied - Windows and services too. The PC can be slow for a minute while pages are loaded back."));
            if (o.FullStandbyList || o.FileCache)
                l.Add(new PreflightItem(PreflightLevel.Warning, "The file cache is dropped - files and applications are read from disk again for a while."));
        }
        if (!GuardEnabled)
            l.Add(new PreflightItem(PreflightLevel.Warning, "Memory Guard is OFF: busy processes may be trimmed."));
        l.Add(new PreflightItem(PreflightLevel.Ok, "Critical system processes (blue-screen risk) are always excluded."));
        return l;
    }

    // ------------------------------------------------------------ SWEEP

    /// <summary>Trims the selected processes (by key) and runs the chosen system operations; refuses to run unconfirmed</summary>
    public SweepResult Sweep(MemoryCleanOptions o, IReadOnlySet<string> only, CancellationToken ct = default)
    {
        var r = new SweepResult { Time = DateTime.Now, Options = o };
        if (!o.Confirmed)
        {
            r.Aborted = true;
            r.AbortReason = "Cleaning was not confirmed by the user.";
            Log("[SAFETY] Refused: " + r.AbortReason);
            return r;
        }

        lock (_sync)
        {
            Log($"[MARK] Scanning processes... (Memory Guard: {(GuardEnabled ? "ON" : "OFF")})");
            ScanCore();

            var block = PreflightCore(o, only).FirstOrDefault(p => p.Level == PreflightLevel.Blocked);
            if (block is not null)
            {
                r.Aborted = true;
                r.AbortReason = block.Text;
                Log("[SAFETY] Cleaning blocked: " + block.Text);
                return r;
            }

            var targets = new List<ProcData>();
            foreach (var p in _procs.Values.OrderByDescending(p => p.WorkingSet))
            {
                if (p.State == ProcState.Protected) r.Protected++;
                if (o.WorkingSets && only.Contains(p.Key) && p.State != ProcState.Protected) targets.Add(p);
            }
            r.Candidates = targets.Count;
            Log($"[MARK] Protected: {r.Protected}, selected for sweep: {r.Candidates}");

            var deadline = DateTime.UtcNow.AddSeconds(SweepLimitSeconds);
            int fg = MemoryNative.ForegroundPid();
            foreach (var p in targets)
            {
                if (ct.IsCancellationRequested) { Log("[SWEEP] Cancelled - the rest was skipped."); break; }
                if (DateTime.UtcNow > deadline)
                {
                    Log($"[WATCHDOG] Time limit of {SweepLimitSeconds} s reached - the rest was skipped.");
                    break;
                }
                if (p.Pid == fg) continue; // last check right before touching the process
                long freed = Trim(p, ignoreCooldown: true);
                if (freed <= 0) continue;
                r.Trimmed++;
                r.FreedBytes += freed;
                r.Items.Add(new MemoryCleanItem(p.Pid, p.Name, p.Category, p.LastBefore, p.LastAfter));
                Log($"[SWEEP] {p.Name} (PID {p.Pid}): -{freed >> 20} MB");
            }
        }

        if (o.OwnMemory)
        {
            using var me = Process.GetCurrentProcess();
            me.Refresh();
            long ws0 = me.WorkingSet64;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect();
            if (OperatingSystem.IsWindows()) MemoryNative.EmptyWorkingSet(me.Handle);
            me.Refresh();
            r.OwnFreed = Math.Max(0, ws0 - me.WorkingSet64);
            Log($"[GC] Purgia itself: -{r.OwnFreed >> 20} MB");
        }

        const string NeedsAdmin = "skipped (administrator rights required)";

        // deep: the file cache first, then all working sets - their pages land on the lists flushed below
        if (o.FileCache)
            Deep(r, "System file cache", CanFlushFileCache ? ListInfo(Guarded(MemoryNative.FlushFileCache), win32: true) : NeedsAdmin);
        if (o.AllWorkingSets)
            Deep(r, "Working sets of all processes", CanUseSystemLists ? ListInfo(Guarded(() => MemoryNative.MemoryListCommand(MemoryNative.EmptyWorkingSets))) : NeedsAdmin);

        if (o.ModifiedList)
        {
            r.ModifiedInfo = CanUseSystemLists ? ListInfo(Guarded(() => MemoryNative.MemoryListCommand(MemoryNative.FlushModifiedList))) : NeedsAdmin;
            Log("[OPTIM] Modified list: " + r.ModifiedInfo);
        }
        if (o.FullStandbyList)
        {
            r.StandbyInfo = CanUseSystemLists ? ListInfo(Guarded(() => MemoryNative.MemoryListCommand(MemoryNative.PurgeStandbyList))) + " (all priorities)" : NeedsAdmin;
            Log("[DEEP] Standby list (all priorities): " + r.StandbyInfo);
        }
        else if (o.StandbyList)
        {
            r.StandbyInfo = CanUseSystemLists ? ListInfo(Guarded(() => MemoryNative.MemoryListCommand(MemoryNative.PurgeLowPriorityStandbyList))) : NeedsAdmin;
            Log("[OPTIM] Standby list (low priority): " + r.StandbyInfo);
        }

        if (o.CombinePages)
        {
            long pages = 0;
            string info = CanCombinePages ? ListInfo(Guarded(() => MemoryNative.CombineMemoryPages(out pages)))
                : CanUseSystemLists ? "skipped (needs Windows 10 or newer)" : NeedsAdmin;
            if (info == "done") info = $"done, {pages:N0} pages ({(pages * Environment.SystemPageSize) >> 20} MB) combined";
            Deep(r, "Combine memory pages", info);
        }
        if (o.RegistryCache)
            Deep(r, "Registry cache", CanFlushRegistry ? ListInfo(Guarded(MemoryNative.FlushRegistryCache))
                : IsAdmin ? "skipped (needs Windows 8.1 or newer)" : NeedsAdmin);

        lock (_sync) _lastCleanUtc = DateTime.UtcNow;
        Log($"[DONE] {r.Trimmed} process(es) trimmed, about {r.FreedBytes >> 20} MB of working set");
        return r;
    }

    /// <summary>The actual trim; -1 = skipped (identity changed, cooldown, no access)</summary>
    private long TrimCore(ProcData pi, bool ignoreCooldown)
    {
        if (GuardEnabled)
        {
            // identity check (PID + start time): never touch another process that reused the PID
            try
            {
                using var chk = Process.GetProcessById(pi.Pid);
                if (pi.Start != DateTime.MinValue && chk.StartTime != pi.Start) return -1;
            }
            catch (Exception ex) when (IsProcessError(ex)) { return -1; }
            if (!ignoreCooldown && (DateTime.UtcNow - pi.LastTrimUtc).TotalSeconds < ProcessCooldownSeconds) return -1;
        }
        // only QUERY_INFORMATION | SET_QUOTA: no VM_READ / VM_WRITE / VM_OPERATION,
        // so Purgia can neither read nor change the memory of other processes
        var h = MemoryNative.OpenProcess(MemoryNative.ProcessQueryInformation | MemoryNative.ProcessSetQuota, false, pi.Pid);
        if (h == IntPtr.Zero) return -1;
        long before, after;
        try
        {
            using (var p = Process.GetProcessById(pi.Pid)) before = p.WorkingSet64;
            MemoryNative.EmptyWorkingSet(h);
            using (var p = Process.GetProcessById(pi.Pid)) after = p.WorkingSet64;
        }
        finally { MemoryNative.CloseHandle(h); }
        pi.LastTrimUtc = DateTime.UtcNow;
        pi.LastBefore = before;
        pi.LastAfter = after;
        return before - after;
    }

    private void Quarantine(ProcData pi, string why)
    {
        _quarantine.Add(pi.Key);
        pi.State = ProcState.Protected;
        pi.Reason = "quarantined (access error / stuck)";
        Log($"[GUARD] {pi.Name} (PID {pi.Pid}): {why} - excluded from cleaning until Purgia restarts");
    }

    /// <summary>Stuck protection: every trim runs on its own thread under a watchdog; errors quarantine the process</summary>
    private long Trim(ProcData pi, bool ignoreCooldown)
    {
        if (_quarantine.Contains(pi.Key)) return -1;
        long result = -1;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { result = TrimCore(pi, ignoreCooldown); }
            catch (Exception ex) when (IsProcessError(ex)) { result = -1; } // the process ended meanwhile
            catch (Exception ex) { error = ex; }
        }) { IsBackground = true, Name = "Purgia memory trim" };
        t.Start();
        if (!t.Join(TrimTimeoutMs))
        {
            Quarantine(pi, $"watchdog: the operation did not finish in {TrimTimeoutMs / 1000} s (stuck)");
            return -1;
        }
        if (error is not null)
        {
            Quarantine(pi, $"access error ({error.GetType().Name})");
            return -1;
        }
        return result;
    }

    /// <summary>Runs a system memory operation on its own thread under a 15 s watchdog; int.MinValue = timed out</summary>
    private static int Guarded(Func<int> operation)
    {
        int st = int.MinValue;
        var t = new Thread(() => st = operation()) { IsBackground = true, Name = "Purgia memory operation" };
        t.Start();
        return t.Join(15000) ? st : int.MinValue;
    }

    private static string ListInfo(int st, bool win32 = false) =>
        st == 0 ? "done" : st == int.MinValue ? "timed out (watchdog)" : win32 ? $"error {st}" : $"error 0x{st:X8}";

    private void Deep(SweepResult r, string name, string info)
    {
        r.DeepResults.Add((name, info));
        Log($"[DEEP] {name}: {info}");
    }

    // ------------------------------------------------------------ single process (after a confirmation in the UI)

    /// <summary>Trims one process; -1 = blocked (protected, no access, quarantined, changed identity or critical pressure)</summary>
    public long TrimOne(string key)
    {
        lock (_sync)
        {
            var pi = _procs.Values.FirstOrDefault(p => p.Key == key);
            if (pi is null || pi.Hard) return -1;
            if (MemoryNative.GetStatus().CommitPercent >= 93)
            {
                Log("[SAFETY] Trim blocked: commit charge is critical (overflow risk).");
                return -1;
            }
            return Trim(pi, ignoreCooldown: true);
        }
    }

    /// <summary>Ends a process; returns an error text or null on success. Hard-protected processes can never be ended</summary>
    public string? TryKill(string key)
    {
        ProcData? pi;
        lock (_sync) pi = _procs.Values.FirstOrDefault(p => p.Key == key);
        if (pi is null) return "The process has already ended.";
        if (pi.Hard) return $"Blocked: {pi.Reason}.\nEnding this process could crash Windows or cause a blue screen.";
        try
        {
            using var p = Process.GetProcessById(pi.Pid);
            if (pi.Start != DateTime.MinValue && p.StartTime != pi.Start)
                return "Blocked: the process has changed (its PID was reused). Refresh the list first.";
            p.Kill();
            return null;
        }
        catch (Exception ex) when (IsProcessError(ex)) { return "Could not end the process: " + ex.Message; }
    }
}
