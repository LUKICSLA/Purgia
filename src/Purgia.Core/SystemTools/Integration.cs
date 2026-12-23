using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using Purgia.Core.Cleaning;
using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>Folder context menu item (current user)</summary>
public static class ExplorerIntegration
{
    private static readonly string[] Roots =
    {
        @"Software\Classes\Directory\shell\Purgia",
        @"Software\Classes\Drive\shell\Purgia",
        @"Software\Classes\Directory\Background\shell\Purgia",
    };

    public static bool IsInstalled()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { using var k = Registry.CurrentUser.OpenSubKey(Roots[0]); return k is not null; }
        catch { return false; }
    }

    public static void Install(string exePath)
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var root in Roots)
        {
            using var k = Registry.CurrentUser.CreateSubKey(root);
            k.SetValue("MUIVerb", "Analyze with Purgia");
            k.SetValue("Icon", $"\"{exePath}\",0");
            using var cmd = k.CreateSubKey("command");
            // on a folder background the path is in %V, otherwise in %1
            var arg = root.Contains("Background") ? "%V" : "%1";
            cmd.SetValue("", $"\"{exePath}\" --analyze \"{arg}\"");
        }
        Log.Write("INTEGRATION context menu added");
    }

    public static void Uninstall()
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var root in Roots)
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false); } catch { }
        }
        Log.Write("INTEGRATION context menu removed");
    }
}

/// <summary>"Uninstall with Purgia" on programs and shortcuts (current user)</summary>
public static class UninstallMenu
{
    private static readonly string[] Roots =
    {
        @"Software\Classes\exefile\shell\PurgiaUninstall",
        @"Software\Classes\lnkfile\shell\PurgiaUninstall",
    };

    public static bool IsInstalled()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { using var k = Registry.CurrentUser.OpenSubKey(Roots[0]); return k is not null; }
        catch { return false; }
    }

    public static void Install(string exePath)
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var root in Roots)
        {
            using var k = Registry.CurrentUser.CreateSubKey(root);
            k.SetValue("MUIVerb", "Uninstall with Purgia");
            k.SetValue("Icon", $"\"{exePath}\",0");
            using var cmd = k.CreateSubKey("command");
            cmd.SetValue("", $"\"{exePath}\" --uninstall \"%1\"");
        }
        Log.Write("INTEGRATION uninstall menu added");
    }

    public static void Uninstall()
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var root in Roots)
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false); } catch { }
        }
        Log.Write("INTEGRATION uninstall menu removed");
    }
}

/// <summary>"Erase securely with Purgia" on files, folders and drives (current user)</summary>
public static class EraseMenu
{
    private static readonly string[] Roots =
    {
        @"Software\Classes\*\shell\PurgiaErase",
        @"Software\Classes\Directory\shell\PurgiaErase",
        @"Software\Classes\Drive\shell\PurgiaErase",
    };

    public static void Install(string exePath)
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var root in Roots)
        {
            using var k = Registry.CurrentUser.CreateSubKey(root);
            k.SetValue("MUIVerb", "Erase securely with Purgia");
            k.SetValue("Icon", $"\"{exePath}\",0");
            k.SetValue("MultiSelectModel", "Player");
            using var cmd = k.CreateSubKey("command");
            cmd.SetValue("", $"\"{exePath}\" --erase \"%1\"");
        }
        Log.Write("INTEGRATION erase menu added");
    }

    public static void Uninstall()
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var root in Roots)
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false); } catch { }
        }
        Log.Write("INTEGRATION erase menu removed");
    }
}

/// <summary>Monitor autostart (HKCU Run)</summary>
public static class TrayAutostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Purgia – monitoring";
    /// <summary>Legacy name (<= 1.0.9)</summary>
    private const string LegacyValueName = "Purgia – monitorovanie";

    public static void Set(bool enabled, string exePath)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        k.DeleteValue(LegacyValueName, throwOnMissingValue: false);
        if (enabled) k.SetValue(ValueName, $"\"{exePath}\" --tray");
        else k.DeleteValue(ValueName, throwOnMissingValue: false);
        Log.Write($"MONITOR start at sign-in: {(enabled ? "enabled" : "disabled")}");
    }
}
