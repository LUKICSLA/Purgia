using Purgia.Core.Analysis;
using Purgia.Core.Cleaning;
using Purgia.Core.IO;
using Purgia.Core.Memory;
using Purgia.Core.RegistryCleaning;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using static TestKit;

static class SystemTests
{
    public static void Tools()
    {
        Console.WriteLine("Startup, apps, disk health, scheduler:");
        Check(CommandLine.Split("\"C:\\Program Files\\X\\unins000.exe\" /SILENT") == (@"C:\Program Files\X\unins000.exe", "/SILENT"), "splitting a quoted command");
        Check(CommandLine.Split("MsiExec.exe /X{AAA-BBB}") == ("MsiExec.exe", "/X{AAA-BBB}"), "splitting MsiExec");
        Check(CommandLine.Split(@"C:\Program Files\App\app.exe --uninstall") == (@"C:\Program Files\App\app.exe", "--uninstall"), "splitting an unquoted command with a space in the path");
        Check(StartupManager.IsEnabledFlag(0x02) && StartupManager.IsEnabledFlag(0x06) && !StartupManager.IsEnabledFlag(0x03) && !StartupManager.IsEnabledFlag(0x07), "StartupApproved flags");
        var off = StartupManager.BuildApprovedValue(false, new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc));
        Check(off.Length == 12 && off[0] == 0x03 && BitConverter.ToInt64(off, 4) == new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc).ToFileTimeUtc(), "disabled value (flag + FILETIME)");
        Check(StartupManager.BuildApprovedValue(true, DateTime.UtcNow).SequenceEqual(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }), "hodnota zapnutia");
        var disks = DiskHealth.Parse("[{\"Name\":\"Samsung SSD 990 PRO\",\"MediaType\":\"SSD\",\"BusType\":\"NVMe\",\"HealthStatus\":\"Healthy\",\"Size\":2000398934016,\"Temperature\":41,\"Wear\":3,\"PowerOnHours\":1234,\"ReadErrors\":null},{\"Name\":\"WD\",\"MediaType\":\"HDD\",\"Size\":1000,\"Temperature\":null}]");
        Check(disks.Count == 2 && disks[0].Temperature == 41 && disks[0].Wear == 3 && disks[0].PowerOnHours == 1234 && disks[0].ReadErrors is null && !disks[1].HasCounters,
            "disk health parsing");
        var nvme = new byte[512];
        BitConverter.TryWriteBytes(nvme.AsSpan(1), (ushort)(273 + 44)); nvme[3] = 100; nvme[5] = 7;
        BitConverter.TryWriteBytes(nvme.AsSpan(48), 40_000_000UL); BitConverter.TryWriteBytes(nvme.AsSpan(128), 5000UL);
        Check(SmartReader.ParseNvme(nvme) is { Wear: 7, Temperature: 44, PowerOnHours: 5000, BytesWritten: 20_480_000_000_000 } && SmartReader.ParseNvme(new byte[512]) is null, "NVMe health log: wear, temperature, hours, data written");
        var stat0 = new byte[512]; stat0[0] = 1; new byte[] { 4, 0, 1, 5, 7 }.CopyTo(stat0, 8);
        var stat7 = new byte[512]; stat7[0] = 1; stat7[2] = 7; stat7[8] = 12; stat7[15] = 0xC0;
        var stat1 = new byte[512]; stat1[0] = 1; stat1[2] = 1; BitConverter.TryWriteBytes(stat1.AsSpan(24), 1000L | 0xC0L << 56);
        Check(SmartReader.StatisticsPages(stat0).SequenceEqual(new[] { 0, 1, 5, 7 }) && SmartReader.StatisticsPages(null).Count == 0 && SmartReader.Statistic(stat7, 7, 8) == 12 && SmartReader.Statistic(stat1, 1, 24) == 1000, "ATA device statistics");
        stat7[15] = 0x80;
        Check(SmartReader.Statistic(stat7, 7, 8) is null && SmartReader.Statistic(stat1, 7, 8) is null && SmartReader.Statistic(null, 7, 8) is null, "supported but not valid, another page, no answer -> unknown");
        var smartData = new byte[512];
        foreach (var (slot, id, value) in new[] { (0, 9, 99), (1, 177, 91), (2, 231, 35) }) { smartData[2 + slot * 12] = (byte)id; smartData[5 + slot * 12] = (byte)value; }
        Check(SmartReader.AttributeWear("Samsung SSD 860 EVO 500GB", smartData) == 9 && SmartReader.AttributeWear("CT500MX500SSD1", smartData) is null && SmartReader.AttributeWear("Some SSD", smartData) is null, "SMART attribute only for a known manufacturer");
        DiskHealthInfo Disk(string bus, string media, int? wear) => new() { BusType = bus, MediaType = media, Wear = wear };
        Check(DiskHealth.Refine(Disk("SATA", "SSD", 0), null).Wear is null && DiskHealth.Refine(Disk("SATA", "SSD", 0), new SmartReading { Wear = 9 }).Wear == 9 && DiskHealth.Refine(Disk("SATA", "SSD", 5), null).Wear == 5
              && DiskHealth.Refine(Disk("NVMe", "SSD", 0), null).Wear == 0 && DiskHealth.Refine(Disk("SATA", "HDD", 0), null).Wear is null, "a 0 % from Windows that only means 'unknown' is not shown");
        Check(DiskHealth.Parse("[{\"DeviceId\":\"2\",\"Name\":\"x\"}]")[0].Number == 2, "disk number");
        {
            // more from the NVMe log
            nvme[0] = 2; nvme[4] = 10; nvme[112] = 9; nvme[144] = 3; nvme[160] = 1; nvme[192] = 30; nvme[196] = 5; BitConverter.TryWriteBytes(nvme.AsSpan(224), 7200);
            Check(SmartReader.ParseNvme(nvme) is { CriticalWarning: 2, Spare: 100, SpareLimit: 10, PowerCycles: 9, UnsafeShutdowns: 3, Uncorrectable: 1, HotMinutes: 35, ThrottledMinutes: 120 }, "NVMe health log: spare, heat, power cuts, errors");

            byte[] Smart(params (int Id, int Value, long Raw)[] attributes)
            {
                var b = new byte[512];
                for (int n = 0; n < attributes.Length; n++)
                {
                    b[2 + n * 12] = (byte)attributes[n].Id; b[5 + n * 12] = (byte)attributes[n].Value;
                    BitConverter.GetBytes(attributes[n].Raw).AsSpan(0, 6).CopyTo(b.AsSpan(7 + n * 12));
                }
                return b;
            }
            var identify = new byte[512]; identify[152] = 0x0E; identify[154] = 0x04; // can 1.5/3/6, runs at 3
            var hdd = SmartReader.FromAta("WDC WD10EZEX", true, Smart((5, 200, 0x0003_0000_0008), (12, 99, 77), (197, 200, 2), (198, 200, 1), (199, 200, 4)), identify, _ => null);
            Check(hdd is { Wear: null, Reallocated: 8, Pending: 2, Uncorrectable: 1, CableErrors: 4, PowerCycles: 77, SataMaxSpeed: 3, SataSpeed: 2, SelfTestFailed: false }, "HDD: sectors, cable, connection");
            var strange = SmartReader.FromAta("Some SSD", false, Smart((5, 1, 99), (197, 1, 99), (231, 35, 35)), null, _ => null);
            Check(strange is { Wear: null, Reallocated: null, Pending: null, SataSpeed: null }, "SSD of an unknown manufacturer: no guessing");
            var samsung = SmartReader.FromAta("Samsung SSD 860 EVO", false, Smart((177, 91, 100), (241, 99, 2_000_000), (235, 99, 12)), null, page => page switch { 0 => stat0, 1 => stat1, _ => null });
            Check(samsung is { Wear: 9, BytesWritten: 512_000, UnsafeShutdowns: 12 } && SmartReader.FromAta("Samsung SSD 860 EVO", false, Smart((241, 99, 2000)), null, _ => null).BytesWritten == 1_024_000, "SSD: statistics first, attributes instead");

            // self-test
            var st = new byte[512]; st[363] = 0xF3;
            Check(DiskSelfTest.ParseAta(st) is { Running: true, Percent: 70 }, "SATA self-test running");
            st[363] = 0x70; Check(DiskSelfTest.ParseAta(st) is { Running: false, Failed: true }, "SATA self-test: read failure");
            st[363] = 0x10; Check(DiskSelfTest.ParseAta(st) is { Running: false, Failed: false }, "an interrupted self-test is not a fault");
            var nt = new byte[512]; nt[0] = 1; nt[1] = 40;
            Check(DiskSelfTest.ParseNvme(nt) is { Running: true, Percent: 40 }, "NVMe self-test running");
            nt[0] = 0; nt[4] = 0x17; Check(DiskSelfTest.ParseNvme(nt) is { Failed: true }, "NVMe self-test: failed segment");
            nt[4] = 0x10; Check(DiskSelfTest.ParseNvme(nt) is { Failed: false, Running: false }, "NVMe self-test passed");
            nt[4] = 0x0F; Check(DiskSelfTest.ParseNvme(nt) is null, "NVMe drive never tested");
            var cmd = DiskSelfTest.NvmeCommand();
            Check(cmd.Length == 144 && cmd[80] == 0x14 && cmd[120] == 1 && BitConverter.ToInt32(cmd, 24) == 64, "NVMe self-test command: short test only");

            // history and findings
            var oldDisks = DiskHistory.FilePath;
            DiskHistory.FilePath = Path.Combine(Path.GetTempPath(), "purgia-disks-" + Guid.NewGuid().ToString("N") + ".json");
            var day0 = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
            DiskHealthInfo Hdd(long re, long pending = 0, long cable = 0) => new() { Name = "HDD", Serial = "1", MediaType = "HDD", HealthStatus = "Healthy", Drive = new SmartReading { Reallocated = re, Pending = pending, CableErrors = cable } };
            DiskHealthInfo Ask(DiskHealthInfo d, int day) => DiskHistory.Record(new[] { d }, day0.AddDays(day))[0];
            string Found(DiskHealthInfo d) => string.Join(",", d.Findings.Select(f => $"{f.Id}:{f.Level}"));
            Check(Found(Ask(Hdd(0, 0, 500), 0)) == "", "old cable errors alone are no problem");
            Check(Found(Ask(Hdd(4, 0, 500), 5)) == "reallocated:Warning" , "new bad sectors -> warning");
            var worse = Ask(Hdd(150, 2, 520), 10);
            Check(Found(worse) == "pending:Bad,reallocated:Bad,cable:Warning" && Purgia.Core.Analysis.HealthScore.DiskLevel(worse) == 2 && worse.Findings[1].Title.Contains("150 more in 10 days"), $"growing fast -> failing although Windows says healthy ({Found(worse)})");
            Check(DiskHistory.TakeNew(new[] { worse }, day0.AddDays(10)).Count == 3 && DiskHistory.TakeNew(new[] { worse }, day0.AddDays(11)).Count == 0 && DiskHistory.TakeNew(new[] { worse }, day0.AddDays(41)).Count == 3, "the monitor tells each problem once in 30 days");
            Check(Purgia.Core.Analysis.HealthScore.DiskProblemText(new[] { worse }).StartsWith("HDD: 2 sectors cannot be read"), "the worst problem is named on Overview");
            for (int n = 45; n <= 80; n += 5) worse = Ask(Hdd(150, 0, 520), n);
            Check(Found(worse) == "reallocated:Info" && Purgia.Core.Analysis.HealthScore.DiskLevel(worse) == 0, $"unchanged for a month -> only a note ({Found(worse)})");

            DiskHealthInfo Ssd(int wear, long gb) => new() { Name = "SSD", Serial = "2", MediaType = "SSD", BusType = "NVMe", HealthStatus = "Healthy", Wear = wear, BytesWritten = gb << 30, Drive = new SmartReading { Wear = wear, Spare = 100, SpareLimit = 10, HotMinutes = 0 } };
            Check(Ask(Ssd(10, 10_000), 0) is { BytesPerDay: null, YearsLeft: null }, "no pace on the first day");
            var pace = Ask(Ssd(10, 10_300), 10);
            Check(Math.Abs(pace.BytesPerDay!.Value / (1L << 30) - 30) < 0.01 && pace.YearsLeft is > 8.4 and < 8.6 && pace.Findings.Count == 0, $"30 GB a day, {pace.YearsLeft:0.0} years left");
            Check(Ask(Ssd(1, 10_600), 20).YearsLeft is null, "no estimate from 1 % of wear");
            var weak = Ssd(95, 10_700) with { PcieSpeed = 3, PcieWidth = 2, PcieMaxSpeed = 3, PcieMaxWidth = 4, Drive = new SmartReading { Spare = 5, SpareLimit = 10, HotMinutes = 50 } };
            Check(Found(Ask(weak, 21)) == "spare:Bad,wear:Warning,heat:Info,link:Info", "SSD: spare cells, wear, heat, fewer lanes");
            Ask(new DiskHealthInfo { Name = "HDD", Serial = "1", MediaType = "HDD", Drive = null }, 80);
            Check(DiskHistory.Load()["HDD|1"].Samples[^1].Values[DiskSample.Reallocated] == 150, "a reading without admin rights does not erase the better one");
            for (int n = 81; n < 600; n++) DiskHistory.Record(new[] { Hdd(150) }, day0.AddDays(n));
            Check(DiskHistory.Load()["HDD|1"].Samples.Count <= DiskHistory.KeepDays + 1, "history does not grow forever");
            Check(Purgia.Core.Analysis.HealthScore.DiskLevel(new DiskHealthInfo()) == 3, "a disk without any data stays unknown");
            File.Delete(DiskHistory.FilePath);
            DiskHistory.FilePath = oldDisks;
        }
        Check(DiskHealth.Parse("{\"Name\":\"Single\",\"Size\":5}").Count == 1 && DiskHealth.Parse("").Count == 0, "single disk / empty output");
        var auto = AutoClean.SelectCategories(new Dictionary<string, bool>());
        Check(auto.All(c => c.Kind == CategoryKind.Files && c.Warning is null && c.DefaultEnabled), "automatic cleanup: no Recycle Bin and no risky categories");
    }

    public static void UpdatesAndTasks()
    {
        Console.WriteLine("Updates, scheduled tasks, snapshots, browser privacy:");
        var wingetSk = "   - \r   \\ \r\nNázov                       Id                       Verzia       K dispozícii  Zdroj\n" +
                       "--------------------------------------------------------------------------------------------\n" +
                       "Mozilla Firefox (x64 sk)    Mozilla.Firefox          132.0        133.0.3       winget\n" +
                       "Microsoft Visual Studio Code Microsoft.VisualStudioCode 1.95.0     1.96.2        winget\n" +
                       "Discord                     Discord.Discord          < 1.0.9000   1.0.9175      winget\n" +
                       "Spotify Music               9NCBCSZSJRSB             1.2.40       1.2.52        msstore\n" +
                       "4 aktualizácie sú k dispozícii.\n";
        var upd = SoftwareUpdates.ParseTable(wingetSk);
        Check(upd.Count == 4, $"winget table: 4 packages (found {upd.Count})");
        Check(upd.Count == 4 && upd[0].Name == "Mozilla Firefox (x64 sk)" && upd[0].Id == "Mozilla.Firefox" && upd[0].Available == "133.0.3", "name with spaces and parentheses");
        Check(upd.Count == 4 && upd[2].Version == "< 1.0.9000" && upd[2].Id == "Discord.Discord", "version “< x”");
        Check(upd.Count == 4 && upd[3].Source == "msstore" && !upd[3].IdTruncated, "zdroj msstore");
        var odd = SoftwareUpdates.ParseTable("Name      Id        Version          Available  Source\n------------------------------------------------------\n" +
                                             "Foo App   Foo.App   1.2 (build 4)    1.3        winget\n" + "日本語ツール   Bar.Bar   1.0              2.0        winget\n");
        Check(odd is [{ Name: "Foo App", Id: "Foo.App", Version: "1.2 (build 4)", Available: "1.3" }, { Id: "Bar.Bar", Version: "1.0", Available: "2.0" }], "winget: a version with spaces, a name in wide characters");
        Check(SoftwareUpdates.ParseTable("No installed package found matching input criteria.").Count == 0, "no updates");
        var updJson = SoftwareUpdates.ParseJson("[{\"Name\":\"7-Zip\",\"Id\":\"7zip.7zip\",\"Version\":\"23.01\",\"Available\":\"24.08\",\"Source\":\"winget\"}]");
        Check(updJson.Count == 1 && updJson[0].Id == "7zip.7zip" && updJson[0].Available == "24.08", "JSON z modulu WinGet");

        var tasks = StartupTasks.Parse("[{\"Name\":\"OneDrive Updater\",\"Path\":\"\\\\\",\"State\":\"Ready\",\"Command\":\"C:\\\\x.exe\",\"Trigger\":\"Logon,Boot\"},{\"Name\":\"Adobe\",\"Path\":\"\\\\\",\"State\":\"Disabled\"}]");
        Check(tasks.Count == 2 && tasks[0].Name == "Adobe" && !tasks[0].Enabled && tasks[1].Enabled && tasks[1].TriggerText == "at sign-in, at startup", "scheduled tasks – parsing");

        SnapshotStore.Folder = P("snapshots");
        Mk(P("grow", "a", "x.bin"), 1000);
        Mk(P("grow", "b", "y.bin"), 500);
        var snap1 = SnapshotStore.Create(DiskAnalyzer.Analyze(P("grow"), 0, new AnalyzeProgress(), default).Root);
        SnapshotStore.Save(snap1);
        Mk(P("grow", "a", "deep", "new.bin"), 7000);
        var snap2 = SnapshotStore.Create(DiskAnalyzer.Analyze(P("grow"), 0, new AnalyzeProgress(), default).Root);
        var loaded = SnapshotStore.Load(PathSafety.Normalize(P("grow")));
        Check(loaded is not null && loaded.Sizes.Count == snap1.Sizes.Count, "snapshot saved and loaded");
        var growth = SnapshotStore.TopGrowth(loaded!, snap2);
        Check(growth.Count == 1 && growth[0].Path.EndsWith("deep") && growth[0].Delta == 7000, "largest growth – the specific subfolder, not the parents");

        var ud = Path.Combine(P("brows", "Local"), "Google", "Chrome", "User Data");
        Mk(Path.Combine(ud, "Default", "History"), 300);
        Mk(Path.Combine(ud, "Default", "Visited Links"), 100);
        Mk(Path.Combine(ud, "Default", "Sessions", "Session_1"), 200);
        Mk(Path.Combine(ud, "Default", "Network", "Cookies"), 400);
        Mk(Path.Combine(ud, "Default", "Bookmarks"), 50);
        Mk(Path.Combine(ud, "Default", "Login Data"), 50);
        var kb = new KnownPaths(P("brows", "Local"), P("brows", "Roaming"), P("brows", "LL"), P("brows"), P("brows", "Win"), P("brows", "PD"), P("brows", "Temp"), Path.GetPathRoot(Root)!, null);
        var bcats = CategoryCatalog.Build(kb);
        var hist = bcats.FirstOrDefault(c => c.Id == "priv.chrome.history");
        var cook = bcats.FirstOrDefault(c => c.Id == "priv.chrome.cookies");
        Check(hist is { DefaultEnabled: false } && cook is { DefaultEnabled: false } && hist.Warning is not null, "privacy categories are off by default");
        var hs = CleanEngine.Scan(hist!, new CleanOptions());
        var cs = CleanEngine.Scan(cook!, new CleanOptions());
        Check(hs.FileCount == 3 && hs.TotalBytes == 600 && cs.FileCount == 1 && cs.TotalBytes == 400, $"history 3 files / cookies 1 file ({hs.FileCount}/{cs.FileCount})");
        CleanEngine.Clean(hs, new CleanOptions());
        CleanEngine.Clean(cs, new CleanOptions());
        Check(File.Exists(Path.Combine(ud, "Default", "Bookmarks")) && File.Exists(Path.Combine(ud, "Default", "Login Data")) && !File.Exists(Path.Combine(ud, "Default", "History")),
            "bookmarks and passwords kept, history deleted");
    }

    public static void Registry()
    {
        Console.WriteLine("Registre:");
        Check(RegistryCleaner.ExtractPath("\"C:\\Program Files\\App X\\unins000.exe\" /SILENT") == @"C:\Program Files\App X\unins000.exe", "quotes + arguments");
        Check(RegistryCleaner.ExtractPath(@"C:\Program Files\Tool\tool.exe --minimized") == @"C:\Program Files\Tool\tool.exe", "unquoted with a space in the path");
        Check(RegistryCleaner.ExtractPath(@"C:\Windows\system32\rundll32.exe C:\x\y.dll,Run") == @"C:\Windows\system32\rundll32.exe", "rundll32 – the .exe is taken, not the argument");
        Check(RegistryCleaner.ExtractPath("MsiExec.exe /X{1234-5678}") is null, "MsiExec (relative) is ignored");
        Check(RegistryCleaner.ExtractPath(@"C:\Tools\foo --start") is null, "ambiguous command without an extension is ignored");
        Check(RegistryCleaner.ExtractPath(@"\\server\share\a.exe") is null, "network path is ignored");
        Check(RegistryCleaner.ExtractPath("") is null && RegistryCleaner.ExtractPath(null) is null, "empty input");
        Check(RegistryCleaner.MuiCacheValueToPath(@"C:\Apps\x.exe.FriendlyAppName") == @"C:\Apps\x.exe", "MUICache FriendlyAppName");
        string? Other(string p) => RegistryCleaner.As32BitProgram(p, @"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)");
        Check(Other(@"c:\windows\system32\a.dll") == @"C:\Windows\SysWOW64\a.dll" && Other(@"C:\Program Files\X\x.exe") == @"C:\Program Files (x86)\X\x.exe"
              && Other(@"C:\Program Files (x86)\X\x.exe") is null && Other(@"C:\Windows\System32x\a.dll") is null, "paths of 32-bit programs are looked for where Windows puts them");
        Check(RegistryCleaner.MuiCacheValueToPath("LangID") is null, "MUICache other value");
        var merged = RegistryCleaner.MergeRegExports(new[]
        {
            "\uFEFFWindows Registry Editor Version 5.00\r\n\r\n[HKEY_CURRENT_USER\\A]\r\n\"x\"=\"1\"\r\n\r\n",
            "Windows Registry Editor Version 5.00\r\n\r\n[HKEY_LOCAL_MACHINE\\B]\r\n",
        });
        Check(merged.Split("Windows Registry Editor").Length == 2 && merged.Contains("[HKEY_CURRENT_USER\\A]") && merged.Contains("[HKEY_LOCAL_MACHINE\\B]"),
            "merging backups – header once, both keys");
        Check(RegistryCleaner.Categories().Count >= 9 && RegistryCleaner.Categories().Select(c => c.Id).Distinct().Count() == RegistryCleaner.Categories().Count,
            "registry category catalog");
    }

    public static void HealthScore()
    {
        Console.WriteLine("PC health score:");
        var now = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        var healthy = Purgia.Core.Analysis.HealthScore.Evaluate(new()
        {
            SystemTotalBytes = 500L << 30, SystemFreeBytes = 200L << 30, JunkBytes = 50L << 20, StartupEnabled = 4,
            WorstDiskLevel = 0, OutdatedApps = 0,
        });
        Check(healthy.Score == 100 && healthy.Grade == "Excellent", $"healthy PC = 100 ({healthy.Score})");
        var sick = Purgia.Core.Analysis.HealthScore.Evaluate(new()
        {
            SystemTotalBytes = 500L << 30, SystemFreeBytes = 15L << 30, JunkBytes = 8L << 30, StartupEnabled = 20,
            WorstDiskLevel = 2, OutdatedApps = 12, OtherLowDrives = new[] { "D:" },
        });
        Check(sick.Score == 0 && sick.Grade == "Poor" && sick.Items[0].Level == Purgia.Core.Analysis.HealthLevel.Bad && sick.Items[0].Penalty == 35,
            $"failing disk first, score clamped to 0 ({sick.Score})");
        var mid = Purgia.Core.Analysis.HealthScore.Evaluate(new()
        {
            SystemTotalBytes = 100L << 30, SystemFreeBytes = 15L << 30, JunkBytes = 2L << 30, StartupEnabled = 10,
            WorstDiskLevel = 3, OutdatedApps = null,
        });
        Check(mid.Score == 100 - 8 - 6 && mid.Items.Count(i => i.Level == Purgia.Core.Analysis.HealthLevel.Unknown) == 2,
            $"partial data: unknown items do not cost points ({mid.Score})");
    }

    public static void AppSleeping()
    {
        {
            var roots = new[] { @"C:\Program Files", @"C:\Program Files (x86)", @"C:\Users\u\AppData\Local\Programs", @"C:\Users\u\AppData\Local", @"C:\Users\u\AppData\Roaming" };
            Check(Purgia.Core.SystemTools.AppSleep.ExeOf("\"C:\\Program Files\\Spot ify\\Spotify.exe\" --minimized") == @"C:\Program Files\Spot ify\Spotify.exe"
                  && Purgia.Core.SystemTools.AppSleep.ExeOf(@"C:\Program Files\Zoom\bin\Zoom.exe /background") == @"C:\Program Files\Zoom\bin\Zoom.exe",
                "app sleep: exe from quoted and unquoted command lines");
            Check(Purgia.Core.SystemTools.AppSleep.AppKey(@"C:\Program Files\Zoom\bin\Zoom.exe", roots) == "Zoom"
                  && Purgia.Core.SystemTools.AppSleep.AppKey(@"C:\Users\u\AppData\Local\Programs\Discord\Update.exe", roots) == "Discord"
                  && Purgia.Core.SystemTools.AppSleep.AppKey(@"C:\Users\u\AppData\Local\Microsoft\OneDrive\OneDrive.exe", roots) == @"Microsoft\OneDrive"
                  && Purgia.Core.SystemTools.AppSleep.AppKey(@"C:\Program Files\WindowsApps\SpotifyAB.SpotifyMusic_1.2.3.0_x64__zpd\Spotify.exe", roots) == "SpotifyAB.SpotifyMusic"
                  && Purgia.Core.SystemTools.AppSleep.AppKey(@"D:\Tools\thing.exe", roots) == "thing",
                "app sleep: items grouped by install folder (vendor and Store folders split)");
            var json = """
                [{"Kind":"Task","Name":"ZoomUpdate","Id":"\\|ZoomUpdate","State":"Ready","Exe":"C:\\Program Files\\Zoom\\bin\\upd.exe","Mem":0},
                 {"Kind":"Task","Name":"ZoomOld","Id":"\\|ZoomOld","State":"Disabled","Exe":"C:\\Program Files\\Zoom\\bin\\old.exe","Mem":0},
                 {"Kind":"Service","Name":"Zoom Sharing","Id":"ZoomShare","State":"Running","Exe":"\"C:\\Program Files\\Zoom\\bin\\svc.exe\" -k","Mem":0},
                 {"Kind":"Process","Name":"Zoom.exe","Id":"42","State":"Running","Exe":"C:\\Program Files\\Zoom\\bin\\Zoom.exe","Mem":104857600},
                 {"Kind":"Process","Name":"notepad++.exe","Id":"7","State":"Running","Exe":"C:\\Program Files\\Notepad++\\notepad++.exe","Mem":5000},
                 {"Kind":"Service","Name":"NVIDIA Display","Id":"NVDisplay","State":"Running","Exe":"C:\\Program Files\\NVIDIA Corporation\\Display\\nvc.exe","Mem":0},
                 {"Kind":"Bogus","Name":"x","Id":"1","Exe":"a.exe"}]
                """;
            var items = Purgia.Core.SystemTools.AppSleep.ParseItems(json);
            var appsList = Purgia.Core.SystemTools.AppSleep.Group(items, roots, Array.Empty<Purgia.Core.SystemTools.SleepingApp>());
            var zoom = appsList.FirstOrDefault(a => a.Key == "Zoom");
            Check(items.Count == 6 && zoom is { Tasks: 1, Services: 1, Running: true, Protected: false } && zoom.Memory == 104857600
                  && !appsList.Any(a => a.Key == "Notepad++") && appsList.Any(a => a.Key == "NVIDIA Corporation" && a.Protected),
                "app sleep: parse + group (disabled task not counted, window-only apps left out, hardware helper protected)");
            Check(!Purgia.Core.SystemTools.AppSleep.IsProtected(@"C:\Program Files\Reset\ResetHelper.exe IntelliJ Command")
                  && Purgia.Core.SystemTools.AppSleep.IsProtected(@"C:\Program Files\ESET\ESET Security\ekrn.exe"),
                "app sleep: protection matches whole words only");
            var mixed = new[]
            {
                new Purgia.Core.SystemTools.BackgroundItem(Purgia.Core.SystemTools.BackgroundKind.Task, "Updater", "\\|Updater", @"C:\Program Files\Acme\upd.exe", true),
                new Purgia.Core.SystemTools.BackgroundItem(Purgia.Core.SystemTools.BackgroundKind.Service, "Acme Antivirus Service", "acmeav", @"C:\Program Files\Acme\svc.exe", true)
            };
            Check(new[] { mixed, mixed.Reverse().ToArray() }.All(m => Purgia.Core.SystemTools.AppSleep.Group(m, roots, Array.Empty<Purgia.Core.SystemTools.SleepingApp>()).Single().Protected),
                "app sleep: one security item protects the app, whatever comes first");
            var stopped = Purgia.Core.SystemTools.AppSleep.SleepAsync(appsList.First(a => a.Key == "Zoom"), true, true, null, new CancellationToken(true)).GetAwaiter().GetResult();
            Check(stopped is { Key: "Zoom", Changes.Count: 0 }, "app sleep: a cancelled run still returns its record");
            var missing = new Purgia.Core.SystemTools.BackgroundApp { Key = "PurgiaTest", Name = "PurgiaTest" };
            missing.Items.Add(new Purgia.Core.SystemTools.BackgroundItem(Purgia.Core.SystemTools.BackgroundKind.Task, "None", "\\PurgiaTest\\|None", @"C:\Program Files\PurgiaTest\x.exe", true));
            var saved = new List<string>();
            var failed = Purgia.Core.SystemTools.AppSleep.SleepAsync(missing, true, true, null, CancellationToken.None,
                r => saved.Add(string.Join(",", r.Changes.Select(c => $"{c.Id}={c.Previous}")))).GetAwaiter().GetResult();
            Check(saved is ["\\PurgiaTest\\|None=enabled"] && failed.Changes.Count == 0,
                "app sleep: an item is recorded before it is switched off, and dropped when it stays on");
            var rec = new Purgia.Core.SystemTools.SleepingApp { Key = "zoom", Name = "Zoom", IncludeServices = false };
            var asleep = Purgia.Core.SystemTools.AppSleep.Group(items, roots, new[] { rec });
            var onlySvc = new Purgia.Core.SystemTools.BackgroundApp { Key = "x", Name = "x" };
            onlySvc.Items.Add(new Purgia.Core.SystemTools.BackgroundItem(Purgia.Core.SystemTools.BackgroundKind.Service, "s", "s", "s.exe", true));
            Check(asleep.First().Key == "Zoom" && asleep.First().Sleeping && Purgia.Core.SystemTools.AppSleep.NeedsSleep(asleep.First(), rec)
                  && !Purgia.Core.SystemTools.AppSleep.NeedsSleep(onlySvc, rec) && Purgia.Core.SystemTools.AppSleep.NeedsSleep(onlySvc, new Purgia.Core.SystemTools.SleepingApp()),
                "app sleep: sleeping apps first, re-enabled items detected (services only when included)");
            var settingsJson = System.Text.Json.JsonSerializer.Serialize(new Purgia.Core.Util.AppSettings { SleepingApps = { new() { Key = "Zoom", Changes = { new() { Kind = Purgia.Core.SystemTools.BackgroundKind.Service, Id = "ZoomShare", Previous = "delayed-auto" } } } } });
            var back = System.Text.Json.JsonSerializer.Deserialize<Purgia.Core.Util.AppSettings>(settingsJson)!;
            Check(back.SleepingApps.Single().Changes.Single().Previous == "delayed-auto" && back.MonitorKeepAppsAsleep,
                "app sleep: sleep record survives saving settings");
        }
    }

    public static void Memory()
    {
        Console.WriteLine("Memory cleaner:");
        Check(ProcessCategories.Of("chrome") == "Browsers" && ProcessCategories.Of("Discord") == "Communication", "browser and chat categories");
        Check(ProcessCategories.Of("ServiceHub.Host") == "Development" && ProcessCategories.Of("gitkraken") == "Development", "prefix rules (servicehub*, git*)");
        Check(ProcessCategories.Of("notepad") == ProcessCategories.Other, "unknown process is Other");
        Check(MemoryCleaner.PressureLevel(50, 40) == 0 && MemoryCleaner.PressureLevel(85, 40) == 1 && MemoryCleaner.PressureLevel(50, 93) == 2,
            "pressure levels from RAM load and commit");
        var leaking = Enumerable.Range(0, 30).Select(i => (long)i * (3L << 20)).ToList();      // +3 MB every sample
        var steady = Enumerable.Range(0, 30).Select(i => 100L << 20).ToList();
        var noisy = Enumerable.Range(0, 30).Select(i => (long)(i % 2 == 0 ? i : i - 10) * (3L << 20)).ToList();
        Check(MemoryCleaner.DetectLeak(leaking, 30, 40, 3) is not null, "steady growth is a possible leak");
        Check(MemoryCleaner.DetectLeak(steady, 30, 40, 3) is null, "flat memory is no leak");
        Check(MemoryCleaner.DetectLeak(noisy, 30, 40, 3) is null, "growth with many drops is no leak");
        Check(MemoryCleaner.DetectLeak(leaking.Take(10).ToList(), 30, 40, 3) is null, "too few samples - no verdict");
        var unconfirmed = new MemoryCleaner().Sweep(new MemoryCleanOptions(), new HashSet<string>());
        Check(unconfirmed.Aborted && unconfirmed.Trimmed == 0, "sweep refuses to run without confirmation");

        var swept = new SweepResult();
        int ran = 0;
        using var stop = new CancellationTokenSource();
        string Step(string? prevented = null) => MemoryCleaner.Step(swept, stop.Token, prevented, () => { ran++; return "done"; });
        bool before = Step() == "done" && Step("no rights") == "no rights" && ran == 1 && !swept.Cancelled;
        stop.Cancel();
        Check(before && Step() == "skipped (cancelled)" && ran == 1 && swept.Cancelled && MemoryReport.Result(swept, 0).StartsWith("Cancelled"),
            "memory: a cancel also stops the deep steps, and the result says so");
    }
}
