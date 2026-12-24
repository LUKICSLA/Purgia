using Purgia.Core.Analysis;
using Purgia.Core.Cleaning;
using Purgia.Core.IO;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using static TestKit;

static class AppTests
{
    public static void Activity()
    {
        Console.WriteLine("Activity:");
        {
            var oldPath = ActivityStore.FilePath;
            var logs = P("actlogs");
            Mk(P("actlogs", "purgia_2026-12-20_225000.log"), 0);
            File.WriteAllLines(P("actlogs", "purgia_2026-12-20_225000.log"), new[]
            {
                @"22:50:00 DEL  C:\\a.tmp", @"22:50:01 DEL  C:\\b.tmp (read-only)", "22:50:02 --- freed 1.50 KB, deleted 2, skipped 0", "22:50:30 --- freed 2,00 MB, deleted 0, skipped 0",
                "22:51:00 ERROR something", "   at Some.Method()", "00:10:00 REG  DeleteKey HKCU\\x", @"00:11:00 BIN  C:\\c.txt", "00:11:01 BIN  Recycle Bin emptied", "00:12:00 SLEEP Chat: 3 items off",
                "00:12:01 SLEEP Idle: 0 items off", @"00:13:00 SHRED C:\\d.txt", @"00:13:01 SHRED folder C:\\d: 4 files", @"00:14:00 RECOVER D:\\e.jpg -> C:\\e.jpg", "00:15:00 === Deleting 3 items (permanently)",
                "00:20:00 --- freed 0 B, deleted 0, skipped 5", @"23:00:00 DEL  C:\\later.tmp",
            });
            Mk(P("actlogs", "purgia_nonsense.log"), 5);
            var d20 = new DateOnly(2026, 12, 20);
            var d21 = new DateOnly(2026, 12, 21);
            var log = ActivityStore.FromLogs(logs, new DateTime(2026, 12, 21, 22, 0, 0));
            Check(log.Get(d20, ActivityCounter.FilesDeleted) == 2 && log.Get(d20, ActivityCounter.BytesFreed) == 1536 + (2 << 20) && log.Get(d20, ActivityCounter.Cleanups) == 1, "activity from the log: files, sizes with a dot or a comma, categories of one cleanup");
            Check(log.Get(d21, ActivityCounter.RegistryFixed) == 1 && log.Get(d21, ActivityCounter.FilesDeleted) == 1 && log.Get(d21, ActivityCounter.AppsSlept) == 1 && log.Get(d21, ActivityCounter.FilesErased) == 1
                  && log.Get(d21, ActivityCounter.FilesRecovered) == 1 && log.Get(d21, ActivityCounter.Cleanups) == 1, "activity from the log: past midnight, and nothing this process counts itself");
            Check(ActivityStore.FromLogs(P("no-such-folder"), DateTime.Now) is { Days.Count: 0 }, "activity: no log");

            ActivityStore.FilePath = P("act", "activity.json");
            ActivityStore.Count(ActivityCounter.FilesDeleted, 5);
            Check(!File.Exists(ActivityStore.FilePath), "activity: nothing is counted until the app turns it on");
            ActivityStore.Enabled = true;
            var todayIs = DateOnly.FromDateTime(DateTime.Now);
            Mk(ActivityStore.FilePath, 0);
            File.WriteAllText(ActivityStore.FilePath, "{}"); // exists, so the real log is not read
            ActivityStore.Count(ActivityCounter.FilesDeleted, 5);
            ActivityStore.Count(ActivityCounter.FilesDeleted);
            ActivityStore.Count(ActivityCounter.BytesFreed, -3);
            for (int n = 0; n < 7; n++) Mk(P("actscan", "sub", n + ".txt"), 1);
            Parallel.For(0, 50, _ => { SafeWalker.ReadDirectory(P("actscan", "sub"), (ref System.IO.Enumeration.FileSystemEntry e) => false); });
            var act = ActivityStore.Load();
            Check(act.Get(todayIs, ActivityCounter.FilesDeleted) == 6 && act.Get(todayIs, ActivityCounter.BytesFreed) == 0 && act.Get(todayIs, ActivityCounter.FilesChecked) == 350, $"activity is counted ({act.Get(todayIs, ActivityCounter.FilesChecked)} files checked)");
            // what another Purgia process adds stays
            File.WriteAllText(ActivityStore.FilePath, "{\"Days\":{\"2001-01-01\":{\"Cleanups\":9},\"" + todayIs.ToString("yyyy-MM-dd") + "\":{\"FilesDeleted\":100}}}");
            ActivityStore.Count(ActivityCounter.FilesDeleted, 1);
            act = ActivityStore.Load();
            Check(act.Get(todayIs, ActivityCounter.FilesDeleted) == 101 && act.Days.Count == 1, "activity: processes add up, old days are forgotten");
            File.WriteAllText(ActivityStore.FilePath, "{ broken");
            Check(ActivityStore.Load().Days.Count == 0, "activity: a damaged file starts again");
            ActivityStore.Enabled = false;
            ActivityStore.FilePath = oldPath;

            var data = new ActivityData { Days = { ["2026-02-28"] = new() { ["Cleanups"] = 1 }, ["2026-03-01"] = new() { ["Cleanups"] = 2 }, ["2026-03-15"] = new() { ["Cleanups"] = 4 }, ["2026-03-16"] = new() { ["Cleanups"] = 8 } } };
            var days = ActivityChart.Columns(data, ActivityCounter.Cleanups, new DateOnly(2026, 3, 15), 30);
            Check(days.Count == 30 && days[^1].Value == 4 && days.Sum(c => c.Value) == 7 && days[0].From == new DateOnly(2026, 2, 14), "chart by days");
            var months = ActivityChart.Columns(data, ActivityCounter.Cleanups, new DateOnly(2026, 3, 15), 0, 12);
            Check(months.Count == 12 && months[^1].Value == 6 && months[^2].Value == 1 && months[0].From == new DateOnly(2025, 4, 1), "chart by months");
            bool grid = true;
            foreach (var bytes in new[] { false, true })
                for (long max = 1; max < long.MaxValue / 8; max = max * 5 / 3 + 1)
                {
                    long step = ActivityChart.Step(max, bytes);
                    if (step < 1 || (max + step - 1) / step is < 1 or > 5) { grid = false; Console.WriteLine($"{max} {bytes} {step}"); }
                }
            Check(grid && ActivityChart.Step(4512, false) == 2000 && ActivityChart.Step(3L << 30, true) == 1L << 30 && ActivityChart.Step(3, false) == 1, "grid lines at round values");
        }
    }

