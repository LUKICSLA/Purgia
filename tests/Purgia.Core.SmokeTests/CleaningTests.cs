using Purgia.Core.Analysis;
using Purgia.Core.Cleaning;
using Purgia.Core.IO;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using static TestKit;

static class CleaningTests
{
    public static void Cleanup()
    {
        Console.WriteLine("Cleanup:");
        var local = P("prof", "Local"); var roaming = P("prof", "Roaming");
        var temp = P("prof", "Temp");
        var chromeUd = Path.Combine(local, "Google", "Chrome", "User Data");
        Mk(Path.Combine(chromeUd, "Default", "Cache", "Cache_Data", "f_000001"), 1000);
        Mk(Path.Combine(chromeUd, "Profile 2", "Code Cache", "js", "x"), 500);
        Mk(Path.Combine(chromeUd, "Default", "Login Data"), 50);   // must not be deleted
        Mk(Path.Combine(chromeUd, "Default", "History"), 50);      // must not be deleted
        Mk(Path.Combine(chromeUd, "ShaderCache", "data_0"), 200);
        Mk(Path.Combine(temp, "old.tmp"), 300, old);
        Mk(Path.Combine(temp, "sub", "old2.tmp"), 300, old);
        Mk(Path.Combine(temp, "new.tmp"), 300);                    // too new
        Mk(Path.Combine(local, "npm-cache", "_cacache", "content", "a"), 400);

        var k = new KnownPaths(local, roaming, P("prof", "LocalLow"), P("prof"), P("prof", "Windows"),
            P("prof", "ProgramData"), temp, Path.GetPathRoot(Root)!, null);
        var cats = CategoryCatalog.Build(k);
        Check(cats.Any(c => c.Id == "br.chrome"), "Chrome found");
        Check(!cats.Any(c => c.Id == "br.edge"), "Edge (missing) hidden");
        Check(cats.Any(c => c.Id == "dev.npm"), "npm found");

        var opt = new CleanOptions { TempMinAgeHours = 24 };
        var chrome = CleanEngine.Scan(cats.First(c => c.Id == "br.chrome"), opt);
        Check(chrome.FileCount == 3 && chrome.TotalBytes == 1700, $"Chrome scan: {chrome.FileCount} files / {chrome.TotalBytes} B");
        var r1 = CleanEngine.Clean(chrome, opt);
        Check(r1.BytesFreed == 1700, "Chrome cleaned");
        Check(File.Exists(Path.Combine(chromeUd, "Default", "Login Data")) && File.Exists(Path.Combine(chromeUd, "Default", "History")), "passwords and history kept");
        Check(Directory.Exists(Path.Combine(chromeUd, "Default", "Cache")) && !Directory.Exists(Path.Combine(chromeUd, "Default", "Cache", "Cache_Data")),
            "target folder kept, empty subfolders deleted");

        var tmpScan = CleanEngine.Scan(cats.First(c => c.Id == "win.usertemp"), opt);
        Check(tmpScan.FileCount == 2, $"TEMP: age filter ({tmpScan.FileCount} old files)");
        var excl = new CleanOptions { TempMinAgeHours = 24, Exclusions = new[] { Path.Combine(temp, "sub") } };
        Check(CleanEngine.Scan(cats.First(c => c.Id == "win.usertemp"), excl).FileCount == 1, "exclusion excluded the subfolder");
        CleanEngine.Clean(tmpScan, opt);
        Check(File.Exists(Path.Combine(temp, "new.tmp")) && !File.Exists(Path.Combine(temp, "old.tmp")), "TEMP: new kept, old deleted");
        Check(Directory.Exists(temp), "TEMP folder itself kept");
    }

    public static void LiveLogAndQuickCheck()
    {
        Console.WriteLine("Live log and quick check:");
        long seq = 0;
        LiveLog.TakeNew(ref seq, 15);
        for (int i = 0; i < 40; i++) LiveLog.Info("line " + i);
        var (liveEntries, liveSkipped) = LiveLog.TakeNew(ref seq, 15);
        Check(liveEntries.Count == 15 && liveSkipped == 25 && liveEntries[^1].Text == "line 39", "log returns the last 15 and the skipped count");
        Check(LiveLog.TakeNew(ref seq, 15).Entries.Count == 0, "nothing returned without new events");
        for (int i = 0; i < 2000; i++) LiveLog.Scan("x" + i);
        var (bigEntries, bigSkipped) = LiveLog.TakeNew(ref seq, 15);
        Check(bigEntries.Count == 15 && bigSkipped == 1985 && bigEntries[^1].Text == "x1999", "ring buffer overflow");
        var qc = QuickCheck.Run(new CleanOptions(), new FinderProgress(), default);
        Check(qc is not null, $"quick check ran ({qc!.Count} findings)");
    }

