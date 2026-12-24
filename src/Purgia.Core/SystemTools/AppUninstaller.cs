using System.Diagnostics;
using System.Text.RegularExpressions;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>Runs a program's uninstaller and waits until it has really finished</summary>
public static class AppUninstaller
{
    // uninstallers that copy themselves to Temp and restart from there (NSIS Au_.exe, Inno _iu14D2N.tmp, unins000.exe...)
    private static readonly Regex SetupProcess = new(@"^(au_|un_[a-z]|_iu\w+|is-\w+|unins\d*|uninst\w*|uninstall\w*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool IsSetupProcessName(string name) => SetupProcess.IsMatch(name);

    /// <summary>Command for a silent uninstall, or null when the program offers none</summary>
    public static string? QuietCommand(InstalledApp app)
    {
        if (app.QuietUninstallString.Length > 0) return app.QuietUninstallString;
        var guid = app.KeyPath.Split('\\').Last();
        if (app.IsMsi && Regex.IsMatch(guid, @"^\{[0-9A-Fa-f\-]{36}\}$")) return $"msiexec.exe /x {guid} /qb /norestart";
        return null;
    }

    /// <summary>Starts the uninstaller (silent when asked and possible); returns when it and its helpers have exited</summary>
    public static async Task RunAsync(InstalledApp app, bool quiet, Action<string>? onLine, CancellationToken ct)
    {
        var command = quiet && QuietCommand(app) is { } q ? q : app.UninstallString;
        var (file, args) = CommandLine.Split(command);
        Log.Write($"UNINSTALL {app.Name}: {command}");
        var started = DateTime.Now;
        // the entry of a program installed only for the user can be changed by any program of the user, so it must not get administrator rights
        using var p = app.Hive == Microsoft.Win32.RegistryHive.CurrentUser && Admin.IsElevatedByUac
            ? DesktopUser.StartCommand(file, args)
            : Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
        onLine?.Invoke($"Waiting for the uninstaller of {app.Name}");
        if (p is not null) await p.WaitForExitAsync(ct);
        await WaitForSetupProcessesAsync(started, ct);
    }

    /// <summary>The installed program a file belongs to (an exe, or a shortcut to it)</summary>
    public static InstalledApp? FindOwner(IReadOnlyList<InstalledApp> apps, string file, IEnumerable<string>? roots = null)
    {
        var target = file;
        if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            try { target = Leftovers.ShortcutTarget(File.ReadAllBytes(file)) ?? file; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        var rootList = (roots ?? Leftovers.DefaultRoots().Select(r => r.Path)).ToList();
        bool IsRoot(string p) => rootList.Any(r => string.Equals(Path.TrimEndingDirectorySeparator(r), Path.TrimEndingDirectorySeparator(p), StringComparison.OrdinalIgnoreCase));
        InstalledApp? best = null;
        int bestScore = 0;
        foreach (var a in apps)
        {
            int score = 0;
            var exes = new[] { a.DisplayIcon.Split(',')[0].Trim('"'), a.IsMsi ? "" : a.UninstallerPath }.Where(e => e.Length > 0).ToList();
            if (exes.Any(e => e.Equals(target, StringComparison.OrdinalIgnoreCase))) score = 100_000;
            if (a.InstallLocation.Length > 3 && !IsRoot(a.InstallLocation) && IO.PathSafety.IsSameOrUnder(target, a.InstallLocation))
                score = Math.Max(score, a.InstallLocation.Length);
            foreach (var dir in exes.Select(Path.GetDirectoryName).OfType<string>().Where(d => d.Length > 0))
                if (!IsRoot(dir) && IO.PathSafety.IsSameOrUnder(target, dir)) score = Math.Max(score, dir.Length);
            if (score > bestScore) { bestScore = score; best = a; }
        }
        return best;
    }

    /// <summary>Waits while setup helpers started after the given time are running</summary>
    public static async Task WaitForSetupProcessesAsync(DateTime since, CancellationToken ct)
    {
        await Task.Delay(1500, ct); // the copy in Temp needs a moment to start
        for (int quiet = 0; quiet < 3;)
        {
            ct.ThrowIfCancellationRequested();
            bool any = false;
            foreach (var proc in Process.GetProcesses())
                using (proc)
                {
                    try
                    {
                        if (!IsSetupProcessName(proc.ProcessName)) continue;
                        // elevated processes do not tell their start time - count them
                        DateTime? start = null;
                        try { start = proc.StartTime; } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                        if (start is null || start >= since.AddSeconds(-2)) { any = true; break; }
                    }
                    catch (InvalidOperationException) { }
                }
            quiet = any ? 0 : quiet + 1;
            await Task.Delay(700, ct);
        }
    }
}
