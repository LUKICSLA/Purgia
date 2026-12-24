using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using Purgia.Core.IO;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed class TargetDriveVm(string drive, string label)
{
    public string Drive { get; } = drive;
    public string Label { get; } = label;
    public override string ToString() => Label;
}

/// <summary>Moves a big folder to another drive; a junction keeps the old path working</summary>
public sealed class FolderMoverViewModel : PageViewModel
{
    private string _folder = "";
    private TargetDriveVm? _target;
    private string _info = "Choose a big folder on a full drive (a game, a program, an old project) and a drive with free space.";
    private MovedFolder? _selectedMoved;
    private volatile string _live = "";

    public FolderMoverViewModel()
    {
        BrowseCommand = new RelayCommand(() => { if (Dialogs.PickFolder(Folder.Length > 0 ? Folder : null, "Folder to move") is { } f) Folder = f; }, () => IsIdle);
        CheckCommand = new AsyncCommand(CheckAsync, () => IsIdle && Directory.Exists(Folder));
        MoveCommand = new AsyncCommand(MoveAsync, () => IsIdle && Directory.Exists(Folder) && Target is not null);
        MoveBackCommand = new AsyncCommand(MoveBackAsync, () => IsIdle && SelectedMoved is not null);
        OpenCommand = new RelayCommand(() => { if (SelectedMoved is { } m) Dialogs.OpenFolder(m.Target); }, () => SelectedMoved is not null);
        foreach (var m in App.Settings.MovedFolders) Moved.Add(m);
    }

    private const string ProgramsFolder = "\\Moved by Purgia (programs)";

    /// <summary>Programs go to a folder of their own that only administrators can change, like Program Files</summary>
    private static string TargetFor(string folder, TargetDriveVm t) => FolderMover.IsProgramFolder(folder) ? t.Drive[..2] + ProgramsFolder : t.Drive;

    public override string Title => "Move to another drive";
    public override string Glyph => ""; // move

    public ObservableCollection<TargetDriveVm> Targets { get; } = new();
    public ObservableCollection<MovedFolder> Moved { get; } = new();
    public string Folder { get => _folder; set { if (SetProperty(ref _folder, value ?? "")) RefreshTargets(); } }
    public TargetDriveVm? Target { get => _target; set => SetProperty(ref _target, value); }
    public string Info { get => _info; private set => SetProperty(ref _info, value); }
    public MovedFolder? SelectedMoved { get => _selectedMoved; set => SetProperty(ref _selectedMoved, value); }
    public ICommand BrowseCommand { get; }
    public ICommand CheckCommand { get; }
    public ICommand MoveCommand { get; }
    public ICommand MoveBackCommand { get; }
    public ICommand OpenCommand { get; }

    public override void OnActivated() => RefreshTargets();

    /// <summary>Local NTFS drives other than the folder's own; removable drives are left out - the link would break when unplugged</summary>
    private void RefreshTargets()
    {
        var source = Folder.Length >= 2 ? Folder[..2] : "";
        var keep = Target?.Drive;
        Targets.Clear();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady || d.DriveFormat != "NTFS") continue;
                var name = d.Name[..2];
                if (name.Equals(source, StringComparison.OrdinalIgnoreCase)) continue;
                var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "" : d.VolumeLabel + " ";
                Targets.Add(new TargetDriveVm(name + "\\Moved by Purgia", $"{name} {label}– free {ByteSize.Format(d.AvailableFreeSpace)} of {ByteSize.Format(d.TotalSize)}"));
            }
            catch { }
        }
        Target = Targets.FirstOrDefault(t => t.Drive == keep) ?? Targets.OrderByDescending(t => t.Label).FirstOrDefault();
    }

    private async Task CheckAsync()
    {
        var folder = Folder;
        await RunBusyAsync("Measuring the folder…", async ct =>
        {
            var (size, files) = await Task.Run(() => FolderMover.Measure(folder, ct), ct);
            var why = Target is { } t ? FolderMover.Refusal(folder, TargetFor(folder, t)) : "There is no other local NTFS drive to move to.";
            var apps = await Task.Run(() => FileLocks.WhoLocks(SafeWalker.EnumerateFiles(folder, "*", true, ct).Select(f => f.Path).Take(1000).ToList()), ct);
            Info = $"{files:N0} files · {ByteSize.Format(size)}" +
                   (why is null ? $" – can be moved to {TargetFor(folder, Target!)}." : $" – {why}") +
                   (apps.Count > 0 ? $" Currently open in: {FileLocks.Describe(apps)} – close it before moving." : "");
        }, () => _live);
    }

    private async Task MoveAsync()
    {
        if (Target is not { } t) return;
        var folder = Folder;
        var parent = TargetFor(folder, t);
        if (FolderMover.Refusal(folder, parent) is { } why) { Dialogs.Info(why); return; }
        bool programFolder = FolderMover.IsProgramFolder(folder);
        if (programFolder && !Admin.IsElevated)
        {
            if (Dialogs.Confirm("Moving a program folder needs administrator rights.\n\nRestart Purgia as administrator?"))
                if (Admin.RestartElevated()) Application.Current.Shutdown();
            return;
        }
        if (!Dialogs.Confirm($"Move\n{folder}\nto\n{parent}?\n\n" +
                             "Purgia copies the folder, checks the copy, and leaves a link (junction) at the old place – programs, shortcuts and games keep working with the old path. " +
                             "Close everything that uses the folder first. Keep the target drive connected; “Move back” returns the folder any time.", "Move to another drive"))
            return;
        MovedFolder? moved = null;
        _copied = null;
        await RunBusyAsync("Moving the folder…", async ct =>
        {
            if (!FolderMover.IsProgramFolder(folder)) Directory.CreateDirectory(parent);
            moved = await Task.Run(() => FolderMover.Move(folder, parent,
                new PctProgress(ShowCopied), l => _live = l, ct), ct);
        }, () => _live, () => _copied);
        if (moved is null) return;
        App.Settings.MovedFolders.Add(moved);
        App.SaveSettings();
        Moved.Add(moved);
        Info = $"Moved {ByteSize.Format(moved.Size)} to {moved.Target}. “{moved.Original}” now points there and freed the space on {moved.Original[..2]}.";
        RefreshTargets();
    }

    private async Task MoveBackAsync()
    {
        if (SelectedMoved is not { } m) return;
        if (!Dialogs.Confirm($"Move\n{m.Target}\nback to\n{m.Original}?\n\nClose everything that uses the folder first.", "Move back")) return;
        bool done = false;
        _copied = null;
        await RunBusyAsync("Moving the folder back…", async ct =>
        {
            await Task.Run(() => FolderMover.MoveBack(m, new PctProgress(ShowCopied), ct), ct);
            done = true;
        }, () => _live, () => _copied);
        if (!done) return;
        App.Settings.MovedFolders.RemoveAll(x => x.Original == m.Original && x.Target == m.Target);
        App.SaveSettings();
        Moved.Remove(m);
        Info = $"“{m.Original}” is back on its original drive.";
        RefreshTargets();
    }

    /// <summary>Share copied; null while the size is measured and while the copy is checked and the original removed</summary>
    private double? _copied;

    private void ShowCopied((long Done, long Total) p)
    {
        _live = $"{ByteSize.Format(p.Done)} of {ByteSize.Format(p.Total)}";
        _copied = p.Done < p.Total ? (double)p.Done / p.Total : null;
    }

    private sealed class PctProgress(Action<(long Done, long Total)> report) : IProgress<(long Done, long Total)>
    {
        public void Report((long Done, long Total) value) => report(value);
    }
}