    public static void OlderData()
    {
        Console.WriteLine("This PC and older data:");
        {
            // the real catalog of the PC the tests run on (on Windows: with everything installed there)
            var real = CategoryCatalog.Build();
            Check(real.Select(c => c.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == real.Count, $"category ids are unique ({real.Count} categories)");
            var never = new[]
                {
                    Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Windows, Environment.SpecialFolder.System, Environment.SpecialFolder.ProgramFiles,
                    Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.ApplicationData,
                    Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.DesktopDirectory,
                }.Select(Environment.GetFolderPath).Where(d => d.Length > 0).Select(PathSafety.Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var dangerous = real.SelectMany(c => c.Targets.Where(t => t.Pattern is "*" or "*.*" && t.Recursive
                && (never.Contains(PathSafety.Normalize(t.Directory)) || Path.GetPathRoot(t.Directory) == t.Directory)).Select(t => c.Id + ": " + t)).ToList();
            Check(dangerous.Count == 0, "no category cleans a whole system or personal folder" + string.Concat(dangerous.Select(d => " | " + d)));

            if (OperatingSystem.IsWindows())
            {
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                Check(!PathSafety.CanUserDelete(win, true, out _) && !PathSafety.CanUserDelete(Path.Combine(win, "System32", "a.dll"), false, out _)
                      && !PathSafety.CanUserDelete(Path.Combine(pf, "App", "a.exe"), false, out _) && !PathSafety.CanUserDelete(win.ToUpperInvariant() + @"\Temp\..", true, out _)
                      && !PathSafety.CanUserDelete(@"C:\pagefile.sys", false, out _) && !PathSafety.CanUserDelete(@"D:\$RECYCLE.BIN\x", false, out _),
                      "Windows, Program Files and system files are refused in any spelling");
                Check(!PathSafety.IsSameOrUnder(win + "2", win) && PathSafety.CanUserDelete(@"D:\Windows2\old.iso", false, out _), "a folder with a similar name is not refused");
            }

            // settings.json written by an older version
            var oldSettings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"TempMinAgeHours\":48,\"Theme\":\"dark\",\"SomethingRemoved\":true}")!;
            Check(oldSettings is { TempMinAgeHours: 48, Theme: "dark", ConfirmBeforeDelete: true, AdvisorOnStart: true, AdvisorLearn: true, UseRecycleBinForTools: true, SecureDeleteAll: false },
                "settings of an older version: kept, new switches get their defaults, removed ones are ignored");
            var oldMemory = System.Text.Json.JsonSerializer.Deserialize<AdvisorMemory>("{}")!;
            Check(Advisor.Evaluate(new AdviceInputs { StartupEnabled = 12 }, oldMemory, DateTime.UtcNow).Items.Count == 1, "empty memory of recommendations works");
            Check(AppFolders.Settings != AppFolders.Data && Path.IsPathFullyQualified(AppFolders.Data), "data folders");

            // Setup.exe deletes its folder, so the data of older versions moves out of it
            var oldData = Path.Combine(Path.GetTempPath(), "purgia_data_" + Guid.NewGuid().ToString("N"));
            string OldAt(string p) => Path.Combine(oldData, "Purgia", p.Replace('/', Path.DirectorySeparatorChar));
            string NewAt(string p) => Path.Combine(oldData, "PurgiaData", p.Replace('/', Path.DirectorySeparatorChar));
            void Put(string file, string text) { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, text); }
            foreach (var p in new[] { "registry-backups/a.reg", "logs/1.log", "snapshots/s.json", "activity.json", "current/Purgia.exe", "Update.exe" }) Put(OldAt(p), "old");
            Check(AppFolders.MoveData(OldAt(""), NewAt("")) && new[] { "registry-backups/a.reg", "logs/1.log", "snapshots/s.json", "activity.json" }.All(p => File.Exists(NewAt(p)) && !File.Exists(OldAt(p)))
                  && File.Exists(OldAt("current/Purgia.exe")) && File.Exists(OldAt("Update.exe")) && !Directory.Exists(NewAt("current")), "backups, logs and history move out of the program folder, the program stays");
            Check(!AppFolders.MoveData(OldAt(""), NewAt("")), "the second start has nothing to move");
            Put(OldAt("registry-backups/a.reg"), "newer"); Put(OldAt("registry-backups/sub/b.reg"), "b"); Put(OldAt("activity.json"), "newer");
            AppFolders.MoveData(OldAt(""), NewAt(""));
            Check(File.ReadAllText(NewAt("registry-backups/a.reg")) == "old" && File.ReadAllText(OldAt("registry-backups/a.reg")) == "newer" && File.Exists(NewAt("registry-backups/sub/b.reg"))
                  && File.ReadAllText(NewAt("activity.json")) == "old", "an existing file is never overwritten, the rest is added");
            Directory.Delete(oldData, true);

            // tasks removed by the uninstall of the old version
            var noteFile = RemovedTasks.FilePath;
            RemovedTasks.FilePath = Path.Combine(oldData, "removed-tasks.txt");
            RemovedTasks.Remember(cleanup: false, defrag: false);
            Check(!File.Exists(RemovedTasks.FilePath), "nothing removed, nothing noted");
            RemovedTasks.Remember(cleanup: true, defrag: true);
            RemovedTasks.Remember(cleanup: false, defrag: false); // a second installer finds no tasks any more
            Check(RemovedTasks.HasCleanup && RemovedTasks.HasDefrag, "the note survives a second installer");
            RemovedTasks.ForgetCleanup();
            Check(!RemovedTasks.HasCleanup && RemovedTasks.HasDefrag, "each task is restored on its own");
            RemovedTasks.ForgetDefrag();
            Check(!File.Exists(RemovedTasks.FilePath), "the note is gone when everything is back");
            Directory.Delete(oldData, true);
            RemovedTasks.FilePath = noteFile;
        }
    }

