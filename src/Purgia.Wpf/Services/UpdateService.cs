using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Velopack;
using Velopack.Sources;

namespace Purgia.Wpf.Services;

/// <summary>
/// Velopack updates from GitHub (skipped in dev builds).
/// Channels: stable = published releases (Velopack channel "win"),
/// nightly = automatic nightly builds (Velopack channel "nightly", GitHub pre-releases from nightly.yml)
/// </summary>
public static class UpdateService
{
    /// <summary>Release repository (must be public)</summary>
    public const string RepoUrl = "https://github.com/LUKICSLA/Purgia";

    public const string Stable = "stable";
    public const string Nightly = "nightly";

    /// <summary>Velopack's default channel on Windows - the one stable releases are packed into</summary>
    private const string StableVelopackChannel = "win";

    private static UpdateManager? _manager;
    private static string? _managerChannel;
    private static UpdateInfo? _pending;

    /// <summary>Running from a Velopack install</summary>
    public static bool IsInstalled => Installation.Kind != InstallKind.None;

    /// <summary>Local folder with releases for tools/test-install.ps1. Only an administrator can set a variable of the machine, other programs cannot redirect updates</summary>
    internal static string? TestFeed { get; } = Environment.GetEnvironmentVariable("PURGIA_TEST_FEED", EnvironmentVariableTarget.Machine);

    /// <summary>Channel from the settings ("stable" or "nightly")</summary>
    public static string Channel => Normalize(App.Settings.UpdateChannel);

    public static string Normalize(string? channel) =>
        string.Equals(channel, Nightly, StringComparison.OrdinalIgnoreCase) ? Nightly : Stable;

    public static string? AvailableVersion => _pending?.TargetFullRelease.Version.ToString();

    /// <summary>The found version is older than the installed one (switching from nightly back to stable)</summary>
    public static bool AvailableIsDowngrade => _pending?.IsDowngrade == true;

    private static UpdateManager Manager
    {
        get
        {
            var channel = Channel;
            if (_manager is not null && _managerChannel == channel) return _manager;
            _pending = null;
            _managerChannel = channel;
            return _manager = CreateManager(channel);
        }
    }

    internal static UpdateManager CreateManager(string channel)
    {
        bool nightly = channel == Nightly;
        var options = new UpdateOptions
        {
            // always explicit, so a copy installed from one channel can switch to the other
            ExplicitChannel = nightly ? Nightly : StableVelopackChannel,
            // back from nightly to stable: the newest stable version is usually lower than the nightly one.
            // Never in Program Files: versions before it did not know how to update there safely, so it waits until stable catches up
            AllowVersionDowngrade = !nightly && Installation.Kind != InstallKind.AllUsers
        };
        IUpdateSource source = TestFeed is { } feed ? new SimpleFileSource(new DirectoryInfo(feed)) : new GithubSource(RepoUrl, null, prerelease: nightly);
        return new UpdateManager(source, options);
    }

    /// <summary>The last check got no answer, so nothing is known about newer versions</summary>
    public static bool CheckFailed { get; private set; }

    /// <summary>Newer version (or the other channel's version after a switch), or null</summary>
    public static async Task<string?> CheckAsync()
    {
        if (!IsInstalled) return null;
        try
        {
            var manager = Manager;
            _pending = await manager.CheckForUpdatesAsync();
            CheckFailed = false;
            if (_pending is not null)
                LiveLog.Info(AvailableIsDowngrade
                    ? $"Purgia {AvailableVersion} is available in the {Channel} channel"
                    : $"A new Purgia version is available: {AvailableVersion} ({Channel})");
            return AvailableVersion;
        }
        catch (Exception ex)
        {
            CheckFailed = true;
            Log.Write($"UPDATE check failed ({Channel}): " + ex.Message);
            return null;
        }
    }

    /// <summary>Downloads the update and restarts. False = the user declined the UAC prompt (Program Files only) or the restart</summary>
    public static async Task<bool> DownloadAndRestartAsync(Action<int> progress)
    {
        if (_pending is null || _manager is null) return true;
        if (Installation.Kind == InstallKind.AllUsers)
        {
            LiveLog.Section($"Installing Purgia {AvailableVersion}");
            ReleaseNotes.SavePending(_pending);
            Log.Flush();
            if (!await AllUsersInstall.UpdateAsync(_managerChannel ?? Channel)) return false;
            await App.QuitAsync(); // the updater waits for it and starts the new version
            return true;
        }
        LiveLog.Section($"Downloading Purgia {AvailableVersion}");
        await _manager.DownloadUpdatesAsync(_pending, progress);
        if (App.IsWorking && !Dialogs.Confirm("The update is downloaded. An operation is in progress and the restart will interrupt it. Restart now?\n\n" +
                                              "Otherwise click “Update and restart” again when it is finished.")) return false;
        ReleaseNotes.SavePending(_pending); // shown as "What's new" after the restart
        LiveLog.Done("Update downloaded – restarting");
        Log.Write($"UPDATE to {AvailableVersion} ({_managerChannel})");
        Log.Flush();
        await App.StopWorkAsync(); // the next line ends Purgia at once
        try { _manager.ApplyUpdatesAndRestart(_pending.TargetFullRelease); }
        catch { App.ResumeWork(); throw; }
        return true;
    }
}
