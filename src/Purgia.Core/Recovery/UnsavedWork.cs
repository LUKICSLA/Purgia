using System.Text;
using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.Recovery;

/// <summary>An automatic backup an application keeps of unsaved or crashed work</summary>
public sealed record UnsavedItem(string App, string Kind, string Path, long Size, DateTime LastWriteUtc, string SuggestedName, bool IsNotepadTab)
{
    /// <summary>From a text editor: a copy is shown as text, because opening a backup of "build.bat" would run it</summary>
    public bool IsText => App is "Notepad" or "Notepad++" or "VS Code" or "Cursor" or "Visual Studio";
}

/// <summary>Finds work that was never saved: Office AutoRecover and unsaved files, Notepad tabs, Notepad++, VS Code, LibreOffice and Photoshop backups</summary>
public static class UnsavedWork
{
    private sealed record Place(string App, string Kind, string Folder, string Pattern, bool Recursive, bool NotepadTabs = false);

    private static IEnumerable<Place> Places(string roaming, string local, string documents)
    {
        yield return new("Word", "AutoRecover", Path.Combine(roaming, "Microsoft", "Word"), "*.asd", true);
        yield return new("Word", "AutoRecover", Path.Combine(roaming, "Microsoft", "Word"), "*.wbk", true);
        yield return new("Excel", "AutoRecover", Path.Combine(roaming, "Microsoft", "Excel"), "*.xl*", true);
        yield return new("Excel", "AutoRecover", Path.Combine(roaming, "Microsoft", "Excel"), "*.xar", true);
        yield return new("PowerPoint", "AutoRecover", Path.Combine(roaming, "Microsoft", "PowerPoint"), "*.ppt*", true);
        yield return new("Office", "Never saved", Path.Combine(local, "Microsoft", "Office", "UnsavedFiles"), "*", true);
        yield return new("Notepad", "Open tab", Path.Combine(local, "Packages", "Microsoft.WindowsNotepad_8wekyb3d8bbwe", "LocalState", "TabState"), "*.bin", false, true);
        yield return new("Notepad++", "Backup", Path.Combine(roaming, "Notepad++", "backup"), "*", true);
        yield return new("VS Code", "Unsaved editor", Path.Combine(roaming, "Code", "Backups"), "*", true);
        yield return new("Cursor", "Unsaved editor", Path.Combine(roaming, "Cursor", "Backups"), "*", true);
        yield return new("LibreOffice", "Backup", Path.Combine(roaming, "LibreOffice", "4", "user", "backup"), "*", true);
        yield return new("Photoshop", "AutoRecover", Path.Combine(roaming, "Adobe"), "*.psb", true);
        if (Directory.Exists(documents))
            foreach (var vs in SafeDirs(documents).Where(d => Path.GetFileName(d).StartsWith("Visual Studio 20", StringComparison.OrdinalIgnoreCase)))
                yield return new("Visual Studio", "Backup", Path.Combine(vs, "Backup Files"), "*", true);
    }

    private static List<string> SafeDirs(string path)
    {
        try { return Directory.EnumerateDirectories(path).ToList(); } catch { return new List<string>(); }
    }

