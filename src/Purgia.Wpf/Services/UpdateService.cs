using Purgia.Core.Util;
using Velopack;
using Velopack.Sources;

namespace Purgia.Wpf.Services;

/// <summary>Velopack updates from GitHub (skipped in dev builds)</summary>
public static class UpdateService
{
    /// <summary>Release repository (must be public)</summary>
    public const string RepoUrl = "https://github.com/LUKICSLA/Purgia";

    private static UpdateManager? _manager;
    private static UpdateInfo? _pending;

    /// <summary>Running from a Velopack install</summary>
    public static bool IsInstalled
    {
        get
        {
            try
            {
                var dir = Path.GetDirectoryName(Environment.ProcessPath);
                var root = dir is null ? null : Path.GetDirectoryName(dir);
                return root is not null && File.Exists(Path.Combine(root, "Update.exe"));
            }
            catch { return false; }
        }
    }

    public static string? AvailableVersion => _pending?.TargetFullRelease.Version.ToString();

    private static UpdateManager Manager => _manager ??= new UpdateManager(new GithubSource(RepoUrl, null, false));

    /// <summary>Newer version, or null</summary>
    public static async Task<string?> CheckAsync()
    {
        if (!IsInstalled) return null;
        try
        {
            _pending = await Manager.CheckForUpdatesAsync();
            if (_pending is not null) LiveLog.Info($"A new Purgia version is available: {AvailableVersion}");
            return AvailableVersion;
        }
        catch (Exception ex)
        {
            Log.Write("UPDATE check failed: " + ex.Message);
            return null;
        }
    }

    /// <summary>Downloads the update and restarts</summary>
    public static async Task DownloadAndRestartAsync(Action<int> progress)
    {
        if (_pending is null) return;
        LiveLog.Section($"Downloading Purgia {AvailableVersion}");
        await Manager.DownloadUpdatesAsync(_pending, progress);
        LiveLog.Done("Update downloaded – restarting");
        Log.Write($"UPDATE to {AvailableVersion}");
        Log.Flush();
        Manager.ApplyUpdatesAndRestart(_pending);
    }
}