    public static void CustomRules()
    {
        Console.WriteLine("Custom cleanup rules:");
        var ruleDir = Path.Combine(Root, "renders");
        Directory.CreateDirectory(Path.Combine(ruleDir, "sub"));
        File.WriteAllText(Path.Combine(ruleDir, "a.log"), "12345");
        File.WriteAllText(Path.Combine(ruleDir, "sub", "b.log"), "123");
        File.WriteAllText(Path.Combine(ruleDir, "keep.txt"), "x");
        var oldLog = Path.Combine(ruleDir, "old.tmp");
        File.WriteAllText(oldLog, "1234567");
        File.SetLastWriteTimeUtc(oldLog, DateTime.UtcNow.AddDays(-40));
        File.SetCreationTimeUtc(oldLog, DateTime.UtcNow.AddDays(-40));
        var rule = new Purgia.Core.Cleaning.CustomCleanRule { Folder = ruleDir, Masks = "*.log; *.tmp" };
        Check(Purgia.Core.Cleaning.CustomRules.Validate(rule) is null, "a valid rule is accepted");
        var ruleScan = CleanEngine.Scan(Purgia.Core.Cleaning.CustomRules.ToCategory(rule), new CleanOptions());
        Check(ruleScan.FileCount == 3 && ruleScan.TotalBytes == 15, $"rule finds *.log + *.tmp incl. subfolders ({ruleScan.FileCount} files)");
        rule.IncludeSubfolders = false;
        Check(CleanEngine.Scan(Purgia.Core.Cleaning.CustomRules.ToCategory(rule), new CleanOptions()).FileCount == 2, "without subfolders");
        rule.MinAgeDays = 30;
        Check(CleanEngine.Scan(Purgia.Core.Cleaning.CustomRules.ToCategory(rule), new CleanOptions()).FileCount == 1, "minimum age 30 days");
        Check(Purgia.Core.Cleaning.CustomRules.Validate(new() { Folder = Path.GetPathRoot(Root)!, Masks = "*" }) is not null, "drive root is rejected");
        Check(Purgia.Core.Cleaning.CustomRules.Validate(new() { Folder = ruleDir, Masks = "../*" }) is not null, "mask with a path is rejected");
        Check(Purgia.Core.Cleaning.CustomRules.Validate(new() { Folder = "relative", Masks = "*" }) is not null, "relative folder is rejected");
        Check(CategoryCatalog.Build(new[] { rule, new Purgia.Core.Cleaning.CustomCleanRule { Folder = "/", Masks = "*" } }).Count(c => c.Group == Purgia.Core.Cleaning.CleanGroup.Custom) == 1,
            "catalog adds only valid rules");
    }

