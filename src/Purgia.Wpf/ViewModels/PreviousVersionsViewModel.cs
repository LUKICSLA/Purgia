using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Purgia.Core.Recovery;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed class SnapshotRowVm : CheckRowVm
{
    private string _status = "";

    public SnapshotRowVm(SnapshotFile f) : base(f.OriginalPath, false, f.Size, f.LastWriteUtc, null) => File = f;
    public SnapshotFile File { get; }
    public new string Name => System.IO.Path.GetFileName(File.RelativePath);
    public new string Folder => System.IO.Path.GetDirectoryName(File.OriginalPath) ?? "";
    public DateTime SnapshotUtc => File.SnapshotCreated;
    public string StateText => File.State == SnapshotFileState.Deleted ? "Deleted" : "Older version";
    public string Status { get => _status; set => SetProperty(ref _status, value); }
}

/// <summary>Deleted and overwritten files from Windows shadow copies (restore points)</summary>
public sealed class PreviousVersionsViewModel : PageViewModel
{
    private string _folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private bool _includeOlder;
    private string _filter = "";
    private string _info = "Shows files that exist in Windows restore points (shadow copies) but are deleted or changed now. Requires administrator rights.";
    private string _summary = "";
    private volatile string _live = "";

    public PreviousVersionsViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Rows);
        View.Filter = o => o is SnapshotRowVm r && (_filter.Length == 0 || r.File.RelativePath.Contains(_filter, StringComparison.OrdinalIgnoreCase));
        BrowseCommand = new RelayCommand(() => { if (Dialogs.PickFolder(Folder, "Folder to search in shadow copies") is { } f) Folder = f; }, () => IsIdle);
        SearchCommand = new AsyncCommand(SearchAsync, () => IsIdle && Directory.Exists(Folder));
        RestoreOriginalCommand = new AsyncCommand(() => RestoreAsync(null), () => IsIdle && Rows.Any(r => r.IsChecked));
        RestoreToCommand = new AsyncCommand(RestoreToAsync, () => IsIdle && Rows.Any(r => r.IsChecked));
        CheckAllCommand = new RelayCommand(() => { foreach (var r in View.Cast<SnapshotRowVm>()) r.IsChecked = true; });
        CheckNoneCommand = new RelayCommand(() => { foreach (var r in Rows) r.IsChecked = false; });
        OpenProtectionCommand = new RelayCommand(OpenSystemProtection);
    }

    public override string Title => "Previous versions";
    public override string Glyph => ""; // history clock

    public ObservableCollection<SnapshotRowVm> Rows { get; } = new();
    public ICollectionView View { get; }
    public string Folder { get => _folder; set => SetProperty(ref _folder, value); }
    public bool IncludeOlder { get => _includeOlder; set => SetProperty(ref _includeOlder, value); }
    public string Info { get => _info; private set => SetProperty(ref _info, value); }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public string Filter
    {
        get => _filter;
        set { if (SetProperty(ref _filter, value ?? "")) View.Refresh(); }
    }

    public ICommand BrowseCommand { get; }
    public ICommand SearchCommand { get; }
    public ICommand RestoreOriginalCommand { get; }
    public ICommand RestoreToCommand { get; }
    public ICommand CheckAllCommand { get; }
    public ICommand CheckNoneCommand { get; }
    public ICommand OpenProtectionCommand { get; }

    private bool EnsureAdmin()
    {
        if (Admin.IsElevated) return true;
        if (Dialogs.Confirm("Reading shadow copies needs administrator rights.\n\nRestart Purgia as administrator?"))
            if (Admin.RestartElevated()) Application.Current.Shutdown();
        return false;
    }

    private async Task SearchAsync()
    {
        if (!EnsureAdmin()) return;
        var folder = Folder;
        bool older = IncludeOlder;
        Rows.Clear();
        Summary = "";
        await RunBusyAsync("Searching shadow copies…", async ct =>
        {
            var copies = await ShadowCopies.ListAsync(ct);
            var drive = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(folder))?[..2] ?? "";
            var forDrive = copies.Where(c => c.Drive.Equals(drive, StringComparison.OrdinalIgnoreCase)).ToList();
            if (forDrive.Count == 0)
            {
                Info = $"Drive {drive} has no shadow copies. Turn on System Protection for the drive so Windows creates restore points – " +
                       "then even overwritten files can be brought back.";
                StatusText = "No shadow copies.";
                return;
            }
            Info = $"{forDrive.Count} shadow {(forDrive.Count == 1 ? "copy" : "copies")} of {drive} · newest {forDrive[0].Created.ToLocalTime():g} · oldest {forDrive[^1].Created.ToLocalTime():g}";
            var found = await Task.Run(() => ShadowCopies.Find(forDrive, folder, older, new SyncProgress(p => _live = p), ct), ct);
            foreach (var f in found) Rows.Add(new SnapshotRowVm(f));
            int deleted = found.Count(f => f.State == SnapshotFileState.Deleted);
            Summary = $"Deleted: {deleted:N0}" + (older ? $" · older versions: {found.Count - deleted:N0}" : "") + $" · {ByteSize.Format(found.Sum(f => f.Size))}";
            StatusText = "Search finished.";
        }, () => _live);
    }

    private async Task RestoreToAsync()
    {
        if (Dialogs.PickFolder(null, "Where to save the restored files (the folder structure is kept)") is not { } target) return;
        await RestoreAsync(target);
    }

    private async Task RestoreAsync(string? target)
    {
        var rows = Rows.Where(r => r.IsChecked).ToList();
        int ok = 0;
        var errors = new List<string>();
        string? last = null;
        await RunBusyAsync("Restoring files…", async ct =>
        {
            foreach (var r in rows)
            {
                ct.ThrowIfCancellationRequested();
                _live = r.File.RelativePath;
                try
                {
                    last = await Task.Run(() => ShadowCopies.Restore(r.File, target), ct);
                    r.Status = "✓ " + System.IO.Path.GetFileName(last);
                    r.IsChecked = false;
                    ok++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    r.Status = "Error: " + ex.Message;
                    errors.Add($"{r.Name}: {ex.Message}");
                }
            }
            StatusText = $"Restored {ok} of {rows.Count} files.";
        }, () => _live);
        if (errors.Count > 0)
            Dialogs.Info($"Restored {ok} of {rows.Count} files.\n\nFailed:\n" + string.Join("\n", errors.Take(8)) + (errors.Count > 8 ? $"\n… and {errors.Count - 8} more" : ""));
        else if (ok > 0 && last is not null)
            Dialogs.ShowInExplorer(last);
    }

    private static void OpenSystemProtection()
    {
        try { Process.Start(new ProcessStartInfo(Purgia.Core.Util.SystemExe.Find("SystemPropertiesProtection.exe")) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }

    /// <summary>IProgress without UI marshaling</summary>
    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }
}
