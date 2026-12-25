using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Input;
using Purgia.Core.SystemTools;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed class ToolItemVm
{
    private static readonly bool Elevated = Admin.IsElevated;

    public ToolItemVm(SystemTool tool, ICommand run)
    {
        Tool = tool;
        RunCommand = run;
    }

    public SystemTool Tool { get; }
    public string Name => Tool.Name;
    public string Description => Tool.Description;
    public string? Warning => Tool.Warning;
    public bool AdminMissing => Tool.RequiresAdmin && !Elevated;
    public string ButtonText => Tool.Action == ToolAction.Launch ? "Open" : "Run";
    public ICommand RunCommand { get; }
}

public sealed class ToolsViewModel : PageViewModel
{
    private readonly StringBuilder _output = new();
    private string _outputText = "";
    private volatile string _lastLine = "";

    public ToolsViewModel()
    {
        var run = new AsyncCommand<SystemTool>(RunAsync);
        foreach (var t in SystemToolCatalog.Build()) Tools.Add(new ToolItemVm(t, run.For(t, () => IsIdle)));
        ClearOutputCommand = new RelayCommand(() => { _output.Clear(); OutputText = ""; });
    }

    public override string Title => "System tools";
    public override string Glyph => "";

    public ObservableCollection<ToolItemVm> Tools { get; } = new();
    public string OutputText { get => _outputText; private set => SetProperty(ref _outputText, value); }
    public ICommand ClearOutputCommand { get; }

    private async Task RunAsync(SystemTool tool)
    {
        if (IsBusy) return;
        if (tool.Id == "repair.file")
        {
            await RepairFileAsync();
            return;
        }
        if (tool.Id is "locks.file" or "locks.folder")
        {
            await WhoLocksAsync(tool.Id == "locks.folder");
            return;
        }
        if (tool.RequiresAdmin && !EnsureAdmin($"“{tool.Name}”")) return;
        if (tool.Warning is { } w && !Dialogs.Confirm($"{tool.Name}\n\n{w}\n\nContinue?", "Warning"))
            return;

        Append($"══ {tool.Name} ══");
        await RunBusyAsync($"{tool.Name}…", async ct =>
        {
            var dispatcher = Application.Current.Dispatcher;
            int code = await SystemToolCatalog.RunAsync(tool, line =>
            {
                _lastLine = line;
                dispatcher.InvokeAsync(() => Append(line));
            }, ct);
            StatusText = code == 0 ? $"{tool.Name}: done." : $"{tool.Name}: finished with code {code}.";
        }, () => _lastLine);
    }

    private async Task RepairFileAsync()
    {
        if (Dialogs.OpenFile("Photos and documents|*.jpg;*.jpeg;*.jfif;*.png;*.docx;*.xlsx;*.pptx;*.docm;*.xlsm;*.pptm;*.odt;*.ods;*.odp;*.epub;*.zip|All files|*.*",
                "File to repair") is not { } path) return;
        Append($"══ Repair {path} ══");
        await RunBusyAsync("Repairing…", async ct =>
        {
            try
            {
                if (await Task.Run(() => Purgia.Core.Recovery.FileRepair.TryRepairFile(path), ct) is { } r)
                {
                    Append(r.Message);
                    Append("Saved as " + r.Path);
                    StatusText = "File repaired.";
                    Dialogs.ShowInExplorer(r.Path);
                }
                else
                {
                    Append("Nothing to repair: the file is either complete or too damaged (its header is missing) - try File recovery with a deep scan.");
                    StatusText = "Nothing to repair.";
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Append("Error: " + ex.Message);
                StatusText = "The repair failed.";
            }
        });
    }

    /// <summary>Lists apps holding the file / folder open, offers to close them</summary>
    private async Task WhoLocksAsync(bool folder)
    {
        string? target = folder ? Dialogs.PickFolder(null, "Folder to check") : Dialogs.OpenFile("All files|*.*", "File to check");
        if (target is null) return;
        Append($"══ Who is locking {target} ══");
        List<LockingApp> apps = new();
        await RunBusyAsync("Checking open files…", async ct =>
        {
            apps = await Task.Run(() =>
            {
                var files = folder
                    ? Purgia.Core.IO.SafeWalker.EnumerateFiles(target, "*", true, ct).Select(f => f.Path).Take(5000).ToList()
                    : new List<string> { target };
                var found = new List<LockingApp>();
                foreach (var chunk in files.Chunk(1000))
                    found.AddRange(FileLocks.WhoLocks(chunk));
                return found.DistinctBy(a => a.ProcessId).ToList();
            }, ct);
            if (apps.Count == 0) Append("No running program has it open. If it still cannot be deleted, check permissions or whether it is read-only.");
            foreach (var a in apps) Append($"{a.Name} (PID {a.ProcessId})" + (a.Service is { } svc ? $" · service {svc}" : ""));
            StatusText = apps.Count == 0 ? "Nothing is locking it." : $"Locked by {apps.Count} {(apps.Count == 1 ? "program" : "programs")}.";
        });

        var names = FileLocks.ProcessNames(apps);
        if (names.Count == 0) return;
        if (!Dialogs.Confirm($"Held open by: {FileLocks.Describe(apps)}.\n\nClose these programs now? They are asked to close like clicking X – nothing is killed and they can still ask you to save your work.", "Close programs"))
            return;
        await RunBusyAsync("Closing programs…", async ct =>
        {
            var still = await Task.Run(() => AppCloser.CloseGracefully(names, TimeSpan.FromSeconds(10), ct), ct);
            Append(still.Count == 0 ? "All programs closed." : "Still running: " + string.Join(", ", still));
            StatusText = still.Count == 0 ? "Programs closed." : "Some programs are still running.";
        });
    }

    private void Append(string line)
    {
        _output.AppendLine(line);
        if (_output.Length > 200_000) _output.Remove(0, _output.Length - 150_000);
        OutputText = _output.ToString();
    }
}

/// <summary>Parameterized async command</summary>
public sealed class AsyncCommand<T>
{
    private readonly Func<T, Task> _execute;
    public AsyncCommand(Func<T, Task> execute) => _execute = execute;
    public ICommand For(T value, Func<bool>? canExecute = null) => new AsyncCommand(() => _execute(value), canExecute);
}