    public static void CountingAndSettings()
    {
        Console.WriteLine("Counting, exclusions, settings:");
        {
            Mk(P("ct", "a.txt"), 100, old); Mk(P("ct", "sub", "b.log"), 200, old); Mk(P("ct", "sub", "new.log"), 400);
            Mk(P("ct", "keep", "c.txt"), 800, old);
            Directory.CreateDirectory(P("ct", "keep", "empty")); Directory.CreateDirectory(P("ct", "gone"));
            CleanCategory CtCat(params CleanTarget[] t) => new() { Id = "ct", Group = CleanGroup.Custom, Name = "ct", Targets = t.ToList(), UseAgeFilter = true };
            CategoryScanResult Totals(CleanCategory c, params string[] excl) => CleanEngine.Scan(c, new CleanOptions { TotalsOnly = true, Exclusions = excl });
            CategoryScanResult Full(CleanCategory c, params string[] excl) => CleanEngine.Scan(c, new CleanOptions { Exclusions = excl });
            bool Same(CategoryScanResult a, CategoryScanResult b) => a.TotalBytes == b.TotalBytes && a.FileCount == b.FileCount;
            var one = CtCat(new CleanTarget { Directory = P("ct") });
            var nested = CtCat(new CleanTarget { Directory = P("ct") }, new CleanTarget { Directory = P("ct", "sub"), Pattern = "*.log" });
            Check(Totals(one) is { TotalBytes: 1100, FileCount: 3, Files.Count: 0 } && Same(Totals(one), Full(one)), "totals without the file list, too new files left out");
            Check(Same(Totals(nested), Full(nested)) && Full(nested).FileCount == 3, "overlapping targets are not counted twice");
            Check(Same(Totals(one, P("ct", "keep")), Full(one, P("ct", "keep"))) && Totals(one, P("ct", "keep")).TotalBytes == 300
                  && Totals(one, P("ct", "a.txt")).TotalBytes == 1000, "totals respect excluded folders and files");
            Check(SafeWalker.MeasureTree(P("ct")) is { Bytes: 1500, Files: 4 } mt && mt.NewestUtc == File.GetLastWriteTimeUtc(P("ct", "sub", "new.log")), "measuring a tree");

            var keepOpt = new CleanOptions { TempMinAgeHours = 0, Exclusions = new[] { P("ct", "keep") } };
            CleanEngine.Clean(CleanEngine.Scan(one, keepOpt), keepOpt);
            Check(Directory.Exists(P("ct", "keep", "empty")) && File.Exists(P("ct", "keep", "c.txt")) && !Directory.Exists(P("ct", "gone")) && !File.Exists(P("ct", "a.txt")),
                  "empty folders inside an excluded folder stay");

            // the analysis is older than the cleanup
            foreach (var n in new[] { "gone", "excluded", "again", "junk" }) Mk(P("late", n + ".tmp"), 10, old);
            var late = Full(CtCat(new CleanTarget { Directory = P("late") }));
            File.Delete(P("late", "gone.tmp"));
            File.WriteAllText(P("late", "again.tmp"), "in use again");
            var lateResult = CleanEngine.Clean(late, new CleanOptions { Exclusions = new[] { P("late", "excluded.tmp") } });
            Check(late.FileCount == 4 && lateResult is { FilesDeleted: 1, BytesFreed: 10 } && File.Exists(P("late", "excluded.tmp")) && File.Exists(P("late", "again.tmp")),
                  "cleanup: a new exclusion and a file changed after the analysis are kept");
            Check(SafeWalker.Since(DateTime.UtcNow, old) > DateTime.UtcNow.AddHours(-1) && SafeWalker.Since(old, old) == old, "a file unpacked today with an old date is not old");

            var counted = new DeleteResult { FilesDeleted = 3, BytesFreed = 30 };
            counted.Merge(new DeleteResult { FilesDeleted = 5, BinItems = 5, BytesFreed = 500 });
            Check(counted is { FilesDeleted: 8, NewlyDeleted: 3, BytesFreed: 530 }, "emptying the Recycle Bin counts its size, not its files again");
            var secureBefore = Deleter.SecureMethod;
            Deleter.SecureMethod = WipeMethods.Get("nist");
            Check(!Deleter.StaysInRecycleBin(P("ct")), "overwritten files do not wait in the Recycle Bin");
            Deleter.SecureMethod = secureBefore;

            var kept = new PathFilter(new[] { P("wk", "photos", "best") });
            Check(kept.WhyKept(P("wk", "photos", "best", "x.jpg"), false) is not null && kept.WhyKept(P("wk", "photos"), true) is not null
                  && kept.WhyKept(P("wk", "photos", "best"), true) is not null && kept.WhyKept(P("wk", "photos", "bestof"), true) is null
                  && kept.WhyKept(P("wk", "other"), true) is null, "tools keep excluded folders and the folders above them");

            for (int n = 0; n < 300; n++) Mk(P("cc", $"f{n}.bin"), 10, old);
            using (var stop = new CancellationTokenSource())
            {
                var partial = new DeleteResult();
                var toClean = Full(CtCat(new CleanTarget { Directory = P("cc") }));
                bool cancelled = false;
                try { CleanEngine.Clean(toClean, new CleanOptions(), stop.Token, _ => stop.Cancel(), partial); } catch (OperationCanceledException) { cancelled = true; }
                Check(cancelled && partial.FilesDeleted is > 0 and < 300 && partial.BytesFreed == partial.FilesDeleted * 10
                      && Directory.GetFiles(P("cc")).Length == 300 - partial.FilesDeleted, $"a cancelled cleanup knows what it deleted ({partial.FilesDeleted})");
            }

            var file = P("cfg", "settings.json");
            Check(SettingsStore.Load(file).Exclusions.Count == 0, "settings: first start");
            SettingsStore.Save(new AppSettings { Exclusions = { "one" } }, file);
            SettingsStore.Save(new AppSettings { Exclusions = { "one", "two" } }, file);
            Check(SettingsStore.Load(file).Exclusions.Count == 2 && Directory.GetFiles(P("cfg")).Length == 2, "settings: saved, one backup, no temporary files");
            File.WriteAllBytes(file, new byte[500]); // what a power cut leaves behind
            Check(SettingsStore.Load(file).Exclusions.SequenceEqual(new[] { "one" }) && File.Exists(file + ".damaged"), "settings: a damaged file does not lose the exclusions");
            SettingsStore.Save(new AppSettings { Exclusions = { "three" } }, file);
            File.WriteAllText(file, "{ broken");
            Check(SettingsStore.Load(file).Exclusions.SequenceEqual(new[] { "one" }), "settings: a damaged file never becomes the backup");
            File.Delete(file);
            Check(SettingsStore.Load(file).Exclusions.Count == 0, "settings: deleting the file resets them");

            // two windows and the monitor, each with its own copy
            var atStart = new AppSettings { StatsRuns = 1, StatsBytesFreed = 100, Exclusions = { "one", "old" }, CategorySelection = { ["a"] = true, ["b"] = true } };
            SettingsStore.Save(atStart, file);
            var other = SettingsStore.Clone(atStart);
            other.Exclusions.Add("two");
            other.CategorySelection["b"] = false;
            other.AddStats(50, 2);
            SettingsStore.SaveChanges(atStart, other, file);
            var mine = SettingsStore.Clone(atStart);
            mine.Theme = "dark";
            mine.Exclusions.Remove("old");
            mine.Exclusions.Add("three");
            mine.CategorySelection["a"] = false;
            mine.AddStats(7, 1);
            var both = SettingsStore.SaveChanges(atStart, mine, file);
            Check(both.Exclusions.SequenceEqual(new[] { "one", "two", "three" }) && both is { Theme: "dark", StatsRuns: 3, StatsBytesFreed: 157, StatsFilesDeleted: 3 }
                  && both.CategorySelection.Values.All(v => !v) && SettingsStore.Load(file).Exclusions.Count == 3, "settings: two windows keep each other's changes");
            File.Delete(file);
            Check(SettingsStore.SaveChanges(atStart, SettingsStore.Clone(atStart), file).Exclusions.Count == 2, "settings: a missing file does not empty the exclusions in memory");
            var moverA = new AppSettings { MovedFolders = { new() { Original = "A", Target = "X" } } };
            Check(SettingsStore.Merge(new(), moverA, new AppSettings { MovedFolders = { new() { Original = "B", Target = "Y" } } }).MovedFolders.Count == 2, "settings: folders moved by two windows are both remembered");
            using (var held = FileLock.Take(P("cfg", "x.lock")))
                Check(held is not null && FileLock.Take(P("cfg", "x.lock"), 60) is null, "file lock: one at a time");

            Check(RunningProcesses.Any(System.Diagnostics.Process.GetCurrentProcess().ProcessName) && !RunningProcesses.Any("purgia-no-such-process"), "running processes");
            Check(LocalDrives.Get().All(d => d.Type is DriveType.Fixed or DriveType.Removable) && ReferenceEquals(LocalDrives.Get(), LocalDrives.Get()), "local drives are read once");
        }
    }

