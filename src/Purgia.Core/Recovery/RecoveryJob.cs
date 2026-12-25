using Purgia.Core.Util;

namespace Purgia.Core.Recovery;

/// <param name="KeepFolders">Files go to their original folders under the target</param>
/// <param name="Repair">Damaged files get a repaired copy next to them</param>
/// <param name="InMemory">Everything is read before the first byte is written: on the same drive files could overwrite each other</param>
public sealed record RecoveryOptions(string Target, bool KeepFolders = true, bool Repair = false, bool InMemory = false);

/// <summary>Saves chosen deleted files to a folder. The counts stay valid when it is cancelled</summary>
public sealed class RecoveryJob(RecoveryVolume volume, IReadOnlyList<DeletedFile> files, RecoveryOptions options)
{
    private readonly long _total = files.Sum(f => f.Size);
    private long _processed;

    public int Recovered { get; private set; }
    public int Incomplete { get; private set; }
    /// <summary>Files with zeros where the disk could not be read; counted in <see cref="Incomplete"/> too</summary>
    public int WithBadPlaces { get; private set; }
    public int Repaired { get; private set; }
    public List<string> Errors { get; } = new();

    /// <summary>Share of the work done, null = nothing to measure</summary>
    public double? Share => _total > 0 ? Math.Min(1, (double)_processed / (options.InMemory ? 2 * _total : _total)) : null; // read, then written

    public static bool FitsInMemory(IReadOnlyCollection<DeletedFile> files) =>
        files.Sum(f => f.Size) <= Math.Min(2L << 30, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 3) && files.All(f => f.Size < int.MaxValue);

    public void Run(CancellationToken ct)
    {
        var content = options.InMemory ? ReadAll(ct) : null;
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            try { Save(f, content, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Errors.Add($"{f.Name}: {ex.Message}");
                LiveLog.Warn($"Could not recover · {f.Name}: {ex.Message}");
            }
            _processed += f.Size;
        }
    }

    private Dictionary<DeletedFile, (byte[] Data, long Unreadable)> ReadAll(CancellationToken ct)
    {
        var content = new Dictionary<DeletedFile, (byte[] Data, long Unreadable)>();
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            try { content[f] = (volume.ReadContent(f, (int)f.Size, out long unreadable, ct), unreadable); }
            catch (Exception ex) when (ex is not OperationCanceledException) { LiveLog.Warn($"Could not read · {f.Name}: {ex.Message}"); }
            _processed += f.Size;
        }
        LiveLog.Info($"Read {content.Count:N0} files ({ByteSize.Format(content.Values.Sum(c => (long)c.Data.Length))}) into memory – writing");
        return content;
    }

    private void Save(DeletedFile f, Dictionary<DeletedFile, (byte[] Data, long Unreadable)>? content, CancellationToken ct)
    {
        var folder = options.KeepFolders ? RecoveryTarget.FolderFor(options.Target, f.Folder) : options.Target;
        Directory.CreateDirectory(folder);
        var path = RecoveryTarget.FreePath(Path.Combine(folder, RecoveryTarget.SafeName(f.Name)));
        MissingContent missing;
        if (content is null) missing = volume.Recover(f, path, ct);
        else
        {
            if (!content.TryGetValue(f, out var c)) throw new IOException("the file could not be read");
            if (c.Data.Length == 0 && f.Size > 0) throw new IOException(RecoveryVolume.NothingReadable);
            using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) fs.Write(c.Data);
            missing = new MissingContent(f.Size - c.Data.Length, c.Unreadable);
        }
        if (missing.Any) Incomplete++;
        if (missing.AtEnd > 0) LiveLog.Warn($"Incomplete · {f.Name}: the last {ByteSize.Format(missing.AtEnd)} could not be found");
        if (missing.Unreadable > 0)
        {
            WithBadPlaces++;
            LiveLog.Warn($"Incomplete · {f.Name}: the disk could not read {ByteSize.Format(missing.Unreadable)} of it, there are zeros instead");
        }
        if (f.ModifiedUtc > DateTime.MinValue.AddDays(1))
            try { File.SetLastWriteTimeUtc(path, f.ModifiedUtc); } catch { }
        LiveLog.Done($"Recovered · {f.FullPath} → {path}");
        ActivityStore.Count(ActivityCounter.FilesRecovered);
        Recovered++;
        if (options.Repair && f.Integrity != IntegrityState.Valid && FileRepair.CanRepair(Path.GetExtension(path))) Repair(f, path);
    }

    private void Repair(DeletedFile f, string path)
    {
        try
        {
            if (FileRepair.TryRepairFile(path) is not { } copy) return;
            Repaired++;
            LiveLog.Done($"Repaired · {copy.Message} → {copy.Path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LiveLog.Warn($"Repair failed · {f.Name}: {ex.Message}"); }
    }

    /// <summary>One line for the status bar</summary>
    public string Status => $"Recovered: {Recovered}" + (Incomplete > 0 ? $", incomplete: {Incomplete}" : "") + (Errors.Count > 0 ? $", failed: {Errors.Count}" : "");

    /// <summary>What the user should know about the result, without the errors</summary>
    public string Report()
    {
        var text = $"Recovered files: {Recovered}\nSaved to: {options.Target}";
        if (Incomplete > 0)
            text += $"\n\n{Incomplete} {(Incomplete == 1 ? "file is" : "files are")} incomplete – a part of the content could not be found or read. The live log names them.";
        if (WithBadPlaces > 0)
            text += "\n\nThe disk could not read some places, they are filled with zeros. It may be failing: do not write to it, and make a drive image before you try again.";
        if (Repaired > 0)
            text += $"\n\n{Repaired} damaged {(Repaired == 1 ? "file was" : "files were")} repaired – the repaired copy is saved next to the original as “… (repaired)”.";
        if (files.Any(f => f.Chance == RecoveryChance.Partial))
            text += "\n\nFiles with a partial chance may be damaged (another file overwrote part of the content).";
        if (files.Any(f => f.IsCarved))
            text += "\n\nFiles from the deep scan have generated names – rename them after checking the content.";
        return text;
    }
}
