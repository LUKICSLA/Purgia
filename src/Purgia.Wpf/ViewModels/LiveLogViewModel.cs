using System.Collections.ObjectModel;
using System.Windows.Threading;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;

namespace Purgia.Wpf.ViewModels;

public sealed class LiveLineVm
{
    public required string Time { get; init; }
    public required LiveKind Kind { get; init; }
    public required string Text { get; init; }
    public required string FullText { get; init; }

    public string Glyph => Kind switch
    {
        LiveKind.Section => "",  // Play
        LiveKind.Scan => "",     // Folder
        LiveKind.Delete => "",   // Delete
        LiveKind.Warning => "",  // Warning
        LiveKind.Error => "",    // ErrorBadge
        LiveKind.Done => "",     // CheckMark
        _ => "",                 // Info
    };
}

/// <summary>Bottom-panel live log; resets per operation</summary>
public sealed class LiveLogViewModel : ObservableObject
{
    private const int MaxChars = 150;
    private readonly DispatcherTimer _timer;
    private long _lastSeq;
    private int _maxLines = 10;
    private bool _enabled = true;

    public LiveLogViewModel()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => Pull();
        ApplySettings();
        LiveLog.TakeNew(ref _lastSeq, 0);
        PageViewModel.OperationStarted += OnOperationStarted;
        _timer.Start();
    }

    public ObservableCollection<LiveLineVm> Lines { get; } = new();

    /// <summary>Visible when enabled and not empty</summary>
    public bool IsVisible => _enabled && Lines.Count > 0;

    public void ApplySettings()
    {
        _maxLines = Math.Clamp(App.Settings.LiveLogLines, 3, 15);
        _enabled = App.Settings.ShowLiveLog;
        LiveLog.Enabled = _enabled;
        if (!_enabled) Lines.Clear();
        while (Lines.Count > _maxLines) Lines.RemoveAt(0);
        OnPropertyChanged(nameof(IsVisible));
    }

    private void OnOperationStarted(string title)
    {
        if (!_enabled) return;
        LiveLog.TakeNew(ref _lastSeq, 0); // drop old events that were not picked up
        Lines.Clear();
        Add(LiveKind.Section, DateTime.Now, title);
        OnPropertyChanged(nameof(IsVisible));
    }

    private void Pull()
    {
        if (!_enabled) return;
        var (entries, skipped) = LiveLog.TakeNew(ref _lastSeq, _maxLines);
        if (entries.Count == 0) return;

        if (skipped > 0) Add(LiveKind.Scan, entries[0].Time, $"… and {skipped:N0} more events");
        foreach (var e in entries) Add(e.Kind, e.Time, e.Text);
        OnPropertyChanged(nameof(IsVisible));
    }

    private void Add(LiveKind kind, DateTime time, string text)
    {
        // simplify double spaces from the core (separator "description  path")
        var clean = text.Replace("  ", " · ");
        Lines.Add(new LiveLineVm
        {
            Time = time.ToString("HH:mm:ss"),
            Kind = kind,
            Text = Shorten(clean),
            FullText = clean,
        });
        while (Lines.Count > _maxLines) Lines.RemoveAt(0);
    }

    /// <summary>Shortens a path in the middle</summary>
    private static string Shorten(string s) =>
        s.Length <= MaxChars ? s : s[..55] + " … " + s[^(MaxChars - 58)..];
}
