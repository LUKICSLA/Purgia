namespace Purgia.Core.IO;

/// <summary>Changes a file so that a power cut, a full disk or a crash leaves either the old or the new content, never half of it</summary>
public static class SafeReplace
{
    /// <summary>Name for the new content next to the file, on the same drive</summary>
    public static string TempFor(string path) => path + ".purgia-tmp";

    public static void Write(string path, byte[] content)
    {
        var temp = TempFor(path);
        try
        {
            using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(content);
                fs.Flush(flushToDisk: true);
            }
            Swap(temp, path);
        }
        finally { TryDelete(temp); }
    }

    /// <summary>Puts the finished file in place of the original, which keeps its permissions, attributes and other streams</summary>
    public static void Swap(string temp, string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0) throw new UnauthorizedAccessException("The file is read-only.");
        File.Replace(temp, path, null, ignoreMetadataErrors: true);
    }

    public static void TryDelete(string temp)
    {
        try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
