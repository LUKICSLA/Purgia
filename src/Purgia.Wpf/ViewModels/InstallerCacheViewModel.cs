using System.Collections.ObjectModel;
using System.Windows.Input;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed class InstallerOrphanRowVm(InstallerOrphan file, Action onChanged) : ObservableObject
{
    private bool _isChecked = !file.Caution;

    public InstallerOrphan File { get; } = file;
    public string Name => System.IO.Path.GetFileName(File.Path);
    public string Type => File.IsPatch ? "Update (.msp)" : "Installer (.msi)";
    public string Product => File.Product.Length > 0 ? File.Product : "(no description)";
    public string Author => File.Author;
    public long Size => File.Size;
    public DateTime Modified => File.Modified;
    public bool Caution => File.Caution;
    public bool IsChecked { get => _isChecked; set { if (SetProperty(ref _isChecked, value)) onChanged(); } }
}

/// <summary>Orphaned .msi / .msp files in C:\Windows\Installer - moved to a backup folder or deleted after confirmation</summary>
public sealed class InstallerCacheViewModel : PageViewModel
{
    private string _summary = "Click Scan - Purgia compares C:\\Windows\\Installer with the programs and updates Windows has installed.";
    private string _selectionText = "";

    public InstallerCacheViewModel()
    {
        ScanCommand = new AsyncCommand(ScanAsync, () => IsIdle && IsAdmin);
        MoveCommand = new AsyncCommand(MoveAsync, () => IsIdle && IsAdmin && Files.Any(f => f.IsChecked));
        DeleteCommand = new AsyncCommand(DeleteAsync, () => IsIdle && IsAdmin && Files.Any(f => f.IsChecked));
        RestoreCommand = new AsyncCommand(RestoreAsync, () => IsIdle && IsAdmin);
        CheckAllCommand = new RelayCommand(() => SetAll(true), () => IsIdle && Files.Count > 0);
        CheckNoneCommand = new RelayCommand(() => SetAll(false), () => IsIdle && Files.Count > 0);
        if (!IsAdmin) _summary = "Reading the installed programs of all users and changing C:\\Windows\\Installer needs administrator rights - use \"Run as administrator\" at the bottom left.";
    }

    public override string Title => "Installer leftovers";
    public override string Glyph => "\uE7C3"; // page

    public ObservableCollection<InstallerOrphanRowVm> Files { get; } = new();
    public bool IsAdmin { get; } = Admin.IsElevated;
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public string SelectionText { get => _selectionText; private set => SetProperty(ref _selectionText, value); }

    public ICommand ScanCommand { get; }
    public ICommand MoveCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand RestoreCommand { get; }
    public ICommand CheckAllCommand { get; }
    public ICommand CheckNoneCommand { get; }

    private void SetAll(bool on)
    {
        foreach (var f in Files) f.IsChecked = on;
    }

