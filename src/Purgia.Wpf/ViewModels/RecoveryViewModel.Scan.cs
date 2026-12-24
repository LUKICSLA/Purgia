using Purgia.Core.Recovery;
using Purgia.Core.Util;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public partial class RecoveryViewModel
{
    private readonly Dictionary<string, string> _sourceLabels = new();

    /// <summary>Lost or deleted partitions on the physical disks (or inside the selected image) become sources</summary>
    private async Task FindPartitionsAsync()
    {
        var image = LostPartitions.ImageOf(Drive);
        if (image is null && !EnsureAdmin("Searching the physical disks for lost partitions")) return;
        var search = new LostPartitions();
        await RunBusyAsync("Searching for lost partitions…", async ct =>
        {
            await search.SearchAsync(image, ct);
            StatusText = $"Partitions found: {search.Found.Count}, lost: {search.Lost.Count()}";
        }, () => search.Status, () => search.Share);

        var found = search.Found;
        var lost = search.Lost.ToList();
        foreach (var (p, disk) in lost)
        {
            _sourceLabels[p.Source] = LostPartitions.Describe(p, disk);
            if (!Drives.Contains(p.Source)) Drives.Add(p.Source);
        }
        if (lost.Count == 0)
        {
            Dialogs.Info(found.Count == 0
                ? "No file systems were found."
                : $"Found {found.Count} partitions, all of them are in the partition table – nothing is lost.\n\nIf a partition was formatted, scan it normally or run the deep scan.");
            return;
        }
        Dialogs.Info($"Found {lost.Count} lost or deleted {(lost.Count == 1 ? "partition" : "partitions")}:\n\n" +
                     string.Join("\n", lost.Select(l => _sourceLabels[l.Partition.Source])) +
                     "\n\nThey were added to the source list – the first one is selected. Run “Search for deleted files” to see its files; recover them to another disk.");
        Drive = lost[0].Partition.Source;
    }

    private static double? Share(double done, double total) => total > 0 ? Math.Min(1, done / total) : null;

    private void OpenImage()
    {
        var path = Dialogs.OpenFile("Disk images (*.img;*.dd;*.raw;*.bin;*.ima)|*.img;*.dd;*.raw;*.bin;*.ima|All files|*.*",
            "Open an NTFS disk image");
        if (path is null) return;
        if (!Drives.Contains(path)) Drives.Add(path);
        Drive = path;
    }

    private async Task ScanAsync(bool deep)
    {
        var source = Drive;
        bool isImage = !RecoverySource.IsDrive(source);
        if (RecoverySource.NeedsAdmin(source) && !EnsureAdmin("Searching for deleted files reads the disk directly and")) return;

        bool reuse = deep && _volume is not null && _scannedSource == source;
        string label = isImage ? System.IO.Path.GetFileName(source) : source;
        if (!reuse)
        {
            Rows.Clear();
            _contentHits = null;
            SelectedRow = null;
            _volume?.Dispose();
            _volume = null;
            _mftFiles = new();
        }
        else
        {
            Rows.RemoveAll(Rows.Where(r => r.File.IsCarved).ToHashSet());
        }
        _progress.RecordsDone = 0; _progress.RecordsTotal = 0; _progress.Found = 0;
        _deepProgress.ClustersDone = 0; _deepProgress.ClustersTotal = 0; _deepProgress.Found = 0; _deepProgress.Files.Clear();

        await RunBusyAsync(deep ? $"Deep scan of {label}…" : $"Searching for deleted files on {label}…", async ct =>
        {
            if (!reuse)
            {
                _phase = "mft";
                var vol = await Task.Run(() => RecoveryVolume.Open(source), ct);
                if (!vol.SupportsQuickScan && !deep)
                {
                    _volume = vol;
                    _scannedSource = source;
                    _sourceIsImage = isImage;
                    Summary = $"{label}: the file system is unknown or damaged (RAW), so file names cannot be read. " +
                              "Run the deep scan – it finds photos, documents, videos and archives by their content.";
                    StatusText = "Use the deep scan.";
                    return;
                }
                List<DeletedFile> files;
                try
                {
                    files = await Task.Run(() =>
                    {
                        var list = vol.Scan(_progress, ct);
                        int renamed = vol.ApplyRecycleBinNames(list);
                        if (renamed > 0) LiveLog.Done($"Recycle Bin: original names restored for {renamed:N0} files");
                        return list;
                    }, ct);
                }
                catch
                {
                    vol.Dispose(); // an open drive cannot be ejected
                    throw;
                }
                _volume = vol;
                _scannedSource = source;
                _sourceIsImage = isImage;
                _mftFiles = files;
                Rows.ReplaceAll(files.OrderByDescending(f => f.ModifiedUtc).Select(f => new RecoveryRowVm(f, UpdateSelection)));
            }

            int carvedCount = 0;
            if (deep && _volume is { } v)
            {
                _phase = "deep";
                var known = _mftFiles;
                List<DeletedFile> carved;
                try { carved = await Task.Run(() => v.DeepScan(_deepProgress, ct, known), ct); }
                catch (Exception) when (_deepProgress.Files.Count > 0)
                {
                    // cancelled or the drive went away: what hours of searching found stays in the list
                    Rows.AddRange(_deepProgress.Files.Select(f => new RecoveryRowVm(f, UpdateSelection)));
                    Summary = $"The deep scan did not finish. It found {_deepProgress.Files.Count:N0} files until then, they are in the list and can be recovered.";
                    Refilter();
                    throw;
                }
                carvedCount = carved.Count;
                Rows.AddRange(carved.Select(f => new RecoveryRowVm(f, UpdateSelection)));
            }

            int good = _mftFiles.Count(f => f.Chance == RecoveryChance.Excellent);
            string fs = _volume?.FileSystem ?? "";
            Summary = $"{fs}: found {_mftFiles.Count:N0} deleted files on {label} – {good:N0} with an excellent chance of recovery." +
                      (deep ? $" Deep scan found another {carvedCount:N0} files in free space (original names are unknown)." :
                              " Missing a file? Try the deep scan.");
            if (RecoverySource.IsDrive(source) && Purgia.Core.Defrag.Defragmenter.IsSsd(source) == true)
                Summary += " This is an SSD: Windows tells it to erase deleted data (TRIM), often within minutes, so older files may contain only zeros – " +
                           "“Check integrity” shows which still have content. Previous versions, Deletion history and the thumbnail cache can still help.";
            Refilter();
            StatusText = deep ? "Deep scan finished." : "Search finished.";
        },
        () => _phase == "deep"
            ? $"Free space {(double)_deepProgress.ClustersDone / Math.Max(1, _deepProgress.ClustersTotal):P0} · found {_deepProgress.Found:N0}"
            : $"MFT {_progress.RecordsDone:N0} / {_progress.RecordsTotal:N0} · found {_progress.Found:N0}",
        () => _phase == "deep"
            ? _deepProgress.ClustersTotal > 0 ? (double)_deepProgress.ClustersDone / _deepProgress.ClustersTotal : null
            : _progress.RecordsTotal > 0 ? (double)_progress.RecordsDone / _progress.RecordsTotal : null);
    }
}
