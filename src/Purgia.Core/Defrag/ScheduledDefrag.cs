using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;

namespace Purgia.Core.Defrag;

/// <summary>Weekly quick defragmentation of HDDs via Task Scheduler, only while the PC is idle</summary>
public static class ScheduledDefrag
{
    public const string TaskName = @"Purgia\Scheduled defragmentation";

    /// <summary>Result of the last run by the task, next to the program: SYSTEM has no settings of the user</summary>
    private const string ResultFile = "last-defrag.txt";

    private const string SystemSid = "S-1-5-18";

    /// <summary>This Purgia.exe when only an administrator can change it (installed in Program Files), otherwise null.
    /// Only then may Windows start it with high rights - in the user's folder any program could replace it and get them too</summary>
    private static string? ProtectedExe()
    {
        if (Installation.Kind != InstallKind.AllUsers || Environment.ProcessPath is not { } exe) return null;
        if (ProtectedPath.IsProtectedProgram(exe, out var weak)) return exe;
        Log.Write("DEFRAG Purgia cannot run with high rights, other programs can change " + weak);
        return null;
    }

    /// <summary>Does the weekly task run Purgia itself? Copies outside Program Files schedule the tool of Windows instead</summary>
    public static bool RunsPurgia => Installation.Kind == InstallKind.AllUsers;

    /// <summary>Creates the task (must be called elevated - the task runs with high rights)</summary>
    public static void Schedule()
    {
        if (!OperatingSystem.IsWindows()) return;
        var exe = ProtectedExe();
        var drives = HardDrives(windowsTool: exe is null);
        if (drives.Count == 0) throw new InvalidOperationException("This PC has no hard drive (HDD) to defragment. SSDs don't need it.");
        string user;
        using (var id = WindowsIdentity.GetCurrent()) user = id.Name;
        AutoClean.CreateTask(TaskName, exe is null ? WindowsTaskXml(user, drives) : PurgiaTaskXml(exe));
        Log.Write($"DEFRAG scheduled weekly ({(exe is null ? "Windows" : "Purgia")}): " + string.Join(' ', drives));
    }

    /// <summary>Local hard drives (not SSDs)</summary>
    /// <param name="windowsTool">Only file systems the Windows optimizer supports (no exFAT)</param>
    private static List<string> HardDrives(bool windowsTool)
    {
        var list = new List<string>();
        foreach (var d in DriveInfo.GetDrives())
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                bool supported = windowsTool ? d.DriveFormat is "NTFS" or "FAT32" : Defragmenter.IsSupportedFormat(d.DriveFormat);
                if (supported && Defragmenter.IsSsd(d.Name[..2]) == false) list.Add(d.Name[..2]);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return list;
    }

    /// <summary>Purgia from Program Files. It runs as SYSTEM and not as the user: .NET loads what the variables of an account tell it to,
    /// and any program can change the variables of the user. Everybody may see the task, only administrators may change it</summary>
    public static string PurgiaTaskXml(string exe) => TaskXml("Purgia - weekly defragmentation of hard drives (HDD only, while idle)",
        $"<UserId>{SystemSid}</UserId>", exe, "--defrag",
        "<SecurityDescriptor>D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FR;;;AU)</SecurityDescriptor>");

    /// <summary>The optimizer of Windows. /O = what suits the drive: should a letter belong to an SSD one day, it gets TRIM</summary>
    public static string WindowsTaskXml(string user, IEnumerable<string> drives) => TaskXml("Purgia - weekly defragmentation of hard drives by Windows (HDD only, while idle)",
        $"<UserId>{SecurityElement.Escape(user)}</UserId><LogonType>InteractiveToken</LogonType>",
        Path.Combine(Environment.SystemDirectory, "defrag.exe"), string.Join(' ', drives) + " /O");

    private static string TaskXml(string description, string account, string exe, string arguments, string rights = "") =>
        $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Author>Purgia</Author>
                <Description>{description}</Description>{rights}
              </RegistrationInfo>
              <Triggers>
                <CalendarTrigger>
                  <StartBoundary>2026-01-01T13:00:00</StartBoundary>
                  <Enabled>true</Enabled>
                  <ScheduleByWeek><WeeksInterval>1</WeeksInterval><DaysOfWeek><Wednesday /></DaysOfWeek></ScheduleByWeek>
                </CalendarTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  {account}
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>true</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>true</StopIfGoingOnBatteries>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfIdle>true</RunOnlyIfIdle>
                <IdleSettings>
                  <Duration>PT10M</Duration>
                  <WaitTimeout>PT8H</WaitTimeout>
                  <StopOnIdleEnd>true</StopOnIdleEnd>
                  <RestartOnIdle>true</RestartOnIdle>
                </IdleSettings>
                <ExecutionTimeLimit>PT3H</ExecutionTimeLimit>
                <Priority>7</Priority>
                <Enabled>true</Enabled>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{SecurityElement.Escape(exe)}</Command>
                  <Arguments>{SecurityElement.Escape(arguments)}</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;