    public static void OtherFixes()
    {
        Console.WriteLine("Other fixes:");
        var older = new[] { ("Python 3.10.4 (64-bit)", "3.10.4150.0") };
        var pyDir = P("pydl");
        Mk(Path.Combine(pyDir, "python-3.14.0-installer.exe"), 3000, old);
        Mk(Path.Combine(pyDir, "python-3.10.4-installer.exe"), 3000, old);
        var pyTidy = Purgia.Core.Analysis.DownloadsTidy.Find(pyDir, older.Select(o => o.Item1), default, versions: older).Select(t => Path.GetFileName(t.Path)).ToList();
        Check(pyTidy.Count == 1 && pyTidy[0].Contains("3.10.4"), $"downloads tidy: an installer newer than the installed program is kept ({string.Join(", ", pyTidy)})");
        Version? V(string s) => Purgia.Core.Analysis.DownloadsTidy.VersionIn(s);
        Check(V("VSCodeUserSetup-x64-1.95.2") == new Version(1, 95, 2) && V("setup") is null && !Purgia.Core.Analysis.DownloadsTidy.IsNewer(V("3.14.0"), [V("3.14")])
              && !Purgia.Core.Analysis.DownloadsTidy.IsNewer(V("3.14"), [V("3.10"), V("3.14.1")]) && !Purgia.Core.Analysis.DownloadsTidy.IsNewer(V("3.14"), [V("3.10"), null]), "versions of installers");
        Check(!Leftovers.OwnsFileType("AudioCD", 1, 1) && !Leftovers.OwnsFileType("SomeType", 1, 2) && Leftovers.OwnsFileType("VLC.mp3", 2, 2), "a file type of Windows is never a leftover as a whole");
        const string taskXml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?><Task xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><Principals><Principal><UserId>S-1-5-21-1</UserId></Principal></Principals></Task>";
        Check(AutoClean.RunsAs(taskXml, "S-1-5-21-1", @"PC\a") && !AutoClean.RunsAs(taskXml, "S-1-5-21-2", @"PC\b") && !AutoClean.RunsAs("", "S-1-5-21-1", ""), "an old shared task belongs only to the user it runs as");
        var blockedSettings = P("settings-blocked");
        Directory.CreateDirectory(Path.Combine(blockedSettings, "settings.json"));
        SettingsStore.SaveChanges(new AppSettings(), new AppSettings(), out bool savedOk, Path.Combine(blockedSettings, "ok.json"));
        SettingsStore.SaveChanges(new AppSettings(), new AppSettings(), out bool savedBad, Path.Combine(blockedSettings, "settings.json"));
        Check(savedOk && !savedBad, "settings that could not be saved are reported");
    }