    public static void Automatic()
    {
        Console.WriteLine("Automatic cleanup:");
        {
            CleanCategory AutoCat(string id, int kb, params string[] processes)
            {
                if (kb > 0) Mk(P("auto", id, "f.bin"), kb * 1024);
                return new CleanCategory { Id = id, Group = CleanGroup.Apps, Name = id + " – cache", ProcessNames = processes, Targets = { new CleanTarget { Directory = P("auto", id) } } };
            }
            var own = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
            List<CleanCategory> AutoCats() => new() { AutoCat("big", 3000), AutoCat("small", 10), AutoCat("back", 2000), AutoCat("busy", 1500, own), AutoCat("none", 0) };
            var autoMem = new AdvisorMemory();
            autoMem.RecordClean("back", 6L << 30, 6L << 30, DateTime.UtcNow.AddDays(-3));
            autoMem.Observe("back", 6L << 30, DateTime.UtcNow.AddDays(-1));
            var autoRules = new AutoCleanRules { Schedule = AutoCleanSchedule.Daily, MinCategoryMb = 1, SkipRunning = true, BelowFreePercent = 20 };
            AutoCleanRun Auto(double? share, AutoCleanTrigger trigger, bool preview, AutoCleanRules? r = null) =>
                AutoClean.Execute(AutoCats(), r ?? autoRules, new CleanOptions(), autoMem, share, trigger, preview, default);
            string Acts(AutoCleanRun r) => string.Join(",", r.Items.OrderBy(i => i.Id, StringComparer.Ordinal).Select(i => i.Id + ":" + i.Action));

            var enough = Auto(0.5, AutoCleanTrigger.Schedule, false);
            Check(enough is { Freed: 0, Items.Count: 0, NotNeeded.Length: > 0 } && File.Exists(P("auto", "big", "f.bin")), "enough free space -> nothing is touched");
            var prev = Auto(0.15, AutoCleanTrigger.Schedule, true);
            Check(Acts(prev) == "back:SkippedComesBack,big:Cleaned,busy:SkippedRunning,small:SkippedSmall" && prev.Freed == 3000 * 1024 && File.Exists(P("auto", "big", "f.bin")),
                $"preview explains everything and deletes nothing ({Acts(prev)})");
            var did = Auto(0.15, AutoCleanTrigger.Schedule, false);
            Check(did.Freed == prev.Freed && did.Files == 1 && !File.Exists(P("auto", "big", "f.bin")) && File.Exists(P("auto", "back", "f.bin")) && File.Exists(P("auto", "busy", "f.bin")),
                "the run does what the preview said");
            Check(Acts(Auto(0.05, AutoCleanTrigger.Schedule, true)) == "back:Cleaned,big:Cleaned,busy:SkippedRunning,small:Cleaned", "almost full drive -> small and returning caches too");
            Check(Auto(0.5, AutoCleanTrigger.LowSpace, true).Items.Count(i => i.Action == AutoCleanAction.Cleaned) == 3 && Auto(0.5, AutoCleanTrigger.Manual, true).NotNeeded == "",
                "low space and the button ignore the free-space limit");
            Check(Acts(Auto(0.5, AutoCleanTrigger.Schedule, true, new AutoCleanRules { SkipComingBack = false })) == "back:Cleaned,big:Cleaned,busy:Cleaned,small:Cleaned", "without rules everything is cleaned as before");

            // goal: 100 MB drive, 10 % free, 12 % wanted -> the 3 MB category is enough
            var goalRules = new AutoCleanRules { Schedule = AutoCleanSchedule.Daily, UntilFreePercent = 12, SkipComingBack = false };
            AutoCleanRun Goal(double share, bool preview, Func<double?>? measure = null, AutoCleanTrigger t = AutoCleanTrigger.Schedule) =>
                AutoClean.Execute(AutoCats(), goalRules, new CleanOptions(), autoMem, share, t, preview, default, 100L << 20, measure);
            Check(Acts(Goal(0.10, true)) == "back:SkippedEnough,big:Cleaned,busy:SkippedEnough,small:SkippedEnough", "goal: the largest first, stops when enough is free");
            Check(Goal(0.12, true).NotNeeded != "" && Goal(0.5, true, null, AutoCleanTrigger.Manual).Items.All(i => i.Action == AutoCleanAction.Cleaned), "goal already met -> nothing; the button ignores it");
            Check(Acts(Goal(0.10, false, () => 0.10)).Split(',').All(a => a.EndsWith(":Cleaned")) && !File.Exists(P("auto", "small", "f.bin")), "goal is measured: files on another drive do not count");
            goalRules = goalRules with { SkipComingBack = true, UntilFreePercent = 9 };
            Check(Acts(Goal(0.05, true)) == "back:SkippedEnough,big:Cleaned,busy:Cleaned,small:SkippedEnough", "returning caches go last");
            goalRules = goalRules with { BelowFreePercent = 20, UntilFreePercent = 5 };
            Check(Goal(0.15, true).NotNeeded == "", "a goal below the limit does not block the cleanup");

            var weeklyRules = new AutoCleanRules { Schedule = AutoCleanSchedule.Weekly };
            var ran = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var status = AutoClean.StatusText(weeklyRules, new AutoCleanRun[] { new() { Utc = ran.AddDays(3), Trigger = AutoCleanTrigger.Manual }, new() { Utc = ran.AddDays(2), NotNeeded = "not needed" }, new() { Utc = ran } }, new DateTime(2026, 12, 23, 13, 0, 0));
            Check(status.Contains("20 ") && status.Contains("27 ") && !status.Contains("22 ") && !status.Contains("23 ") && AutoClean.StatusText(new(), Array.Empty<AutoCleanRun>(), DateTime.Now) is var none
                  && none.Contains("none yet") && none.Contains("not scheduled"), $"Overview: last and next automatic cleanup ({status.Replace("\n", " | ")})");

            DateTime? Next(AutoCleanSchedule sch, string now, DayOfWeek day = DayOfWeek.Sunday) =>
                AutoClean.NextRun(new() { Schedule = sch, Day = day }, DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture));
            Check(Next(AutoCleanSchedule.Daily, "2026-12-23 11:59") == new DateTime(2026, 12, 23, 12, 0, 0) && Next(AutoCleanSchedule.Daily, "2026-12-31 12:00") == new DateTime(2027, 1, 1, 12, 0, 0)
                  && Next(AutoCleanSchedule.Weekly, "2026-12-23 13:00") == new DateTime(2026, 12, 27, 12, 0, 0) && Next(AutoCleanSchedule.Weekly, "2026-12-23 13:00", DayOfWeek.Wednesday) == new DateTime(2026, 12, 30, 12, 0, 0)
                  && Next(AutoCleanSchedule.Monthly, "2026-12-01 11:00") == new DateTime(2026, 12, 1, 12, 0, 0) && Next(AutoCleanSchedule.Monthly, "2026-12-23 11:00") == new DateTime(2027, 1, 1, 12, 0, 0)
                  && Next(AutoCleanSchedule.Off, "2026-12-23 11:00") is null, "next run: daily, weekly, monthly, off");
            string TaskText(string exe) => "\r\n" + AutoClean.TaskXml(new() { Schedule = AutoCleanSchedule.Daily, OnlyWhenIdle = true }, "PC\\me", exe) + "\r\n";
            Check(AutoClean.ReadTask(TaskText(@"C:\P\Purgia.exe"), @"c:\p\purgia.EXE") == AutoCleanTaskState.Ok && AutoClean.ReadTask(TaskText(@"D:\Old\Purgia.exe"), @"C:\P\Purgia.exe") == AutoCleanTaskState.OtherProgram
                  && AutoClean.ReadTask(TaskText(@"C:\J?n\Purgia.exe"), @"C:\Ján\Purgia.exe") == AutoCleanTaskState.Ok && AutoClean.ReadTask("nonsense", "x") == AutoCleanTaskState.Unknown
                  && AutoClean.ReadTask(TaskText(@"C:\P\Purgia.exe").Replace("    <Enabled>true</Enabled>\n  </Settings>", "    <Enabled>false</Enabled>\n  </Settings>").Replace("    <Enabled>true</Enabled>\r\n  </Settings>", "    <Enabled>false</Enabled>\r\n  </Settings>"), @"C:\P\Purgia.exe") == AutoCleanTaskState.Disabled,
                "deleted, disabled and foreign tasks are recognised");

            var ns = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/windows/2004/02/mit/task");
            System.Xml.Linq.XElement Task(AutoCleanRules r) => System.Xml.Linq.XDocument.Parse(AutoClean.TaskXml(r, @"PC\Ján & syn", @"C:\A & B\Purgia.exe")).Root!;
            var weekly = Task(new() { Schedule = AutoCleanSchedule.Weekly, Day = DayOfWeek.Friday, Time = "7:5", OnlyWhenIdle = true, OnBattery = true });
            Check(weekly.Descendants(ns + "Friday").Any() && weekly.Descendants(ns + "StartBoundary").Single().Value.EndsWith("T07:05:00") && weekly.Descendants(ns + "RunOnlyIfIdle").Single().Value == "true"
                  && weekly.Descendants(ns + "DisallowStartIfOnBatteries").Single().Value == "false" && weekly.Descendants(ns + "Command").Single().Value == @"C:\A & B\Purgia.exe", "weekly task: day, time, idle, battery, escaping");
            var monthly = Task(new() { Schedule = AutoCleanSchedule.Monthly, Time = "nonsense" });
            Check(monthly.Descendants(ns + "Months").Single().Elements().Count() == 12 && monthly.Descendants(ns + "December").Any() && monthly.Descendants(ns + "StartBoundary").Single().Value.EndsWith("T12:00:00")
                  && !monthly.Descendants(ns + "RunOnlyIfIdle").Any() && monthly.Descendants(ns + "DisallowStartIfOnBatteries").Single().Value == "true", "monthly task and the defaults");
            Check(AutoCleanRules.From(new AppSettings { AutoCleanSchedule = "Weekly" }) is { Schedule: AutoCleanSchedule.Weekly, Day: DayOfWeek.Sunday, Time: "12:00", OnBattery: false } fromOld
                  && AutoClean.SameTask(fromOld, fromOld with { MinCategoryMb = 5 }) && !AutoClean.SameTask(fromOld, fromOld with { Day = DayOfWeek.Monday }), "settings of an older version keep their schedule");
            Check(AutoClean.SafeCategories().All(c => c.Kind == CategoryKind.Files && c.Warning is null), "an own selection offers only safe categories");

            var oldHistory = AutoCleanHistory.FilePath;
            AutoCleanHistory.FilePath = P("autohist", "auto-clean.json");
            for (int n = 0; n < 33; n++) AutoCleanHistory.Add(new AutoCleanRun { Utc = DateTime.UtcNow, Freed = n, Items = did.Items });
            var hist2 = AutoCleanHistory.Load();
            Check(hist2.Count == AutoCleanHistory.Keep && hist2[0].Freed == 32 && hist2[0].Items.Count == did.Items.Count && hist2[0].Items[0].Text == did.Items[0].Text, "history keeps the last 30 runs, newest first");
            for (int n = 0; n < 40; n++) AutoCleanHistory.Add(new AutoCleanRun { NotNeeded = "not needed" });
            Check(AutoCleanHistory.Load() is [{ NotNeeded: "not needed" }, { Freed: 32 }, ..], "days without a cleanup take only one line");
            AutoCleanHistory.FilePath = oldHistory;
        }
    }

    public static void Deep()
    {
        Console.WriteLine("PC deep scan:");
        {
            var ad = P("deep", "ad"); var drv = P("deep", "drv");
            var tenDays = DateTime.UtcNow.AddDays(-10); var twoDays = DateTime.UtcNow.AddDays(-2);
            // app caches: recognized by the Chromium layout, not just by the name
            Mk(Path.Combine(ad, "Local", "Acme", "Chat", "Cache", "Cache_Data", "index"), 20);
            Mk(Path.Combine(ad, "Local", "Acme", "Chat", "Cache", "Cache_Data", "data_0"), 20);
            Mk(Path.Combine(ad, "Local", "Acme", "Chat", "Cache", "Cache_Data", "f_000001"), 1000);
            Mk(Path.Combine(ad, "Local", "Acme", "Chat", "Code Cache", "js", "index"), 10);
            Mk(Path.Combine(ad, "Local", "Acme", "Chat", "Code Cache", "js", "index-dir", "the-real-index"), 10);
            Mk(Path.Combine(ad, "Local", "Acme", "Chat", "Settings", "config.json"), 10);
            Mk(Path.Combine(ad, "Local", "Fake", "Cache", "notes.txt"), 500);                // named Cache, not a cache
            Mk(Path.Combine(ad, "Local", "Known", "Cache", "index"), 10);
            Mk(Path.Combine(ad, "Local", "Known", "Cache", "data_0"), 10);                    // already in the catalog
            Mk(Path.Combine(ad, "Roaming", "Tool", "Crashpad", "settings.dat"), 10);
            Mk(Path.Combine(ad, "Roaming", "Tool", "Crashpad", "reports", "a.dmp"), 300);
            // drive sweep
            Mk(Path.Combine(drv, "old.tmp"), 100, tenDays);
            Mk(Path.Combine(drv, "new.tmp"), 100);
            Mk(Path.Combine(drv, "dl", "movie.mp4.crdownload"), 400, tenDays);
            Mk(Path.Combine(drv, "dl", "fresh.mp4.crdownload"), 400);
            Mk(Path.Combine(drv, "docs", "~$report.docx"), 162, twoDays);
            Mk(Path.Combine(drv, "docs", "report.docx"), 5000, tenDays);
            Mk(Path.Combine(drv, "docs", "~$big.docx"), 50_000, tenDays);                    // too big for an owner file
            Mk(Path.Combine(drv, "pics", "Thumbs.db"), 50);
            Mk(Path.Combine(drv, "FOUND.000", "FILE0001.CHK"), 70);
            Mk(Path.Combine(drv, "sub", "FOUND.000", "FILE0002.CHK"), 70);                    // not at the drive root
            Mk(Path.Combine(drv, "crash.dmp"), 90, twoDays);
            Mk(Path.Combine(drv, "proj", ".git", "x.tmp"), 10, tenDays);
            Mk(Path.Combine(drv, "proj", "node_modules", "y.tmp"), 10, tenDays);
            Mk(Path.Combine(drv, "excl", "z.tmp"), 10, tenDays);
            Mk(Path.Combine(drv, "cov", "c.tmp"), 10, tenDays);
            Mk(Path.Combine(drv, "proj", "notes.log"), 10, tenDays);

            var knownCats = new List<CleanCategory>
            {
                new() { Id = "t.known", Group = CleanGroup.Apps, Name = "Known",
                        Targets = { new CleanTarget { Directory = Path.Combine(ad, "Local", "Known", "Cache") }, new CleanTarget { Directory = Path.Combine(drv, "cov") } } },
            };
            var dopt = new DeepScanOptions
            {
                AppDataRoots = new[] { Path.Combine(ad, "Local"), Path.Combine(ad, "Roaming") },
                Drives = new[] { drv }, Exclusions = new[] { Path.Combine(drv, "excl") }, StaleDays = 7,
            };
            var deep = DeepScan.Run(knownCats, dopt);
            CategoryScanResult? D(string id) => deep.FirstOrDefault(r => r.Category.Id == DeepScan.IdPrefix + id);
            IEnumerable<string> Names(CategoryScanResult? r) => r?.Files.Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal) ?? Enumerable.Empty<string>();

            var acme = deep.FirstOrDefault(r => r.Category.Name == "Acme – cache");
            Check(acme is not null && acme.Category.Group == CleanGroup.Deep && acme.FileCount == 5 && acme.TotalBytes == 1060
                  && acme.Category.Targets.Count == 2 && !acme.Files.Any(f => f.Name == "config.json"),
                "PC deep scan: unknown app's Chromium cache and code cache found, its settings left alone");
            Check(!deep.Any(r => r.Files.Any(f => f.Name == "notes.txt")) && !deep.Any(r => r.Files.Any(f => f.Path.Contains("Known"))),
                "PC deep scan: folder only named Cache is ignored, caches already in the catalog are not counted twice");
            Check(deep.Any(r => r.Category.Name == "Tool – cache" && r.Files.Single().Name == "a.dmp"), "PC deep scan: Crashpad crash reports of an unknown app");
            Check(Names(D("tmp")).SequenceEqual(new[] { "old.tmp" }), "PC deep scan: only stale temp files; .git, node_modules, exclusions and catalog folders skipped");
            Check(Names(D("partial")).SequenceEqual(new[] { "movie.mp4.crdownload" }), "PC deep scan: unfinished download only when old");
            Check(Names(D("officelock")).SequenceEqual(new[] { "~$report.docx" }) && Names(D("thumbsdb")).SequenceEqual(new[] { "Thumbs.db" }),
                "PC deep scan: Office owner files (not big ~$ files) and Thumbs.db");
            Check(Names(D("chkdsk")).SequenceEqual(new[] { "FILE0001.CHK" }) && Names(D("dumps")).SequenceEqual(new[] { "crash.dmp" }),
                "PC deep scan: CHKDSK fragments only in FOUND.xxx at the root, memory dumps");
            Check(D("dumps")?.Category.DefaultEnabled == false && D("chkdsk")?.Category.DefaultEnabled == false && D("tmp")?.Category.DefaultEnabled == true,
                "PC deep scan: risky findings are not pre-selected");
            Check(!deep.Any(r => r.Files.Any(f => f.Name is "report.docx" or "notes.log" or "new.tmp" or "fresh.mp4.crdownload")),
                "PC deep scan: documents, logs and fresh files never touched");

            // cleaning: only exactly what was found
            var tmp = D("tmp")!;
            tmp.Files.Add(new FsEntry(Path.Combine(drv, "new.tmp"), "new.tmp", false, 100, DateTime.UtcNow, FileAttributes.Normal)); // smuggled in
            var dr2 = CleanEngine.Clean(tmp, new CleanOptions());
            Check(!File.Exists(Path.Combine(drv, "old.tmp")) && File.Exists(Path.Combine(drv, "new.tmp")) && dr2.FilesDeleted == 1,
                "PC deep scan: clean deletes only the files the scan found");
            Mk(Path.Combine(drv, "dl", "movie.mp4.crdownload"), 400); // resumed meanwhile → fresh again
            var part = CleanEngine.Scan(D("partial")!.Category, new CleanOptions());
            Check(part.FileCount == 0, "PC deep scan: re-analysis drops a file that became fresh");
            var dr3 = CleanEngine.Clean(acme!, new CleanOptions());
            Check(dr3.FilesDeleted == 5 && Directory.Exists(Path.Combine(ad, "Local", "Acme", "Chat", "Cache")) && File.Exists(Path.Combine(ad, "Local", "Acme", "Chat", "Settings", "config.json")),
                "PC deep scan: app cache emptied, cache folder and settings kept");
        }
    }
}
