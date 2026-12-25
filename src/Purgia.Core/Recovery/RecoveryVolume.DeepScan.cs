using Purgia.Core.Util;

namespace Purgia.Core.Recovery;

/// <summary>Deep scan and drive imaging</summary>
public abstract partial class RecoveryVolume
{
    /// <summary>Carves free space as a stream of free clusters, so fragmented files reassemble</summary>
    /// <param name="known">Quick-scan files to skip</param>
    public List<DeletedFile> DeepScan(DeepScanProgress progress, CancellationToken ct,
        IEnumerable<DeletedFile>? known = null, int maxResults = 100_000)
    {
        LoadBitmap();
        var knownStarts = new HashSet<long>();
        if (known is not null)
            foreach (var f in known)
                if (!f.IsResident && f.Runs.Count > 0 && f.Runs[0].Lcn >= 0 && f.Chance == RecoveryChance.Excellent)
                    knownStarts.Add(f.Runs[0].Lcn);

        long dataBytes = TotalClusters * ClusterSize;
        int chunkClusters = Math.Max(1, (4 << 20) / ClusterSize);
        int headLen = Math.Min(32, ClusterSize);
        progress.ClustersTotal = TotalClusters;
        progress.ClustersDone = 0;
        progress.Found = 0;
        LiveLog.Section($"Deep scan: free space of {Source} ({FileSystem}, {ByteSize.Format(dataBytes)}, cluster {ClusterSize} B)");

        var result = progress.Files = new List<DeletedFile>();
        var counters = new Dictionary<string, int>();
        long lcn = 0, lastLog = 0, unreadableClusters = 0;
        int failedChunksInRow = 0;
        while (lcn < TotalClusters && result.Count < maxResults)
        {
            ct.ThrowIfCancellationRequested();
            if (IsClusterUsed(lcn)) { lcn = NextFreeCluster(lcn); progress.ClustersDone = lcn; continue; }

            long runEnd = lcn;
            while (runEnd < TotalClusters && runEnd - lcn < chunkClusters && !IsClusterUsed(runEnd)) runEnd++;
            int n = (int)(runEnd - lcn);
            var (buf, bad) = ReadClustersTolerant(lcn, n);
            long next = runEnd;
            if (bad > 0)
            {
                unreadableClusters += bad;
                if (bad == n && ++failedChunksInRow >= 8)
                    throw new IOException($"{Source} stopped responding during the deep scan (disconnected or failing). " +
                                          "Create a drive image first and run the deep scan on the image.");
            }
            else failedChunksInRow = 0;

            for (int c = 0; c < n; c++)
            {
                if (!CarveFormats.LooksLikeHeader(buf.AsSpan(c * ClusterSize, headLen))) continue;
                long cur = lcn + c;
                if (knownStarts.Contains(cur)) continue;
                (CarveHit Hit, List<(long, long)> Runs, string? Note)? carved;
                try { carved = CarveAt(cur, dataBytes); }
                catch (IOException ex) when (IsTransientDeviceError(ex) || Win32Error(ex) is 23 or 27 or 483)
                {
                    LiveLog.Warn($"Cannot read the file at cluster {cur:N0} ({ex.Message.Trim()}) – skipped");
                    continue;
                }
                if (carved is not { } found) continue;

                var (hit, runs, note) = found;
                counters[hit.Extension] = counters.GetValueOrDefault(hit.Extension) + 1;
                var file = new DeletedFile
                {
                    RecordNumber = -1,
                    Name = $"{hit.Extension.ToUpperInvariant()}_{cur:D9}.{hit.Extension}",
                    Size = hit.Length,
                    IsCarved = true,
                    Kind = hit.Kind,
                    Runs = runs,
                    Folder = @"\Deep scan\" + hit.Kind,
                    Note = note,
                };
                Evaluate(file);
                file.Integrity = file.Chance == RecoveryChance.Excellent ? IntegrityState.Valid : IntegrityState.NotChecked;
                result.Add(file);
                progress.Found = result.Count;
                LiveLog.Info($"Found · {hit.Kind} · {ByteSize.Format(hit.Length)} at cluster {cur:N0}" + (note is null ? "" : $" · {note}"));
                var last = runs[^1];
                next = Math.Max(cur + 1, last.Item1 + last.Item2); // continue right after the carved file
                break;
            }

            lcn = Math.Max(next, lcn + 1);
            progress.ClustersDone = Math.Min(lcn, TotalClusters);
            if (lcn - lastLog > TotalClusters / 50 + 1)
            {
                lastLog = lcn;
                LiveLog.Scan($"Deep scan: {(double)lcn / TotalClusters:P0} · {result.Count:N0} files found");
            }
        }

        if (unreadableClusters > 0)
            LiveLog.Warn($"Deep scan: {ByteSize.Format(unreadableClusters * ClusterSize)} of free space could not be read and was skipped – " +
                         "a drive image may recover more.");
        LiveLog.Done($"Deep scan done: {result.Count:N0} files" +
                     (counters.Count > 0 ? " (" + string.Join(", ", counters.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value}")) + ")" : ""));
        return result;
    }

    /// <summary>Reads clusters; if the whole span fails, reads it in 64 KB pieces and zero-fills what stays unreadable</summary>
    private (byte[] Buffer, int BadClusters) ReadClustersTolerant(long lcn, int count)
    {
        try { return (ReadClusters(lcn, count), 0); }
        catch (IOException ex) when (ex is not MediumChangedException)
        {
            LiveLog.Warn($"Deep scan: clusters {lcn:N0}–{lcn + count - 1:N0} unreadable ({ex.Message.Trim()}) – reading in smaller pieces");
        }
        var buf = new byte[(long)count * ClusterSize];
        int step = Math.Max(1, (64 << 10) / ClusterSize), bad = 0, failsInRow = 0;
        for (int c = 0; c < count; c += step)
        {
            int k = Math.Min(step, count - c);
            if (failsInRow >= 4) { bad += k; continue; } // damaged area: skip the rest instead of hammering it
            try { ReadClusters(lcn + c, k).CopyTo(buf, (long)c * ClusterSize); failsInRow = 0; }
            catch (IOException ex) when (ex is not MediumChangedException) { bad += k; failsInRow++; }
        }
        return (buf, bad);
    }

    /// <summary>Free-cluster stream first, then contiguous</summary>
    private (CarveHit Hit, List<(long, long)> Runs, string? Note)? CarveAt(long start, long dataBytes)
    {
        var stream = new FreeClusterStream(this, start);
        var hit = CarveFormats.TryCarve(new CarveReader(stream.Read, 0, dataBytes - start * ClusterSize));
        if (hit is { } h)
        {
            long clusters = (h.Length + ClusterSize - 1) / ClusterSize;
            var runs = stream.RunsFor(clusters);
            return (h, runs, runs.Count > 1 ? $"reassembled from {runs.Count} fragments" : null);
        }

        // contiguous fallback
        var contiguous = CarveFormats.TryCarve(new CarveReader((o, len) => ReadRaw(DataOffset + o, len), start * (long)ClusterSize, dataBytes - start * ClusterSize));
        if (contiguous is { } c)
            return (c, ContiguousLayout(start, (c.Length + ClusterSize - 1) / ClusterSize), null);
        return null;
    }

    /// <summary>Free clusters as one byte stream</summary>
    private sealed class FreeClusterStream
    {
        private readonly RecoveryVolume _v;
        private readonly List<(long Lcn, long Length, long VirtStart)> _runs = new();
        private long _scanPos;
        private long _virtEnd;

        public FreeClusterStream(RecoveryVolume v, long start) { _v = v; _scanPos = start; }

        private bool Extend()
        {
            long c = _scanPos;
            if (c >= _v.TotalClusters) return false;
            if (_v.IsClusterUsed(c)) c = _v.NextFreeCluster(c);
            if (c >= _v.TotalClusters) return false;
            long s = c;
            while (c < _v.TotalClusters && c - s < 65536 && !_v.IsClusterUsed(c)) c++;
            _runs.Add((s, c - s, _virtEnd));
            _virtEnd += (c - s) * _v.ClusterSize;
            _scanPos = c;
            return true;
        }

        /// <summary>Reads virtual bytes (offset counted in the stream)</summary>
        public byte[] Read(long offset, int count)
        {
            while (_virtEnd < offset + count && Extend()) { }
            var result = new byte[Math.Max(0, (int)Math.Min(count, _virtEnd - offset))];
            int done = 0;
            // binary search the run containing the offset
            int i = _runs.BinarySearch((0, 0, offset), Comparer<(long, long, long)>.Create((a, b) => a.Item3.CompareTo(b.Item3)));
            if (i < 0) i = Math.Max(0, ~i - 1);
            for (; i < _runs.Count && done < result.Length; i++)
            {
                var (lcn, len, vs) = _runs[i];
                long runBytes = len * _v.ClusterSize;
                long pos = offset + done;
                if (pos >= vs + runBytes) continue;
                long inRun = pos - vs;
                int n = (int)Math.Min(result.Length - done, runBytes - inRun);
                _v.ReadRaw(_v.ClusterOffset(lcn) + inRun, n).CopyTo(result, done);
                done += n;
            }
            return result;
        }

        public List<(long, long)> RunsFor(long clusters)
        {
            while (_virtEnd < clusters * _v.ClusterSize && Extend()) { }
            var list = new List<(long, long)>();
            long need = clusters;
            foreach (var (lcn, len, _) in _runs)
            {
                if (need <= 0) break;
                long take = Math.Min(len, need);
                list.Add((lcn, take));
                need -= take;
            }
            return list;
        }
    }

    /// <summary>Like <see cref="CreateImage"/>, but checks the space first and replaces an older image. A failed or cancelled one is deleted</summary>
    public void SaveImage(string targetPath, ImageProgress progress, CancellationToken ct)
    {
        var old = new FileInfo(targetPath);
        var root = Path.GetPathRoot(old.FullName)!;
        long free = new DriveInfo(root).AvailableFreeSpace + (old.Exists ? old.Length : 0);
        if (free < ImageLength)
            throw new IOException($"Not enough space on {root}: the image needs {ByteSize.Format(ImageLength)}, free is {ByteSize.Format(free)}.");
        if (old.Exists) old.Delete(); // only now: the drive could be opened and there is room, an older image may be the only copy
        try { CreateImage(targetPath, progress, ct); }
        catch
        {
            try { File.Delete(targetPath); } catch { }
            throw;
        }
    }

    /// <summary>Sector copy of the volume; unreadable sectors become zeros and are listed in "*.badsectors.txt"</summary>
    public void CreateImage(string targetPath, ImageProgress progress, CancellationToken ct)
    {
        int sector = Math.Max(512, BytesPerSector);
        long total = ImageLength;
        if (IsImageFile) total = Math.Min(total, RandomAccess.GetLength(Handle) - BaseOffset);
        LiveLog.Section($"Drive image: {Source} → {targetPath} ({ByteSize.Format(total)})");
        List<(long Offset, long Length)> bad;
        using (var output = new FileStream(targetPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20))
            bad = ImageRescue.Copy(TryReadFully, total, sector, output, progress, ct);
        if (bad.Count > 0) ImageRescue.WriteMap(targetPath, bad, sector);
        Log.Write($"IMAGE {Source} -> {targetPath} ({total} B, bad sectors {progress.BadSectors})");
        ActivityStore.Count(ActivityCounter.DriveImages);
        LiveLog.Done($"Drive image saved: {targetPath}" + (progress.BadSectors > 0 ? $" · {progress.BadSectors:N0} unreadable sectors filled with zeros (list in .badsectors.txt)" : ""));
    }

    /// <summary>Bytes read; an unreadable place and a drive that is gone are told apart, see <see cref="ImageRescue"/></summary>
    private int TryReadFully(long offset, Span<byte> dst)
    {
        try
        {
            int read = 0;
            while (read < dst.Length)
            {
                int n = ReadWithRetry(dst[read..], BaseOffset + offset + read, imaging: true);
                if (n <= 0) break;
                read += n;
            }
            return read;
        }
        catch (IOException ex)
        {
            return ex is MediumChangedException || Win32Error(ex) is ErrorDeviceNotConnected or ErrorNoMediaInDrive or ErrorNotReady or ErrorDeviceGone or ErrorNoSuchDevice ? ImageRescue.Gone : ImageRescue.Unreadable;
        }
    }
}
