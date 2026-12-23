using System.ComponentModel;
using System.Windows;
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

    protected override void OnClosing(CancelEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.Pages.Any(p => p.IsBusy))
        {
            if (!Dialogs.Confirm("An operation is in progress. Really quit Purgia?"))
            {
                e.Cancel = true;
                return;
            }
            foreach (var p in vm.Pages.Where(p => p.IsBusy))
                if (p.CancelCommand.CanExecute(null)) p.CancelCommand.Execute(null);
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        Help.HelpWindow.CloseIfOpen();
        base.OnClosed(e);
    }
}
