using System.Text.Json;
using Purgia.Core.Util;

namespace Purgia.Core.IO;

/// <summary>Note about a folder that is being moved. It stays behind when Purgia is ended or the power goes out in the middle,
/// and the next start puts the folder back to a place where programs find it. Nothing is ever deleted because of a note:
/// it lies in the user's folder, where any program can write one</summary>
public static class MoveJournal
{
    private sealed record Note(bool Back, string Original, string Target);

    /// <summary>What was found and done</summary>
    /// <param name="Moved">The move had finished: the original is a link to the target and belongs to the moved folders</param>
    /// <param name="Returned">The folder is back at its original place and does not belong there any more</param>
    public sealed record Recovery(string Message, MovedFolder? Moved = null, MovedFolder? Returned = null);

    public static string Folder { get; set; } = Path.Combine(AppFolders.Settings, "moves");

    /// <summary>Keep it open during the move: that is how another Purgia knows that it is still running</summary>
    internal static Entry Start(bool back, string original, string target)
    {
        Directory.CreateDirectory(Folder);
        var fs = new FileStream(Path.Combine(Folder, $"{Guid.NewGuid():N}.json"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        JsonSerializer.Serialize(fs, new Note(back, original, target));
        fs.Flush(flushToDisk: true);
        return new Entry(fs);
    }

    internal sealed class Entry(FileStream file) : IDisposable
    {
        /// <summary>As if Purgia was ended right now</summary>
        internal void LeaveForTest() => file.Dispose();

        public void Dispose()
        {
            file.Dispose();
            try { File.Delete(file.Name); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Finishes or takes back every interrupted move</summary>
    public static List<Recovery> Recover()
    {
        var result = new List<Recovery>();
        if (!Directory.Exists(Folder)) return result;
        foreach (var file in Directory.GetFiles(Folder, "*.json"))
        {
            try
            {
                Note? note;
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) // fails while the move is running
                {
                    try { note = JsonSerializer.Deserialize<Note>(fs); }
                    catch (JsonException) { note = null; } // the power went out while it was written, nothing had been done yet
                }
                if (note is { Original.Length: > 0, Target.Length: > 0 }
                    && Path.IsPathFullyQualified(note.Original) && Path.IsPathFullyQualified(note.Target))
                {
                    var r = note.Back ? RecoverReturn(note) : RecoverMove(note);
                    Log.Write("MOVE interrupted: " + r.Message.ReplaceLineEndings(" "));
                    result.Add(r);
                }
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // running right now, a drive that is not connected, or a program folder without administrator rights: next time
                Log.Write($"MOVE interrupted move not finished yet: {ex.Message}");
                if (ex is UnauthorizedAccessException) result.Add(new("A move of a folder was interrupted and Windows does not allow Purgia to finish it. Start Purgia as administrator once.\n" + ex.Message));
            }
        }
        return result;
    }

    private static Recovery RecoverMove(Note n)
    {
        string parked = n.Original + FolderMover.ParkedSuffix, left = Directory.Exists(n.Target) ? $"\nThe unfinished copy “{n.Target}” can be deleted." : "";
        if (IsLink(n.Original))
        {
            var moved = new MovedFolder { Original = n.Original, Target = n.Target, MovedUtc = DateTime.UtcNow };
            return new($"“{n.Original}” was moved to “{n.Target}”." + (Directory.Exists(parked) ? $"\nThe rest of the original in “{parked}” can be deleted." : ""), Moved: moved);
        }
        if (!Directory.Exists(n.Original) && Directory.Exists(parked))
        {
            Directory.Move(parked, n.Original);
            return new($"“{n.Original}” is back at its place, moving it was interrupted." + left);
        }
        return new($"Moving “{n.Original}” was interrupted, the folder is unchanged." + left);
    }

    private static Recovery RecoverReturn(Note n)
    {
        string parked = n.Target + FolderMover.ParkedSuffix, returning = n.Original + FolderMover.ReturningSuffix;
        var folder = new MovedFolder { Original = n.Original, Target = n.Target };
        if (IsLink(n.Original))
        {
            if (!Directory.Exists(n.Target) && Directory.Exists(parked)) Directory.Move(parked, n.Target);
            else if (!Directory.Exists(n.Target)) throw new IOException($"“{n.Target}” is not available."); // the drive is not connected
            return new($"Moving “{n.Original}” back was interrupted, it still lies in “{n.Target}”."
                + (Directory.Exists(returning) ? $"\nThe unfinished copy “{returning}” can be deleted." : ""));
        }
        // the link goes only after the copy was checked, so the copy is complete
        if (!Directory.Exists(n.Original) && Directory.Exists(returning)) Directory.Move(returning, n.Original);
        return Directory.Exists(n.Original)
            ? new($"“{n.Original}” is back on its original drive." + (Directory.Exists(parked) ? $"\nThe copy “{parked}” can be deleted." : ""), Returned: folder)
            : new($"Moving “{n.Original}” back was interrupted. Look for it in “{(Directory.Exists(parked) ? parked : n.Target)}”.");
    }

    private static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }
}
