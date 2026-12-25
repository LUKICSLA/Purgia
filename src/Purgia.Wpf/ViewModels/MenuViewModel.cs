using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using Purgia.Wpf.Mvvm;

namespace Purgia.Wpf.ViewModels;

/// <summary>Group title in the menu; a click opens or closes the group</summary>
public sealed class MenuGroupVm : ObservableObject
{
    private bool _isOpen;
    private bool _isBusy;

    public MenuGroupVm(string title, IReadOnlyList<PageViewModel> pages, Action<MenuGroupVm> toggle)
    {
        Title = title;
        Pages = pages;
        ToggleCommand = new RelayCommand(() => toggle(this));
    }

    public string Title { get; }
    public IReadOnlyList<PageViewModel> Pages { get; internal set; }
    public bool IsOpen { get => _isOpen; internal set { if (SetProperty(ref _isOpen, value)) OnPropertyChanged(nameof(ActionText)); } }
    /// <summary>An operation runs on a page that is not visible now</summary>
    public bool IsBusy { get => _isBusy; internal set => SetProperty(ref _isBusy, value); }
    public string ActionText => (IsOpen ? "Close " : "Open ") + Title;
    public ICommand ToggleCommand { get; }
}

/// <summary>
/// The sidebar: Overview, favorites and groups that open and close, or the results of a search.
/// Every page is there at most once – a favorite moves from its group to the top. The open page is always visible, also in a closed group
/// </summary>
public sealed class MenuViewModel : ObservableObject
{
    /// <summary>Open on the first start; everything open would need scrolling again</summary>
    private static readonly string[] OpenAtFirst = ["Clean up"];
    public const string Favorites = "Favorites";

    /// <summary>Words people look for that are in neither the title nor the description (by <see cref="PageViewModel.HelpId"/>)</summary>
    private static readonly Dictionary<string, string> Keywords = new()
    {
        ["dashboard"] = "home start health score recommended drives",
        ["cleaner"] = "junk temp browser cookies history deep scan clean trash",
        ["freespace"] = "plan goal gb full disk",
        ["registry"] = "regedit reg backup keys",
        ["analyzer"] = "treemap size folder tree map",
        ["largefiles"] = "big old videos iso",
        ["duplicates"] = "copies identical images hard links",
        ["downloadstidy"] = "installers archives",
        ["compression"] = "compress compact os ntfs shrink",
        ["installercache"] = "msi msp orphaned",
        ["cloudfiles"] = "onedrive dropbox icloud online",
        ["foldermover"] = "junction games steam move",
        ["emptyfolders"] = "directories",
        ["projects"] = "node_modules bin obj developer build unity",
        ["startup"] = "autostart boot tasks slow sign-in",
        ["performance"] = "optimize background services sleep",
        ["memory"] = "ram vram page file leak processes",
        ["apps"] = "uninstall remove programs leftovers extensions browser force",
        ["updates"] = "winget upgrade outdated",
        ["drivers"] = "nvidia amd intel graphics driver store",
        ["recovery"] = "undelete restore deleted files photos partition carving image",
        ["previousversions"] = "shadow copies restore points vss",
        ["deletionhistory"] = "usn journal deleted log",
        ["unsavedwork"] = "autosave word excel notepad crash autorecover",
        ["health"] = "smart ssd hdd nvme temperature wear speed test benchmark",
        ["surfacescan"] = "bad sectors chkdsk repair surface",
        ["mbrrescue"] = "master boot record partition table lost gpt boot sector backup beta",
        ["defrag"] = "fragments optimize trim fragmentation",
        ["tools"] = "dism winsxs hibernation windows.old dns restore point locked file repair",
        ["photoprivacy"] = "exif gps location author metadata",
        ["secureerase"] = "shred wipe overwrite destroy sell disk",
    };

    private readonly PageViewModel _home;
    private readonly List<MenuGroupVm> _groups;
    private readonly MenuGroupVm _favorites;
    private readonly Action<Action> _later;
    private readonly Action<IReadOnlyList<string>, IReadOnlyList<string>> _save;
    private readonly Action<PageViewModel> _open;
    private readonly HashSet<string> _pinned;
    private readonly List<string> _openGroups;
    private PageViewModel _current;
    private string _search = "";
    private bool _showAll;
    private bool _updateWaits;

