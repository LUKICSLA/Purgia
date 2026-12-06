using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Purgia.Wpf.Services;

/// <summary>Colour theme: follow Windows, or always light / dark</summary>
public enum ThemeMode { System, Light, Dark }

/// <summary>Light / dark theme; every themed brush lives here (XAML uses DynamicResource)</summary>
public static class ThemeManager
{
    /// <summary>Key -> (light, dark)</summary>
    private static readonly (string Key, string Light, string Dark)[] Palette =
    [
        // brand
        ("AccentBrush",              "#0B7A75", "#3DD9C5"),
        ("AccentSoftBrush",          "#D3F4EE", "#11302D"),
        ("AccentTextBrush",          "#0A4B47", "#86EBDD"),
        ("AccentButtonBrush",        "#0B7A75", "#2EC4B3"),
        ("AccentButtonHoverBrush",   "#09625E", "#4FD8C7"),
        ("AccentButtonPressedBrush", "#074C49", "#25A597"),
        ("AccentButtonTextBrush",    "#FFFFFF", "#04211F"),
        // surfaces and text
        ("WindowBgBrush",            "#F2F5F7", "#0E1116"),
        ("CardBrush",                "#FFFFFF", "#161B22"),
        ("SubtleBgBrush",            "#F7FAFB", "#1A2029"),
        ("BorderBrush",              "#E1E7EB", "#262D36"),
        ("TextBrush",                "#0F1A1F", "#E6EDF3"),
        ("MutedBrush",               "#5E6B77", "#8D99A6"),
        ("SubtleTextBrush",          "#94A3B0", "#5F6B78"),
        // controls
        ("ControlBgBrush",           "#FFFFFF", "#1B2129"),
        ("ControlBorderBrush",       "#CBD5DD", "#353D48"),
        ("ControlBorderHoverBrush",  "#94A3B0", "#4D5866"),
        ("ControlHoverBrush",        "#EEF3F6", "#232A34"),
        ("ControlPressedBrush",      "#E1E8ED", "#2B333E"),
        ("TabStripBrush",            "#EAF0F3", "#11161C"),
        ("TabSelectedBrush",         "#FFFFFF", "#232B35"),
        ("TrackBrush",               "#E1E7EB", "#29313B"),
        ("RowHoverBrush",            "#EEF9F7", "#1B2A2C"),
        ("RowSelectedBrush",         "#D3F4EE", "#173B38"),
        ("ScrollThumbBrush",         "#C3CDD5", "#3A434F"),
        ("ScrollThumbHoverBrush",    "#9DAAB5", "#525D6B"),
        ("ToolTipBrush",             "#1C2730", "#2A323D"),
        // sidebar (dark in both themes)
        ("SidebarBrush",             "#0F1C24", "#0A0E13"),
        ("SidebarHoverBrush",        "#1B2C37", "#161D25"),
        ("SidebarCardBrush",         "#162630", "#121820"),
        ("SidebarTextBrush",         "#C9D4DE", "#B4BFCA"),
        ("SidebarMutedBrush",        "#6E808F", "#5D6B78"),
        ("SidebarAccentBrush",       "#2DD4BF", "#2DD4BF"),
        ("SidebarWarnBrush",         "#F59E0B", "#F5A524"),
        // states
        ("DangerBrush",              "#C62828", "#FF7B7B"),
        ("DangerButtonBrush",        "#D92D2D", "#D92D2D"),
        ("DangerHoverBrush",         "#B91C1C", "#EF4444"),
        ("DangerSoftBrush",          "#FEE2E2", "#3A1B1D"),
        ("WarningBrush",             "#B45309", "#F2B252"),
        ("WarningSoftBrush",         "#FEF3C7", "#33280F"),
        ("SuccessBrush",             "#047857", "#4ADE9A"),
        ("SuccessSoftBrush",         "#D1FAE5", "#0F2E22"),
        ("DotOkBrush",               "#10B981", "#34D399"),
        ("DotWarnBrush",             "#F59E0B", "#F5A524"),
        ("DotBadBrush",              "#DC2626", "#F87171"),
        ("DotIdleBrush",             "#94A3B0", "#5F6B78"),
        // drive map
        ("MapFreeBrush",             "#E1E7EB", "#2A313B"),
        ("MapUsedBrush",             "#0B7A75", "#2EC4B3"),
        ("MapFragmentedBrush",       "#DC2626", "#F05252"),
    ];

