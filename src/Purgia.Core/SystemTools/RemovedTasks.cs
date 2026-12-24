using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>The scheduled tasks an uninstall removed. A newer .msi uninstalls the old version first, and Purgia cannot tell that from a real uninstall:
/// the note stays with the settings and the next start puts the tasks back</summary>
public static class RemovedTasks
{
    private const string Cleanup = "cleanup", Defrag = "defragmentation";

    public static string FilePath { get; set; } = Path.Combine(AppFolders.Settings, "removed-tasks.txt");

    public static bool HasCleanup => Read().Contains(Cleanup);
    public static bool HasDefrag => Read().Contains(Defrag);

    /// <summary>Adds to what is noted already: two installers can run before Purgia starts again</summary>
    public static void Remember(bool cleanup, bool defrag)
    {
        var all = Read();
        if (cleanup) all.Add(Cleanup);
        if (defrag) all.Add(Defrag);
        Write(all);
    }

    public static void ForgetCleanup() => Forget(Cleanup);
    public static void ForgetDefrag() => Forget(Defrag);

    private static void Forget(string task)
    {
        var all = Read();
        if (all.Remove(task)) Write(all);
    }

    private static HashSet<string> Read()
    {
        try { return File.Exists(FilePath) ? File.ReadAllLines(FilePath).ToHashSet() : new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(); }
    }

    private static void Write(HashSet<string> tasks)
    {
        try
        {
            if (tasks.Count == 0) { File.Delete(FilePath); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllLines(FilePath, tasks);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("ERROR removed tasks not noted: " + ex.Message); }
    }
}
