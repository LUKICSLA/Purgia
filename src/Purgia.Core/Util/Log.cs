using System.Text;

namespace Purgia.Core.Util;

/// <summary>File log in %LocalAppData%\Purgia\logs</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static StreamWriter? _writer;
    private static bool _initFailed;

    public static bool Enabled { get; set; } = true;

    public static string LogDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Purgia", "logs");

    public static string? CurrentFile { get; private set; }

    public static void Write(string line)
    {
        Forward(line);
        if (!Enabled || _initFailed) return;
        lock (Gate)
        {
            try
            {
                if (_writer is null)
                {
                    Directory.CreateDirectory(LogDirectory);
                    CurrentFile = Path.Combine(LogDirectory, $"purgia_{DateTime.Now:yyyy-MM-dd_HHmmss}.log");
                    _writer = new StreamWriter(CurrentFile, append: true, new UTF8Encoding(false)) { AutoFlush = false };
                }
                _writer.Write(DateTime.Now.ToString("HH:mm:ss "));
                _writer.WriteLine(line);
            }
            catch
            {
                _initFailed = true;
            }
        }
    }

    /// <summary>Mirrors a log line to the live log</summary>
    private static void Forward(string line)
    {
        if (!LiveLog.Enabled) return;
        static string Rest(string l, int n) => l.Length > n ? l[n..].TrimStart() : "";
        if (line.StartsWith("DEL ")) LiveLog.Add(LiveKind.Delete, "Deleted  " + Rest(line, 4));
        else if (line.StartsWith("RMD ")) LiveLog.Add(LiveKind.Delete, "Folder removed  " + Rest(line, 4));
        else if (line.StartsWith("BIN ")) LiveLog.Add(LiveKind.Delete, "To Recycle Bin  " + Rest(line, 4));
        else if (line.StartsWith("REGBACKUP")) LiveLog.Add(LiveKind.Info, "Registry backup  " + Rest(line, 9));
        else if (line.StartsWith("REGRESTORE")) LiveLog.Add(LiveKind.Info, "Registry restore  " + Rest(line, 10));
        else if (line.StartsWith("REG ")) LiveLog.Add(LiveKind.Delete, "Register  " + Rest(line, 4));
        else if (line.StartsWith("TOOL ")) LiveLog.Add(LiveKind.Section, "Starting  " + Rest(line, 5));
        else if (line.StartsWith("=== ")) LiveLog.Add(LiveKind.Section, Rest(line, 4));
        else if (line.StartsWith("--- ")) LiveLog.Add(LiveKind.Done, Rest(line, 4));
        else if (line.StartsWith("ERROR") || line.StartsWith("CRASH"))
            LiveLog.Add(LiveKind.Error, line.Split('\n')[0]);
        else LiveLog.Add(LiveKind.Info, line);
    }

    public static void Flush()
    {
        lock (Gate)
        {
            try { _writer?.Flush(); } catch { }
        }
    }

    /// <summary>Deletes logs older than the given number of days</summary>
    public static void Prune(int keepDays = 30)
    {
        try
        {
            if (!Directory.Exists(LogDirectory)) return;
            var limit = DateTime.UtcNow.AddDays(-keepDays);
            foreach (var f in Directory.EnumerateFiles(LogDirectory, "purgia_*.log"))
                if (File.GetLastWriteTimeUtc(f) < limit) File.Delete(f);
        }
        catch { }
    }
}
