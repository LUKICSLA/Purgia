using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using Purgia.Core.RegistryCleaning;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed class RegCategoryVm : ObservableObject
{
    private bool _isChecked;
    private int? _count;

    public RegCategoryVm(RegCategory c, bool isChecked)
    {
        Category = c;
        _isChecked = isChecked;
    }

    public RegCategory Category { get; }
    public string Name => Category.Name;
    public string Description => Category.Description;
    public bool PartlyAdmin => Category.TouchesLocalMachine && !Admin.IsElevated;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (!SetProperty(ref _isChecked, value)) return;
            App.Settings.CategorySelection[Category.Id] = value;
            App.SaveSettings();
        }
    }

    public int? Count { get => _count; set { SetProperty(ref _count, value); OnPropertyChanged(nameof(CountText)); } }
    public string CountText => _count is null ? "" : _count == 0 ? "OK" : _count.Value.ToString("N0");
}

public sealed class RegIssueRowVm : ObservableObject
{
    private static readonly bool Elevated = Admin.IsElevated;
    private bool _isChecked;
    private readonly Action _onChanged;

    public RegIssueRowVm(RegIssue issue, Action onChanged)
    {
        Issue = issue;
        _onChanged = onChanged;
        _isChecked = !NeedsAdmin;
    }

    public RegIssue Issue { get; }
    public string CategoryName => Issue.CategoryName;
    public string Problem => Issue.Problem;
    public string FullKey => Issue.FullKey;
    public string? ValueName => Issue.ValueName;
    public string? Data => Issue.Data;
    public bool NeedsAdmin => Issue.RequiresAdmin && !Elevated;
    public string Location => Issue.ValueName is null ? Issue.FullKey : $"{Issue.FullKey}  →  {Issue.ValueName}";

    public bool IsChecked
    {
        get => _isChecked;
        set { if (SetProperty(ref _isChecked, value)) _onChanged(); }
    }

    public void SetCheckedSilently(bool v) { _isChecked = v; OnPropertyChanged(nameof(IsChecked)); }
}

public sealed class BackupVm
{
    public required string Path { get; init; }
    public required DateTime Created { get; init; }
    public required long Size { get; init; }
    public string Display => $"{Created:d MMM yyyy HH:mm:ss}  ·  {ByteSize.Format(Size)}";
}

public sealed class RegistryViewModel : PageViewModel
{
    private volatile string _live = "";
    private string _selectionText = "";
    private BackupVm? _selectedBackup;

    public RegistryViewModel()
    {
        var sel = App.Settings.CategorySelection;
        foreach (var c in RegistryCleaner.Categories())
            Categories.Add(new RegCategoryVm(c, sel.TryGetValue(c.Id, out var v) ? v : c.DefaultEnabled));

        View = CollectionViewSource.GetDefaultView(Issues);
        View.GroupDescriptions.Add(new PropertyGroupDescription(nameof(RegIssueRowVm.CategoryName)));

        ScanCommand = new AsyncCommand(ScanAsync, () => IsIdle && Categories.Any(c => c.IsChecked));
        FixCommand = new AsyncCommand(FixAsync, () => IsIdle && Issues.Any(i => i.IsChecked));
        CheckAllCommand = new RelayCommand(() => SetChecked(true), () => IsIdle && Issues.Count > 0);
        CheckNoneCommand = new RelayCommand(() => SetChecked(false), () => IsIdle && Issues.Count > 0);
        RestoreCommand = new AsyncCommand(RestoreAsync, () => IsIdle && SelectedBackup is not null);
        OpenBackupFolderCommand = new RelayCommand(() => Dialogs.OpenFolder(RegistryCleaner.BackupDirectory));
        ShowInRegeditCommand = new RelayCommand(o => { if (o is RegIssueRowVm r) OpenInRegedit(r.Issue); });
        LoadBackups();
        UpdateSelection();
    }

    public override string Title => "Registry";
    public override string Glyph => "";

    public ObservableCollection<RegCategoryVm> Categories { get; } = new();
    public BulkCollection<RegIssueRowVm> Issues { get; } = new();
    public ICollectionView View { get; }
    public ObservableCollection<BackupVm> Backups { get; } = new();

    public BackupVm? SelectedBackup { get => _selectedBackup; set => SetProperty(ref _selectedBackup, value); }
    public string SelectionText { get => _selectionText; private set => SetProperty(ref _selectionText, value); }
    public bool IsElevated { get; } = Admin.IsElevated;

    public ICommand ScanCommand { get; }
    public ICommand FixCommand { get; }
    public ICommand CheckAllCommand { get; }
    public ICommand CheckNoneCommand { get; }
    public ICommand RestoreCommand { get; }
    public ICommand OpenBackupFolderCommand { get; }
    public ICommand ShowInRegeditCommand { get; }

    public override void OnActivated() => LoadBackups();

    private void LoadBackups()
    {
        var keep = SelectedBackup?.Path;
        Backups.Clear();
        foreach (var f in RegistryCleaner.ListBackups())
            Backups.Add(new BackupVm { Path = f.FullName, Created = f.LastWriteTime, Size = f.Length });
        SelectedBackup = Backups.FirstOrDefault(b => b.Path == keep) ?? Backups.FirstOrDefault();
    }

    private void UpdateSelection()
    {
        int sel = Issues.Count(i => i.IsChecked);
        int admin = Issues.Count(i => i.NeedsAdmin);
        SelectionText = Issues.Count == 0
            ? "Run a check."
            : $"Selected: {sel:N0} of {Issues.Count:N0}" + (admin > 0 ? $" · {admin:N0} require administrator rights" : "");
        CommandManager.InvalidateRequerySuggested();
    }

