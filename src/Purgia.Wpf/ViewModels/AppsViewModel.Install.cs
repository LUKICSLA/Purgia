using Purgia.Core.SystemTools;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public partial class AppsViewModel
{
    private async Task TrackInstallAsync()
    {
        if (Dialogs.OpenFile("Installers (*.exe;*.msi)|*.exe;*.msi", "Installer to run with tracking") is not { } installer) return;
        if (!Dialogs.Confirm($"Install with tracking:\n{installer}\n\n" +
                             "Purgia notes the current state of program folders, shortcuts, registry, services and tasks, runs the installer and compares the state afterwards. " +
                             "Later the program can be removed completely, including everything the installation added.\n\n" +
                             "Do not install or uninstall anything else meanwhile.", "Install with tracking"))
            return;

        InstallTracer.Snapshot? before = null;
        bool ran = false;
        await RunBusyAsync("Noting the current state...", async ct =>
        {
            before = await InstallTracer.TakeAsync(ct);
            _live = "Running the installer";
            await InstallTracer.RunInstallerAsync(installer, l => _live = l, ct);
            ran = true;
        }, () => _live);
        if (before is null) return;
        if (!ran && !Dialogs.Confirm("Purgia stopped waiting for the installer. Record what has changed so far?", "Install with tracking")) return;
        if (ran && !Dialogs.Confirm("The installer has finished.\n\nIf the program asked to restart or is still being set up, finish that first. Record the changes now?", "Install with tracking"))
            return;

        InstallTrace? trace = null;
        await RunBusyAsync("Recording what the installation added...", async ct =>
        {
            var after = await InstallTracer.TakeAsync(ct);
            var apps = InstalledApps.List();
            var trace0 = InstallTracer.Diff(before, after, Path.GetFileNameWithoutExtension(installer), installer);
            var app = apps.FirstOrDefault(a => trace0.UninstallKeys.Any(k => k.Equals(a.KeyId, StringComparison.OrdinalIgnoreCase)));
            if (app is not null) trace0.Name = app.Name;
            InstallTracer.Save(trace0);
            trace = trace0;
        });
        if (trace is null) return;
        Load();
        Dialogs.Info($"Recorded the installation of {trace.Name}: " +
                     $"{trace.Count(LeftoverKind.Folder)} folders, {trace.Count(LeftoverKind.File)} files, {trace.Count(LeftoverKind.RegistryKey)} registry keys, " +
                     $"{trace.Count(LeftoverKind.Service)} services and {trace.Count(LeftoverKind.Task)} tasks." +
                     (trace.UninstallKeys.Count == 0 ? "\n\nThe installer created no uninstall entry - remove it later on the Tracked installs tab." :
                         "\n\nWhen you uninstall it, everything recorded is offered for removal too."));
    }

    private async Task RemoveTracedAsync()
    {
        if (SelectedTrace is not { } t) return;
        if (t.App is not null)
        {
            if (Dialogs.Confirm($"{t.Name} is still installed. Uninstall it normally first? Its tracked changes are included afterwards.\n\n" +
                                "Choose No to remove everything without running its uninstaller (force removal).", "Remove tracked install"))
            {
                foreach (var i in Items) i.IsChecked = i.App.KeyId == t.App.KeyId;
                await UninstallAsync();
                return;
            }
        }
        else if (!Dialogs.Confirm($"Remove everything the installation of {t.Name} added?\n\nThe list is shown before anything is deleted." + AdminTip, "Remove tracked install"))
            return;

        List<Leftover>? found = null;
        await RunBusyAsync($"Looking for what {t.Name} added...", async ct =>
        {
            var installed = InstalledApps.List();
            var target = t.App is not null ? LeftoverTarget.FromApp(t.App, t.Trace) : new LeftoverTarget { Name = t.Name, Trace = t.Trace };
            found = await Core.SystemTools.Leftovers.ScanAsync(target, Core.SystemTools.Leftovers.OtherAppPaths(installed, t.App), l => _live = l, ct, Depth);
        }, () => _live);
        if (found is null) return;
        RememberTraces([t.Trace]);
        ShowLeftovers($"What the installation of {t.Name} added", found);
    }

    private void ForgetTrace()
    {
        if (SelectedTrace is not { } t) return;
        if (!Dialogs.Confirm($"Forget the tracked installation of {t.Name}? Nothing on the PC changes.", "Forget")) return;
        InstallTracer.Delete(t.Trace);
        Load();
    }
}
