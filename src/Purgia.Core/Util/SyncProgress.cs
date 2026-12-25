namespace Purgia.Core.Util;

/// <summary>Reports on the calling thread; the built-in Progress posts every report to the UI thread</summary>
public sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
