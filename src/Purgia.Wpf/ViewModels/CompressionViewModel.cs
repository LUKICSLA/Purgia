using System.Windows;
using System.Windows.Input;
using Purgia.Core.Analysis;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

/// <summary>Transparent compression of folders and Compact OS - space without deleting anything</summary>
public sealed class CompressionViewModel : PageViewModel
{
    private string _folder = "";
    private int _algorithmIndex = 3;
    private string _result = "Choose a folder with programs or games and click Estimate.";
    private string _compactOsText = "";
    private bool? _compactOs;
    private CompressionEstimate? _estimate;
    private volatile string _live = "";

    public CompressionViewModel()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        Suggestions = new[]
        {
            System.IO.Path.Combine(pf86, "Steam", "steamapps", "common"),
            System.IO.Path.Combine(pf, "Epic Games"),
            pf, pf86,
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        }.Where(p => p.Length > 0 && Directory.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        BrowseCommand = new RelayCommand(() => { if (Dialogs.PickFolder(Folder.Length > 0 ? Folder : null, "Folder to compress") is { } f) Folder = f; }, () => IsIdle);
        EstimateCommand = new AsyncCommand(EstimateAsync, () => IsIdle && Directory.Exists(Folder));
        CompressCommand = new AsyncCommand(CompressAsync, () => IsIdle && Directory.Exists(Folder));
        UncompressCommand = new AsyncCommand(UncompressAsync, () => IsIdle && Directory.Exists(Folder));
        CompactOsCommand = new AsyncCommand(ToggleCompactOsAsync, () => IsIdle && _compactOs is not null);
        UpdateCompactOs();
    }

    public override string Title => "Compression";
    public override string Glyph => ""; // package

    public List<string> Suggestions { get; }
    public string Folder { get => _folder; set { if (SetProperty(ref _folder, value ?? "")) { _estimate = null; CommandManager.InvalidateRequerySuggested(); } } }
    public string[] AlgorithmOptions { get; } =
    {
        "XPRESS 4K – fastest, smallest saving", "XPRESS 8K – balanced", "XPRESS 16K – stronger", "LZX – strongest (best for games and programs)",
    };
    public int AlgorithmIndex { get => _algorithmIndex; set => SetProperty(ref _algorithmIndex, value); }
    public string Result { get => _result; private set => SetProperty(ref _result, value); }
    public string CompactOsText { get => _compactOsText; private set => SetProperty(ref _compactOsText, value); }
    public string CompactOsButton => _compactOs == true ? "Turn off Compact OS" : "Turn on Compact OS";

    public ICommand BrowseCommand { get; }
    public ICommand EstimateCommand { get; }
    public ICommand CompressCommand { get; }
    public ICommand UncompressCommand { get; }
    public ICommand CompactOsCommand { get; }

    private void UpdateCompactOs()
    {
        _compactOs = FolderCompression.CompactOsState();
        CompactOsText = _compactOs switch
        {
            true => "Compact OS is ON – Windows system files are stored compressed (saves about 2–4 GB).",
            false => "Compact OS is off. Turning it on compresses Windows system files and saves about 2–4 GB; it takes 10–30 minutes and is safe on any PC with an SSD or a fast CPU.",
            _ => "The Compact OS state could not be read.",
        };
        OnPropertyChanged(nameof(CompactOsButton));
    }