    public static ThemeMode Mode { get; private set; } = ThemeMode.System;

    /// <summary>The dark palette is active</summary>
    public static bool IsDark { get; private set; }

    /// <summary>Raised after the palette changed, for colours drawn in code</summary>
    public static event Action? Changed;

    private static bool _hooked;

    /// <summary>Stored setting ("system", "light", "dark")</summary>
    public static ThemeMode Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "light" => ThemeMode.Light,
        "dark" => ThemeMode.Dark,
        _ => ThemeMode.System,
    };

    public static string ToSetting(ThemeMode mode) => mode.ToString().ToLowerInvariant();

    /// <summary>Themed brush by key (light value if the app has no resources yet)</summary>
    public static Brush Brush(string key) =>
        Application.Current?.TryFindResource(key) as Brush ?? Create(Palette.First(p => p.Key == key).Light);

    public static IEnumerable<string> Keys => Palette.Select(p => p.Key);

    /// <summary>Replaces the brushes, switches title bars, notifies listeners</summary>
    public static void Apply(ThemeMode mode)
    {
        Mode = mode;
        bool dark = mode == ThemeMode.Dark || (mode == ThemeMode.System && WindowsUsesDarkApps());
        var resources = Application.Current.Resources;
        foreach (var (key, light, darkColor) in Palette)
            resources[key] = Create(dark ? darkColor : light);
        IsDark = dark;
        MapSystemColors(resources);

        if (!_hooked)
        {
            _hooked = true;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, _) =>
                {
                    var window = (Window)sender;
                    // windows built in code follow the theme too, also after a switch
                    window.SetResourceReference(Window.BackgroundProperty, "WindowBgBrush");
                    window.SetResourceReference(Control.ForegroundProperty, "TextBrush");
                    ApplyTitleBar(window);
                }));
        }
        foreach (Window window in Application.Current.Windows) ApplyTitleBar(window);
        Changed?.Invoke();
    }

    /// <summary>Built-in control styles (TreeView, ListBox, menus, tooltips) read SystemColors, not inherited values</summary>
    private static void MapSystemColors(ResourceDictionary r)
    {
        var text = (Brush)r["TextBrush"];
        var surface = (Brush)r["CardBrush"];
        r[SystemColors.ControlTextBrushKey] = text;
        r[SystemColors.WindowTextBrushKey] = text;
        r[SystemColors.MenuTextBrushKey] = text;
        r[SystemColors.InfoTextBrushKey] = Create("#FFFFFF");
        r[SystemColors.HighlightTextBrushKey] = (Brush)r["AccentTextBrush"];
        r[SystemColors.InactiveSelectionHighlightTextBrushKey] = text;
        r[SystemColors.GrayTextBrushKey] = (Brush)r["SubtleTextBrush"];
        r[SystemColors.HotTrackBrushKey] = (Brush)r["AccentBrush"];
        r[SystemColors.HighlightBrushKey] = (Brush)r["RowSelectedBrush"];
        r[SystemColors.InactiveSelectionHighlightBrushKey] = (Brush)r["RowSelectedBrush"];
        r[SystemColors.WindowBrushKey] = surface;
        r[SystemColors.ControlBrushKey] = surface;
        r[SystemColors.MenuBrushKey] = surface;
        r[SystemColors.InfoBrushKey] = (Brush)r["ToolTipBrush"];
        r[SystemColors.ControlLightBrushKey] = (Brush)r["BorderBrush"];
        r[SystemColors.ControlDarkBrushKey] = (Brush)r["ControlBorderHoverBrush"];
    }

    /// <summary>Windows app mode: AppsUseLightTheme = 0 means dark</summary>
    public static bool WindowsUsesDarkApps()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>In System mode follows a change of the Windows app mode</summary>
    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (Mode != ThemeMode.System || e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color)) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (Mode == ThemeMode.System && WindowsUsesDarkApps() != IsDark) Apply(ThemeMode.System);
        });
    }

    /// <summary>Dark or light title bar (DWMWA_USE_IMMERSIVE_DARK_MODE; 19 on early Windows 10 builds)</summary>
    private static void ApplyTitleBar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        int on = IsDark ? 1 : 0;
        if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0)
            DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));
    }

    private static SolidColorBrush Create(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
