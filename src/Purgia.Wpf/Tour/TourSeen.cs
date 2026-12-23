using System.IO;
using Purgia.Core.Util;

namespace Purgia.Wpf.Tour;

/// <summary>Remembers that the tour has opened by itself. A separate file: the background monitor is another process
/// that writes settings.json as a whole and could bring an old value back.</summary>
internal static class TourSeen
{
    private static string FilePath => Path.Combine(SettingsStore.Folder, "tour-seen.txt");

    /// <summary>True only the first time; when it can't be remembered, the tour does not open at all rather than on every start</summary>
    public static bool TakeFirst()
    {
        try
        {
            if (File.Exists(FilePath)) return false;
            Directory.CreateDirectory(SettingsStore.Folder);
            File.WriteAllText(FilePath, App.Version);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("TOUR " + ex.Message);
            return false;
        }
    }
}
