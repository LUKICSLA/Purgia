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
    public bool IsBytes { get; } = kind == ActivityCounter.MemoryReleased || kind.ToString().StartsWith("Bytes", StringComparison.Ordinal);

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

/// <summary>Numbers of related pages; a number can be in more of them</summary>
public sealed record ActivityAreaVm(string Name, IReadOnlyList<ActivityCardVm> Cards)
{
    /// <summary>For screen readers</summary>
    public override string ToString() => Name;
}

/// <summary>Everything Purgia did in one day or month</summary>
public sealed record ActivityDayVm(string Day, string Text);

/// <summary>What Purgia did, day by day</summary>
public sealed class ActivityViewModel : PageViewModel
{
    private sealed record Span(string Name, int Days, int Months);
    private static readonly Span[] Spans = [new("Last 7 days", 7, 0), new("Last 30 days", 30, 0), new("Last 90 days", 90, 0), new("Last 12 months", 0, 12)];

    private int _periodIndex = 1;
    private readonly Dictionary<ActivityCounter, ActivityCardVm> _byKind;
    private ActivityAreaVm _area;
    private ActivityCardVm _selected;
    private IReadOnlyList<ActivityDayVm> _days = [];
    private ActivityData _data = new();
    private IReadOnlyList<ChartColumn> _chart = [];
    private string _detail = "", _allTime = "";

    public ActivityViewModel()
    {
        ActivityCardVm deleted = new(ActivityCounter.FilesDeleted, "Files deleted", "\uE74D", "By cleanups and tools, including those moved to the Recycle Bin"),
            freed = new(ActivityCounter.BytesFreed, "Space freed", "\uEDA2", "Size of what was deleted; the Recycle Bin counts when Purgia empties it. Compressed folders and cloud files have their own numbers"),
            cleanups = new(ActivityCounter.Cleanups, "Cleanups", "\uEA99", "How many times something was deleted, also by automatic cleanup and the monitor"),
            scanned = new(ActivityCounter.FilesChecked, "Files checked", "\uE721", "Files Purgia has looked at in scans; a file is counted in each of them"),
            registry = new(ActivityCounter.RegistryFixed, "Registry entries fixed", "\uE8F1", "On the Registry page, each of them backed up"),
            programs = new(ActivityCounter.ProgramsRemoved, "Programs uninstalled", "\uE71D", "On the Applications page"),
            recovered = new(ActivityCounter.FilesRecovered, "Files recovered", "\uE777", "Saved by File recovery"),
            erased = new(ActivityCounter.FilesErased, "Files erased for good", "\uE72E", "Overwritten, so that nothing can bring them back"),
            slept = new(ActivityCounter.AppsSlept, "Apps put to sleep", "\uE945", "On the Performance page");
        Areas =
        [
            new("Overview", [deleted, freed, cleanups, scanned, registry, programs, recovered, erased, slept]),
            new("Cleaning and space",
            [
                deleted, freed, cleanups, scanned, registry,
                new(ActivityCounter.DuplicatesLinked, "Duplicates linked", "\uE8C8", "Copies replaced with hard links; their size is part of Space freed"),
                new(ActivityCounter.BytesCompressed, "Saved by compression", "\uE7B8", "How much smaller folders are on the drive. Counted when their size was estimated before compressing"),
                new(ActivityCounter.BytesToCloud, "Left only in the cloud", "\uE753", "Size of files switched to online-only on the Cloud files page"),
                new(ActivityCounter.FoldersMoved, "Folders moved", "\uE8DE", "To another drive"),
                new(ActivityCounter.BytesMoved, "Size of moved folders", "\uE8DE", "What was moved to another drive"),
            ]),
            new("Recovery",
            [
                recovered,
                new(ActivityCounter.FilesRepaired, "Files repaired", "\uE90F", "Damaged files File recovery saved a repaired copy of"),
                new(ActivityCounter.VersionsRestored, "Older versions restored", "\uE81C", "On the Previous versions page"),
                new(ActivityCounter.UnsavedSaved, "Unsaved work saved", "\uE74E", "Documents and notes saved on the Unsaved work page"),
                new(ActivityCounter.ThumbnailsSaved, "Thumbnails saved", "\uE8B9", "Small pictures taken out of the thumbnail cache of Windows"),
                new(ActivityCounter.DriveImages, "Drive images", "\uEDA2", "Drives copied into an image file by File recovery"),
                new(ActivityCounter.MbrWrites, "MBR repairs", "\uE90F", "How many times MBR rescue wrote a repaired or saved MBR to a disk"),
            ]),
            new("Erasing and privacy",
            [
                erased,
                new(ActivityCounter.BytesErased, "Data overwritten", "\uE72E", "Files, free space, partitions and disks together; more passes over the same place count once"),
                new(ActivityCounter.FreeSpaceErased, "Free space erased", "\uE75C", "How many times the free space of a drive was overwritten"),
                new(ActivityCounter.DrivesErased, "Drives erased", "\uEDA2", "Whole partitions and disks, only those that were finished"),
                new(ActivityCounter.MetadataRemoved, "Metadata removed", "\uE707", "Photos and documents without their location or personal data"),
            ]),
            new("Disks and Windows",
            [
                new(ActivityCounter.FilesDefragmented, "Files defragmented", "\uE9E9", "Files that are in fewer pieces than before; the weekly defragmentation runs outside your account and is not counted"),
                new(ActivityCounter.FragmentsRemoved, "Fragments removed", "\uE9E9", "How many pieces fewer the defragmented files have"),
                new(ActivityCounter.DiskTests, "Disk tests", "\uE9D9", "Finished surface tests, file system checks and self-tests of drives"),
                new(ActivityCounter.BytesTested, "Surface tested", "\uE9D9", "How much of the disks the surface test has read"),
                new(ActivityCounter.ToolsRun, "Windows tools run", "\uE90F", "Commands of Windows that Purgia ran to the end, for example on the System tools page"),
            ]),
            new("Speed",
            [
                new(ActivityCounter.MemoryReleased, "Memory released", "\uE950", "What programs gave back when Purgia cleaned the memory; Windows loads a part of it again"),
                new(ActivityCounter.MemoryCleanings, "Memory cleanings", "\uE950", "On the Memory page"),
                slept,
                new(ActivityCounter.StartupDisabled, "Startup items turned off", "\uE7E8", "Programs and scheduled tasks turned off on the Startup page"),
            ]),
            new("Programs and drivers",
            [
                programs,
                new(ActivityCounter.LeftoversRemoved, "Leftovers removed", "\uE74D", "Files, folders, registry entries, services and tasks of uninstalled programs"),
                new(ActivityCounter.ProgramsUpdated, "Programs updated", "\uE895", "On the Updates page"),
                new(ActivityCounter.DriversInstalled, "Drivers installed", "\uE964", "From Windows Update; an installer from NVIDIA finishes on its own and is not counted"),
                new(ActivityCounter.DriversRemoved, "Old drivers removed", "\uE964", "From the Driver Store of Windows"),
                new(ActivityCounter.ExtensionsRemoved, "Add-ons removed", "\uE71D", "Firefox add-ons removed on the Applications page"),
            ]),
        ];
        Cards = Areas.SelectMany(a => a.Cards).Distinct().ToList();
        _byKind = Cards.ToDictionary(c => c.Kind);
        _area = Areas[0];
        _selected = Cards[0];
        RefreshCommand = new AsyncCommand(LoadAsync, () => IsIdle);
    }

