using System.Diagnostics;

namespace Purgia.Core.Memory;

public partial class MemoryCleaner
{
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
                if (r.Cancelled |= ct.IsCancellationRequested) { Log("[SWEEP] Cancelled - the rest was skipped."); break; }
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

        if (o.OwnMemory && !(r.Cancelled |= ct.IsCancellationRequested))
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
            Deep(r, "System file cache", Step(r, ct, CanFlushFileCache ? null : NeedsAdmin, () => ListInfo(Guarded(MemoryNative.FlushFileCache), win32: true)));
        if (o.AllWorkingSets)
            Deep(r, "Working sets of all processes", ListStep(MemoryNative.EmptyWorkingSets));

        if (o.ModifiedList)
        {
            r.ModifiedInfo = ListStep(MemoryNative.FlushModifiedList);
            Log("[OPTIM] Modified list: " + r.ModifiedInfo);
        }
        if (o.FullStandbyList)
        {
            r.StandbyInfo = ListStep(MemoryNative.PurgeStandbyList);
            Log("[DEEP] Standby list (all priorities): " + r.StandbyInfo);
        }
        else if (o.StandbyList)
        {
            r.StandbyInfo = ListStep(MemoryNative.PurgeLowPriorityStandbyList);
            Log("[OPTIM] Standby list (low priority): " + r.StandbyInfo);
        }

        if (o.CombinePages)
            Deep(r, "Combine memory pages", Step(r, ct, CanCombinePages ? null : CanUseSystemLists ? "skipped (needs Windows 10 or newer)" : NeedsAdmin, () =>
            {
                long pages = 0;
                string info = ListInfo(Guarded(() => MemoryNative.CombineMemoryPages(out pages)));
                return info == "done" ? $"done, {pages:N0} pages ({(pages * Environment.SystemPageSize) >> 20} MB) combined" : info;
            }));
        if (o.RegistryCache)
            Deep(r, "Registry cache", Step(r, ct, CanFlushRegistry ? null : IsAdmin ? "skipped (needs Windows 8.1 or newer)" : NeedsAdmin,
                () => ListInfo(Guarded(MemoryNative.FlushRegistryCache))));

        string ListStep(int command) => Step(r, ct, CanUseSystemLists ? null : NeedsAdmin, () => ListInfo(Guarded(() => MemoryNative.MemoryListCommand(command))));

        lock (_sync) _lastCleanUtc = DateTime.UtcNow;
        Log($"[{(r.Cancelled ? "CANCELLED" : "DONE")}] {r.Trimmed} process(es) trimmed, about {r.FreedBytes >> 20} MB of working set");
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

    /// <summary>Runs one system operation unless something prevents it or the user cancelled meanwhile</summary>
    internal static string Step(SweepResult r, CancellationToken ct, string? prevented, Func<string> operation)
    {
        if (r.Cancelled |= ct.IsCancellationRequested) return "skipped (cancelled)";
        return prevented ?? operation();
    }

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
