using System.Collections.ObjectModel;
using System.Windows.Input;
using Purgia.Core.SystemTools;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed class UpdateRowVm : ObservableObject
{
    private bool _isChecked;
    private string _state = "";
    private readonly Action _onChanged;

    public UpdateRowVm(UpdateItem item, Action onChanged)
    {
        Item = item;
        _onChanged = onChanged;
        _isChecked = !item.IdTruncated;
    }

    public UpdateItem Item { get; }
    public string Name => Item.Name;
    public string Id => Item.Id;
    public string Version => Item.Version;
    public string Available => Item.Available;
    public string Source => Item.Source;
    public bool CanUpdate => !Item.IdTruncated;

    public bool IsChecked
    {
        get => _isChecked;
        set { if (SetProperty(ref _isChecked, value && CanUpdate)) _onChanged(); }
    }

    public string State { get => _state; set => SetProperty(ref _state, value); }
}

public sealed class UpdatesViewModel : PageViewModel
{
    private string _summary = "Click Check – finds out which programs have a newer version.";
    private bool _moduleMissing;
    private volatile string _live = "";

    public UpdatesViewModel()
    {
        CheckCommand = new AsyncCommand(CheckAsync, () => IsIdle);
        UpdateCommand = new AsyncCommand(UpdateAsync, () => IsIdle && Items.Any(i => i.IsChecked));
        InstallModuleCommand = new AsyncCommand(InstallModuleAsync, () => IsIdle);
        CheckAllCommand = new RelayCommand(() => { foreach (var i in Items) i.IsChecked = true; }, () => IsIdle && Items.Count > 0);
        CheckNoneCommand = new RelayCommand(() => { foreach (var i in Items) i.IsChecked = false; }, () => IsIdle && Items.Count > 0);
    }

    public override string Title => "Updates";
    public override string Glyph => "";

    public ObservableCollection<UpdateRowVm> Items { get; } = new();
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public bool ModuleMissing { get => _moduleMissing; private set => SetProperty(ref _moduleMissing, value); }

    public ICommand CheckCommand { get; }
    public ICommand UpdateCommand { get; }
    public ICommand InstallModuleCommand { get; }
    public ICommand CheckAllCommand { get; }
    public ICommand CheckNoneCommand { get; }

    /// <summary>The running installer is waited for</summary>
    public override bool FinishBeforeClosing => _updating;
    private bool _updating;

    private void Changed() => CommandManager.InvalidateRequerySuggested();

    private async Task CheckAsync()
    {
        Items.Clear();
        await RunBusyAsync("Checking for updates…", async ct =>
        {
            var r = await SoftwareUpdates.CheckAsync(ct);
            if (r.Error is not null)
            {
                Summary = r.Error;
                StatusText = "Check failed.";
                return;
            }
            foreach (var i in r.Items) Items.Add(new UpdateRowVm(i, Changed));
            ModuleMissing = !r.UsedPowerShellModule;
            int truncated = r.Items.Count(i => i.IdTruncated);
            Summary = r.Items.Count == 0
                ? "All programs managed by winget are up to date."
                : $"Updates available: {r.Items.Count}" + (truncated > 0 ? $" · {truncated} with an incomplete Id (install the WinGet module)" : "");
            StatusText = "Check finished.";
        }, () => _live);
    }

    private async Task UpdateAsync()
    {
        var rows = Items.Where(i => i.IsChecked).ToList();
        if (!Dialogs.Confirm($"Update {rows.Count} {Plural(rows.Count, "program", "programs", "programs")}?\n\n" +
                             "Installers run in the background; some will ask for UAC confirmation. It is best to close the programs being updated.",
                "Update"))
            return;

        int ok = 0, fail = 0;
        _updating = true;
        await RunBusyAsync("Updating…", async ct =>
        {
            // an installer is never ended in the middle, the program would stay half installed
            using var stopping = ct.Register(() => StatusText = "Stopping once the program being updated is finished…");
            foreach (var row in rows)
            {
                if (ct.IsCancellationRequested) break;
                row.State = "Updating…";
                _live = row.Name;
                int code = await SoftwareUpdates.UpgradeAsync(row.Item, line => _live = $"{row.Name}: {line}");
                if (code == 0) { row.State = "✓ Updated"; row.IsChecked = false; ok++; }
                else { row.State = $"Error (0x{code:X8})"; fail++; }
            }
            int left = rows.Count - ok - fail;
            StatusText = (left > 0 ? "Cancelled. " : "") + $"Updated: {ok}" + (fail > 0 ? $", failed: {fail}" : "") + (left > 0 ? $", not started: {left}" : "");
        }, () => _live);
        _updating = false;
    }

    private async Task InstallModuleAsync()
    {
        if (!Dialogs.Confirm($"Install the PowerShell module Microsoft.WinGet.Client from the PowerShell Gallery ({(Admin.IsElevated ? "for all users of this PC" : "for your account only")})?\n\n" +
                             "Purgia then gets exact package data – without truncated names and Ids.", "WinGet module"))
            return;
        (bool Ok, string Message) r = default;
        await RunBusyAsync("Installing WinGet module…", async ct => { r = await SoftwareUpdates.InstallModuleAsync(ct); });
        if (r.Ok)
        {
            ModuleMissing = false;
            if (CheckCommand.CanExecute(null)) CheckCommand.Execute(null);
        }
        else Dialogs.Error("The module could not be installed:\n\n" + r.Message);
    }
}