    /// <summary>Should the task be created again? An older version ran Purgia from the user's folder as administrator,
    /// and a copy that has moved to Program Files no longer needs the tool of Windows</summary>
    public static bool IsOutdated() =>
        OperatingSystem.IsWindows() && AutoClean.Run($"/Query /TN \"{TaskName}\" /XML") is { Code: 0 } task && IsOutdated(task.Output, ProtectedExe());

    /// <param name="protectedExe">Purgia in Program Files, null = this copy must not run with high rights</param>
    public static bool IsOutdated(string taskXml, string? protectedExe)
    {
        bool runsPurgia = taskXml.Contains("--defrag", StringComparison.OrdinalIgnoreCase);
        if (protectedExe is null) return runsPurgia && !RunsProtected(taskXml);
        return !runsPurgia || !taskXml.Contains(SystemSid, StringComparison.Ordinal)
            || AutoClean.ReadTask(taskXml, protectedExe) == AutoCleanTaskState.OtherProgram;
    }

    /// <summary>The task of another copy, installed in Program Files (e.g. next to a portable one)</summary>
    private static bool RunsProtected(string taskXml) =>
        taskXml.Contains(SystemSid, StringComparison.Ordinal) && Installation.AllUsersExe() is { } exe && AutoClean.ReadTask(taskXml, exe) != AutoCleanTaskState.OtherProgram;

    /// <summary>Replaces an outdated task (elevated); without a hard drive it is only removed</summary>
    public static void Renew()
    {
        if (!Admin.IsElevated || !IsOutdated()) return;
        if (HardDrives(windowsTool: ProtectedExe() is null).Count == 0) Remove();
        else Schedule();
    }

    /// <summary>--defrag started by the task as SYSTEM: no window, no settings. False = not started by the task</summary>
    public static bool RunFromTask()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using (var id = WindowsIdentity.GetCurrent()) if (!id.IsSystem) return false;
        if (ProtectedExe() is null || Installation.Root is not { } root)
        {
            Remove(); // somebody opened the folder to other users
            return true;
        }
        string text;
        try { text = RunNow(CancellationToken.None); }
        catch (Exception ex) { Log.Write("ERROR scheduled defrag: " + ex); text = "error: " + ex.Message; }
        try { File.WriteAllText(Path.Combine(root, ResultFile), string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{DateTime.Now:d MMM yyyy HH:mm} - {text}")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("ERROR scheduled defrag result: " + ex.Message); }
        Log.Flush();
        return true;
    }

    /// <summary>What the task did last time, or null</summary>
    public static string? LastResult()
    {
        try
        {
            var file = Installation.Kind == InstallKind.AllUsers ? Path.Combine(Installation.Root!, ResultFile) : null;
            return file is not null && File.Exists(file) ? File.ReadAllText(file).Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void Remove()
    {
        if (!OperatingSystem.IsWindows()) return;
        AutoClean.Run($"/Delete /F /TN \"{TaskName}\"");
        Log.Write("DEFRAG schedule removed");
    }

    /// <summary>The task was created as administrator, so a normal process may not delete it: then Windows asks for permission</summary>
    public static void RemoveOnUninstall()
    {
        if (!Exists()) return;
        Remove();
        if (Admin.IsElevated || !Exists()) return;
        using var p = Process.Start(new ProcessStartInfo(SystemExe.Find("schtasks.exe"), $"/Delete /F /TN \"{TaskName}\"")
        {
            UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
        });
        p?.WaitForExit(20_000);
    }

    /// <summary>Starts Purgia as administrator only to create the weekly task again</summary>
    public const string RestoreArgument = "--restore-defrag";

    /// <summary>Exit code</summary>
    public static int Restore()
    {
        try
        {
            if (!Admin.IsElevated) return 1;
            Schedule();
            return 0;
        }
        catch (Exception ex)
        {
            Log.Write("ERROR weekly defragmentation not restored: " + ex.Message);
            return 1;
        }
        finally { Log.Flush(); }
    }

    public static bool Exists() => OperatingSystem.IsWindows() && AutoClean.Run($"/Query /TN \"{TaskName}\"").Code == 0;

    /// <summary>Quick defragmentation of every local HDD (NTFS, FAT32, exFAT); SSDs and unknown drives are skipped</summary>
    public static string RunNow(CancellationToken ct)
    {
        if (!Admin.IsElevated) return "Skipped - administrator rights are required.";
        var parts = new List<string>();
        foreach (var d in DriveInfo.GetDrives())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady || !Defragmenter.IsSupportedFormat(d.DriveFormat)) continue;
            }
            catch { continue; }
            var drive = d.Name[..2];
            if (Defragmenter.IsSsd(drive) != false) continue;
            try
            {
                var r = Defragmenter.DefragmentDrive(drive, DefragOptions.Quick, null, ct);
                parts.Add($"{drive} {r.Defragmented}/{r.Candidates} files");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Write($"ERROR scheduled defrag {drive}: {ex.Message}");
                parts.Add($"{drive} error: {ex.Message}");
            }
        }
        Log.Flush();
        return parts.Count == 0 ? "No hard drive (HDD) to defragment." : string.Join(", ", parts);
    }
}
