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
        if (tool.RequiresAdmin && !Admin.IsElevated)
        {
            if (Dialogs.Confirm($"“{tool.Name}” needs administrator rights.\n\nRestart Purgia as administrator?"))
            {
                if (Admin.RestartElevated()) Application.Current.Shutdown();
            }
            return;
        }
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
