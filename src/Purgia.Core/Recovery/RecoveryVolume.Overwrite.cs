using System.Buffers.Binary;
using Purgia.Core.Util;

namespace Purgia.Core.Recovery;

public partial class RecoveryVolume
{
    // ------------------------------------------------------------------ secure overwrite

    /// <summary>Why wiping is unavailable, or null</summary>
    public string? WipeUnavailableReason =>
        IsImageFile ? "This is a disk image – secure overwrite works only on a live drive."
        : ParseSource(Source).Path.Length > 3 ? "This is a lost partition – Windows has no drive for it, so it cannot place data on it safely."
        : this is RawVolume ? "The drive has no readable file system (RAW) – Windows cannot place data on it safely."
        : !OperatingSystem.IsWindows() ? "Secure overwrite needs Windows."
        : null;

    /// <summary>Overwrites the still-free clusters of a deleted file; returns their count</summary>
    public long Wipe(DeletedFile file, CancellationToken ct)
    {
        if (WipeUnavailableReason is { } why) throw new NotSupportedException(why);
        if (file.IsResident) throw new NotSupportedException("The file is so small that NTFS stores it inside its MFT record – such data cannot be overwritten this way.");
        var (bits, clusters) = Defrag.Defragmenter.ReadVolumeBitmap(Source);
        bool Used(long c) => c >= clusters || (bits[c >> 3] & (1 << (int)(c & 7))) != 0;
        long wiped = 0, alreadyUsed = 0;
        foreach (var (lcn, len) in file.Runs)
        {
            if (lcn < 0) continue;
            long c = lcn, end = lcn + len;
            while (c < end)
            {
                ct.ThrowIfCancellationRequested();
                if (Used(c)) { c++; alreadyUsed++; continue; }
                long s = c;
                while (c < end && c - s < 16384 && !Used(c)) c++;
                try
                {
                    Defrag.Defragmenter.OverwriteFreeClusters(Source, s, c - s, ClusterSize, ct);
                    wiped += c - s;
                }
                catch (Defrag.Defragmenter.ClustersInUseException)
                {
                    alreadyUsed += c - s; // another file took them - the old data is gone anyway
                }
            }
        }
        if (wiped > 0) ActivityStore.Count(ActivityCounter.FilesErased);
        ActivityStore.Count(ActivityCounter.BytesErased, wiped * ClusterSize);
        file.Chance = RecoveryChance.Overwritten;
        file.OverwrittenShare = 1;
        file.Integrity = IntegrityState.Damaged;
        LiveLog.Done($"Securely overwritten · {file.FullPath} ({wiped:N0} clusters" + (alreadyUsed > 0 ? $", {alreadyUsed:N0} already used by other files" : "") + ")");
        return wiped;
    }

    // ------------------------------------------------------------------ data layout reconstruction

    /// <summary>Contiguous clusters</summary>
    protected static List<(long, long)> ContiguousLayout(long startLcn, long clusters) => new() { (startLcn, clusters) };

    /// <summary>Next free clusters, skipping allocated ones</summary>
    protected List<(long, long)>? FreeSkippingLayout(long startLcn, long clusters)
    {
        var runs = new List<(long, long)>();
        long need = clusters, c = startLcn;
        while (need > 0 && c < TotalClusters)
        {
            if (IsClusterUsed(c)) { c = NextFreeCluster(c); continue; }
            long s = c;
            while (c < TotalClusters && need > 0 && !IsClusterUsed(c)) { c++; need--; }
            runs.Add((s, c - s));
            if (runs.Count > 100_000) return null;
        }
        return need == 0 ? runs : null;
    }

    /// <summary>Picks the layout whose content has a valid structure</summary>
    protected (List<(long, long)> Runs, string? Note) ChooseLayout(long startLcn, long size, string ext, List<(long, long)>? chain)
    {
        long clusters = Math.Max(1, (size + ClusterSize - 1) / ClusterSize);
        var contiguous = ContiguousLayout(startLcn, clusters);
        var skipping = FreeSkippingLayout(startLcn, clusters);
        bool chainFree = chain is not null && AllFree(chain), contiguousFree = AllFree(contiguous);

        // free-only layouts are far more likely
        var candidates = new List<(List<(long, long)> Runs, string? Note)>();
        if (chain is not null && chainFree) candidates.Add((chain, chain.Count > 1 ? $"cluster chain with {chain.Count} fragments" : null));
        bool chainIsContiguous = chain is not null && chain.Count == 1 && chain[0] == contiguous[0];
        if (contiguousFree && !(chainFree && chainIsContiguous)) candidates.Add((contiguous, null));
        if (skipping is not null && skipping.Count > 1)
            candidates.Add((skipping, $"reassembled from {skipping.Count} fragments around allocated clusters"));
        if (!contiguousFree) candidates.Add((contiguous, null));
        if (chain is not null && !chainFree) candidates.Add((chain, null));
        if (candidates.Count == 1) return candidates[0];

        if (CarveFormats.CanVerify(ext))
        {
            foreach (var cand in candidates)
            {
                var probe = new DeletedFile { Name = "probe." + ext, Size = size, Runs = cand.Runs };
                if (CheckIntegrity(probe) == IntegrityState.Valid)
                    return (cand.Runs, cand.Note is null ? "layout verified by the file structure" : cand.Note + " (verified)");
            }
        }
        return candidates[0];
    }

    protected long NextFreeCluster(long lcn)
    {
        var b = Bitmap!;
        long idx = lcn >> 3;
        // whole bytes of allocated clusters can be skipped at once
        if ((lcn & 7) == 0)
            while (idx < b.Length && b[idx] == 0xFF) idx++;
        long c = Math.Max(lcn, idx << 3);
        while (c < TotalClusters && IsClusterUsed(c)) c++;
        return c;
    }

    protected static DateTime FromFileTime(long ft)
    {
        try { return ft > 0 ? DateTime.FromFileTimeUtc(ft) : DateTime.MinValue; }
        catch { return DateTime.MinValue; }
    }

    protected static ushort U16(byte[] b, int o) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o));
    protected static uint U32(byte[] b, int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));
    protected static long I64(byte[] b, int o) => BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(o));

    public void Dispose()
    {
        if (_ownsHandle)
        {
            Handle.Dispose();
            foreach (var h in _retiredHandles) h.Dispose();
        }
        GC.SuppressFinalize(this);
    }
}
