using Purgia.Core.Util;

namespace Purgia.Core.IO;

/// <summary>Overwrites a list of files once and deletes them; excluded ones stay. The counts stay valid when it is cancelled</summary>
public sealed class FileShredder(PathFilter exclusions)
{
    private readonly WipeMethod _method = WipeMethods.Get("random");
    private int _linked, _compressed, _onlyDeleted;
    private long _processed, _total;

    /// <summary>Files that no longer exist</summary>
    public List<string> Gone { get; } = new();
    public long FreedBytes { get; private set; }
    public List<string> Errors { get; } = new();
    public double? Share => _total > 0 ? (double)_processed / _total : null;

    public void Run(IReadOnlyCollection<(string Path, long Size)> files, CancellationToken ct)
    {
        _total = files.Sum(f => f.Size);
        foreach (var (path, size) in files)
        {
            ct.ThrowIfCancellationRequested();
            if (exclusions.WhyKept(path, false) is { } kept) Errors.Add($"{path} ({kept})");
            else Shred(path, size, ct);
            _processed += size;
        }
    }

    private void Shred(string path, long size, CancellationToken ct)
    {
        var r = Wiper.WipePaths([path], _method, null, ct);
        _compressed += r.WereCompressed;
        _onlyDeleted += r.NotOverwritten;
        if (r.Files == 0)
        {
            Errors.Add(r.Errors.FirstOrDefault() ?? $"{path}: it is no longer there");
            return;
        }
        Gone.Add(path);
        bool linked = r.KeptElsewhere > 0;
        if (linked) _linked++; // the space is not free either
        else if (r.Bytes > 0 || r.NotOverwritten == 0) FreedBytes += size;
        LiveLog.Add(LiveKind.Delete, (linked ? "Only this name deleted · " : r.NotOverwritten > 0 ? "Deleted, not overwritten · " : "Overwritten and deleted · ") + path);
    }

    /// <summary>One line for the status bar</summary>
    public string Status => $"Securely deleted: {Gone.Count - _linked}" + (_linked > 0 ? $", content kept under another name: {_linked}" : "") + (Errors.Count > 0 ? $", failed: {Errors.Count}" : "");

    /// <summary>Where the old content may still be</summary>
    public IEnumerable<string> Notes()
    {
        if (_linked > 0) yield return $"{_linked:N0} of the files have another name on the drive (hard link), so their content stays there.";
        if (_compressed > 0) yield return $"{_compressed:N0} of the files were compressed. {WipeReport.CompressedNote}";
        if (_onlyDeleted > 0) yield return WipeReport.NotOverwritten(_onlyDeleted);
    }
}
