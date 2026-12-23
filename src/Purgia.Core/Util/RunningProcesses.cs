using System.Diagnostics;

namespace Purgia.Core.Util;

/// <summary>Names of running processes, read once for many questions (each separate question would list all processes again)</summary>
public static class RunningProcesses
{
    private const long ValidMs = 2000;
    private static readonly object Gate = new();
    private static HashSet<string> _names = new();
    private static long _readAt = long.MinValue / 2;

    /// <param name="name">Without .exe, any case</param>
    public static bool Any(string name)
    {
        lock (Gate)
        {
            long now = Environment.TickCount64;
            if (now - _readAt > ValidMs)
            {
                _names = Read();
                _readAt = now;
            }
            return _names.Contains(name);
        }
    }

    private static HashSet<string> Read()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var p in Process.GetProcesses())
                using (p)
                {
                    try { names.Add(p.ProcessName); } catch { /* it just ended */ }
                }
        }
        catch { }
        return names;
    }
}
