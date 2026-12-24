namespace Purgia.Core.Util;

/// <summary>One Purgia process at a time. A file instead of a named mutex, because a mutex created as administrator can refuse normal processes</summary>
public sealed class FileLock : IDisposable
{
    private readonly FileStream _file;
    private FileLock(FileStream file) => _file = file;

    /// <summary>Waits for the lock; null = not available in time</summary>
    public static FileLock? Take(string path, int timeoutMs = 2000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                return new(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) // held by another process, or just being deleted
            {
                if (Environment.TickCount64 >= until) return null;
                Thread.Sleep(20);
            }
        }
    }

    public void Dispose() => _file.Dispose();
}
