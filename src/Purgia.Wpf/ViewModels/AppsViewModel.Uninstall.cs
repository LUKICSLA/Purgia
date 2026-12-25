using System.Windows.Input;
using Purgia.Core.IO;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public partial class AppsViewModel
{
    // ------------------------------------------------------------------ uninstall

    private async Task UninstallAsync()
    {
        var rows = Items.Where(i => i.IsChecked).ToList();
        if (rows.Count == 0 && Selected is { } s) rows.Add(s);
        if (rows.Count == 0) return;
        var missing = rows.Where(r => r.App.UninstallerMissing).ToList();
        if (missing.Count > 0)
        {
            Dialogs.Info($"The uninstaller of {string.Join(", ", missing.Select(m => m.Name))} no longer exists. Use Force removal for {(missing.Count == 1 ? "it" : "them")}.");
            rows = rows.Except(missing).ToList();
            if (rows.Count == 0) return;
        }
        var names = string.Join("\n", rows.Select(r => "  " + r.Name));
        if (!Dialogs.Confirm($"Uninstall {(rows.Count == 1 ? "this program" : $"these {rows.Count} programs")}?\n\n{names}\n\n" +
                             (rows.Count > 1 ? "The uninstallers run one after another. " : "") +
                             (Silent ? "Programs that support it are removed silently; the others show their uninstaller. " : "Each program's own uninstaller opens - follow it. ") +
                             "Afterwards Purgia looks for what they left behind and shows it before anything is deleted." + AdminTip, "Uninstall"))
            return;

        if (!await RestorePointAsync($"Purgia - before uninstalling {(rows.Count == 1 ? rows[0].Name : $"{rows.Count} programs")}")) return;
        var found = new List<Leftover>();
        var done = new List<AppRowVm>();
        foreach (var row in rows)
        {
            bool waited = false;
            await RunBusyAsync($"Uninstalling {row.Name}... (Cancel stops waiting)", async ct =>
            {
                await AppUninstaller.RunAsync(row.App, Silent, l => _live = l, ct);
                waited = true;
            }, () => _live);
            bool gone = !InstalledApps.StillInstalled(row.App);
            if (gone) ActivityStore.Count(ActivityCounter.ProgramsRemoved);
            if (!gone &&
                !Dialogs.Confirm($"{row.Name} still appears to be installed{(waited ? "" : " (Purgia stopped waiting)")}. The uninstaller may have been cancelled or may still be running.\n\nLook for its leftovers anyway?", "Uninstall"))
                continue;
            done.Add(row);
        }
        if (done.Count == 0) { Load(); return; }

        bool searched = false;
        await RunBusyAsync("Looking for leftovers...", async ct =>
        {
            var installed = InstalledApps.List();
            foreach (var row in done)
            {
                var others = Core.SystemTools.Leftovers.OtherAppPaths(installed, row.App);
                var target = LeftoverTarget.FromApp(row.App, row.Trace);
                found.AddRange(await Core.SystemTools.Leftovers.ScanAsync(target, others, l => _live = l, ct, Depth));
            }
            searched = true;
        }, () => _live);
        if (!searched) { SearchStopped(); return; }
        RememberTraces(done.Select(r => r.Trace));
        ShowLeftovers(done.Count == 1 ? $"Leftovers of {done[0].Name}" : $"Leftovers of {done.Count} programs", found);
    }

    private async Task ForceAsync()
    {
        if (Selected is not { } row) return;
        if (!Dialogs.Confirm($"Force removal of {row.Name}?\n\n" +
                             "Use it only when the normal uninstall does not work or the uninstaller is missing. The program's uninstaller is not run: " +
                             "Purgia closes the program, then finds its folders, shortcuts, registry entries, services and tasks - including the uninstall entry - " +
                             "and shows them before anything is deleted." + AdminTip, "Force removal"))
            return;
        if (!await RestorePointAsync($"Purgia - before removing {row.Name}")) return;
        var found = new List<Leftover>();
        bool searched = false;
        await RunBusyAsync($"Looking for everything that belongs to {row.Name}...", async ct =>
        {
            await Task.Run(() => CloseProcessesIn(row.App.InstallLocation, ct), ct);
            var others = Core.SystemTools.Leftovers.OtherAppPaths(InstalledApps.List(), row.App);
            found = await Core.SystemTools.Leftovers.ScanAsync(LeftoverTarget.FromApp(row.App, row.Trace), others, l => _live = l, ct, Depth);
            searched = true;
        }, () => _live);
        if (!searched) { SearchStopped(); return; }
        RememberTraces([row.Trace]);
        ShowLeftovers($"Everything found for {row.Name}", found);
    }

    /// <summary>Creates a restore point when asked; false = the user stopped</summary>
    private async Task<bool> RestorePointAsync(string description)
    {
        if (!RestorePoint) return true;
        (bool Ok, string Message) r = (false, "");
        await RunBusyAsync("Creating a restore point...", async ct => r = await RestorePoints.CreateAsync(description, ct));
        if (r.Ok) { StatusText = r.Message; return true; }
        return r.Message.Length > 0 && Dialogs.Confirm(r.Message + "\n\nContinue without a restore point?", "Restore point");
    }

    /// <summary>From the Explorer context menu: uninstall the program the exe or shortcut belongs to</summary>
    public async Task UninstallForPathAsync(string file)
    {
        if (!IsIdle) return;
        Load();
        var owner = AppUninstaller.FindOwner(Items.Select(i => i.App).ToList(), file);
        if (owner is null)
        {
            Dialogs.Info($"No installed program owns\n{file}\n\nIt may be a portable program - delete its folder, or use Find old leftovers.", "Uninstall with Purgia");
            return;
        }
        var row = Items.First(i => i.App.KeyId == owner.KeyId);
        Search = "";
        foreach (var i in Items) i.IsChecked = false;
        Selected = row;
        if (row.App.UninstallerMissing) await ForceAsync();
        else await UninstallAsync();
    }

    private async Task FindOldAsync()
    {
        if (!Dialogs.Confirm("Look for leftovers of programs uninstalled earlier?\n\n" +
                             "Purgia looks for program and data folders no installed program uses (data folders only when unused for half a year), " +
                             "settings that point only to deleted folders and broken shortcuts. Nothing is deleted before you confirm the list.", "Find old leftovers"))
            return;
        List<Leftover>? found = null;
        await RunBusyAsync("Looking for leftovers of uninstalled programs...", async ct =>
            found = await Core.SystemTools.Leftovers.FindOldAsync(InstalledApps.List(), l => _live = l, ct), () => _live);
        if (found is null) return;
        RememberTraces([]);
        ShowLeftovers("Leftovers of programs uninstalled earlier", found);
    }

    // ------------------------------------------------------------------ leftovers

    private void ShowLeftovers(string title, List<Leftover> found)
    {
        Leftovers.Clear();
        var exclusions = new PathFilter(App.Settings.Exclusions);
        _keptLeftovers = found.RemoveAll(l => Core.SystemTools.Leftovers.WhyKept(l, exclusions) is not null);
        if (found.Count == 0 && _keptLeftovers > 0)
        {
            CloseLeftovers(); // the record of a tracked install stays, the exclusion may be removed later
            StatusText = "Only leftovers excluded in Settings were found.";
            Dialogs.Info($"{title}: only files and folders excluded in Settings are left. Purgia keeps them.");
            return;
        }
        if (found.Count == 0)
        {
            ForgetTraces();
            Load();
            StatusText = "No leftovers found.";
            Dialogs.Info($"{title}: nothing was left behind.");
            return;
        }
        foreach (var l in found) Leftovers.Add(new LeftoverRowVm(l, UpdateLeftoverSummary));
        SecureLeftovers = App.Settings.SecureDeleteAll;
        LeftoverTitle = title;
        OnPropertyChanged(nameof(HasLeftovers));
        UpdateLeftoverSummary();
        CommandManager.InvalidateRequerySuggested();
    }

    private void UpdateLeftoverSummary()
    {
        var marked = Leftovers.Where(l => l.IsChecked).ToList();
        int needAdmin = marked.Count(l => l.Item.RequiresAdmin);
        LeftoverSummary = $"{Leftovers.Count} found, {marked.Count} selected ({ByteSize.Format(marked.Sum(l => l.Size))})" +
                          (needAdmin > 0 && !Admin.IsElevated ? $" · {needAdmin} need administrator rights" : "") +
                          (_keptLeftovers > 0 ? $" · {_keptLeftovers} kept, excluded in Settings" : "");
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task DeleteLeftoversAsync()
    {
        var marked = Leftovers.Where(l => l.IsChecked).Select(l => l.Item).ToList();
        var secure = SecureLeftovers ? Purgia.Core.IO.WipeMethods.Get(App.Settings.SecureDeleteAll ? App.Settings.SecureDeleteWipe : "nist") : null;
        if (!Dialogs.Confirm($"Remove {marked.Count} selected {(marked.Count == 1 ? "item" : "items")}?\n\n" +
                             (secure is null ? "Files and folders go to the Recycle Bin" : $"Files and folders are overwritten ({secure.Display}) and cannot be recovered") +
                             ", registry entries are backed up first (Registry > Backups restores them).", "Remove leftovers"))
            return;
        App.ReloadSettings(); // another window may have added an exclusion
        var r = new Core.SystemTools.Leftovers.Removal();
        bool finished = false;
        await RunBusyAsync("Removing leftovers...", async ct =>
        {
            await Core.SystemTools.Leftovers.RemoveAsync(marked, new PathFilter(App.Settings.Exclusions), l => { _live = l; LiveLog.Info(l); }, ct, secure, r);
            finished = true;
            LiveLog.Done($"Removed {r.Removed} leftovers");
        }, () => _live);
        var gone = marked.Where(l => l.Kind is LeftoverKind.Folder or LeftoverKind.File && !File.Exists(l.Path) && !Directory.Exists(l.Path)).ToList();
        App.AddStats(gone.Where(l => secure is not null || !Purgia.Core.IO.Deleter.StaysInRecycleBin(l.Path)).Sum(l => l.Size), gone.Count); // also after a cancel
        if (!finished)
        {
            // cancelled: the list keeps only what is still there
            var why = StatusText;
            foreach (var row in Leftovers.Where(l => r.Gone.Contains(l.Item)).ToList()) Leftovers.Remove(row);
            if (Leftovers.Count == 0) CloseLeftovers();
            else UpdateLeftoverSummary();
            StatusText = $"{why} Removed until then: {r.Removed} leftovers ({ByteSize.Format(r.Bytes)})" + (r.Failed > 0 ? $", {r.Failed} could not be removed." : ".");
            return;
        }
        StatusText = $"Removed {r.Removed} leftovers ({ByteSize.Format(r.Bytes)})" + (r.Failed > 0 ? $", {r.Failed} could not be removed." : ".");
        if (r.Failed > 0)
            Dialogs.Info(StatusText + "\n\n" + string.Join("\n", r.Errors.Take(8)) + (r.Errors.Count > 8 ? "\n..." : "") +
                         (Admin.IsElevated ? "\n\nSome items are in use - close the programs or restart and try again." : "\n\nRun Purgia as administrator and use Force removal to remove the rest."));
        int left = Leftovers.Count - marked.Count + _keptLeftovers;
        if (r.Failed == 0 && left == 0) ForgetTraces();
        else if (_tracesToForget.Count > 0 && left > 0)
            StatusText += $" {left} {(left == 1 ? "item was" : "items were")} left out, so the record stays on the Tracked installs tab.";
        CloseLeftovers();
    }

    /// <summary>Records of tracked installs that are no longer needed once these leftovers are removed</summary>
    private void RememberTraces(IEnumerable<InstallTrace?> traces)
    {
        _tracesToForget.Clear();
        _tracesToForget.AddRange(traces.OfType<InstallTrace>());
    }

    /// <summary>A cancelled search says nothing about what was left behind</summary>
    private void SearchStopped()
    {
        var status = StatusText;
        Load();
        StatusText = status + " The search for leftovers did not finish - Find old leftovers looks for them again.";
    }

    private void ForgetTraces()
    {
        foreach (var t in _tracesToForget) InstallTracer.Delete(t);
        _tracesToForget.Clear();
    }

    private void CloseLeftovers()
    {
        Leftovers.Clear();
        _tracesToForget.Clear();
        OnPropertyChanged(nameof(HasLeftovers));
        Load();
        CommandManager.InvalidateRequerySuggested();
    }
}
