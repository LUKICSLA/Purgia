using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Purgia.Wpf.Services;
using Purgia.Wpf.ViewModels;

namespace Purgia.Wpf;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private Tour.TourOverlay? _tour;

    /// <summary>The open tour (self-test)</summary>
    internal Tour.TourOverlay? Tour => _tour;

    /// <summary>Guided tour of the pages (opens once by itself, Help > Take the tour)</summary>
    public void StartTour()
    {
        if (_tour is not null || DataContext is not MainViewModel vm) return;
        _tour = new Tour.TourOverlay(Root, PagesList, vm, () => _tour = null);
    }

    /// <summary>Ctrl+F: search in the menu (the tour covers the window and has its own keys)</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && _tour is null)
        {
            MenuSearch.Focus();
            MenuSearch.SelectAll();
            e.Handled = true;
        }
        if (e.Key == Key.Escape && DataContext is MainViewModel { GuideOpen: true } vm)
        {
            vm.GuideOpen = false;
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    private long _guideClosedAt;

    private void Guide_Closed(object? sender, EventArgs e) => _guideClosedAt = Environment.TickCount64;

    /// <summary>A click on Purgi while she is talking has just closed the window by itself – it must not open again</summary>
    private void Guide_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && Environment.TickCount64 - _guideClosedAt > 250) vm.GuideOpen = true;
    }

    /// <summary>The right button only opens the context menu; a list would also select the row, which here means opening the page</summary>
    private void PagesList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void MenuSearch_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel { Menu: var menu }) return;
        switch (e.Key)
        {
            case Key.Enter: menu.OpenFirst(); break;
            case Key.Escape when menu.IsSearching: menu.Search = ""; break;
            case Key.Down: MenuSearch.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)); break;
            default: return;
        }
        e.Handled = true;
    }

    private bool _finishing;

    protected override void OnClosing(CancelEventArgs e)
    {
        // closed again while it waits: quit at once, what is not back on yet stays saved for Wake up
        if (!_finishing && DataContext is MainViewModel vm && vm.Pages.Any(p => p.IsBusy))
        {
            if (!Dialogs.Confirm("An operation is in progress. Really quit Purgia?"))
            {
                e.Cancel = true;
                return;
            }
            var stopped = StopWorkAsync();
            if (!stopped.IsCompleted)
            {
                e.Cancel = true;
                _ = CloseAfterAsync(stopped);
                return;
            }
        }
        base.OnClosing(e);
    }

    private async Task CloseAfterAsync(Task stopped)
    {
        await stopped;
        Close();
    }

    /// <summary>An operation is in progress on a page</summary>
    public bool IsWorking => DataContext is MainViewModel vm && vm.Pages.Any(p => p.IsBusy);

    /// <summary>Cancels what is in progress and waits for pages that put things back. The window can be closed afterwards without a question</summary>
    public async Task StopWorkAsync()
    {
        _finishing = true;
        if (DataContext is not MainViewModel vm) return;
        foreach (var p in vm.Pages.Where(p => p.IsBusy))
            if (p.CancelCommand.CanExecute(null)) p.CancelCommand.Execute(null);
        if (!vm.Pages.Any(p => p.IsBusy && p.FinishBeforeClosing)) return;
        IsEnabled = false; // nothing new may start while it waits
        while (vm.Pages.Any(p => p.IsBusy && p.FinishBeforeClosing)) await Task.Delay(100);
    }

    /// <summary>After <see cref="StopWorkAsync"/>, when Purgia stays open</summary>
    public void ResumeWork()
    {
        _finishing = false;
        IsEnabled = true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        (PresentationSource.FromVisual(this) as HwndSource)?.AddHook(OnWindowMessage);
    }

    private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int queryEndSession = 0x0011;
        if (message != queryEndSession) return IntPtr.Zero;
        var busy = (DataContext as MainViewModel)?.Pages.FirstOrDefault(p => p.IsBusy);
        WorkGuard.ExplainShutdown(hwnd, busy is null ? null : $"{busy.Title} is still working. Restarting now interrupts it.");
        handled = busy is not null; // the answer 0 = not now
        return IntPtr.Zero;
    }

    protected override void OnClosed(EventArgs e)
    {
        Help.HelpWindow.CloseIfOpen();
        base.OnClosed(e);
    }
}
