using System.Runtime.InteropServices;

namespace Purgia.Wpf.Services;

/// <summary>While a page works, the PC does not fall asleep by itself, Windows says who is working before it restarts,
/// and an update installed by another process waits</summary>
internal static class WorkGuard
{
    private const string MutexName = @"Local\Purgia.Working";
    private const uint Continuous = 0x80000000, SystemRequired = 0x00000001;

    private static int _pages;
    private static Mutex? _working;

    /// <summary>A page started or finished an operation (always on the thread of the window)</summary>
    public static void PageChanged(bool started)
    {
        _pages += started ? 1 : -1;
        if (started && _pages == 1)
        {
            SetThreadExecutionState(Continuous | SystemRequired);
            try { _working = new Mutex(false, MutexName); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException) { }
        }
        else if (_pages == 0)
        {
            SetThreadExecutionState(Continuous);
            _working?.Dispose();
            _working = null;
        }
    }

    /// <summary>Until no Purgia window of this user session has an operation in progress; called by the process that updates Purgia as administrator</summary>
    public static async Task WaitUntilIdleAsync()
    {
        while (IsWorkingAnywhere()) await Task.Delay(1000);
    }

    private static bool IsWorkingAnywhere()
    {
        try
        {
            if (!Mutex.TryOpenExisting(MutexName, out var m)) return false;
            m.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException) { return true; } // it exists, the administrator is another user
        catch (IOException) { return false; }
    }

    /// <summary>The text Windows shows under Purgia when it asks whether to restart anyway; null = nothing is in progress</summary>
    public static void ExplainShutdown(IntPtr window, string? reason)
    {
        if (reason is null) ShutdownBlockReasonDestroy(window);
        else ShutdownBlockReasonCreate(window, reason);
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool ShutdownBlockReasonCreate(IntPtr window, string reason);

    [DllImport("user32.dll")]
    private static extern bool ShutdownBlockReasonDestroy(IntPtr window);
}
