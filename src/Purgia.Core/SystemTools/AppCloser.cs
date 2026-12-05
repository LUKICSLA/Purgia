using System.Diagnostics;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>Closes applications the polite way (like clicking X) - never kills them</summary>
public static class AppCloser
{
    /// <summary>Asks windows of the processes to close; returns names still running after the timeout</summary>
    public static List<string> CloseGracefully(IEnumerable<string> processNames, TimeSpan timeout, CancellationToken ct = default)
    {
        var names = processNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var deadline = DateTime.UtcNow + timeout;
        List<string> running;
        int round = 0;
        do
        {
            ct.ThrowIfCancellationRequested();
            // re-send every second - apps with several windows close one window at a time
            if (round++ % 4 == 0)
                foreach (var name in names)
                    foreach (var p in SafeGet(name))
                        using (p)
                        {
                            try
                            {
                                if (p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow() && round == 1)
                                    LiveLog.Info($"Closing {name} (PID {p.Id})");
                            }
                            catch { }
                        }
            running = names.Where(IsRunning).ToList();
            if (running.Count == 0) break;
            Thread.Sleep(250);
        } while (DateTime.UtcNow < deadline);

        foreach (var n in running) LiveLog.Warn($"{n} is still running (no window or it asked to save work)");
        return running;
    }

    private static Process[] SafeGet(string name)
    {
        try { return Process.GetProcessesByName(name); } catch { return Array.Empty<Process>(); }
    }

    private static bool IsRunning(string name)
    {
        var procs = SafeGet(name);
        foreach (var p in procs) p.Dispose();
        return procs.Length > 0;
    }
}
