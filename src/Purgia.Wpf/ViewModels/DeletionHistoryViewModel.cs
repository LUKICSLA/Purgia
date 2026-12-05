using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Purgia.Core.Recovery;
using Purgia.Core.SystemTools;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed class UsnEventVm(UsnEvent e)
{
    public UsnEvent Event { get; } = e;
    public DateTime TimeUtc => Event.TimeUtc;
    public string Name => Event.Name + (Event.IsDirectory ? "\\" : "");
    public string Folder => Event.Folder.Length > 0 ? Event.Folder : "(folder no longer known)";
    public string ActionText => Event.Action switch
    {
        UsnAction.MovedToRecycleBin => "Moved to Recycle Bin",
        UsnAction.EmptiedFromRecycleBin => "Deleted from Recycle Bin",
        _ => "Deleted",
    };
    public bool IsNoise { get; } = UsnJournal.IsNoise(e);
}

/// <summary>What was deleted, where and when - from the NTFS change journal</summary>
public sealed class DeletionHistoryViewModel : PageViewModel
{
    private static readonly Dictionary<string, TimeSpan?> Periods = new()
    {
        ["Last 24 hours"] = TimeSpan.FromDays(1),
        ["Last 7 days"] = TimeSpan.FromDays(7),
        ["Last 30 days"] = TimeSpan.FromDays(30),
        ["Everything in the journal"] = null,
    };

    private readonly Action<string, string> _openInRecovery;
    private string _drive;
    private string _period = "Last 7 days";
    private bool _hideNoise = true;
    private string _filter = "";
    private string _summary = "";
    private UsnEventVm? _selected;

    public DeletionHistoryViewModel(Action<string, string> openInRecovery)
    {
        _openInRecovery = openInRecovery;
        Drives = DriveInfo.GetDrives()
            .Where(d => { try { return d.IsReady && d.DriveFormat == "NTFS" && d.DriveType is DriveType.Fixed or DriveType.Removable; } catch { return false; } })
            .Select(d => d.Name[..2]).ToList();
        _drive = Drives.FirstOrDefault(d => Environment.GetFolderPath(Environment.SpecialFolder.Windows).StartsWith(d, StringComparison.OrdinalIgnoreCase))
                 ?? Drives.FirstOrDefault() ?? "C:";
        View = CollectionViewSource.GetDefaultView(Rows);
        View.Filter = o => o is UsnEventVm r && Matches(r);
        LoadCommand = new AsyncCommand(LoadAsync, () => IsIdle);
        FindInRecoveryCommand = new RelayCommand(FindInRecovery, () => IsIdle && Selected is not null);
    }

    public override string Title => "Deletion history";
    public override string Glyph => ""; // trash can

    public List<string> Drives { get; }
    public string Drive { get => _drive; set { if (SetProperty(ref _drive, value)) Rows.Clear(); } }
    public IEnumerable<string> PeriodOptions => Periods.Keys;
    public string Period { get => _period; set { if (SetProperty(ref _period, value)) Refresh(); } }
    public bool HideNoise { get => _hideNoise; set { if (SetProperty(ref _hideNoise, value)) Refresh(); } }
    public string Filter { get => _filter; set { if (SetProperty(ref _filter, value ?? "")) Refresh(); } }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public UsnEventVm? Selected { get => _selected; set => SetProperty(ref _selected, value); }
    public ObservableCollection<UsnEventVm> Rows { get; } = new();
    public ICollectionView View { get; }
    public ICommand LoadCommand { get; }
    public ICommand FindInRecoveryCommand { get; }

    private bool Matches(UsnEventVm r)
    {
        if (_hideNoise && r.IsNoise) return false;
        if (Periods[_period] is { } span && r.TimeUtc < DateTime.UtcNow - span) return false;
        return _filter.Length == 0 || r.Event.FullPath.Contains(_filter, StringComparison.OrdinalIgnoreCase);
    }

    private void Refresh()
    {
        View.Refresh();
        int shown = View.Cast<object>().Count();
        if (Rows.Count > 0)
            Summary = $"Shown {shown:N0} of {Rows.Count:N0} deletions" + (Rows.Count > 0 ? $" · journal reaches back to {Rows.Min(r => r.TimeUtc).ToLocalTime():g}" : "");
    }

    private async Task LoadAsync()
    {
        if (!Admin.IsElevated)
        {
            if (Dialogs.Confirm("Reading the change journal needs administrator rights.\n\nRestart Purgia as administrator?"))
                if (Admin.RestartElevated()) Application.Current.Shutdown();
            return;
        }
        Rows.Clear();
        var drive = Drive;
        await RunBusyAsync($"Reading the change journal of {drive}…", async ct =>
        {
            var events = await Task.Run(() => UsnJournal.ReadDeletions(drive, ct), ct);
            foreach (var e in events) Rows.Add(new UsnEventVm(e));
            Refresh();
            StatusText = "Journal loaded.";
        });
    }

    private void FindInRecovery()
    {
        if (Selected is not { } r) return;
        _openInRecovery(Drive, System.IO.Path.GetFileNameWithoutExtension(r.Event.Name));
    }
}
