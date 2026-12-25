using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Purgia.Core.Util;
using Purgia.Wpf.Help;
using Purgia.Wpf.Tour;
using Purgia.Wpf.ViewModels;

namespace Purgia.Wpf.Services;

/// <summary>
/// "Purgia.exe --self-test [report.txt]": opens the real window off-screen, walks through every page, the tour, the user guide and Settings,
/// and ends with exit code 0 (fine), 1 (something failed) or 3 (stuck). Runs in CI and before every nightly (tools/self-test.ps1).
/// Changes nothing on the PC: only what a page does by itself when it is opened, and Purgia's own data go to a temporary folder.
/// </summary>
internal static class SelfTest
{
    public const string Argument = "--self-test";
    private const int TimeoutSeconds = 240;

    private static readonly StringBuilder Report = new();
    private static readonly object Gate = new();
    private static string _reportPath = "";
    private static string? _tempData;
    private static string _step = "start";
    private static int _failed, _passed, _warnings;

    public static bool IsRequested(IEnumerable<string> args) => args.Any(a => a.Equals(Argument, StringComparison.OrdinalIgnoreCase));

    /// <summary>Before anything reads the settings: own data folder, no message boxes, a limit on the running time</summary>
    public static void Prepare(string[] args)
    {
        int i = Array.FindIndex(args, a => a.Equals(Argument, StringComparison.OrdinalIgnoreCase));
        _reportPath = Path.GetFullPath(i + 1 < args.Length ? args[i + 1] : Path.Combine(Path.GetTempPath(), "purgia-self-test.txt"));
        _tempData = Path.Combine(Path.GetTempPath(), "purgia-self-test-" + Guid.NewGuid().ToString("N")[..8]);
        Environment.SetEnvironmentVariable(AppFolders.Variable, _tempData);

        // nobody is there to click a message box away; a page may show one on a PC without some hardware or rights
        Dialogs.Intercept = (kind, text) => Warn($"{kind}: {text.ReplaceLineEndings(" ")}");

        new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(TimeoutSeconds));
            Fail($"not finished after {TimeoutSeconds} s");
            WriteReport();
            Environment.Exit(3);
        }) { IsBackground = true, Name = "Purgia.SelfTestLimit" }.Start();
    }

    public static void Unhandled(Exception ex) => Fail("unhandled exception: " + ex);

    public static async void Run(Application app)
    {
        try { await RunAsync(app); }
        catch (Exception ex) { Fail(ex.ToString()); }
        Line($"\n{_passed} OK, {_failed} FAIL, {_warnings} warnings");
        WriteReport();
        ActivityStore.Enabled = false; // its last save would create the folder again
        try { if (_tempData is not null && Directory.Exists(_tempData)) Directory.Delete(_tempData, true); } catch { }
        Environment.Exit(_failed == 0 ? 0 : 1); // operations of the pages may still be running
    }

    private static async Task RunAsync(Application app)
    {
        Log.Enabled = false; // an open log would keep the temporary folder
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        PresentationTraceSources.DataBindingSource.Listeners.Add(new BindingErrors());

        Line($"Purgia {App.Version} self-test, {Environment.OSVersion}, {(Purgia.Core.SystemTools.Admin.IsElevated ? "administrator" : "standard user")}");
        Check(AppFolders.Settings.StartsWith(_tempData!, StringComparison.OrdinalIgnoreCase), "own data folder is used");

        Step("window");
        var window = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = -5000, ShowActivated = false, ShowInTaskbar = false };
        app.MainWindow = window;
        window.Show();
        await Idle();
        Check(window.IsLoaded && window.ActualWidth > 0, "main window opens");
        if (window.DataContext is not MainViewModel vm) { Fail("main window has no view model"); return; }

        Step("recommendations");
        await vm.Dashboard.AdviseOnStartAsync();
        Check(vm.Dashboard.HealthScoreValue is >= 0 and <= 100, $"PC check gives a score ({vm.Dashboard.HealthScoreText})");
        Check(vm.Dashboard.HealthItems.Count > 0 && vm.Dashboard.Advices.Count <= Purgia.Core.Analysis.Advisor.MaxShown, $"{vm.Dashboard.Advices.Count} recommended steps");
        vm.Dashboard.ToggleResultsCommand.Execute(null);

        foreach (var theme in new[] { "light", "dark" })
        {
            ThemeManager.Apply(ThemeManager.Parse(theme));
            foreach (var page in vm.Pages)
            {
                Step($"page {page.Title} ({theme})");
                vm.Navigate(page);
                await Idle();
                Check(FindView(window, page) is { ActualHeight: > 0 }, $"{page.Title} ({theme})");
            }
        }

        Step("activity");
        vm.Navigate(vm.Activity);
        foreach (var a in vm.Activity.Areas)
        {
            vm.Activity.Area = a;
            await Idle();
            Check(a.Cards.Contains(vm.Activity.Selected), $"activity: {a.Name} has a selected number");
            foreach (var c in a.Cards) { vm.Activity.Selected = c; await Idle(); }
        }
        Check(vm.Activity.Cards.Select(c => c.Kind).Order().SequenceEqual(Enum.GetValues<ActivityCounter>()), "activity shows everything that is counted");
        for (int i = 0; i < vm.Activity.Periods.Count; i++) { vm.Activity.PeriodIndex = i; await Idle(); }
        Check(vm.Activity.Chart.Count == 12 && vm.Activity.Cards.All(c => c.Capacity == 12), "activity charts for every period");

        Step("menu");
        var groups = TourContent.Build(vm).Where(s => s.Pages.Length > 0).ToList();
        vm.Navigate(vm.SecureErase);
        await Idle();
        Check(vm.Menu.Items.Contains(vm.SecureErase) && ReferenceEquals(window.PagesList.SelectedItem, vm.SecureErase), "a page in a closed group is visible and selected");
        vm.Menu.OpenAllCommand.Execute(null);
        await Idle();
        Check(vm.Pages.All(p => vm.Menu.Items.Count(i => ReferenceEquals(i, p)) == 1) && vm.Menu.Items.OfType<MenuGroupVm>().Count() == groups.Count, "menu has every page once");
        vm.Menu.TogglePinCommand.Execute(vm.Memory);
        await Idle();
        Check(vm.Menu.Items.IndexOf(vm.Memory) == 2 && vm.Pages.All(p => vm.Menu.Items.Contains(p)), "favorites are at the top");
        vm.Menu.TogglePinCommand.Execute(vm.Memory);
        vm.Menu.Search = "ram";
        await Idle();
        Check(vm.Menu.Items.FirstOrDefault() == vm.Memory, "search finds a page");
        vm.Menu.OpenFirst();
        await Idle();
        Check(vm.CurrentPage == vm.Memory && !vm.Menu.IsSearching && ReferenceEquals(window.PagesList.SelectedItem, vm.Memory), "Enter opens the page found");
        vm.Menu.CloseAllCommand.Execute(null);

        Step("guide");
        Check(vm.Pages.All(p => PageGuide.For(p) is { Intro.Length: > 10, Points.Count: > 0 }), "Purgi knows every page");
        vm.GuideOpen = true;
        await Idle();
        vm.GuideOpen = false;

        Step("tour");
        vm.Navigate(vm.Dashboard);
        window.StartTour();
        await Idle();
        Check(window.Tour is not null, "tour opens");
        while (window.Tour is { } tour)
        {
            Step($"tour step {tour.StepTitle}");
            var missing = tour.MissingTargets().ToList();
            Check(missing.Count == 0, $"tour: {tour.StepTitle}{(missing.Count == 0 ? "" : " – nothing to highlight: " + string.Join(", ", missing))}");
            tour.Next();
            await Idle();
        }
        var explained = TourContent.Build(vm).SelectMany(s => s.Pages).Select(p => p.Page).ToList();
        Check(explained.Distinct().Count() == explained.Count && vm.Pages.Except(explained).SequenceEqual(new[] { (PageViewModel)vm.Dashboard }), "tour explains every page once");

        Step("user guide");
        CheckHelp(vm);
        HelpWindow.Open(window, vm.Dashboard.HelpId);
        await Idle();
        Check(app.Windows.OfType<HelpWindow>().Any(), "user guide opens");
        HelpWindow.CloseIfOpen();

        Step("settings");
        CheckSettingsRoundTrip();
        var settings = new SettingsWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = -5000, ShowActivated = false };
        settings.Show();
        await Idle();
        Check(settings.IsLoaded, "Settings open");
        settings.Close();

        Step("end");
        foreach (var p in vm.Pages.Where(p => p.IsBusy))
            if (p.CancelCommand.CanExecute(null)) p.CancelCommand.Execute(null);
        await Idle();
    }

    /// <summary>Every page has a topic, every link leads somewhere, every topic can be drawn</summary>
    private static void CheckHelp(MainViewModel vm)
    {
        var anchors = new Dictionary<string, HashSet<string>>();
        foreach (var t in HelpContent.Topics)
            anchors[t.Id] = HelpRenderer.Render(t.Markdown, "", _ => { }).Anchors.Keys.ToHashSet();
        Check(anchors.Count == HelpContent.Topics.Count, $"{anchors.Count} help topics drawn");

        var without = vm.Pages.Where(p => !anchors.ContainsKey(p.HelpId)).Select(p => p.Title).ToList();
        Check(without.Count == 0, "every page has a help topic" + (without.Count == 0 ? "" : ", missing: " + string.Join(", ", without)));

        var broken = new List<string>();
        foreach (var t in HelpContent.Topics)
        foreach (Match m in Regex.Matches(t.Markdown, @"\]\(topic:(?<id>[\w-]+)(#(?<a>[^)]+))?\)"))
            if (!anchors.TryGetValue(m.Groups["id"].Value, out var a) || (m.Groups["a"].Success && !a.Contains(m.Groups["a"].Value)))
                broken.Add($"{t.Id} -> {m.Groups["id"].Value}{(m.Groups["a"].Success ? "#" + m.Groups["a"].Value : "")}");
        Check(broken.Count == 0, "links in the user guide" + (broken.Count == 0 ? "" : ", broken: " + string.Join("; ", broken)));
    }

    /// <summary>A switch added to the settings but forgotten in the Settings window would be reset by every Save</summary>
    private static void CheckSettingsRoundTrip()
    {
        var switches = typeof(AppSettings).GetProperties().Where(p => p.PropertyType == typeof(bool)).ToList();
        var changed = new AppSettings();
        foreach (var p in switches) p.SetValue(changed, !(bool)p.GetValue(changed)!);
        var saved = new SettingsViewModel(changed).ToSettings();
        var lost = switches.Where(p => (bool)p.GetValue(saved)! != (bool)p.GetValue(changed)!).Select(p => p.Name).ToList();
        Check(lost.Count == 0, $"Settings keep all {switches.Count} switches" + (lost.Count == 0 ? "" : ", lost: " + string.Join(", ", lost)));
    }

    /// <summary>The view WPF created for a page</summary>
    private static UserControl? FindView(DependencyObject root, PageViewModel page)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is UserControl u && ReferenceEquals(u.DataContext, page)) return u;
            if (FindView(child, page) is { } found) return found;
        }
        return null;
    }

    /// <summary>Layout, bindings and drawing are done</summary>
    private static async Task Idle() => await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);

    private sealed class BindingErrors : TraceListener
    {
        private readonly HashSet<string> _seen = new();
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            if (message is not null && _seen.Add(message)) Warn("binding: " + message);
        }
    }

    private static void Step(string name) => _step = name;

    private static void Check(bool ok, string what)
    {
        if (!ok) { Fail(what); return; }
        Interlocked.Increment(ref _passed);
        Line("  OK   " + what);
    }

    private static void Fail(string what)
    {
        Interlocked.Increment(ref _failed);
        Line($"  FAIL [{_step}] {what}");
    }

    private static void Warn(string what)
    {
        Interlocked.Increment(ref _warnings);
        Line($"  WARN [{_step}] {what}");
    }

    private static void Line(string text) { lock (Gate) Report.AppendLine(text); }

    private static void WriteReport()
    {
        try { lock (Gate) File.WriteAllText(_reportPath, Report.ToString()); } catch { }
    }
}
