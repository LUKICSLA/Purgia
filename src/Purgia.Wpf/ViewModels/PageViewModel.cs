using System.Windows.Input;
using System.Windows.Threading;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

/// <summary>Page base: title, icon, busy state, progress</summary>
public abstract class PageViewModel : ObservableObject
{
    private bool _isBusy;
    private string _statusText = "";
    private string _currentPath = "";
    private double _progressValue;
    private bool _isIndeterminate = true;
    private CancellationTokenSource? _cts;

    protected PageViewModel()
    {
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy);
    }

    public abstract string Title { get; }
    public abstract string Glyph { get; }

    /// <summary>What the page is for, in one line (menu tooltip, search)</summary>
    public string? Purpose { get; internal set; }

    private bool _isPinned;
    /// <summary>Favorite in the menu</summary>
    public bool IsPinned { get => _isPinned; internal set { if (SetProperty(ref _isPinned, value)) OnPropertyChanged(nameof(PinText)); } }
    public string PinText => IsPinned ? "Remove from favorites" : "Add to favorites";

    /// <summary>Help topic opened by F1 / the Help button on this page ("CleanerViewModel" → "cleaner")</summary>
    public virtual string HelpId => GetType().Name.Replace("ViewModel", "").ToLowerInvariant();

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool IsIdle => !IsBusy;

    public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }
    public string CurrentPath { get => _currentPath; private set => SetProperty(ref _currentPath, value); }
    public double ProgressValue { get => _progressValue; private set => SetProperty(ref _progressValue, value); }
    public bool IsProgressIndeterminate { get => _isIndeterminate; private set => SetProperty(ref _isIndeterminate, value); }

    public ICommand CancelCommand { get; }

    /// <summary>A long operation started</summary>
    public static event Action<string>? OperationStarted;

    /// <summary>Called when the page is shown</summary>
    public virtual void OnActivated() { }

    /// <summary>Called when another page is shown instead (stop timers here)</summary>
    public virtual void OnDeactivated() { }

    /// <summary>Runs a long operation with progress, cancel and error handling</summary>
    protected async Task RunBusyAsync(string status, Func<CancellationToken, Task> work,
        Func<string?>? pathProbe = null, Func<double?>? progressProbe = null)
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusText = status;
        OperationStarted?.Invoke($"{Title} – {status.TrimEnd('…', '.')}");
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        _cts = new CancellationTokenSource();

        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) =>
        {
            CurrentPath = pathProbe?.Invoke() ?? "";
            var p = progressProbe?.Invoke();
            if (p is { } v && !double.IsNaN(v))
            {
                IsProgressIndeterminate = false;
                ProgressValue = Math.Clamp(v * 100, 0, 100);
            }
            else IsProgressIndeterminate = true;
        };
        timer.Start();

        try
        {
            await work(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Cancelled.";
        }
        catch (Exception ex)
        {
            StatusText = "Error: " + ex.Message;
            Log.Write("ERROR " + ex);
            Dialogs.Error(ex.Message);
        }
        finally
        {
            timer.Stop();
            CurrentPath = "";
            IsBusy = false;
            _cts.Dispose();
            _cts = null;
            Log.Flush();
        }
    }

    protected static string Plural(long n, string one, string few, string many) =>
        n == 1 ? one : n is >= 2 and <= 4 ? few : many;
}