    public override string Title => "Activity";
    public override string Glyph => "\uE9D2"; // chart

    /// <summary>Every number once</summary>
    public IReadOnlyList<ActivityCardVm> Cards { get; }
    public IReadOnlyList<ActivityAreaVm> Areas { get; }
    public ActivityAreaVm Area
    {
        get => _area;
        set
        {
            if (value is null || value == _area) return;
            // the shown number stays when the new area has it, otherwise the first one with something to show
            var keep = value.Cards.Contains(_selected) ? _selected : value.Cards.FirstOrDefault(c => c.Total > 0) ?? value.Cards[0];
            SetProperty(ref _area, value);
            Selected = keep;
            OnPropertyChanged(nameof(Selected)); // the cards were exchanged, so the list has to select it again
            ShowDays();
        }
    }
    /// <summary>What was done in the shown area, the newest day first</summary>
    public IReadOnlyList<ActivityDayVm> Days { get => _days; private set { if (SetProperty(ref _days, value)) OnPropertyChanged(nameof(NoDays)); } }
    public bool NoDays => Days.Count == 0;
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
        ShowDays();
    }

    private void ShowDays()
    {
        var span = Spans[PeriodIndex];
        // Overview tells everything, its cards are only the most common numbers
        var kinds = (Area == Areas[0] ? Cards : Area.Cards).Select(c => c.Kind).ToList();
        Days = ActivityChart.ByDay(_data, kinds, DateOnly.FromDateTime(DateTime.Now), span.Days, span.Months)
            .Select(d => new ActivityDayVm(d.When.From.ToString(span.Months > 0 ? "MMMM yyyy" : "ddd d MMM yyyy"),
                string.Join("  ·  ", d.Counts.Select(c => $"{_byKind[c.Kind].Title}: {_byKind[c.Kind].Format(c.Value)}")))).ToList();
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
