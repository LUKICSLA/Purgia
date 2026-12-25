using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Threading;
using Purgia.Core.SystemTools;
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
    private string _timeLeftText = "";
    private bool _isIndeterminate = true;
    private CancellationTokenSource? _cts;

    protected PageViewModel()
    {
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy);
    }

    public abstract string Title { get; }
    public abstract string Glyph { get; }
    /// <summary>New and not tried by many people yet; shown as BETA in the menu and next to the page title</summary>
    public virtual bool IsBeta => false;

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
                WorkGuard.PageChanged(value);
                OnPropertyChanged(nameof(IsIdle));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool IsIdle => !IsBusy;

    /// <summary>A cancelled operation of this page still puts things back; the window waits for it before it closes</summary>
    public virtual bool FinishBeforeClosing => false;

    public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }
    public string CurrentPath { get => _currentPath; private set => SetProperty(ref _currentPath, value); }
    public double ProgressValue { get => _progressValue; private set => SetProperty(ref _progressValue, value); }
    /// <summary>"about 12 min left" next to the progress bar; empty = unknown</summary>
    public string TimeLeftText { get => _timeLeftText; private set => SetProperty(ref _timeLeftText, value); }
    public bool IsProgressIndeterminate { get => _isIndeterminate; private set => SetProperty(ref _isIndeterminate, value); }

    public ICommand CancelCommand { get; }

    /// <summary>A long operation started</summary>
    public static event Action<string>? OperationStarted;

    /// <summary>Called when the page is shown</summary>
    public virtual void OnActivated() { }

    /// <summary>Called when another page is shown instead (stop timers here)</summary>
    public virtual void OnDeactivated() { }

    /// <summary>Runs a long operation with progress, cancel and error handling</summary>
    /// <param name="progressProbe">Share of the work done (0 to 1), null = unknown</param>
    /// <param name="showTimeLeft">False when the steps are too different to tell the time from them</param>
    protected async Task RunBusyAsync(string status, Func<CancellationToken, Task> work,
        Func<string?>? pathProbe = null, Func<double?>? progressProbe = null, bool showTimeLeft = true)
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusText = status;
        OperationStarted?.Invoke($"{Title} – {status.TrimEnd('…', '.')}");
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        _cts = new CancellationTokenSource();

        var clock = Stopwatch.StartNew();
        var timeLeft = new TimeLeft();
        var shownAt = TimeSpan.Zero;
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

            if (!showTimeLeft) return;
            var left = timeLeft.Update(p, clock.Elapsed);
            if (left is null) TimeLeftText = "";
            else if (TimeLeftText.Length == 0 || clock.Elapsed - shownAt >= TimeSpan.FromSeconds(1))
            {
                TimeLeftText = TimeLeft.Format(left.Value);
                shownAt = clock.Elapsed;
            }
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
            TimeLeftText = "";
            IsBusy = false;
            _cts.Dispose();
            _cts = null;
            Log.Flush();
        }
    }

    /// <summary>True as administrator; otherwise offers a restart with the rights and returns false</summary>
    protected static bool EnsureAdmin(string what)
    {
        if (Admin.IsElevated) return true;
        if (Dialogs.Confirm($"{what} needs administrator rights.\n\nRestart Purgia as administrator?" +
                            (App.IsWorking ? "\n\nAn operation is in progress on another page. Restarting will interrupt it." : "")) && Admin.RestartElevated())
            _ = App.QuitAsync();
        return false;
    }

    protected static string Plural(long n, string one, string few, string many) =>
        n == 1 ? one : n is >= 2 and <= 4 ? few : many;
}
