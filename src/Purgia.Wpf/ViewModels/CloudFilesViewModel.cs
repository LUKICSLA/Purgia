using System.Collections.ObjectModel;
using System.Windows.Input;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed class CloudFolderRowVm(CloudFolder folder, Action onChanged) : ObservableObject
{
    private bool _isChecked;

    public CloudFolder Folder { get; } = folder;
    public string Provider => Folder.Root.Provider;
    public string Name => Folder.Name.Length == 0 ? "(files directly in " + System.IO.Path.GetFileName(Folder.Root.Path) + ")" : Folder.Name;
    public string FullPath => Folder.Name.Length == 0 ? Folder.Root.Path : System.IO.Path.Combine(Folder.Root.Path, Folder.Name);
    public int Count => Folder.Files.Count;
    public long Size => Folder.Size;
    public long PinnedSize => Folder.PinnedSize;
    public string PinnedText => PinnedSize > 0 ? ByteSize.Format(PinnedSize) : "";
    public bool IsChecked { get => _isChecked; set { if (SetProperty(ref _isChecked, value)) onChanged(); } }
}

public sealed record AgeChoice(int Days, string Text);

/// <summary>Frees space taken by downloaded cloud files - they become online-only and stay in the cloud</summary>
public sealed class CloudFilesViewModel : PageViewModel
{
    private string _summary = "Click Scan - Purgia lists the cloud files (OneDrive, Dropbox, iCloud...) that are also stored on this PC.";
    private string _selectionText = "";
    private AgeChoice _age;
    private bool _includePinned;
    private volatile string _live = "";

    public CloudFilesViewModel()
    {
        Ages = new[]
        {
            new AgeChoice(0, "all files"), new AgeChoice(30, "not changed for 30 days"), new AgeChoice(90, "not changed for 3 months"),
            new AgeChoice(180, "not changed for 6 months"), new AgeChoice(365, "not changed for a year"),
        };
        _age = Ages[1];
        ScanCommand = new AsyncCommand(ScanAsync, () => IsIdle);
        FreeCommand = new AsyncCommand(FreeAsync, () => IsIdle && Folders.Any(f => f.IsChecked));
        CheckAllCommand = new RelayCommand(() => SetAll(true), () => IsIdle && Folders.Count > 0);
        CheckNoneCommand = new RelayCommand(() => SetAll(false), () => IsIdle && Folders.Count > 0);
        OpenCommand = new RelayCommand(o => { if (o is CloudFolderRowVm r) Dialogs.OpenFolder(r.FullPath); });
    }

    public override string Title => "Cloud files";
    public override string Glyph => ""; // cloud

    public ObservableCollection<CloudFolderRowVm> Folders { get; } = new();
    public IReadOnlyList<AgeChoice> Ages { get; }
    public AgeChoice Age { get => _age; set => SetProperty(ref _age, value); }
    public bool IncludePinned { get => _includePinned; set { if (SetProperty(ref _includePinned, value)) UpdateSelection(); } }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public string SelectionText { get => _selectionText; private set => SetProperty(ref _selectionText, value); }

    public ICommand ScanCommand { get; }
    public ICommand FreeCommand { get; }
    public ICommand CheckAllCommand { get; }
    public ICommand CheckNoneCommand { get; }
    public ICommand OpenCommand { get; }

    private void SetAll(bool on)
    {
        foreach (var f in Folders) f.IsChecked = on;
    }

    private long SelectedBytes() => Folders.Where(f => f.IsChecked).Sum(f => IncludePinned ? f.Size : f.Size - f.PinnedSize);

    private void UpdateSelection()
    {
        int n = Folders.Count(f => f.IsChecked);
        SelectionText = $"Selected: {n} {Plural(n, "folder", "folders", "folders")}, {ByteSize.Format(SelectedBytes())} can be freed";
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task ScanAsync()
    {
        Folders.Clear();
        int roots = 0;
        bool finished = false;
        await RunBusyAsync("Looking for downloaded cloud files...", async ct =>
        {
            var found = await Task.Run(() =>
            {
                var all = new List<CloudFolder>();
                var rs = CloudFiles.Roots();
                roots = rs.Count;
                foreach (var r in rs)
                {
                    _live = r.Path;
                    all.AddRange(CloudFiles.Scan(r, Age.Days, p => _live = p, ct));
                }
                return all;
            }, ct);
            foreach (var f in found.OrderByDescending(f => f.Size)) Folders.Add(new CloudFolderRowVm(f, UpdateSelection));
            finished = true;
        }, () => _live);
        if (!finished) { Summary = "The scan did not finish."; UpdateSelection(); return; }

        long total = Folders.Sum(f => f.Size), pinned = Folders.Sum(f => f.PinnedSize);
        Summary = roots == 0
            ? "No cloud folder found. OneDrive, Dropbox and iCloud folders appear here when their \"Files On-Demand\" (online-only files) is turned on."
            : Folders.Count == 0
                ? $"Nothing to free in {roots} cloud {Plural(roots, "folder", "folders", "folders")} - the files ({Age.Text}) are already online-only."
                : $"{ByteSize.Format(total)} of cloud files ({Age.Text}) is also stored on this PC" +
                  (pinned > 0 ? $", {ByteSize.Format(pinned)} of it set to \"Always keep on this device\"." : ".") +
                  " Freeing space keeps them in the cloud and in Explorer; they download again when you open them.";
        StatusText = $"Scan finished: {Folders.Count} {Plural(Folders.Count, "folder", "folders", "folders")} with downloaded files.";
        UpdateSelection();
    }

    private async Task FreeAsync()
    {
        var sel = Folders.Where(f => f.IsChecked).ToList();
        long bytes = SelectedBytes();
        if (!Dialogs.Confirm($"Free up {ByteSize.Format(bytes)} in {sel.Count} {Plural(sel.Count, "folder", "folders", "folders")}?\n\n" +
                             "The files are not deleted: they stay in the cloud and in Explorer and download again when you open them. " +
                             "Without an internet connection they can't be opened until then." +
                             (IncludePinned ? "\n\nFiles set to \"Always keep on this device\" are switched to online-only too." : ""),
                             "Free up space"))
            return;

        (int Done, long Bytes, List<string> Errors) result = default;
        await RunBusyAsync("Switching files to online-only...", async ct =>
        {
            result = await Task.Run(() => CloudFiles.FreeUpSpace(sel.SelectMany(f => f.Folder.Files), IncludePinned, ct), ct);
        });
        if (result.Errors is null) return;

        var msg = $"{result.Done:N0} {Plural(result.Done, "file", "files", "files")} ({ByteSize.Format(result.Bytes)}) switched to online-only. " +
                  "The cloud app removes the local copies in the background - usually within a few minutes.";
        StatusText = msg;
        LiveLog.Done("Cloud files: " + msg);
        Dialogs.Info(result.Errors.Count == 0 ? msg
            : msg + $"\n\nSkipped ({result.Errors.Count}):\n" + string.Join("\n", result.Errors.Take(15)) + (result.Errors.Count > 15 ? "\n..." : ""));
        foreach (var f in sel) Folders.Remove(f);
        UpdateSelection();
    }
}