    private void SetChecked(bool value)
    {
        foreach (var i in Issues) i.SetCheckedSilently(value && !i.NeedsAdmin);
        UpdateSelection();
    }

    private async Task ScanAsync()
    {
        var cats = Categories.Where(c => c.IsChecked).ToList();
        foreach (var c in Categories) c.Count = null;
        Issues.Clear();
        UpdateSelection();

        await RunBusyAsync("Checking the registry…", async ct =>
        {
            var found = await Task.Run(() => RegistryCleaner.Scan(cats.Select(c => c.Category), n => _live = n, ct), ct);
            Issues.ReplaceAll(found.Select(issue => new RegIssueRowVm(issue, UpdateSelection)));
            foreach (var c in cats) c.Count = found.Count(f => f.CategoryId == c.Category.Id);
            UpdateSelection();
            StatusText = found.Count == 0 ? "The registry is fine – nothing to fix." : $"Found: {found.Count:N0} items.";
        }, () => _live);
    }

    private async Task FixAsync()
    {
        var rows = Issues.Where(i => i.IsChecked && !i.NeedsAdmin).ToList();
        if (rows.Count == 0)
        {
            Dialogs.Info("The selected items require administrator rights. Run Purgia as administrator (bottom left).");
            return;
        }
        if (!Dialogs.Confirm($"Fix {rows.Count:N0} registry items?\n\nBefore the change all affected keys are saved to a backup (.reg) that you can restore on this page at any time.",
                "Confirm registry fix"))
            return;

        RegFixResult? result = null;
        await RunBusyAsync("Backing up and fixing…", async ct =>
        {
            var issues = rows.Select(r => r.Issue).ToList();
            result = await Task.Run(() => RegistryCleaner.Fix(issues, s => _live = s, ct), ct);
            var fixedText = (result.Cancelled ? "Cancelled. " : "") + $"Fixed: {result.Fixed:N0}"
                + (result.Failed + result.SkippedNoBackup > 0 ? $", not fixed: {result.Failed + result.SkippedNoBackup:N0}" : "");
            var left = Issues.Where(i => !result.Gone.Contains(i.Issue)).ToList();
            Issues.Clear();
            Issues.ReplaceAll(left);
            foreach (var c in Categories.Where(c => c.Count is not null)) c.Count = left.Count(i => i.Issue.CategoryId == c.Category.Id);
            LoadBackups();
            UpdateSelection();
            StatusText = fixedText;
            if (result.Cancelled) return;

            // check again so the table shows the real state
            var cats = Categories.Where(c => c.IsChecked).ToList();
            List<RegIssue> found;
            try { found = await Task.Run(() => RegistryCleaner.Scan(cats.Select(c => c.Category), n => _live = n, ct), ct); }
            catch (OperationCanceledException) { return; } // the fixed ones are out of the table already
            Issues.Clear();
            Issues.ReplaceAll(found.Select(issue => new RegIssueRowVm(issue, UpdateSelection)));
            foreach (var c in Categories) c.Count = c.IsChecked ? found.Count(f => f.CategoryId == c.Category.Id) : null;
            UpdateSelection();
        }, () => _live);

        if (result is null) return;
        var msg = (result.Cancelled ? "The fix was cancelled. What was fixed until then stays fixed.\n\n" : "") + $"Fixed: {result.Fixed:N0} items.";
        if (result.AlreadyFine > 0) msg += $"\n\n{result.AlreadyFine} {(result.AlreadyFine == 1 ? "item was" : "items were")} fine again since the check and left alone.";
        if (result.BackupFile is not null) msg += $"\n\nBackup: {result.BackupFile}";
        if (result.SkippedNoBackup > 0) msg += $"\n\n{result.SkippedNoBackup} items could not be backed up and were therefore left unchanged.";
        if (result.Errors.Count > 0) msg += "\n\n" + string.Join("\n", result.Errors.Take(10));
        Dialogs.Info(msg);
    }

    private async Task RestoreAsync()
    {
        if (SelectedBackup is not { } b) return;
        if (RegistryCleaner.BackupTouchesLocalMachine(b.Path) && !Admin.IsElevated)
        {
            Dialogs.Error("This backup contains HKEY_LOCAL_MACHINE keys – run Purgia as administrator to restore it.");
            return;
        }
        if (!Dialogs.Confirm($"Restore the registry from the backup of {b.Created:d MMM yyyy HH:mm:ss}?\n\nKeys and values from the backup are written back to the registry.", "Restore backup"))
            return;

        (bool Ok, string Message) r = default;
        await RunBusyAsync("Restoring backup…", async _ =>
        {
            r = await Task.Run(() => RegistryCleaner.RestoreBackup(b.Path));
            StatusText = r.Ok ? "Backup restored." : "Restore failed.";
        });
        if (r.Ok) Dialogs.Info("The backup was restored. Run the check again to see the current state.");
        else Dialogs.Error(r.Message ?? "Restore failed.");
    }

    /// <summary>Opens regedit at the key</summary>
    private static void OpenInRegedit(RegIssue issue)
    {
        try
        {
            var full = (issue.Hive == Microsoft.Win32.RegistryHive.LocalMachine ? "HKEY_LOCAL_MACHINE" : "HKEY_CURRENT_USER") + "\\" + issue.KeyPath;
            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Applets\Regedit"))
                k.SetValue("LastKey", "Computer\\" + full);
            ProcessRunner.Open("regedit.exe", "/m");
        }
        catch (Exception ex)
        {
            Dialogs.Error(ex.Message);
        }
    }
}
