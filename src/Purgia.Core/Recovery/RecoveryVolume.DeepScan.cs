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

        var result = new List<DeletedFile>();
        var counters = new Dictionary<string, int>();
        long lcn = 0, lastLog = 0;
        while (lcn < TotalClusters && result.Count < maxResults)
        {
            ct.ThrowIfCancellationRequested();
            if (IsClusterUsed(lcn)) { lcn = NextFreeCluster(lcn); progress.ClustersDone = lcn; continue; }

            long runEnd = lcn;
            while (runEnd < TotalClusters && runEnd - lcn < chunkClusters && !IsClusterUsed(runEnd)) runEnd++;
            int n = (int)(runEnd - lcn);
            var buf = ReadClusters(lcn, n);
            long next = runEnd;

            for (int c = 0; c < n; c++)
            {
                if (!CarveFormats.LooksLikeHeader(buf.AsSpan(c * ClusterSize, headLen))) continue;
                long cur = lcn + c;
                if (knownStarts.Contains(cur)) continue;
                if (CarveAt(cur, dataBytes) is not { } found) continue;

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

        LiveLog.Done($"Deep scan done: {result.Count:N0} files" +
                     (counters.Count > 0 ? " (" + string.Join(", ", counters.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value}")) + ")" : ""));
        return result;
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

    /// <summary>Sector copy of the volume; unreadable sectors become zeros</summary>
    public void CreateImage(string targetPath, ImageProgress progress, CancellationToken ct)
    {
        int sector = Math.Max(512, BytesPerSector);
        long total = ImageLength;
        if (IsImageFile) total = Math.Min(total, RandomAccess.GetLength(Handle));
        progress.BytesTotal = total;
        progress.BytesDone = 0;
        progress.BadSectors = 0;
        LiveLog.Section($"Drive image: {Source} → {targetPath} ({ByteSize.Format(total)})");

        const int chunk = 4 << 20;
        var buf = new byte[chunk];
        using var output = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
        long lastLog = 0;
        for (long pos = 0; pos < total; pos += chunk)
        {
            ct.ThrowIfCancellationRequested();
            int n = (int)Math.Min(chunk, total - pos);
            int got = TryReadFully(pos, buf.AsSpan(0, n));
            if (got < 0)
            {
                // a bad area - fall back to sector-by-sector reading
                for (int s = 0; s < n; s += sector)
                {
                    var span = buf.AsSpan(s, Math.Min(sector, n - s));
                    if (TryReadFully(pos + s, span) < 0) { span.Clear(); progress.BadSectors++; }
                }
                got = n;
            }
            if (got < n) buf.AsSpan(got, n - got).Clear();
            output.Write(buf, 0, n);
            progress.BytesDone = pos + n;
            if (pos - lastLog >= total / 50 + 1)
            {
                lastLog = pos;
                LiveLog.Scan($"Drive image: {(double)(pos + n) / total:P0}" + (progress.BadSectors > 0 ? $" · {progress.BadSectors:N0} unreadable sectors" : ""));
            }
        }
        Log.Write($"IMAGE {Source} -> {targetPath} ({total} B, bad sectors {progress.BadSectors})");
        LiveLog.Done($"Drive image saved: {targetPath}" + (progress.BadSectors > 0 ? $" · {progress.BadSectors:N0} unreadable sectors filled with zeros" : ""));
    }

    /// <summary>Reads the span; -1 on I/O error</summary>
    private int TryReadFully(long offset, Span<byte> dst)
    {
        try
        {
            int read = 0;
            while (read < dst.Length)
            {
                int n = RandomAccess.Read(Handle, dst[read..], offset + read);
                if (n <= 0) break;
                read += n;
            }
            return read;
        }
        catch (IOException)
        {
            return -1;
        }
    }
}
