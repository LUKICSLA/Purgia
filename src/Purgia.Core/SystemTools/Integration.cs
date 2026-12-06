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

public enum AutoCleanSchedule { Off, Daily, Weekly }

/// <summary>Automatic cleanup via Task Scheduler (no window, no Recycle Bin, no risky categories)</summary>
public static class AutoClean
{
    public const string TaskName = @"Purgia\Automatic cleanup";
    /// <summary>Task name used by versions up to 1.0.9 (Slovak UI)</summary>
    private const string LegacyTaskName = @"Purgia\Automaticke cistenie";

    /// <summary>Renames a legacy task; true if one existed</summary>
    public static bool MigrateLegacy(AutoCleanSchedule schedule, string exePath)
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (Run($"/Query /TN \"{LegacyTaskName}\"").Code != 0) return false;
        Run($"/Delete /F /TN \"{LegacyTaskName}\"");
        Log.Write("AUTOCLEAN legacy task removed");
        if (schedule != AutoCleanSchedule.Off)
        {
            try { Schedule(schedule, exePath); } catch (Exception ex) { Log.Write("AUTOCLEAN migration failed: " + ex.Message); }
        }
        return true;
    }

    public static void Schedule(AutoCleanSchedule schedule, string exePath)
    {
        if (!OperatingSystem.IsWindows()) return;
        if (schedule == AutoCleanSchedule.Off) { Remove(); return; }

        var trigger = schedule == AutoCleanSchedule.Daily
            ? "<ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>"
            : "<ScheduleByWeek><WeeksInterval>1</WeeksInterval><DaysOfWeek><Sunday /></DaysOfWeek></ScheduleByWeek>";
        string user;
        using (var id = WindowsIdentity.GetCurrent()) user = id.Name;

        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Author>Purgia</Author>
                <Description>Purgia – automatic cleanup of cache and temporary files</Description>
              </RegistrationInfo>
              <Triggers>
                <CalendarTrigger>
                  <StartBoundary>2026-01-01T12:00:00</StartBoundary>
                  <Enabled>true</Enabled>
                  {trigger}
                </CalendarTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{SecurityElement.Escape(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>LeastPrivilege</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>true</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>true</StopIfGoingOnBatteries>
                <StartWhenAvailable>true</StartWhenAvailable>
                <ExecutionTimeLimit>PT1H</ExecutionTimeLimit>
                <Priority>7</Priority>
                <Enabled>true</Enabled>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{SecurityElement.Escape(exePath)}</Command>
                  <Arguments>--auto-clean</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;

        var file = Path.Combine(Path.GetTempPath(), $"purgia_task_{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(file, xml, Encoding.Unicode);
            var (code, output) = Run($"/Create /F /TN \"{TaskName}\" /XML \"{file}\"");
            if (code != 0) throw new InvalidOperationException($"Task Scheduler returned an error: {output}");
            Log.Write($"AUTOCLEAN scheduled: {schedule}");
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
    }

    public static void Remove()
    {
        if (!OperatingSystem.IsWindows()) return;
        Run($"/Delete /F /TN \"{TaskName}\"");
        Run($"/Delete /F /TN \"{LegacyTaskName}\"");
        Log.Write("AUTOCLEAN removed");
    }

    public static bool Exists()
    {
        if (!OperatingSystem.IsWindows()) return false;
        return Run($"/Query /TN \"{TaskName}\"").Code == 0;
    }

    /// <summary>Selected safe categories for auto-clean</summary>
    public static List<CleanCategory> SelectCategories(IReadOnlyDictionary<string, bool> selection,
        IEnumerable<CustomCleanRule>? custom = null) =>
        CategoryCatalog.Build(custom)
            .Where(c => c.Kind == CategoryKind.Files && c.Warning is null)
            .Where(c => selection.TryGetValue(c.Id, out var s) ? s : c.DefaultEnabled)
            .ToList();

    /// <summary>Runs auto-clean without UI</summary>
    public static DeleteResult RunNow(IReadOnlyDictionary<string, bool> selection, CleanOptions options, CancellationToken ct,
        IEnumerable<CustomCleanRule>? custom = null)
    {
        var total = new DeleteResult();
        Log.Write("=== Automatic cleanup");
        foreach (var cat in SelectCategories(selection, custom))
        {
            ct.ThrowIfCancellationRequested();
            var scan = CleanEngine.Scan(cat, options, ct);
            if (scan.FileCount == 0) continue;
            total.Merge(CleanEngine.Clean(scan, options, ct));
        }
        Log.Write($"--- Automatic cleanup: freed {ByteSize.Format(total.BytesFreed)}, {total.FilesDeleted} files");
        Log.Flush();
        return total;
    }

    internal static (int Code, string Output) Run(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            p.WaitForExit(30_000);
            return (p.ExitCode, (o.Result + " " + e.Result).Trim());
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }
}