    private void UpdateSelection()
    {
        var sel = Files.Where(f => f.IsChecked).ToList();
        SelectionText = $"Selected: {sel.Count} {Plural(sel.Count, "file", "files", "files")}, {ByteSize.Format(sel.Sum(f => f.Size))}";
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task ScanAsync()
    {
        Files.Clear();
        InstallerScan? scan = null;
        await RunBusyAsync("Comparing the Installer folder with installed programs...", async ct =>
        {
            scan = await Task.Run(() => InstallerCache.Scan(ct), ct);
        });
        if (scan is null) { Summary = "The scan did not finish - nothing was marked."; UpdateSelection(); return; }

        foreach (var o in scan.Orphans.OrderByDescending(o => o.Size)) Files.Add(new InstallerOrphanRowVm(o, UpdateSelection));
        long total = scan.Orphans.Sum(o => o.Size);
        Summary = scan.Orphans.Count == 0
            ? $"No orphaned files. All {scan.FilesInFolder} installer files ({ByteSize.Format(scan.ReferencedBytes)}) belong to {scan.Products} installed programs and {scan.Patches} updates."
            : $"{scan.Orphans.Count} orphaned {Plural(scan.Orphans.Count, "file takes", "files take", "files take")} {ByteSize.Format(total)}. " +
              $"{scan.Referenced} files still belong to {scan.Products} installed programs and {scan.Patches} updates and stay untouched." +
              (scan.SkippedRecent > 0 ? $" {scan.SkippedRecent} files from the last two days are left out." : "") +
              (scan.Orphans.Any(o => o.Caution) ? " Adobe files are left unticked - Adobe products may still need them." : "");
        StatusText = $"Scan finished: {scan.Orphans.Count} orphaned files.";
        UpdateSelection();
    }

    private bool CheckNoInstall()
    {
        if (!InstallerCache.InstallRunning()) return true;
        Dialogs.Error("A program is being installed or uninstalled right now. Wait until it finishes, then scan again.", "Installer leftovers");
        return false;
    }

    private async Task MoveAsync()
    {
        var sel = Files.Where(f => f.IsChecked).ToList();
        if (!CheckNoInstall()) return;
        var root = Dialogs.PickFolder(null, "Choose where to keep the backup (ideally another drive or a USB disk)");
        if (root is null) return;
        var winRoot = Path.GetPathRoot(InstallerCache.Folder);
        if (string.Equals(Path.GetPathRoot(Path.GetFullPath(root)), winRoot, StringComparison.OrdinalIgnoreCase) &&
            !Dialogs.Confirm($"The backup folder is on the same drive ({winRoot}) - moving there does not free any space on it.\n\nMove anyway?", "Installer leftovers"))
            return;
        if (!Dialogs.Confirm($"Move {sel.Count} orphaned installer {Plural(sel.Count, "file", "files", "files")} ({ByteSize.Format(sel.Sum(f => f.Size))}) to\n{root}?\n\n" +
                             "They are not used by any installed program. If a program ever asks for its installation source during repair or uninstall, " +
                             "put them back with \"Restore from backup\".", "Move to backup"))
            return;

        (string Folder, long Bytes, List<string> Errors) result = default;
        await RunBusyAsync("Moving installer files...", async ct =>
        {
            result = await Task.Run(() => InstallerCache.MoveToBackup(sel.Select(f => f.File).ToList(), root, ct), ct);
        });
        if (result.Folder is null) return;
        Finish($"Moved {ByteSize.Format(result.Bytes)} to {result.Folder}.", result.Errors);
    }

    private async Task DeleteAsync()
    {
        var sel = Files.Where(f => f.IsChecked).ToList();
        if (!CheckNoInstall()) return;
        if (!Dialogs.Confirm($"Delete {sel.Count} orphaned installer {Plural(sel.Count, "file", "files", "files")} ({ByteSize.Format(sel.Sum(f => f.Size))}) permanently?\n\n" +
                             "They are not used by any installed program, but they can't be restored - \"Move to backup\" is the safer choice.", "Delete permanently"))
            return;
        if (!Dialogs.Confirm("Really delete them permanently? This can't be undone.", "Delete permanently")) return;

        (long Bytes, List<string> Errors) result = default;
        await RunBusyAsync("Deleting installer files...", async ct =>
        {
            result = await Task.Run(() => InstallerCache.Delete(sel.Select(f => f.File).ToList(), ct), ct);
        });
        if (result.Errors is null) return;
        Finish($"Deleted {ByteSize.Format(result.Bytes)}.", result.Errors);
    }

    private async Task RestoreAsync()
    {
        var folder = Dialogs.PickFolder(null, "Choose a \"Purgia Installer backup\" folder");
        if (folder is null) return;
        (int Restored, List<string> Errors, List<string> Unknown) result = default;
        await RunBusyAsync("Restoring installer files...", async _ =>
        {
            result = await Task.Run(() => InstallerCache.Restore(folder));
        });
        if (result.Errors is null || result.Unknown is null) return;
        if (result.Unknown.Count > 0)
        {
            if (Dialogs.Confirm($"Purgia does not recognize {result.Unknown.Count} {Plural(result.Unknown.Count, "file", "files", "files")} in this backup:\n" +
                                string.Join("\n", result.Unknown.Take(8)) + (result.Unknown.Count > 8 ? "\n..." : "") +
                                "\n\nThat is normal for a backup made by an older version of Purgia or before Windows was installed again. It can also mean that somebody changed the files, " +
                                "and Windows runs them with full rights.\n\nRestore them only if nobody else had access to the backup folder. Restore?", "Restore installer files"))
            {
                var first = result;
                result = default;
                await RunBusyAsync("Restoring installer files...", async _ =>
                {
                    result = await Task.Run(() => InstallerCache.Restore(folder, trustUnknown: true));
                });
                result = result.Errors is null ? first : (result.Restored + first.Restored, result.Errors, first.Unknown);
            }
            else result.Errors.AddRange(result.Unknown.Select(n => n + ": not recognized, left in the backup"));
        }
        Finish($"Restored {result.Restored} {Plural(result.Restored, "file", "files", "files")} to C:\\Windows\\Installer.", result.Errors);
    }

    private void Finish(string message, List<string> errors)
    {
        StatusText = message;
        LiveLog.Done("Installer leftovers: " + message);
        Dialogs.Info(errors.Count == 0 ? message
            : message + $"\n\nSkipped ({errors.Count}):\n" + string.Join("\n", errors.Take(15)) + (errors.Count > 15 ? "\n..." : ""));
        if (ScanCommand.CanExecute(null)) ScanCommand.Execute(null);
    }
}
