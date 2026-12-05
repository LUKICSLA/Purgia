using System.Security;
using System.Security.Principal;
using System.Text;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;

namespace Purgia.Core.Defrag;

/// <summary>Weekly quick defragmentation of HDDs via Task Scheduler, only while the PC is idle</summary>
public static class ScheduledDefrag
{
    public const string TaskName = @"Purgia\Scheduled defragmentation";

    /// <summary>Creates the task (must be called elevated - the task runs with highest privileges)</summary>
    public static void Schedule(string exePath)
    {
        if (!OperatingSystem.IsWindows()) return;
        string user;
        using (var id = WindowsIdentity.GetCurrent()) user = id.Name;

        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Author>Purgia</Author>
                <Description>Purgia - weekly quick defragmentation of hard drives (HDD only, while idle)</Description>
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
                  <UserId>{SecurityElement.Escape(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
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
                  <Command>{SecurityElement.Escape(exePath)}</Command>
                  <Arguments>--defrag</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;

        var file = Path.Combine(Path.GetTempPath(), $"purgia_defrag_{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(file, xml, Encoding.Unicode);
            var (code, output) = AutoClean.Run($"/Create /F /TN \"{TaskName}\" /XML \"{file}\"");
            if (code != 0) throw new InvalidOperationException($"Task Scheduler returned an error: {output}");
            Log.Write("DEFRAG scheduled weekly");
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
    }

    public static void Remove()
    {
        if (!OperatingSystem.IsWindows()) return;
        AutoClean.Run($"/Delete /F /TN \"{TaskName}\"");
        Log.Write("DEFRAG schedule removed");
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
                if (!d.IsReady || d.DriveType != DriveType.Fixed || !Defragmenter.IsSupportedFormat(d.DriveFormat)) continue;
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
