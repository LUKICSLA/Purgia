using System.Globalization;
using System.Security;
using System.Security.Principal;
using System.Text;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

public static partial class AutoClean
{
    /// <summary>Renames a legacy task; true if one existed</summary>
    public static bool MigrateLegacy(AutoCleanRules rules, string exePath)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var old = new[] { LegacyTaskName, SharedTaskName }.Where(IsMine).ToList();
        if (old.Count == 0) return false;
        // somebody turned it off in Windows on purpose
        bool disabled = old.All(name => ReadTask(Run($"/Query /TN \"{name}\" /XML").Output, exePath) == AutoCleanTaskState.Disabled);
        foreach (var name in old) Run($"/Delete /F /TN \"{name}\"");
        Log.Write("AUTOCLEAN legacy task removed");
        if (rules.Schedule != AutoCleanSchedule.Off && !disabled)
        {
            try { Schedule(rules, exePath); } catch (Exception ex) { Log.Write("AUTOCLEAN migration failed: " + ex.Message); }
        }
        return true;
    }

    /// <summary>Creates the task again when a reinstall removed it; one that somebody disabled in Windows stays as it is</summary>
    public static void RestoreMissing(AutoCleanRules rules, string exePath)
    {
        if (rules.Schedule == AutoCleanSchedule.Off || TaskState(exePath) != AutoCleanTaskState.Missing) return;
        Schedule(rules, exePath);
        Log.Write("AUTOCLEAN the task was missing after a new installation, created again");
    }

    private static string? UserSid()
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var id = WindowsIdentity.GetCurrent();
        return id.User?.Value;
    }

    /// <summary>A task under a shared name that runs as this user</summary>
    private static bool IsMine(string task)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var (code, xml) = Run($"/Query /TN \"{task}\" /XML");
        if (code != 0) return false;
        using var id = WindowsIdentity.GetCurrent();
        return RunsAs(xml, id.User?.Value ?? "", id.Name);
    }

    /// <summary>Windows writes the SID of the user into the task, older versions the name</summary>
    internal static bool RunsAs(string xml, string sid, string name)
    {
        try
        {
            var root = System.Xml.Linq.XDocument.Parse(xml[xml.IndexOf("<Task", StringComparison.Ordinal)..(xml.LastIndexOf('>') + 1)]).Root!;
            var user = root.Descendants(root.Name.Namespace + "UserId").FirstOrDefault()?.Value.Trim() ?? "";
            return user.Length > 0 && (user.Equals(sid, StringComparison.OrdinalIgnoreCase) || user.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or ArgumentOutOfRangeException) { return false; }
    }

    /// <summary>Do these rules need another task than the old ones?</summary>
    public static bool SameTask(AutoCleanRules a, AutoCleanRules b) =>
        a.Schedule == b.Schedule && (a.Schedule == AutoCleanSchedule.Off ||
            a.Time == b.Time && (a.Day == b.Day || a.Schedule != AutoCleanSchedule.Weekly) && a.OnlyWhenIdle == b.OnlyWhenIdle && a.OnBattery == b.OnBattery);

    public static void Schedule(AutoCleanRules rules, string exePath)
    {
        if (!OperatingSystem.IsWindows()) return;
        if (rules.Schedule == AutoCleanSchedule.Off) { Remove(); return; }

        string user;
        using (var id = WindowsIdentity.GetCurrent()) user = id.Name;
        CreateTask(TaskName, TaskXml(rules, user, exePath));
        Log.Write($"AUTOCLEAN scheduled: {rules.Schedule} {rules.Time}");
    }

    /// <summary>Creates a task or replaces it. Nobody can exchange the definition between writing it and Windows reading it:
    /// an administrator writes it where other programs cannot change it, and the file stays open for reading only</summary>
    internal static void CreateTask(string name, string xml)
    {
        var folder = Admin.IsElevated ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp") : Path.GetTempPath();
        var file = Path.Combine(folder, $"purgia_task_{Guid.NewGuid():N}.xml");
        try
        {
            using (var fs = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var w = new StreamWriter(fs, Encoding.Unicode)) w.Write(xml);
            using var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            using (var r = new StreamReader(hold, Encoding.Unicode, true, -1, leaveOpen: true))
                if (r.ReadToEnd() != xml) throw new InvalidOperationException("The task definition was changed by another program.");
            var (code, output) = Run($"/Create /F /TN \"{name}\" /XML \"{file}\"");
            if (code != 0) throw new InvalidOperationException($"Task Scheduler returned an error: {output}");
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
    }

    public static string TaskXml(AutoCleanRules rules, string user, string exePath)
    {
        static string Bool(bool b) => b ? "true" : "false";
        var trigger = rules.Schedule switch
        {
            AutoCleanSchedule.Weekly => $"<ScheduleByWeek><WeeksInterval>1</WeeksInterval><DaysOfWeek><{rules.Day} /></DaysOfWeek></ScheduleByWeek>",
            AutoCleanSchedule.Monthly => "<ScheduleByMonth><DaysOfMonth><Day>1</Day></DaysOfMonth><Months>"
                + string.Concat(Enumerable.Range(1, 12).Select(m => $"<{CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(m)} />")) + "</Months></ScheduleByMonth>",
            _ => "<ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>",
        };
        // once the PC is idle for 10 minutes; a cleanup that started is finished even when the user comes back
        var idle = !rules.OnlyWhenIdle ? "" : """
            <RunOnlyIfIdle>true</RunOnlyIfIdle>
                <IdleSettings>
                  <Duration>PT10M</Duration>
                  <WaitTimeout>PT12H</WaitTimeout>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
            """;
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Author>Purgia</Author>
                <Description>Purgia – automatic cleanup of cache and temporary files</Description>
              </RegistrationInfo>
              <Triggers>
                <CalendarTrigger>
                  <StartBoundary>2026-01-01T{NormalizeTime(rules.Time)}:00</StartBoundary>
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
                <DisallowStartIfOnBatteries>{Bool(!rules.OnBattery)}</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>{Bool(!rules.OnBattery)}</StopIfGoingOnBatteries>
                <StartWhenAvailable>true</StartWhenAvailable>
                {idle}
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
    }

    public static void Remove()
    {
        if (!OperatingSystem.IsWindows()) return;
        Run($"/Delete /F /TN \"{TaskName}\"");
        foreach (var name in new[] { LegacyTaskName, SharedTaskName }.Where(IsMine)) Run($"/Delete /F /TN \"{name}\"");
        Log.Write("AUTOCLEAN removed");
    }

    public static bool Exists()
    {
        if (!OperatingSystem.IsWindows()) return false;
        return Run($"/Query /TN \"{TaskName}\"").Code == 0;
    }

    /// <summary>Somebody may delete or disable the task in Windows, or move a portable Purgia</summary>
    public static AutoCleanTaskState TaskState(string exePath)
    {
        if (!OperatingSystem.IsWindows()) return AutoCleanTaskState.Unknown;
        var (code, output) = Run($"/Query /TN \"{TaskName}\" /XML");
        return code < 0 ? AutoCleanTaskState.Unknown : code > 0 ? AutoCleanTaskState.Missing : ReadTask(output, exePath);
    }

    public static AutoCleanTaskState ReadTask(string xml, string exePath)
    {
        try
        {
            // the encoding in the header is not the one schtasks writes with
            var root = System.Xml.Linq.XDocument.Parse(xml[xml.IndexOf("<Task", StringComparison.Ordinal)..(xml.LastIndexOf('>') + 1)]).Root!;
            var ns = root.Name.Namespace;
            if (root.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value.Trim() == "false") return AutoCleanTaskState.Disabled;
            var command = root.Descendants(ns + "Command").FirstOrDefault()?.Value.Trim().Trim('"') ?? "";
            // schtasks garbles accented letters, such paths cannot be compared
            bool comparable = command.All(char.IsAscii) && exePath.All(char.IsAscii);
            return comparable && !command.Equals(exePath, StringComparison.OrdinalIgnoreCase) ? AutoCleanTaskState.OtherProgram : AutoCleanTaskState.Ok;
        }
        catch { return AutoCleanTaskState.Unknown; }
    }

    /// <summary>Next scheduled start (local time), null = off</summary>
    public static DateTime? NextRun(AutoCleanRules rules, DateTime now)
    {
        var at = now.Date + TimeOnly.ParseExact(NormalizeTime(rules.Time), "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan();
        switch (rules.Schedule)
        {
            case AutoCleanSchedule.Daily:
                return at > now ? at : at.AddDays(1);
            case AutoCleanSchedule.Weekly:
                at = at.AddDays(((int)rules.Day - (int)now.DayOfWeek + 7) % 7);
                return at > now ? at : at.AddDays(7);
            case AutoCleanSchedule.Monthly:
                at = at.AddDays(1 - now.Day);
                return at > now ? at : at.AddMonths(1);
            default:
                return null;
        }
    }

    /// <summary>When it last cleaned by itself and when it runs next, in two lines (Overview)</summary>
    /// <param name="history">Newest first</param>
    public static string StatusText(AutoCleanRules rules, IEnumerable<AutoCleanRun> history, DateTime now)
    {
        var last = history.FirstOrDefault(r => r.Trigger != AutoCleanTrigger.Manual && r.NotNeeded.Length == 0);
        return "Last automatic cleanup: " + (last is null ? "none yet" : $"{last.Utc.ToLocalTime():dddd d MMM yyyy HH:mm}")
            + "\nNext automatic cleanup: " + (NextRun(rules, now) is { } next
                ? $"{next:dddd d MMM yyyy HH:mm}" + (rules.OnlyWhenIdle ? ", or later once nobody uses the PC" : "")
                : "not scheduled – turn it on in Settings");
    }
}