    public static List<UnsavedItem> Find(CancellationToken ct) => Find(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), ct);

    public static List<UnsavedItem> Find(string roaming, string local, string documents, CancellationToken ct)
    {
        LiveLog.Section("Unsaved work");
        var list = new List<UnsavedItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Places(roaming, local, documents))
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(p.Folder)) continue;
            foreach (var f in SafeWalker.EnumerateFiles(p.Folder, p.Pattern, p.Recursive, ct))
            {
                if (f.Length == 0 || !seen.Add(f.Path)) continue;
                if (p.NotepadTabs)
                {
                    // TabState holds one file per tab plus small *.0.bin / *.1.bin state files
                    var stem = Path.GetFileNameWithoutExtension(f.Name);
                    if (stem.EndsWith(".0") || stem.EndsWith(".1")) continue;
                    if (NotepadText(f.Path) is not { Length: > 0 } text) continue;
                    var first = text.Split('\n')[0].Trim();
                    var title = first.Length == 0 ? "Untitled" : new string(first.Take(40).Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray()).Trim();
                    list.Add(new UnsavedItem(p.App, p.Kind, f.Path, Encoding.UTF8.GetByteCount(text), f.LastWriteUtc, $"{(title.Length == 0 ? "Untitled" : title)}.txt", true));
                    continue;
                }
                if (p.App is "VS Code" or "Cursor" && f.Name.Equals("workspaces", StringComparison.OrdinalIgnoreCase)) continue;
                if (f.Path.Contains(@"\XLSTART\", StringComparison.OrdinalIgnoreCase) || f.Path.Contains("/XLSTART/", StringComparison.OrdinalIgnoreCase)) continue; // personal macro workbook
                list.Add(new UnsavedItem(p.App, p.Kind, f.Path, f.Length, f.LastWriteUtc, SuggestName(p.App, f.Path), false));
            }
        }
        LiveLog.Done($"Unsaved work: {list.Count:N0} backups");
        return list.OrderByDescending(i => i.LastWriteUtc).ToList();
    }

    /// <summary>Name for the restored copy: AutoRecover .asd opens in Word as is, VS Code backups carry their original name on the first line</summary>
    private static string SuggestName(string app, string path)
    {
        var name = Path.GetFileName(path);
        if (app is "VS Code" or "Cursor")
        {
            try
            {
                using var r = new StreamReader(path);
                var header = r.ReadLine() ?? "";
                // "file:///c%3A/Users/me/notes.md {...}" or "untitled:Untitled-1 {...}"
                var uri = header.Split(' ')[0];
                var last = Uri.UnescapeDataString(uri).Split('/', '\\', ':').LastOrDefault() ?? "";
                if (last.Length > 0) return last.Contains('.') ? last : last + ".txt";
            }
            catch (IOException) { }
        }
        return name;
    }

    /// <summary>Text of a Windows 11 Notepad tab: the longest run of readable UTF-16 text</summary>
    public static string? NotepadText(string path)
    {
        byte[] d;
        try { d = File.ReadAllBytes(path); } catch (IOException) { return null; }
        if (d.Length < 4 || d[0] != 'N' || d[1] != 'P') return null;
        return LengthPrefixed(d) ?? LongestUtf16(d);
    }

    /// <summary>Every character can be shown; an emoji is a pair of two characters that belong together</summary>
    private static bool Readable(string text)
    {
        for (int i = 0; i < text.Length; i++)
            if (char.IsSurrogatePair(text, i)) i++;
            else if (char.IsSurrogate(text[i]) || !Readable(text[i])) return false;
        return true;
    }

    private static bool Readable(char c) =>
        c is '\r' or '\n' or '\t' || c >= ' ' && c < '\uFFFE' && !(c >= '\u0080' && c < '\u00A0');

    /// <summary>The tab text is stored as a ULEB128 character count followed by UTF-16 - the longest such run near the start</summary>
    private static string? LengthPrefixed(byte[] d)
    {
        string? best = null;
        for (int k = 2; k < Math.Min(d.Length, 256); k++)
        {
            long len = 0;
            int shift = 0, p = k;
            while (p < d.Length && p - k < 4)
            {
                byte b = d[p++];
                len |= (long)(b & 0x7F) << shift;
                shift += 7;
                if ((b & 0x80) == 0) break;
            }
            if (len < 1 || p + len * 2 > d.Length) continue;
            var text = Encoding.Unicode.GetString(d, p, (int)len * 2);
            if (!Readable(text) || best is not null && text.Length <= best.Length) continue;
            best = text;
        }
        return best?.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", Environment.NewLine);
    }

    internal static string? LongestUtf16(byte[] d)
    {
        string best = "";
        for (int parity = 0; parity < 2; parity++)
        {
            var sb = new StringBuilder();
            for (int i = parity; i + 1 < d.Length; i += 2)
            {
                char c = (char)(d[i] | d[i + 1] << 8);
                if (char.IsHighSurrogate(c) && i + 3 < d.Length && (char)(d[i + 2] | d[i + 3] << 8) is var low && char.IsLowSurrogate(low))
                {
                    sb.Append(c).Append(low);
                    i += 2;
                    continue;
                }
                if (!char.IsSurrogate(c) && Readable(c)) { sb.Append(c); continue; }
                if (sb.Length > best.Length) best = sb.ToString();
                sb.Clear();
            }
            if (sb.Length > best.Length) best = sb.ToString();
        }
        best = best.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", Environment.NewLine);
        return best.Trim().Length >= 3 ? best : null;
    }

    /// <summary>Copies the backup out (Notepad tabs as plain text); never overwrites</summary>
    public static string Restore(UnsavedItem item, string targetFolder)
    {
        Directory.CreateDirectory(targetFolder);
        var name = RecoveryTarget.SafeName(item.SuggestedName); // it comes from inside the backup
        var target = RecoveryTarget.FreePath(Path.Combine(targetFolder, name));
        if (item.IsNotepadTab) File.WriteAllText(target, NotepadText(item.Path) ?? "", new UTF8Encoding(true));
        else
        {
            using var src = new FileStream(item.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var dst = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
            if (item.App is "VS Code" or "Cursor")
            {
                // the first line is the editor's own header, the content follows
                int b;
                while ((b = src.ReadByte()) >= 0 && b != '\n') { }
            }
            src.CopyTo(dst);
        }
        try { File.SetLastWriteTimeUtc(target, item.LastWriteUtc); } catch { }
        Log.Write($"UNSAVED {item.Path} -> {target}");
        ActivityStore.Count(ActivityCounter.UnsavedSaved);
        return target;
    }
}
