using System.Text.Json;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>Last automatic cleanups. A separate file: an open Purgia window rewrites settings.json as a whole and would lose a run done meanwhile.</summary>
public static class AutoCleanHistory
{
    public const int Keep = 30;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly object Gate = new();

    public static string FilePath { get; set; } = Path.Combine(AppFolders.Settings, "auto-clean.json");

    /// <summary>Newest first</summary>
    public static List<AutoCleanRun> Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<List<AutoCleanRun>>(File.ReadAllText(FilePath), Json) ?? new();
        }
        catch { /* corrupted file - start again */ }
        return new();
    }

    public static void Add(AutoCleanRun run)
    {
        lock (Gate)
        {
            try
            {
                var all = Load();
                // a daily "not needed" must not push the real cleanups out
                if (run.NotNeeded.Length > 0 && all.Count > 0 && all[0].NotNeeded.Length > 0) all.RemoveAt(0);
                all.Insert(0, run);
                if (all.Count > Keep) all.RemoveRange(Keep, all.Count - Keep);
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(all, Json));
                File.Move(tmp, FilePath, overwrite: true);
            }
            catch (Exception ex) { Log.Write("AUTOCLEAN history: " + ex.Message); }
        }
    }
}
