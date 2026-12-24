using System.Windows.Input;
using Purgia.Core.Util;
using Purgia.Wpf.Controls;
using Purgia.Wpf.Mvvm;

namespace Purgia.Wpf.ViewModels;

/// <summary>One number with its small chart</summary>
public sealed class ActivityCardVm(ActivityCounter kind, string title, string glyph, string about) : ObservableObject
{
    private string _valueText = "0";
    private double[] _values = [];

    public ActivityCounter Kind { get; } = kind;
    public string Title { get; } = title;
    public string Glyph { get; } = glyph;
    /// <summary>What exactly is counted</summary>
    public string About { get; } = about;
    public bool IsBytes => Kind == ActivityCounter.BytesFreed;

    public string ValueText { get => _valueText; private set => SetProperty(ref _valueText, value); }
    /// <summary>0 to 1</summary>
    public double[] Values { get => _values; private set { if (SetProperty(ref _values, value)) OnPropertyChanged(nameof(Capacity)); } }
    public int Capacity => Values.Length;
    /// <summary>For screen readers</summary>
    public override string ToString() => $"{Title}: {ValueText}";

    public string Format(long n) => IsBytes ? ByteSize.Format(n) : n.ToString("N0");

    internal long Total { get; private set; }
    internal List<ActivityColumn> Columns { get; private set; } = [];

    internal void Show(List<ActivityColumn> columns)
    {
        Columns = columns;
        Total = columns.Sum(c => c.Value);
        ValueText = Format(Total);
        double max = Math.Max(1, columns.Max(c => c.Value));
        Values = columns.Select(c => c.Value / max).ToArray();
    }
}

/// <summary>What Purgia did, day by day</summary>
public sealed class ActivityViewModel : PageViewModel
{
    private sealed record Span(string Name, int Days, int Months);
    private static readonly Span[] Spans = [new("Last 7 days", 7, 0), new("Last 30 days", 30, 0), new("Last 90 days", 90, 0), new("Last 12 months", 0, 12)];

    private int _periodIndex = 1;
    private ActivityCardVm _selected;
    private ActivityData _data = new();
    private IReadOnlyList<ChartColumn> _chart = [];
    private string _detail = "", _allTime = "";

    public ActivityViewModel()
    {
        Cards =
        [
            new(ActivityCounter.FilesDeleted, "Files deleted", "\uE74D", "By cleanups and tools, including those moved to the Recycle Bin"),
            new(ActivityCounter.BytesFreed, "Space freed", "\uEDA2", "Size of what was deleted, compressed or moved to the cloud; the Recycle Bin counts when Purgia empties it"),
            new(ActivityCounter.Cleanups, "Cleanups", "\uEA99", "How many times something was deleted, also by automatic cleanup and the monitor"),
            new(ActivityCounter.FilesChecked, "Files checked", "\uE721", "Files Purgia has looked at in scans; a file is counted in each of them"),
            new(ActivityCounter.RegistryFixed, "Registry entries fixed", "\uE8F1", "On the Registry page, each of them backed up"),
            new(ActivityCounter.ProgramsRemoved, "Programs uninstalled", "\uE71D", "On the Applications page"),
            new(ActivityCounter.FilesRecovered, "Files recovered", "\uE777", "Saved by File recovery"),
            new(ActivityCounter.FilesErased, "Files erased for good", "\uE72E", "Overwritten, so that nothing can bring them back"),
            new(ActivityCounter.AppsSlept, "Apps put to sleep", "\uE945", "On the Performance page"),
        ];
        _selected = Cards[0];
        RefreshCommand = new AsyncCommand(LoadAsync, () => IsIdle);
    }

    public override string Title => "Activity";
    public override string Glyph => "\uE9D2"; // chart

    public IReadOnlyList<ActivityCardVm> Cards { get; }
    public IReadOnlyList<string> Periods { get; } = Spans.Select(s => s.Name).ToList();
    public int PeriodIndex { get => _periodIndex; set { if (value >= 0 && SetProperty(ref _periodIndex, value)) Show(); } }
    /// <summary>The number shown in the big chart</summary>
    public ActivityCardVm Selected { get => _selected; set { if (value is not null && SetProperty(ref _selected, value)) ShowChart(); } }
    public IReadOnlyList<ChartColumn> Chart { get => _chart; private set => SetProperty(ref _chart, value); }
    /// <summary>"Most on 12 Dec: 4,512"</summary>
    public string Detail { get => _detail; private set => SetProperty(ref _detail, value); }
    public string AllTime { get => _allTime; private set => SetProperty(ref _allTime, value); }
    public ICommand RefreshCommand { get; }

    public override void OnActivated() => _ = LoadAsync();

    private async Task LoadAsync()
    {
        _data = await Task.Run(ActivityStore.Load);
        var s = App.Settings;
        AllTime = s.StatsRuns == 0 ? "Purgia has not deleted anything yet."
            : $"Since the beginning: {ByteSize.Format(s.StatsBytesFreed)} freed, {s.StatsFilesDeleted:N0} files deleted in {s.StatsRuns:N0} {(s.StatsRuns == 1 ? "cleanup" : "cleanups")}.";
        Show();
    }

    private void Show()
    {
        var span = Spans[PeriodIndex];
        var today = DateOnly.FromDateTime(DateTime.Now);
        foreach (var c in Cards) c.Show(ActivityChart.Columns(_data, c.Kind, today, span.Days, span.Months));
        ShowChart();
    }

    private void ShowChart()
    {
        bool months = Spans[PeriodIndex].Months > 0;
        string Day(ActivityColumn c) => c.From.ToString(months ? "MMMM yyyy" : "ddd d MMM yyyy");
        Chart = Selected.Columns.Select(c => new ChartColumn(c.From.ToString(months ? "MMM" : "d MMM"), c.Value, $"{Day(c)}\n{Selected.Format(c.Value)}")).ToList();
        Detail = Selected.Total == 0 ? "Nothing in this period."
            : Selected.Columns.MaxBy(c => c.Value) is { } most ? $"{Selected.ValueText} in total, most {(months ? "in" : "on")} {Day(most)}: {Selected.Format(most.Value)}" : "";
    }
}
