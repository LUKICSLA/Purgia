using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using System.Windows.Input;
using Purgia.Core.Memory;
using Purgia.Core.Util;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public partial class MemoryViewModel
{
    // ------------------------------------------------------------ processes

    public ObservableCollection<MemoryProcRowVm> ProcessRows { get; } = new();
    public ICollectionView ProcessView { get; }

    public MemoryProcRowVm? SelectedProcess
    {
        get => _selectedProcess;
        set { if (SetProperty(ref _selectedProcess, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    public ICommand TrimSelectedCommand { get; }
    public ICommand EndSelectedCommand { get; }

    private void RefreshProcesses() => ApplyProcesses(_engine.Snapshot());

    /// <summary>Updates the rows in place, so the selection and the scroll position stay</summary>
    private void ApplyProcesses(List<ProcSnapshot> snapshot)
    {
        var keys = new HashSet<string>(snapshot.Select(s => s.Key));
        foreach (var gone in _processIndex.Keys.Where(k => !keys.Contains(k)).ToList())
        {
            ProcessRows.Remove(_processIndex[gone]);
            _processIndex.Remove(gone);
        }
        foreach (var s in snapshot)
        {
            if (_processIndex.TryGetValue(s.Key, out var row)) row.Update(s);
            else
            {
                row = new MemoryProcRowVm(s);
                _processIndex[s.Key] = row;
                ProcessRows.Add(row);
            }
        }
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task TrimSelectedAsync()
    {
        if (SelectedProcess is not { } p) return;
        if (p.IsProtected) { Dialogs.Info("This process is protected: " + p.Data.Reason); return; }
        if (!Dialogs.Confirm($"Trim the working set of {p.Name} (PID {p.Pid}, {ByteSize.Format(p.WorkingSet)})?\n\n" +
                             "Its data is preserved and Windows loads it back when the application needs it.", "Confirm trim"))
        {
            AppendLog("[SAFETY] Manual trim cancelled.");
            return;
        }
        long freed = await Task.Run(() => _engine.TrimOne(p.Key));
        ActivityStore.Count(ActivityCounter.MemoryReleased, freed);
        AppendLog(freed < 0
            ? $"[MANUAL] {p.Name} (PID {p.Pid}): blocked (no access, quarantine, changed identity or critical memory pressure)"
            : $"[MANUAL] {p.Name} (PID {p.Pid}): {ByteSize.Format(freed)} freed");
        StatusText = freed < 0 ? $"{p.Name} could not be trimmed." : $"{p.Name}: {ByteSize.Format(freed)} freed.";
        await Task.Run(_engine.Scan);
        RefreshProcesses();
    }

    private async Task EndSelectedAsync()
    {
        if (SelectedProcess is not { } p) return;
        if (p.IsHard)
        {
            AppendLog($"[SAFETY] Ending blocked: {p.Name} ({p.Data.Reason})");
            Dialogs.Error($"Blocked: {p.Data.Reason}.\nEnding this process could crash Windows or cause a blue screen.", "Protected process");
            return;
        }
        if (!Dialogs.Confirm($"End {p.Name} (PID {p.Pid})?\n\nUnsaved data in this application will be lost.", "Confirm ending"))
            return;
        if (p.IsProtected && !Dialogs.Confirm($"{p.Name} is protected right now ({p.Data.Reason}).\nEnding an active application is risky.\n\nEnd it anyway?",
                "Second confirmation"))
            return;
        var error = await Task.Run(() => _engine.TryKill(p.Key));
        if (error is not null)
        {
            AppendLog("[KILL] " + error.Replace('\n', ' '));
            Dialogs.Error(error);
        }
        else
        {
            AppendLog($"[KILL] {p.Name} (PID {p.Pid}) ended");
            Log.Write($"MEMORY ended process {p.Name} (PID {p.Pid})");
            StatusText = $"{p.Name} ended.";
        }
        await Task.Run(_engine.Scan);
        RefreshProcesses();
    }

    // ------------------------------------------------------------ report and log

    public ObservableCollection<MemoryReportRowVm> ReportRows { get; } = new();
    public string ReportSummary { get => _reportSummary; private set => SetProperty(ref _reportSummary, value); }
    public string LogText => _log.ToString();
    public ICommand ClearLogCommand { get; }

    private void ShowReport(SweepResult r, MemoryStatus before, MemoryStatus after, long gain)
    {
        ReportRows.Clear();
        var items = r.Items.OrderByDescending(i => i.Freed).ToList();
        foreach (var i in items)
            ReportRows.Add(new MemoryReportRowVm(i.Name, i.Category, i.Pid.ToString(), i.Before, i.After, i.Freed, false));
        ReportRows.Add(new MemoryReportRowVm($"TOTAL ({items.Count} {Plural(items.Count, "process", "processes", "processes")})", "", "", null, null, r.FreedBytes, true));

        var o = r.Options;
        string Box(bool on) => on ? "[x]" : "[ ]";
        var sb = new StringBuilder();
        sb.AppendLine($"Cleaning of {r.Time:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"TOTAL CLEANED: {ByteSize.Format(r.FreedBytes + r.OwnFreed)}   (processes: {ByteSize.Format(r.FreedBytes)} in {r.Trimmed}, Purgia itself: {ByteSize.Format(r.OwnFreed)})");
        sb.AppendLine($"Free RAM: {Gb(before.AvailPhys)} GB -> {Gb(after.AvailPhys)} GB   ({(gain >= 0 ? "+" : "-")}{ByteSize.Format(Math.Abs(gain))})");
        sb.AppendLine();
        sb.AppendLine("Data:");
        sb.AppendLine($"  {Box(o.WorkingSets)} Application working sets: {(o.WorkingSets ? ByteSize.Format(r.FreedBytes) : "not selected")}");
        sb.AppendLine($"  {Box(o.OwnMemory)} Purgia itself (.NET GC): {(o.OwnMemory ? ByteSize.Format(r.OwnFreed) : "not selected")}");
        sb.AppendLine($"  {Box(o.ModifiedList)} Modified list: {r.ModifiedInfo}");
        sb.AppendLine($"  {Box(o.StandbyList || o.FullStandbyList)} Standby list ({(o.FullStandbyList ? "all priorities" : "low priority")}): {r.StandbyInfo}");
        foreach (var (name, result) in r.DeepResults) sb.AppendLine($"  [x] {name}: {result}");
        sb.AppendLine();
        sb.AppendLine("Cleaned processes: " + (items.Count > 0 ? string.Join(", ", items.Select(i => $"{i.Name} ({ByteSize.Format(i.Freed)})")) : "none"));
        sb.AppendLine();
        sb.Append($"Session total: {ByteSize.Format(_sessionFreed)} in {_sessionRuns} {Plural(_sessionRuns, "cleaning", "cleanings", "cleanings")}");
        ReportSummary = sb.ToString();
    }

    private void AppendLog(string line)
    {
        _log.Append(DateTime.Now.ToString("HH:mm:ss")).Append("  ").Append(line).Append(Environment.NewLine);
        if (_log.Length > MaxLogChars) _log.Remove(0, _log.Length - MaxLogChars / 2);
        OnPropertyChanged(nameof(LogText));
    }

    private void ClearLog()
    {
        if (!Dialogs.Confirm("Clear the operation log?\n\nThe report of the last cleaning stays.", "Clear log")) return;
        _log.Clear();
        AppendLog("[LOG] Log cleared.");
    }
}