    private bool CheckFolder()
    {
        if (FolderCompression.Refusal(Folder) is { } why) { Dialogs.Info(why); return false; }
        try
        {
            if (new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(Folder))!).DriveFormat != "NTFS")
            {
                Dialogs.Info("Transparent compression works only on NTFS drives.");
                return false;
            }
        }
        catch { }
        return true;
    }

    private async Task EstimateAsync()
    {
        if (!CheckFolder()) return;
        var folder = Folder;
        await RunBusyAsync("Estimating the saving…", async ct =>
        {
            var e = await Task.Run(() => FolderCompression.Estimate(folder, ct, p => _live = p), ct);
            _estimate = e;
            Result = $"{e.Files:N0} files · {ByteSize.Format(e.Size)} · on disk now {ByteSize.Format(e.OnDisk)}" +
                     (e.AlreadyCompressed ? " (already partly compressed)" : "") +
                     $"\nEstimated on disk after LZX compression: {ByteSize.Format(e.EstimatedOnDisk)} – saves about {ByteSize.Format(e.Savings)}" +
                     (e.Size > 0 ? $" ({(double)e.Savings / Math.Max(1, e.OnDisk):P0})." : ".");
            StatusText = "Estimate finished.";
        }, () => _live);
    }

    private bool NeedsAdmin(string folder) =>
        folder.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase) ||
        folder.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), StringComparison.OrdinalIgnoreCase);

    private bool EnsureAdmin(string what)
    {
        if (Admin.IsElevated) return true;
        if (Dialogs.Confirm($"{what} needs administrator rights.\n\nRestart Purgia as administrator?"))
            if (Admin.RestartElevated()) Application.Current.Shutdown();
        return false;
    }

    private async Task CompressAsync()
    {
        if (!CheckFolder()) return;
        var folder = Folder;
        if (NeedsAdmin(folder) && !EnsureAdmin("Compressing program folders")) return;
        var alg = FolderCompression.Algorithms[Math.Clamp(AlgorithmIndex, 0, 3)];
        if (!Dialogs.Confirm($"Compress all files in\n{folder}\nwith {alg}?\n\n" +
                             "Files stay where they are and open normally – Windows unpacks them in memory while reading. " +
                             "Best for programs and games, which are mostly read. A file that a program rewrites is stored uncompressed again. " +
                             "Close programs and games from this folder first; it can take several minutes.", "Compress folder"))
            return;
        var before = _estimate?.OnDisk;
        await RunBusyAsync("Compressing…", async ct =>
        {
            int code = await FolderCompression.CompressAsync(folder, alg, l => _live = l, ct);
            var after = await Task.Run(() => FolderCompression.Estimate(folder, ct), ct);
            _estimate = after;
            Result = $"Compressed ({alg}). On disk now {ByteSize.Format(after.OnDisk)} of {ByteSize.Format(after.Size)}" +
                     (before is { } b && b > after.OnDisk ? $" – freed {ByteSize.Format(b - after.OnDisk)}." : ".") +
                     (code != 0 ? $"\nSome files were skipped (in use or protected), exit code {code}." : "");
            StatusText = "Compression finished.";
            LiveLog.Done(Result.Split('\n')[0]);
        }, () => _live);
    }

    private async Task UncompressAsync()
    {
        var folder = Folder;
        if (NeedsAdmin(folder) && !EnsureAdmin("Uncompressing program folders")) return;
        if (!Dialogs.Confirm($"Uncompress all files in\n{folder}?\n\nThe folder will take its full size on the disk again.", "Uncompress folder")) return;
        await RunBusyAsync("Uncompressing…", async ct =>
        {
            await FolderCompression.UncompressAsync(folder, l => _live = l, ct);
            var after = await Task.Run(() => FolderCompression.Estimate(folder, ct), ct);
            _estimate = after;
            Result = $"Uncompressed. On disk now {ByteSize.Format(after.OnDisk)}.";
            StatusText = "Done.";
        }, () => _live);
    }

    private async Task ToggleCompactOsAsync()
    {
        if (!EnsureAdmin("Compact OS")) return;
        bool on = _compactOs != true;
        if (!Dialogs.Confirm(on
                ? "Turn on Compact OS?\n\nWindows compresses its system files (saves about 2–4 GB). It takes 10–30 minutes; the PC can be used meanwhile."
                : "Turn off Compact OS?\n\nWindows system files will be stored uncompressed again and take 2–4 GB more.", "Compact OS"))
            return;
        await RunBusyAsync(on ? "Compressing Windows (Compact OS)…" : "Uncompressing Windows…", async ct =>
        {
            int code = await FolderCompression.SetCompactOsAsync(on, l => _live = l, ct);
            UpdateCompactOs();
            StatusText = code == 0 ? "Compact OS changed." : $"compact.exe ended with code {code}.";
        }, () => _live);
    }
}
