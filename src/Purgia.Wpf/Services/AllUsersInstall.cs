using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Velopack.Locators;

namespace Purgia.Wpf.Services;

/// <summary>
/// Purgia in Program Files. A window with normal rights asks Windows for permission and starts this Purgia once more as administrator with one of the arguments below.
/// That process downloads what it installs by itself into folders only administrators can change - it takes no file from the user's folders,
/// where another program could exchange it.
/// </summary>
public static class AllUsersInstall
{
    /// <summary>Installs this version into Program Files</summary>
    private const string InstallArg = "--install-all-users";
    /// <summary>Updates Purgia in Program Files; followed by the channel</summary>
    private const string UpdateArg = "--update-all-users";
    /// <summary>The updater ran as administrator and starts Purgia the same way: start it again with normal rights</summary>
    private const string NormalRightsArg = "--start-normal";

    private const int Ok = 0, Failed = 1, NothingNew = 2;

    /// <summary>Offered to copies of Setup.exe; a portable copy is where somebody wanted it to be</summary>
    public static bool CanMove => Installation.Kind == InstallKind.User;

    public static bool InProgramFiles => Installation.Kind == InstallKind.AllUsers;

    // ------------------------------------------------------------ in the window

    /// <summary>Moves this copy to Program Files and starts it there; the caller then closes the application. False = declined in UAC, or something is in progress</summary>
    public static async Task<bool> MoveAsync()
    {
        // it may be there already (another user of this PC, the installer); an older version then updates itself
        if (Installation.AllUsersExe() is not { } exe)
        {
            LiveLog.Section("Installing Purgia into Program Files");
            if (await Admin.RunElevatedAsync(InstallArg) is not { } code) return false;
            exe = Installation.AllUsersExe();
            if (code != Ok || exe is null) throw new InvalidOperationException("Purgia was not installed into Program Files. This copy keeps working, details are in the log.");
        }
        if (App.IsWorking && !Dialogs.Confirm("Purgia is installed in Program Files. An operation is in progress and the restart will interrupt it. Restart now?\n\n" +
                                              "Otherwise click “Move and restart” again when it is finished.")) return false;
        Log.Write("INSTALL moved to " + exe);
        Log.Flush();
        DesktopUser.Start(exe);
        return true;
    }

    /// <summary>Updates Purgia in Program Files; it restarts by itself. False = declined in UAC</summary>
    public static async Task<bool> UpdateAsync(string channel)
    {
        if (await Admin.RunElevatedAsync($"{UpdateArg} {channel}") is not { } code) return false;
        return code switch
        {
            Ok => true,
            NothingNew => throw new InvalidOperationException("There is no newer version any more."),
            _ => throw new InvalidOperationException("The update could not be installed. Details are in the log."),
        };
    }

    // ------------------------------------------------------------ as administrator, without a window

    /// <summary>Before anything else in the process; true = done, exit</summary>
    public static bool HandleRestart(string[] args)
    {
        if (!args.Contains(NormalRightsArg) || Environment.ProcessPath is not { } exe) return false;
        try { DesktopUser.Start(exe); }
        catch (Exception ex) { Log.Write("ERROR restart after the update: " + ex.Message); Log.Flush(); }
        return true;
    }

    public static bool IsRequested(string[] args) => args.Length > 0 && args[0] is InstallArg or UpdateArg;

    /// <summary>Exit code</summary>
    public static int Run(string[] args)
    {
        try
        {
            if (!Admin.IsElevated) throw new UnauthorizedAccessException("Administrator rights are required.");
            return Task.Run(() => args[0] == InstallArg ? InstallAsync() : UpdateNowAsync(UpdateService.Normalize(args.ElementAtOrDefault(1)))).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Log.Write("ERROR installation in Program Files: " + ex);
            return Failed;
        }
        finally { Log.Flush(); }
    }

    private static async Task<int> InstallAsync()
    {
        // the installer of exactly this version and channel
        var name = App.Version.Contains("-nightly", StringComparison.OrdinalIgnoreCase) ? "Purgia-nightly.msi" : "Purgia-win.msi";
        var temp = ProtectedPath.CreateTemp();
        try
        {
            var msi = Path.Combine(temp, "Purgia.msi");
            if (UpdateService.TestFeed is { } feed) File.Copy(Path.Combine(feed, name), msi);
            else await DownloadAsync(name, msi);
            var info = new System.Diagnostics.ProcessStartInfo(SystemExe.Find("msiexec.exe")) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "/i", msi, "/qn", "/norestart", "ALLUSERS=1" }) info.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(info)!;
            await p.WaitForExitAsync();
            Log.Write($"INSTALL {name} {App.Version}: Windows Installer returned {p.ExitCode}");
            return p.ExitCode is 0 or 3010 /* restart needed */ && Installation.AllUsersExe() is not null ? Ok : Failed;
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task DownloadAsync(string name, string file)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Purgia");
        var api = UpdateService.RepoUrl.Replace("https://github.com/", "https://api.github.com/repos/") + "/releases/tags/v" + App.Version;
        using var release = JsonDocument.Parse(await http.GetStringAsync(api));
        var asset = release.RootElement.GetProperty("assets").EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == name);
        if (asset.ValueKind == JsonValueKind.Undefined) throw new FileNotFoundException($"Release {App.Version} has no {name}.");
        var url = asset.GetProperty("browser_download_url").GetString()!;
        if (!url.StartsWith(UpdateService.RepoUrl + "/releases/download/", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Unexpected download address.");
        var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
        await using (var target = new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            await using (var source = await http.GetStreamAsync(url)) await source.CopyToAsync(target);
            target.Position = 0;
            var hash = "sha256:" + Convert.ToHexStringLower(await SHA256.HashDataAsync(target));
            if (hash != digest) throw new InvalidDataException("The downloaded installer is damaged.");
        }
    }

    private static async Task<int> UpdateNowAsync(string channel)
    {
        if (Installation.Kind != InstallKind.AllUsers || Installation.Root is not { } root) throw new InvalidOperationException("This copy is not in Program Files.");
        // files unpacked in the user's folder would keep the user's rights after they are moved to Program Files
        if (!ProtectedPath.IsProtectedFolder(VelopackLocator.Current.PackagesDir ?? "")) throw new InvalidOperationException("The folder for updates is not protected.");
        var manager = UpdateService.CreateManager(channel);
        if (await manager.CheckForUpdatesAsync() is not { } update) return NothingNew;
        await manager.DownloadUpdatesAsync(update);
        await WorkGuard.WaitUntilIdleAsync(); // the updater ends every Purgia that runs from this folder
        Log.Write($"UPDATE to {update.TargetFullRelease.Version} ({channel}) in {root}");
        manager.WaitExitThenApplyUpdates(update.TargetFullRelease, silent: false, restart: true, new[] { NormalRightsArg });
        return Ok;
    }
}
