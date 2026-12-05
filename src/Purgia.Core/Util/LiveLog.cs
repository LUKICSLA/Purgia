namespace Purgia.Core.Util;

public enum LiveKind
{
    Info,
    Section,
    Scan,
    Delete,
    Warning,
    Error,
    Done,
}

public readonly record struct LiveEntry(long Seq, DateTime Time, LiveKind Kind, string Text);

/// <summary>Ring buffer of recent events for the UI (cheap, thread-safe)</summary>
public static class LiveLog
{
    private const int Capacity = 512;
    private static readonly LiveEntry[] Ring = new LiveEntry[Capacity];
    private static readonly object Gate = new();
    private static long _next;

    /// <summary>When the log is hidden, writes are skipped</summary>
    public static bool Enabled { get; set; } = true;

    public static void Add(LiveKind kind, string text)
    {
        if (!Enabled) return;
        lock (Gate)
        {
            Ring[_next % Capacity] = new LiveEntry(_next, DateTime.Now, kind, text);
            _next++;
        }
    }

    public static void Info(string text) => Add(LiveKind.Info, text);
    public static void Scan(string text) => Add(LiveKind.Scan, text);
    public static void Warn(string text) => Add(LiveKind.Warning, text);
    public static void Done(string text) => Add(LiveKind.Done, text);
    public static void Section(string text) => Add(LiveKind.Section, text);

    /// <summary>Events after <paramref name="lastSeq"/> (max <paramref name="max"/>) and the skipped count</summary>
    public static (List<LiveEntry> Entries, long Skipped) TakeNew(ref long lastSeq, int max)
    {
        var list = new List<LiveEntry>();
        long skipped = 0;
        lock (Gate)
        {
            long from = lastSeq;
            long oldestAvailable = Math.Max(0, _next - Capacity);
            if (from < oldestAvailable) { skipped += oldestAvailable - from; from = oldestAvailable; }
            if (_next - from > max) { skipped += _next - from - max; from = _next - max; }
            for (long s = from; s < _next; s++) list.Add(Ring[s % Capacity]);
            lastSeq = _next;
        }
        return (list, skipped);
    }
}
