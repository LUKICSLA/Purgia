using Purgia.Core.Util;

namespace Purgia.Core.Recovery;

public partial class RecoveryVolume
{
    /// <summary>Reads <paramref name="count"/> bytes at <paramref name="offset"/></summary>
    public byte[] ReadFileRange(DeletedFile file, long offset, int count)
    {
        if (offset >= file.Size || count <= 0) return Array.Empty<byte>();
        count = (int)Math.Min(count, file.Size - offset);
        if (file.IsResident)
        {
            var d = file.ResidentData!;
            if (offset >= d.Length) return Array.Empty<byte>();
            return d.AsSpan((int)offset, (int)Math.Min(count, d.Length - offset)).ToArray();
        }
        var result = new byte[count];
        int done = 0;
        long vcnByte = 0;
        foreach (var (lcn, len) in file.Runs)
        {
            long runBytes = len * ClusterSize;
            long runEnd = vcnByte + runBytes;
            long pos = offset + done;
            if (pos < runEnd)
            {
                long inRun = pos - vcnByte;
                int n = (int)Math.Min(count - done, runBytes - inRun);
                if (lcn >= 0) ReadRaw(ClusterOffset(lcn) + inRun, n).CopyTo(result, done);
                done += n;
                if (done >= count) break;
            }
            vcnByte = runEnd;
        }
        return done == count ? result : result.AsSpan(0, done).ToArray();
    }

    /// <summary>Start of a file (preview)</summary>
    /// <summary>Gives emptied Recycle Bin files ($Rxxxxxx) their original names and folders</summary>
    public int ApplyRecycleBinNames(List<DeletedFile> files) => RecycleBinNames.Apply(files, f => ReadContent(f, (int)f.Size));

    public byte[] ReadContent(DeletedFile file, int maxBytes)
    {
        if (file.Chance == RecoveryChance.Unsupported) return Array.Empty<byte>();
        return ReadFileRange(file, 0, (int)Math.Min(maxBytes, file.Size));
    }

    /// <summary>Writes the file to <paramref name="targetPath"/>; a cancelled or failed one is removed again</summary>
    /// <returns>Bytes missing at the end, because the disk no longer knows where they were</returns>
    public long Recover(DeletedFile file, string targetPath, CancellationToken ct)
    {
        if (file.Chance == RecoveryChance.Unsupported)
            throw new NotSupportedException("Compressed or encrypted files cannot be recovered.");

        long written = 0;
        using (var output = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
        {
            bool done = false;
            try
            {
                const int chunk = 1 << 20;
                while (written < file.Size)
                {
                    ct.ThrowIfCancellationRequested();
                    var data = ReadFileRange(file, written, (int)Math.Min(chunk, file.Size - written));
                    if (data.Length == 0) break;
                    output.Write(data);
                    written += data.Length;
                }
                if (written == 0 && file.Size > 0) throw new IOException("nothing of the content can be read");
                output.Flush();
                done = true;
            }
            finally
            {
                if (!done)
                {
                    output.Dispose();
                    try { File.Delete(targetPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        long missing = file.Size - written;
        Log.Write($"RECOVER {Source}{file.FullPath} -> {targetPath}" + (missing > 0 ? $" (incomplete, {missing} B missing)" : ""));
        return missing;
    }

    /// <summary>Structure check (JPEG, PNG CRC, ZIP...)</summary>
    public IntegrityState CheckIntegrity(DeletedFile file)
    {
        if (file.Chance is RecoveryChance.Unsupported or RecoveryChance.Overwritten) return file.Integrity = IntegrityState.Damaged;
        if (file.IsCarved && file.Chance == RecoveryChance.Excellent) return file.Integrity = IntegrityState.Valid;
        if (IsZeroed(file))
        {
            const string note = "The content is all zeros - the data was erased (on an SSD by TRIM)";
            if (file.Note?.Contains(note) != true) file.Note = file.Note is null ? note : file.Note + " · " + note;
            return file.Integrity = IntegrityState.Damaged;
        }
        var reader = new CarveReader((off, n) => ReadFileRange(file, off, n), 0, file.Size);
        return file.Integrity = CarveFormats.Verify(reader, file.Extension, file.Size);
    }

    /// <summary>Start, middle and end of the content are zeros - typical for files an SSD erased after deletion (TRIM)</summary>
    public bool IsZeroed(DeletedFile file)
    {
        if (file.IsResident || file.Size < 4096 || file.Chance == RecoveryChance.Unsupported) return false;
        int block = (int)Math.Min(65536, file.Size);
        foreach (long at in new[] { 0, file.Size / 2 / 4096 * 4096, Math.Max(0, file.Size - block) / 4096 * 4096 })
        {
            var data = ReadFileRange(file, at, (int)Math.Min(block, file.Size - at));
            if (data.Length == 0 || data.AsSpan().IndexOfAnyExcept((byte)0) >= 0) return false;
        }
        return true;
    }
}