    /// <param name="groups">Title and pages; pages in no group are left out except <paramref name="home"/></param>
    /// <param name="pinned">Help ids of favorites</param>
    /// <param name="openGroups">Titles of open groups, null = first start</param>
    /// <param name="open">Shows a page</param>
    /// <param name="save">Remembers favorites and open groups</param>
    /// <param name="later">Runs after the current event – the list must not change while it reports a click</param>
    public MenuViewModel(PageViewModel home, IEnumerable<(string Title, IReadOnlyList<PageViewModel> Pages)> groups, IEnumerable<string> pinned,
        IEnumerable<string>? openGroups, Action<PageViewModel> open, Action<IReadOnlyList<string>, IReadOnlyList<string>> save, Action<Action> later)
    {
        _home = _current = home;
        _open = open;
        _save = save;
        _later = later;
        _pinned = pinned.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _openGroups = (openGroups ?? OpenAtFirst.Append(Favorites)).ToList();
        _groups = groups.Select(g => new MenuGroupVm(g.Title, g.Pages, Toggle)).ToList();
        _favorites = new MenuGroupVm(Favorites, [], Toggle);
        foreach (var g in AllGroups) g.IsOpen = _openGroups.Contains(g.Title);
        foreach (var p in _groups.SelectMany(g => g.Pages))
        {
            p.IsPinned = _pinned.Contains(p.HelpId);
            p.PropertyChanged += OnPageChanged;
        }
        TogglePinCommand = new RelayCommand(p => { if (p is PageViewModel page) TogglePin(page); }, p => p is PageViewModel page && page != _home);
        OpenAllCommand = new RelayCommand(() => SetAll(true));
        CloseAllCommand = new RelayCommand(() => SetAll(false));
        ClearSearchCommand = new RelayCommand(() => Search = "");
        Update();
    }

    private IEnumerable<MenuGroupVm> AllGroups => _groups.Prepend(_favorites);

    /// <summary>What the list shows: <see cref="MenuGroupVm"/> and <see cref="PageViewModel"/></summary>
    public ObservableCollection<object> Items { get; } = new();

    public ICommand TogglePinCommand { get; }
    public ICommand OpenAllCommand { get; }
    public ICommand CloseAllCommand { get; }
    public ICommand ClearSearchCommand { get; }

    /// <summary>Selected row; null when the open page is not among the results of a search</summary>
    public object? Selected
    {
        get => Items.Contains(_current) ? _current : null;
        set
        {
            if (value is not PageViewModel page || page == _current) return; // null comes when the list changes
            _open(page);
        }
    }

    public string Search
    {
        get => _search;
        set
        {
            if (!SetProperty(ref _search, value ?? "")) return;
            OnPropertyChanged(nameof(IsSearching));
            Update();
        }
    }
    public bool IsSearching => _search.Trim().Length > 0;
    public bool NothingFound => IsSearching && Items.Count == 0;

    /// <summary>Everything in its own group and open (guided tour); not remembered</summary>
    public bool ShowAll
    {
        get => _showAll;
        set
        {
            if (_showAll == value) return;
            _showAll = value;
            Search = "";
            Update();
        }
    }

    /// <summary>A page was opened, here or by a button somewhere else</summary>
    public void SetCurrent(PageViewModel page)
    {
        _current = page;
        if (_updateWaits) return;
        _updateWaits = true;
        _later(() =>
        {
            _updateWaits = false;
            if (IsSearching) Search = ""; // found - back to the whole menu
            else Update();
        });
    }

    /// <summary>Enter in the search box</summary>
    public void OpenFirst()
    {
        if (!IsSearching || Items.OfType<PageViewModel>().FirstOrDefault() is not { } first) return;
        if (first == _current) Search = "";
        else _open(first);
    }

