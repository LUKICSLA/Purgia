using Purgia.Core.Cleaning;
using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.Analysis;

public enum QuickAction
{
    None,
    OpenCleaner,
    OpenTools,
    OpenLargeFiles,
    OpenAnalyzer,
    OpenFolder,
}

public enum QuickKind { Junk, RecycleBin, Hibernation, WindowsOld, Downloads, LowDrive }

public sealed class QuickFinding
{
    public required QuickKind Kind { get; init; }
    public required string Title { get; init; }
    public required string Detail { get; init; }
    public long Bytes { get; init; }
    /// <summary>Downloads: files older than 90 days</summary>
    public long OldBytes { get; init; }
    public bool IsWarning { get; init; }
    public QuickAction Action { get; init; }
    public string? Target { get; init; }
    public string ActionText { get; init; } = "";
}

/// <summary>Quick check: where space can be freed fastest (deletes nothing)</summary>
public static class QuickCheck
{
    /// <summary>Freeable right away (without Downloads)</summary>
    public static long Reclaimable(IEnumerable<QuickFinding> findings) =>
        findings.Where(f => f.Action is QuickAction.OpenCleaner or QuickAction.OpenTools).Sum(f => f.Bytes);

    /// <param name="categories">Categories to measure; null = the recommended ones</param>
    /// <param name="onScanned">Result of each category</param>
    public static List<QuickFinding> Run(CleanOptions options, FinderProgress progress, CancellationToken ct,
        IEnumerable<CleanCategory>? categories = null, Action<CategoryScanResult>? onScanned = null)
    {
        var findings = new List<QuickFinding>();
        LiveLog.Section("Quick check");
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var sysRoot = Path.GetPathRoot(string.IsNullOrEmpty(windows) ? Path.GetTempPath() : windows) ?? "C:\\";
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        // 1) cache and temporary files (recommended categories)
        var cats = (categories ?? CategoryCatalog.Build().Where(c => c.DefaultEnabled)).Where(c => c.Kind == CategoryKind.Files).ToList();
        progress.Total = cats.Count + 5;
        progress.Processed = 0;
        var perCat = new List<(string Name, long Bytes)>();
        foreach (var c in cats)
        {
            ct.ThrowIfCancellationRequested();
            progress.Phase = c.Name;
            var r = CleanEngine.Scan(c, options, ct, d => progress.CurrentPath = d);
            onScanned?.Invoke(r);
            if (r.TotalBytes > 0) perCat.Add((c.Name, r.TotalBytes));
            progress.Processed++;
        }
        long cacheBytes = perCat.Sum(x => x.Bytes);
        if (cacheBytes > 0)
        {
            var top = perCat.OrderByDescending(x => x.Bytes).Take(3)
                .Select(x => $"{x.Name.Replace(" – cache", "")} {ByteSize.Format(x.Bytes)}");
            findings.Add(new QuickFinding
            {
                Kind = QuickKind.Junk,
                Title = "Cache and temporary files",
                Detail = $"{perCat.Count} categories. Largest: {string.Join(", ", top)}.",
                Bytes = cacheBytes, Action = QuickAction.OpenCleaner, ActionText = "Clean",
            });
        }

        // 2) Recycle Bin
        ct.ThrowIfCancellationRequested();
        progress.Phase = "Recycle Bin";
        var (binBytes, binItems) = Deleter.QueryRecycleBin();
        LiveLog.Done($"Recycle Bin: {binItems:N0} items, {ByteSize.Format(binBytes)}");
        if (binBytes > 0)
            findings.Add(new QuickFinding
            {
                Kind = QuickKind.RecycleBin,
                Title = "Recycle Bin", Detail = $"{binItems:N0} items waiting to be emptied.",
                Bytes = binBytes, Action = QuickAction.OpenCleaner, ActionText = "Empty",
            });
        progress.Processed++;

        // 3) hibernation
        ct.ThrowIfCancellationRequested();
        progress.Phase = "Hibernation file";
        var rootEntries = SafeWalker.ReadDirectory(sysRoot);
        var hiber = rootEntries.FirstOrDefault(e => e.Name.Equals("hiberfil.sys", StringComparison.OrdinalIgnoreCase));
        if (hiber.Length > 0)
        {
            LiveLog.Info($"hiberfil.sys: {ByteSize.Format(hiber.Length)}");
            findings.Add(new QuickFinding
            {
                Kind = QuickKind.Hibernation,
                Title = "Hibernation file (hiberfil.sys)",
                Detail = "If you use neither hibernation nor Fast Startup, turning it off frees this space.",
                Bytes = hiber.Length, Action = QuickAction.OpenTools, ActionText = "Tools",
            });
        }
        progress.Processed++;

        // 4) Windows.old
        ct.ThrowIfCancellationRequested();
        progress.Phase = "Previous Windows installation";
        var winOld = Path.Combine(sysRoot, "Windows.old");
        if (Directory.Exists(winOld))
        {
            LiveLog.Scan("Measuring " + winOld);
            var (bytes, _, _) = SafeWalker.MeasureTree(winOld, ct);
            LiveLog.Info($"Windows.old: at least {ByteSize.Format(bytes)}");
            findings.Add(new QuickFinding
            {
                Kind = QuickKind.WindowsOld,
                Title = "Previous Windows installation (Windows.old)",
                Detail = "A Windows upgrade left the old installation behind. Windows Disk Cleanup removes it (in Tools).",
                Bytes = bytes, Action = QuickAction.OpenTools, ActionText = "Tools",
            });
        }
        progress.Processed++;

        // 5) Downloads
        ct.ThrowIfCancellationRequested();
        progress.Phase = "Downloads";
        var downloads = Path.Combine(profile, "Downloads");
        if (Directory.Exists(downloads))
        {
            long total = 0, oldBytes = 0, installers = 0, files = 0;
            var limit = DateTime.UtcNow.AddDays(-90);
            foreach (var f in SafeWalker.EnumerateFiles(downloads, "*", true, ct, d => { progress.CurrentPath = d; LiveLog.Scan(d); }))
            {
                total += f.Length;
                files++;
                if (f.LastWriteUtc < limit) oldBytes += f.Length;
                var ext = Path.GetExtension(f.Name).ToLowerInvariant();
                if (ext is ".exe" or ".msi" or ".iso" or ".msix" or ".appx" or ".img") installers += f.Length;
            }
            LiveLog.Info($"Downloads: {files:N0} files, {ByteSize.Format(total)}");
            if (total > 200L * 1024 * 1024)
                findings.Add(new QuickFinding
                {
                    Kind = QuickKind.Downloads, OldBytes = oldBytes,
                    Title = "Downloads folder",
                    Detail = $"{files:N0} files. Older than 90 days: {ByteSize.Format(oldBytes)}, installers and disk images: {ByteSize.Format(installers)}.",
                    Bytes = total, Action = QuickAction.OpenLargeFiles, Target = downloads, ActionText = "Open",
                });
        }
        progress.Processed++;

        // 6) drives low on space
        progress.Phase = "Drives";
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed || d.TotalSize == 0) continue;
                double freeShare = (double)d.AvailableFreeSpace / d.TotalSize;
                if (freeShare >= 0.10) continue;
                LiveLog.Warn($"Drive {d.Name} has only {freeShare:P0} free space");
                findings.Add(new QuickFinding
                {
                    Kind = QuickKind.LowDrive,
                    Title = $"Drive {d.Name.TrimEnd('\\')} is almost full",
                    Detail = $"Only {ByteSize.Format(d.AvailableFreeSpace)} free ({freeShare:P0}). See what takes up the most space.",
                    IsWarning = true, Action = QuickAction.OpenAnalyzer, Target = d.Name, ActionText = "Analyze",
                });
            }
            catch { }
        }
        progress.Processed++;

        long sum = Reclaimable(findings);
        LiveLog.Done($"Quick check finished – potentially reclaimable {ByteSize.Format(sum)}");
        return findings.OrderByDescending(f => f.IsWarning).ThenByDescending(f => f.Bytes).ToList();
    }
}
