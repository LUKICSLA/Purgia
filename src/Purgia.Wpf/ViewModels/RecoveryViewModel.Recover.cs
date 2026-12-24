using Purgia.Core.Defrag;
using Purgia.Core.Recovery;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public partial class RecoveryViewModel
{
    // ------------------------------------------------------------------ drive image

    private async Task SaveImageAsync()
    {
        var drive = Drive;
        if (!RecoverySource.IsDrive(drive)) return;
        if (!EnsureAdmin("Creating a drive image reads the disk directly and")) return;
        var target = Dialogs.SaveFile($"{drive[0]}-drive-{DateTime.Now:yyyy-MM-dd}.img", "Disk image (*.img)|*.img");
        if (target is null) return;
        var targetRoot = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(target)) ?? "";
        if (targetRoot.StartsWith(drive, StringComparison.OrdinalIgnoreCase))
        {
            Dialogs.Error($"The image must be saved to another drive than {drive} – it is as large as the whole drive and would overwrite the deleted files.");
            return;
        }
        _phase = "image";
        bool done = false;
        await RunBusyAsync($"Saving an image of {drive}…", async ct =>
        {
            using var vol = await Task.Run(() => RecoveryVolume.Open(drive), ct);
            await Task.Run(() => vol.SaveImage(target, _imageProgress, ct), ct);
            done = true;
            StatusText = $"Image saved: {target}";
        },
        () => $"{ByteSize.Format(_imageProgress.BytesDone)} / {ByteSize.Format(_imageProgress.BytesTotal)}" +
              (_imageProgress.BadSectors > 0 ? $" · {_imageProgress.BadSectors:N0} unreadable sectors" : ""),
        () => _imageProgress.BytesTotal > 0 ? (double)_imageProgress.BytesDone / _imageProgress.BytesTotal : null);

        if (done && Dialogs.Confirm($"The image of {drive} was saved to:\n{target}" +
                                     (_imageProgress.BadSectors > 0 ? $"\n\n{_imageProgress.BadSectors:N0} unreadable sectors were filled with zeros." : "") +
                                     "\n\nSearch for deleted files in the image now? Working with the image does not touch the drive at all."))
        {
            if (!Drives.Contains(target)) Drives.Add(target);
            Drive = target;
            await ScanAsync(deep: false);
        }
    }

    // ------------------------------------------------------------------ recovery

    private async Task RecoverAsync()
    {
        var rows = Rows.Where(r => r.IsChecked).ToList();
        if (_volume is null || _scannedSource is null || rows.Count == 0) return;
        var target = Dialogs.PickFolder(null, "Where to save recovered files (preferably another drive!)");
        if (target is null) return;

        var realTarget = Purgia.Core.IO.PathSafety.FinalPath(target) ?? System.IO.Path.GetFullPath(target);
        bool sameDrive = RecoveryTarget.IsOnSource(_scannedSource, realTarget, RecoverySource.IsDrive(_scannedSource) ? null : Purgia.Core.DiskTest.DiskInventory.DisksOf(realTarget));
        string sourceName = RecoverySource.IsDrive(_scannedSource) ? _scannedSource : "the disk with the lost partition";
        var files = rows.Select(r => r.File).ToList();
        // same drive: buffer everything first so files can't overwrite each other
        bool buffered = sameDrive && RecoveryJob.FitsInMemory(files);
        if (sameDrive)
        {
            var msg = $"The target folder is on the same drive ({sourceName}) you are recovering from.\n\n" +
                      "Every recovered file is written into free space of this drive, so it can permanently overwrite other deleted files " +
                      "you may still want. Recovering to another drive or a USB stick is always safer.\n\n" +
                      (buffered
                          ? "Purgia will first read all selected files into memory and only then write them, so they cannot damage each other."
                          : $"The selection ({ByteSize.Format(files.Sum(f => f.Size))}) is too large to buffer in memory – later files may be damaged by earlier ones. Consider recovering in smaller batches.") +
                      $"\n\nRecover to {sourceName} anyway?";
            if (!Dialogs.Confirm(msg, "Purgia – recover to the same drive?")) return;
        }

        var job = new RecoveryJob(_volume, files, new RecoveryOptions(target, KeepFolders, RepairDamaged, buffered));
        await RunBusyAsync("Recovering files…", async ct =>
        {
            await Task.Run(() => job.Run(ct), ct);
            StatusText = job.Status;
        }, progressProbe: () => job.Share);

        Dialogs.Info(job.Report() + (job.Errors.Count > 0 ? "\n\n" + Dialogs.List(job.Errors) : ""));
        if (job.Recovered > 0) Dialogs.OpenFolder(target);
    }

    // ------------------------------------------------------------------ integrity, wipe, export

    private async Task VerifyAsync()
    {
        var rows = Rows.Where(r => r.IsChecked).ToList();
        if (_volume is not { } vol || rows.Count == 0) return;
        int valid = 0, damaged = 0, unknown = 0, i = 0;
        await RunBusyAsync("Checking file structure…", async ct =>
        {
            LiveLog.Section($"Structure check of {rows.Count:N0} files");
            foreach (var r in rows)
            {
                ct.ThrowIfCancellationRequested();
                i++;
                var state = await Task.Run(() => vol.CheckIntegrity(r.File), ct);
                r.Refresh();
                switch (state)
                {
                    case IntegrityState.Valid: valid++; break;
                    case IntegrityState.Damaged: damaged++; LiveLog.Warn($"Damaged · {r.File.FullPath}"); break;
                    default: unknown++; break;
                }
            }
            StatusText = $"Valid: {valid} · damaged: {damaged} · cannot verify: {unknown}";
            LiveLog.Done(StatusText);
        }, () => $"{i:N0} / {rows.Count:N0}", () => rows.Count > 0 ? (double)i / rows.Count : null);
    }

    private async Task WipeAsync()
    {
        if (_volume is not { } vol) return;
        if (vol.WipeUnavailableReason is { } why) { Dialogs.Info(why); return; }
        if (!Admin.IsElevated) { Dialogs.Info("Secure overwrite needs administrator rights – use “Run as administrator” at the bottom left."); return; }
        var all = Rows.Where(r => r.IsChecked).ToList();
        var rows = all.Where(r => !r.File.IsResident).ToList();
        if (rows.Count == 0)
        {
            Dialogs.Info("The checked files are so small that NTFS stores them inside their MFT records – their data cannot be overwritten this way.");
            return;
        }
        string ssd = Defragmenter.IsSsd(vol.Source) == true
            ? "\n\nThis is an SSD: Windows usually erases deleted data on SSDs by itself (TRIM), so the data may already be gone."
            : "";
        string skipped = all.Count > rows.Count ? $"\n\n{all.Count - rows.Count:N0} very small files stored inside the MFT will be skipped." : "";
        if (!Dialogs.Confirm($"Securely overwrite the remaining data of {rows.Count:N0} deleted files ({ByteSize.Format(rows.Sum(r => r.Size))})?\n\n" +
                             "Their content will be replaced with zeros and can NEVER be recovered – not by Purgia or any other tool. " +
                             "Only clusters that are still free are overwritten; existing files are not touched." + ssd + skipped, "Purgia – secure overwrite"))
            return;
        int ok = 0;
        long clusters = 0, bytes = rows.Sum(r => r.Size), processed = 0;
        var errors = new List<string>();
        await RunBusyAsync("Securely overwriting…", async ct =>
        {
            LiveLog.Section($"Secure overwrite of {rows.Count:N0} deleted files on {vol.Source}");
            foreach (var r in rows)
            {
                ct.ThrowIfCancellationRequested();
                try { clusters += await Task.Run(() => vol.Wipe(r.File, ct), ct); ok++; }
                catch (Exception ex) when (ex is not OperationCanceledException) { errors.Add($"{r.Name}: {ex.Message}"); LiveLog.Warn($"Not overwritten · {r.Name}: {ex.Message}"); }
                processed += r.Size;
                r.Refresh();
            }
            StatusText = $"Overwritten: {ok}" + (errors.Count > 0 ? $", failed: {errors.Count}" : "");
        }, progressProbe: () => Share(processed, bytes));
        Dialogs.Info($"Securely overwritten: {ok} of {rows.Count} files ({ByteSize.Format(clusters * vol.ClusterSize)})." +
                     (errors.Count > 0 ? "\n\nFailed:\n" + Dialogs.List(errors) + $"\n\nDetails are in the log: {Log.LogDirectory}" : ""));
        UpdateSelection();
    }

    private void Export()
    {
        var path = Dialogs.SaveFile($"deleted-files-{DateTime.Now:yyyy-MM-dd}.csv");
        if (path is null) return;
        try
        {
            Csv.Write(path, ["Name", "Folder", "Size", "Modified", "Chance", "Integrity", "Fragments", "Note"],
                View.Cast<RecoveryRowVm>().Select(r => new[]
                {
                    r.Name, r.Folder, r.Size.ToString(),
                    r.ModifiedUtc > DateTime.MinValue.AddDays(1) ? r.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "",
                    r.ChanceText, r.IntegrityText, r.Fragments.ToString(), r.Note,
                }));
            StatusText = $"Exported {View.Cast<object>().Count():N0} rows · {path}";
        }
        catch (Exception ex) { Dialogs.Error($"Export failed: {ex.Message}"); }
    }
}