    public static void TimeLeftText()
    {
        {
            static TimeSpan S(double s) => TimeSpan.FromSeconds(s);
            var even = new TimeLeft();
            TimeSpan? at4 = null, at50 = null;
            for (int i = 0; i <= 500; i++)
            {
                var e = even.Update(i / 10.0 / 100, S(i / 10.0));
                if (i == 40) at4 = e;
                at50 = e;
            }
            Check(at4 is null && at50 is { TotalSeconds: > 49 and < 51 }, "time left: nothing in the first seconds, then exact at a steady speed");
            Check(even.Update(0.01, S(51)) is null && even.Update(1, S(60)) is null, "time left: starts again with the next phase, nothing at the end");

            // 600 s at 0.08 %/s, then 0.03 %/s: the last 40 % take 1333 s
            var slower = new TimeLeft();
            TimeSpan? after = null;
            for (int t = 0; t <= 1000; t++) after = slower.Update(t <= 600 ? t / 1000.0 * 0.8 : 0.48 + (t - 600) * 0.0003, S(t));
            Check(after is { TotalSeconds: > 1330 and < 1340 }, "time left: follows a drive that slowed down");

            // ten large files, 30 s each
            var steps = new TimeLeft();
            TimeSpan? early = null, middle = null;
            for (int t = 0; t <= 135; t++)
            {
                middle = steps.Update(t / 30 / 10.0, S(t));
                if (t == 29) early = middle;
            }
            Check(early is null && middle is { TotalSeconds: > 164 and < 166 }, "time left: counts down also while one large file is copied");
            for (int t = 136; t < 400; t++) middle = steps.Update(0.4, S(t));
            Check(middle is null, "time left: disappears when the operation hangs");

            Check(TimeLeft.Format(S(-3)) == "about 5 s left" && TimeLeft.Format(S(42)) == "about 45 s left" && TimeLeft.Format(S(58)) == "about 1 min left"
                  && TimeLeft.Format(S(61)) == "about 2 min left" && TimeLeft.Format(S(3600)) == "about 1 h left" && TimeLeft.Format(S(5100)) == "about 1 h 25 min left"
                  && TimeLeft.Format(S(93600)) == "about 1 d 2 h left", "time left: rounded text");
        }
    }
}
