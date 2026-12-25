using System.Diagnostics;

namespace Purgia.Core.Memory;

public partial class MemoryCleaner
{
    // ------------------------------------------------------------ MARK

    /// <summary>Reads all processes and classifies them (protected / candidate / small, warnings)</summary>
    public void Scan()
    {
        lock (_sync) ScanCore();
    }

    /// <summary>A process counts as idle after this many measurements without CPU use; the first one is only the starting point</summary>
    private const int IdleScans = 3;
    private volatile int _scans;

    /// <summary>Until then every process looks busy, so there is nothing to choose from</summary>
    public bool KnowsIdle => !GuardEnabled || _scans > IdleScans;

    /// <summary>Watches the processes until the idle ones can be told; a few seconds, nothing when it is known already</summary>
    public async Task WatchAsync(CancellationToken ct)
    {
        while (!KnowsIdle)
        {
            await Task.Run(Scan, ct);
            if (!KnowsIdle) await Task.Delay(TimeSpan.FromSeconds(ScanIntervalSeconds), ct);
        }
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

        _scans++;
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
        else if (GuardEnabled && (pi.Cpu >= 1.5 || pi.IdleTicks < IdleScans)) pi.Reason = "busy (CPU)";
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
}
