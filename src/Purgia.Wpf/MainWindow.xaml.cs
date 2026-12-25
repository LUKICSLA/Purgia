using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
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
            foreach (var p in vm.Pages.Where(p => p.IsBusy))
                if (p.CancelCommand.CanExecute(null)) p.CancelCommand.Execute(null);
            if (vm.Pages.Any(p => p.IsBusy && p.FinishBeforeClosing))
            {
                e.Cancel = true;
                _finishing = true;
                IsEnabled = false; // nothing new may start while it waits
                _ = CloseWhenFinishedAsync(vm);
                return;
            }
        }
        base.OnClosing(e);
    }

    private async Task CloseWhenFinishedAsync(MainViewModel vm)
    {
        while (vm.Pages.Any(p => p.IsBusy && p.FinishBeforeClosing)) await Task.Delay(100);
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        Help.HelpWindow.CloseIfOpen();
        base.OnClosed(e);
    }
}
