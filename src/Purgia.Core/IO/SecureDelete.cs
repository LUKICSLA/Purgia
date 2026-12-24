using System.Security.Cryptography;
using Purgia.Core.Util;

namespace Purgia.Core.IO;

/// <summary>Overwrites with random data, renames, then deletes (not guaranteed on SSDs)</summary>
public static class SecureDelete
{
    public static bool OverwriteAndDelete(string path, int passes, CancellationToken ct, out string? error)
    {
        error = null;
        try
        {
            if (!PathSafety.CanUserDelete(path, false, out var reason)) { error = reason; return false; }
            bool shared = HardLinks.HasOtherNames(path);
            var attr = File.GetAttributes(path);
            if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
            if (shared)
            {
                // another file name shares the data: only this name goes, the other file stays whole
                File.Delete(path);
                Log.Write($"DEL  {path} (hard link, the other name keeps the data)");
                return true;
            }

            long length = new FileInfo(path).Length;
            var buffer = new byte[1 << 20];
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.WriteThrough))
            {
                for (int pass = 0; pass < Math.Max(1, passes); pass++)
                {
                    fs.Position = 0;
                    for (long done = 0; done < length; done += buffer.Length)
                    {
                        ct.ThrowIfCancellationRequested();
                        RandomNumberGenerator.Fill(buffer);
                        fs.Write(buffer, 0, (int)Math.Min(buffer.Length, length - done));
                    }
                    fs.Flush(flushToDisk: true);
                }
                fs.SetLength(0);
            }

            var dir = Path.GetDirectoryName(path)!;
            var renamed = Path.Combine(dir, Convert.ToHexString(RandomNumberGenerator.GetBytes(8)));
            File.Move(path, renamed);
            File.SetLastWriteTimeUtc(renamed, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.Delete(renamed);
            Log.Write($"SHRED {path}");
            ActivityStore.Count(ActivityCounter.FilesErased);
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex))
        {
            error = ex.Message;
            return false;
        }
    }
}