    private void Toggle(MenuGroupVm group)
    {
        if (_showAll) return;
        group.IsOpen = !group.IsOpen;
        Remember();
        Update();
    }

    private void SetAll(bool open)
    {
        foreach (var g in AllGroups) g.IsOpen = open;
        Remember();
        Update();
    }

    private void TogglePin(PageViewModel page)
    {
        page.IsPinned = !page.IsPinned;
        if (page.IsPinned)
        {
            _pinned.Add(page.HelpId);
            _favorites.IsOpen = true; // otherwise the page would seem to disappear
        }
        else _pinned.Remove(page.HelpId);
        Remember();
        Update();
    }

    private void Remember()
    {
        _openGroups.Clear();
        _openGroups.AddRange(AllGroups.Where(g => g.IsOpen).Select(g => g.Title));
        _save(_pinned.Order(StringComparer.Ordinal).ToList(), _openGroups.ToList());
    }

    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PageViewModel.IsBusy)) UpdateBusy();
    }

    private void UpdateBusy()
    {
        foreach (var g in AllGroups) g.IsBusy = g.Pages.Any(p => p.IsBusy && !Items.Contains(p));
    }

    private List<object> Wanted()
    {
        if (IsSearching) return Find(_search).ToList<object>();
        var list = new List<object> { _home };
        void Add(MenuGroupVm g, bool open)
        {
            if (g.Pages.Count == 0) return;
            list.Add(g);
            list.AddRange(g.Pages.Where(p => open || p == _current));
        }
        if (_showAll)
        {
            foreach (var g in _groups) Add(g, true);
            return list;
        }
        _favorites.Pages = _groups.SelectMany(g => g.Pages).Where(p => p.IsPinned).ToList();
        Add(_favorites, _favorites.IsOpen);
        foreach (var g in _groups)
        {
            var rest = g.Pages.Where(p => !p.IsPinned).ToList();
            if (rest.Count == 0) continue;
            list.Add(g);
            list.AddRange(rest.Where(p => g.IsOpen || p == _current));
        }
        return list;
    }

    /// <summary>Pages with all the words: in the title first, then in the description, group and keywords</summary>
    public IEnumerable<PageViewModel> Find(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var all = _groups.SelectMany(g => g.Pages.Select(p => (Page: p, Group: g.Title))).Prepend((Page: _home, Group: ""));
        return all.Select(x =>
            {
                var hidden = $"{x.Page.Purpose} {x.Group} {Keywords.GetValueOrDefault(x.Page.HelpId)}";
                int rank = 0;
                foreach (var w in words)
                {
                    int r = x.Page.Title.StartsWith(w, StringComparison.OrdinalIgnoreCase) ? 0
                        : StartsWord(x.Page.Title, w) ? 1
                        : StartsWord(hidden, w) ? 2 : -1;
                    if (r < 0) return (x.Page, Rank: -1);
                    rank = Math.Max(rank, r);
                }
                return (x.Page, Rank: rank);
            })
            .Where(x => x.Rank >= 0).OrderBy(x => x.Rank).Select(x => x.Page);
    }

    /// <summary>"ram" finds "RAM" but not "programs"</summary>
    private static bool StartsWord(string text, string word)
    {
        for (int i = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(word, i + 1, StringComparison.OrdinalIgnoreCase))
            if (i == 0 || !char.IsLetterOrDigit(text[i - 1])) return true;
        return false;
    }

    /// <summary>Changes only the rows that differ, so the list keeps its scroll position</summary>
    private void Update()
    {
        var wanted = Wanted();
        var set = wanted.ToHashSet();
        for (int i = Items.Count - 1; i >= 0; i--)
            if (!set.Contains(Items[i])) Items.RemoveAt(i);
        for (int i = 0; i < wanted.Count; i++)
        {
            if (i < Items.Count && ReferenceEquals(Items[i], wanted[i])) continue;
            int at = Items.IndexOf(wanted[i]);
            if (at >= 0) Items.RemoveAt(at);
            Items.Insert(i, wanted[i]);
        }
        UpdateBusy();
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(NothingFound));
    }
}
