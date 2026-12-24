// Core smoke tests (also run outside Windows)
using Purgia.Core.Analysis;
using Purgia.Core.Cleaning;
using Purgia.Core.IO;
using Purgia.Core.RegistryCleaning;
using Purgia.Core.SystemTools;
using Purgia.Core.Defrag;
using Purgia.Core.DiskTest;
using Purgia.Core.Memory;
using Purgia.Core.Util;

// for tools/test-install.ps1: writes the weekly task of a Purgia.exe as the app would create it
if (args is ["--defrag-task", var taskExe, var taskFile])
{
    File.WriteAllText(taskFile, ScheduledDefrag.PurgiaTaskXml(taskExe), System.Text.Encoding.Unicode);
    return 0;
}

int failed = 0, passed = 0;
void Check(bool cond, string name)
{
    if (cond) { passed++; Console.WriteLine($"  OK   {name}"); }
    else { failed++; Console.WriteLine($"  FAIL {name}"); }
}

Log.Enabled = false;
var root = Path.Combine(Path.GetTempPath(), "purgia_smoke_" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(root);
string P(params string[] parts) => Path.Combine(new[] { root }.Concat(parts).ToArray());
MoveJournal.Folder = P("moves");
void Mk(string path, int bytes = 10, DateTime? mtime = null, byte fill = 1)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    var data = new byte[bytes];
    Array.Fill(data, fill);
    File.WriteAllBytes(path, data);
    if (mtime is { } t) { File.SetLastWriteTimeUtc(path, t); File.SetCreationTimeUtc(path, t); } // the later of the two is the age of a file
}
var old = DateTime.UtcNow.AddDays(-5);

try
{
    // ------------------------------------------------------------ reparse points
    Console.WriteLine("Symlinks / junctions:");
    Mk(P("outside", "keep.txt"), 100);
    Mk(P("victim", "a.txt"), 10);
    string? linkKind = CreateDirectoryLink(P("victim", "link"), P("outside"));
    if (linkKind is null)
        Console.WriteLine("  SKIP neither a symlink nor a junction could be created on this system");
    else
    {
        var walked = SafeWalker.EnumerateFiles(P("victim")).Select(f => f.Name).ToList();
        Check(walked.SequenceEqual(new[] { "a.txt" }), $"walker does not enter the {linkKind}");
        var dr = new DeleteResult();
        Deleter.DeleteDirectoryTree(P("victim"), dr);
        Check(!Directory.Exists(P("victim")), "DeleteDirectoryTree deleted the tree");
        Check(File.Exists(P("outside", "keep.txt")), $"{linkKind} target left untouched");
    }

    // ------------------------------------------------------------ path protection
    Console.WriteLine("Path protection:");
    Check(PathSafety.IsProtectedDirectory(Path.GetPathRoot(root)!), "drive root is protected");
    Check(PathSafety.IsProtectedDirectory(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), "profile is protected");
    Check(PathSafety.IsProtectedDirectory(Path.GetTempPath()), "TEMP itself is protected");
    Check(!PathSafety.IsProtectedDirectory(P("outside")), "regular folder is not protected");
    Check(PathSafety.IsSameOrUnder(P("a", "b"), P("a")) && !PathSafety.IsSameOrUnder(P("ab"), P("a")), "IsSameOrUnder distinguishes name prefixes");

    // ------------------------------------------------------------ cleanup (fake profile)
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
        P("prof", "ProgramData"), temp, Path.GetPathRoot(root)!, null);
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

    // ------------------------------------------------------------ duplicates
    Console.WriteLine("Duplicates:");
    var big = 300_000;
    Mk(P("dup", "a.bin"), big, fill: 7);
    Mk(P("dup", "x", "b.bin"), big, fill: 7);
    Mk(P("dup", "y", "c.bin"), big, fill: 7);
    // same size and ends, different middle -> full hash must tell them apart
    Mk(P("dup", "d.bin"), big, fill: 7);
    using (var fs = new FileStream(P("dup", "d.bin"), FileMode.Open)) { fs.Seek(big / 2, SeekOrigin.Begin); fs.WriteByte(9); }
    Mk(P("dup", "small1.txt"), 5000, fill: 3);
    Mk(P("dup", "small2.txt"), 5000, fill: 3);
    Mk(P("dup", "unique.txt"), 5001, fill: 3);
    var groups = DuplicateFinder.Find(P("dup"), 1, Array.Empty<string>(), new FinderProgress(), default);
    Check(groups.Count == 2, $"2 duplicate groups (found {groups.Count})");
    var g1 = groups.FirstOrDefault(g => g.Size == big);
    Check(g1 is not null && g1.Files.Count == 3 && !g1.Files.Any(f => f.Name == "d.bin"), "large: 3 copies, file with a different middle excluded");
    Check(g1?.WastedBytes == 2L * big, "wasted space");

    // ------------------------------------------------------------ empty folders
    Console.WriteLine("Empty folders:");
    Directory.CreateDirectory(P("emp", "a", "b", "c"));
    Directory.CreateDirectory(P("emp", "a", "d"));
    Mk(P("emp", "junk", "desktop.ini"), 20);
    Mk(P("emp", "full", "file.txt"), 20);
    Directory.CreateDirectory(P("emp", "full", "inner"));
    var empties = EmptyFolderFinder.Find(P("emp"), true, Array.Empty<string>(), new FinderProgress(), default);
    var rel = empties.Select(e => Path.GetRelativePath(P("emp"), e)).OrderBy(x => x).ToList();
    Check(rel.SequenceEqual(new[] { "a", Path.Combine("full", "inner"), "junk" }), "found: " + string.Join(", ", rel));
    var noJunk = EmptyFolderFinder.Find(P("emp"), false, Array.Empty<string>(), new FinderProgress(), default);
    Check(!noJunk.Any(e => e.EndsWith("junk")), "without ignoring desktop.ini 'junk' does not count");
    Check(EmptyFolderFinder.IsStillEmpty(P("emp", "a"), true), "IsStillEmpty before deletion");

    // ------------------------------------------------------------ projekty
    Console.WriteLine("Project artifacts:");
    Mk(P("proj", "App", "App.csproj"), 10);
    Mk(P("proj", "App", "bin", "Debug", "App.dll"), 1000);
    Mk(P("proj", "App", "obj", "x.cache"), 500);
    Mk(P("proj", "Web", "package.json"), 10);
    Mk(P("proj", "Web", "node_modules", "lodash", "index.js"), 2000);
    Mk(P("proj", "Random", "bin", "tool.exe"), 100);           // no project -> must not be found
    Mk(P("proj", "Game", "Assets", "x.cs"), 10);
    Directory.CreateDirectory(P("proj", "Game", "ProjectSettings"));
    Mk(P("proj", "Game", "Library", "ArtifactDB"), 3000);
    var arts = ProjectArtifactFinder.Find(P("proj"), Array.Empty<string>(), new FinderProgress(), default);
    var names = arts.Select(a => Path.GetRelativePath(P("proj"), a.Path)).OrderBy(x => x).ToList();
    Check(names.SequenceEqual(new[] { Path.Combine("App", "bin"), Path.Combine("App", "obj"), Path.Combine("Game", "Library"), Path.Combine("Web", "node_modules") }),
        "found: " + string.Join(", ", names));
    Check(arts.First().Bytes == 3000, "sorted by size");

    // ------------------------------------------------------------ analyzer + large files
    Console.WriteLine("Analyzer and large files:");
    var progress = new AnalyzeProgress();
    var an = DiskAnalyzer.Analyze(P("proj"), 1000, progress, default);
    long expected = SafeWalker.EnumerateFiles(P("proj")).Sum(f => f.Length);
    Check(an.Root.Size == expected, $"sum of sizes matches ({an.Root.Size} B)");
    Check(an.Root.Children[0].Name == "Game", "largest folder is first");
    Check(an.Root.Children.Sum(c => c.Size) == an.Root.Size, "children total = parent");
    var webNode = an.Root.Children.First(c => c.Name == "Web");
    Check(webNode.Children.Any(c => c.Kind == NodeKind.SmallFiles), "small files merged");

    var largest = LargeFileFinder.Find(root, 1000, 3, Array.Empty<string>(), new FinderProgress(), default);
    Check(largest.Count == 3 && largest[0].Length >= largest[1].Length && largest[0].Length == big, "top 3 large files, sorted");

    // ------------------------------------------------------------ skipping folders + threads
    Console.WriteLine("Skipping virtualized folders:");
    Mk(P("skip", "normal", "a.bin"), 100);
    Mk(P("skip", "virt", "b.bin"), 5000);
    ScanTuning.SetSkippedDirectories(new[] { P("skip", "virt") });
    Check(SafeWalker.EnumerateFiles(P("skip")).Select(f => f.Name).SequenceEqual(new[] { "a.bin" }), "walker does not enter the skipped folder");
    var anSkip = DiskAnalyzer.Analyze(P("skip"), 0, new AnalyzeProgress(), default);
    Check(anSkip.Root.Size == 100 && anSkip.Skipped.Count == 1 && anSkip.Root.Children.Any(c => c.Name == "virt (skipped)"),
        "analyzer marks the skipped folder");
    ScanTuning.SetSkippedDirectories(Array.Empty<string>());
    ScanTuning.MaxThreads = 4;
    var anPar = DiskAnalyzer.Analyze(P("skip"), 0, new AnalyzeProgress(), default);
    Check(anPar.Root.Size == 5100, "parallel mode (4 threads) gives the same sum");
    ScanTuning.MaxThreads = 1;

    // ------------------------------------------------------------ live log + quick check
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

    // ------------------------------------------------------------ new features (pure logic)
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

    // ------------------------------------------------------------ updates, tasks, snapshots, privacy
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
    var kb = new KnownPaths(P("brows", "Local"), P("brows", "Roaming"), P("brows", "LL"), P("brows"), P("brows", "Win"), P("brows", "PD"), P("brows", "Temp"), Path.GetPathRoot(root)!, null);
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

    // ------------------------------------------------------------ defragmentation + secure delete
    Console.WriteLine("Defragmentation and secure delete:");
    var ext = new List<Extent> { new(0, 100, 10), new(10, 110, 5), new(15, -1, 3), new(18, 500, 2), new(20, 900, 1) };
    Check(Defragmenter.CountFragments(ext) == 3, "fragment count (adjacent ones merge, sparse ones are skipped)");
    Check(Defragmenter.CountFragments(new List<Extent>()) == 0 && Defragmenter.CountFragments(new List<Extent> { new(0, 7, 4) }) == 1, "0 a 1 fragment");
    var bmp = new byte[8];
    Array.Fill(bmp, (byte)0xFF);
    bmp[2] = 0b1100_0011; // clusters 18-21 free
    bmp[5] = 0x00;        // clusters 40-47 free
    Check(Defragmenter.FindFreeRun(bmp, 64, 4) == 18, "free run of 4 clusters");
    Check(Defragmenter.FindFreeRun(bmp, 64, 6) == 40, "free run of 6 clusters");
    Check(Defragmenter.FindFreeRun(bmp, 64, 9) == -1, "not enough contiguous space");
    Check(Defragmenter.CountUsed(bmp, 0, 64) == 64 - 4 - 8 && Defragmenter.CountUsed(bmp, 17, 23) == 2, "counting allocated clusters");
    Check(Defragmenter.FreeRuns(bmp, 64).SequenceEqual(new (long, long)[] { (18, 4), (40, 8) }) && Defragmenter.LargestFreeRun(bmp, 64) == 8,
          "free runs and the largest free block");
    var tail = new byte[3];
    Array.Fill(tail, (byte)0xFF);
    tail[2] = 0b0000_0011; // clusters 18-19 free, volume has 20 clusters
    Check(Defragmenter.FreeRuns(tail, 20).SequenceEqual(new (long, long)[] { (18, 2) }), "free run at the unaligned end of the volume");
    // 64 clusters: 0-9 free, A at 50 (4), B at 30 (8), C at 12 (3), the rest used
    var cbits = new byte[8];
    Array.Fill(cbits, (byte)0xFF);
    for (int c = 0; c < 10; c++) cbits[c >> 3] &= (byte)~(1 << (c & 7));
    var placed = new[] { new Defragmenter.PlacedFile(0, 50, 4), new Defragmenter.PlacedFile(1, 30, 8), new Defragmenter.PlacedFile(2, 12, 3) };
    Check(Defragmenter.PlanConsolidation(cbits, 64, placed).SequenceEqual(new (int, long)[] { (0, 0), (2, 4) }),
          "free space plan: farthest file first, first fit, too big ones stay");
    Check(Defragmenter.PlanConsolidation(cbits, 64, placed, (0, 3)).SequenceEqual(new (int, long)[] { (0, 3), (2, 7) }),
          "free space plan avoids the MFT zone");
    Check(Defragmenter.PlanConsolidation(cbits, 64, new[] { new Defragmenter.PlacedFile(0, 8, 4) }).SequenceEqual(new (int, long)[] { (0, 0) })
          && Defragmenter.PlanConsolidation(cbits, 64, new[] { new Defragmenter.PlacedFile(0, 5, 6) }).Count == 0,
          "free space plan only moves files down and never onto their own clusters");
    Check(new[] { "NTFS", "FAT", "FAT32", "exFAT" }.All(Defragmenter.IsSupportedFormat) && !Defragmenter.IsSupportedFormat("ReFS") && !Defragmenter.IsSupportedFormat("CDFS"),
          "defragmentation supports NTFS, FAT32 and exFAT");
    // 64 clusters: free 10-19 and 40-63; A at 0 (8), B at 20 (12), C at 33 (4)
    var ebits = new byte[8];
    Array.Fill(ebits, (byte)0xFF);
    foreach (var c in Enumerable.Range(10, 10).Concat(Enumerable.Range(40, 24))) ebits[c >> 3] &= (byte)~(1 << (c & 7));
    var largeFiles = new[] { new Defragmenter.PlacedFile(0, 0, 8), new Defragmenter.PlacedFile(1, 20, 12), new Defragmenter.PlacedFile(2, 33, 4) };
    Check(Defragmenter.PlanMoveToEnd(ebits, 64, largeFiles).SequenceEqual(new (int, long)[] { (1, 52), (0, 44), (2, 40) })
          && Defragmenter.PlanMoveToEnd(ebits, 64, largeFiles, (52, 64)).SequenceEqual(new (int, long)[] { (1, 40), (0, 12) }),
          "large files to the end: biggest gets the very end, flush placement, the MFT zone is avoided");
    var atEnd = new byte[8];
    Array.Fill(atEnd, (byte)0xFF);
    for (int c = 0; c < 10; c++) atEnd[c >> 3] &= (byte)~(1 << (c & 7));
    Check(Defragmenter.PlanMoveToEnd(atEnd, 64, new[] { new Defragmenter.PlacedFile(0, 56, 8) }).Count == 0
          && DefragOptions.Layout is { MoveLargeToEnd: true, ConsolidateFreeSpace: true },
          "a file never moves towards the start when sent to the end");
    Check(DefragOptions.Quick.MinFragments == 5 && !DefragOptions.Quick.ConsolidateFreeSpace && DefragOptions.Full.ConsolidateFreeSpace,
          "defragmentation presets");
    Mk(P("shred", "secret.txt"), 5000, fill: 42);
    Check(SecureDelete.OverwriteAndDelete(P("shred", "secret.txt"), 1, default, out var shredErr) && !File.Exists(P("shred", "secret.txt"))
          && Directory.GetFiles(P("shred")).Length == 0, "secure delete (overwrite, rename, delete) " + shredErr);

    // ------------------------------------------------------------ registry (pure logic)
    Console.WriteLine("Registre:");
    Check(RegistryCleaner.ExtractPath("\"C:\\Program Files\\App X\\unins000.exe\" /SILENT") == @"C:\Program Files\App X\unins000.exe", "quotes + arguments");
    Check(RegistryCleaner.ExtractPath(@"C:\Program Files\Tool\tool.exe --minimized") == @"C:\Program Files\Tool\tool.exe", "unquoted with a space in the path");
    Check(RegistryCleaner.ExtractPath(@"C:\Windows\system32\rundll32.exe C:\x\y.dll,Run") == @"C:\Windows\system32\rundll32.exe", "rundll32 – the .exe is taken, not the argument");
    Check(RegistryCleaner.ExtractPath("MsiExec.exe /X{1234-5678}") is null, "MsiExec (relative) is ignored");
    Check(RegistryCleaner.ExtractPath(@"C:\Tools\foo --start") is null, "ambiguous command without an extension is ignored");
    Check(RegistryCleaner.ExtractPath(@"\\server\share\a.exe") is null, "network path is ignored");
    Check(RegistryCleaner.ExtractPath("") is null && RegistryCleaner.ExtractPath(null) is null, "empty input");
    Check(RegistryCleaner.MuiCacheValueToPath(@"C:\Apps\x.exe.FriendlyAppName") == @"C:\Apps\x.exe", "MUICache FriendlyAppName");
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

    // ------------------------------------------------------------ similar photos, speed test, boot log
    Console.WriteLine("Similar photos / speed test / boot log:");
    var grad = Enumerable.Range(0, 72).Select(i => (byte)(i % 9 * 20 + i / 9)).ToArray();
    ulong hGrad = Purgia.Core.Analysis.SimilarImageFinder.DHash(grad);
    var gradNoisy = grad.Select((b, i) => i == 40 ? (byte)(b + 30) : (byte)(b + 3)).ToArray(); // brighter + one changed pixel
    ulong hNoisy = Purgia.Core.Analysis.SimilarImageFinder.DHash(gradNoisy);
    ulong hOther = Purgia.Core.Analysis.SimilarImageFinder.DHash(grad.Reverse().ToArray());
    Check(hGrad == ulong.MaxValue && Purgia.Core.Analysis.SimilarImageFinder.Distance(hGrad, hNoisy) <= 2 && Purgia.Core.Analysis.SimilarImageFinder.Distance(hGrad, hOther) > 30,
        $"dHash: rising gradient = all ones, brightness change ≈ same ({Purgia.Core.Analysis.SimilarImageFinder.Distance(hGrad, hNoisy)}), mirrored = different");
    var rnd = new Random(1);
    var hashes = Enumerable.Range(0, 2000).Select(_ => (ulong)rnd.NextInt64()).ToList();
    hashes.Add(hashes[5] ^ 0b1010001UL);      // 3 bits from #5
    hashes.Add(hashes[5] ^ (0x81UL << 56));   // 2 bits from #5, in another byte
    hashes.Add(hashes[9] ^ 0xFF00FFUL);       // 16 bits - not similar
    var simGroups = Purgia.Core.Analysis.SimilarImageFinder.Group(hashes, 6);
    Check(simGroups.Count == 1 && simGroups[0].OrderBy(x => x).SequenceEqual(new[] { 5, 2000, 2001 }),
        $"grouping by Hamming distance (pigeonhole buckets): {simGroups.Count} group(s)");

    var bench = Purgia.Core.SystemTools.DiskBenchmark.Run(root, 16L << 20, new Purgia.Core.SystemTools.BenchmarkProgress(), default);
    Check(bench.SeqWriteMBps > 0 && bench.SeqReadMBps > 0 && bench.RandomReadIops > 0 && !Directory.EnumerateFiles(root, "~purgia-speedtest*").Any(),
        $"speed test: write {bench.SeqWriteMBps:N0} MB/s, read {bench.SeqReadMBps:N0} MB/s, {bench.RandomReadIops:N0} IOPS (uncached: {bench.Uncached}), temp file deleted");

    var bootJson = """
        [{"Id":100,"Time":"2026-12-05T08:00:00.0000000Z","BootTime":"41250","MainPathBootTime":"18000","BootPostBootTime":"23250"},
         {"Id":100,"Time":"2026-12-04T08:00:00.0000000Z","BootTime":"30000","MainPathBootTime":"15000","BootPostBootTime":"15000"},
         {"Id":101,"Time":"2026-12-05T08:00:00.0000000Z","Name":"Updater.exe","FriendlyName":"Vendor Updater","DegradationTime":"6200"},
         {"Id":101,"Time":"2026-12-04T08:00:00.0000000Z","Name":"updater.exe","FriendlyName":"","DegradationTime":"5800"},
         {"Id":102,"Time":"2026-12-04T08:00:00.0000000Z","Name":"slowdrv.sys","FriendlyName":"Slow driver","DegradationTime":"900"}]
        """;
    var boot = Purgia.Core.SystemTools.BootPerformance.Parse(bootJson);
    Check(boot.Error is null && boot.Boots.Count == 2 && Math.Abs(boot.Boots[0].BootSeconds - 41.25) < 0.01
          && boot.Slowdowns.Count == 2 && boot.Slowdowns[0].Name == "Updater.exe" && boot.Slowdowns[0].Count == 2 && Math.Abs(boot.Slowdowns[0].DelaySeconds - 6.0) < 0.01
          && boot.Slowdowns[0].FriendlyName == "Vendor Updater",
        "boot log: durations and culprits merged and ranked");

    // ------------------------------------------------------------ PC health score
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

    // ------------------------------------------------------------ custom cleanup rules
    Console.WriteLine("Custom cleanup rules:");
    var ruleDir = Path.Combine(root, "renders");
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
    Check(Purgia.Core.Cleaning.CustomRules.Validate(new() { Folder = Path.GetPathRoot(root)!, Masks = "*" }) is not null, "drive root is rejected");
    Check(Purgia.Core.Cleaning.CustomRules.Validate(new() { Folder = ruleDir, Masks = "../*" }) is not null, "mask with a path is rejected");
    Check(Purgia.Core.Cleaning.CustomRules.Validate(new() { Folder = "relative", Masks = "*" }) is not null, "relative folder is rejected");
    Check(CategoryCatalog.Build(new[] { rule, new Purgia.Core.Cleaning.CustomCleanRule { Folder = "/", Masks = "*" } }).Count(c => c.Group == Purgia.Core.Cleaning.CleanGroup.Custom) == 1,
        "catalog adds only valid rules");

    // ------------------------------------------------------------ file carving (deep scan)
    Console.WriteLine("Shadow copies:");
    var t0 = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
    Mk(P("snap", "Docs", "deleted.txt"), 100, t0);
    Mk(P("snap", "Docs", "same.txt"), 50, t0);
    Mk(P("snap", "Docs", "edited.txt"), 70, t0);
    Mk(P("snap", "Docs", "Sub", "gone.jpg"), 300, t0);
    Mk(P("live", "Docs", "same.txt"), 50, t0);
    Mk(P("live", "Docs", "edited.txt"), 90, t0.AddDays(3));
    var snapCreated = new DateTime(2026, 11, 2, 8, 0, 0, DateTimeKind.Utc);
    var onlyDeleted = Purgia.Core.Recovery.ShadowCopies.Compare(P("snap", "Docs"), P("live", "Docs"), snapCreated, false, default).ToList();
    Check(onlyDeleted.Select(f => f.RelativePath.Replace('\\', '/')).OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(new[] { "Sub/gone.jpg", "deleted.txt" })
          && onlyDeleted.All(f => f.State == Purgia.Core.Recovery.SnapshotFileState.Deleted), "snapshot compare: deleted files (also in subfolders)");
    var withOlder = Purgia.Core.Recovery.ShadowCopies.Compare(P("snap", "Docs"), P("live", "Docs"), snapCreated, true, default).ToList();
    Check(withOlder.Count == 3 && withOlder.Single(f => f.State == Purgia.Core.Recovery.SnapshotFileState.OlderVersion).RelativePath == "edited.txt",
          "snapshot compare: older version of a changed file, unchanged files are skipped");
    var restoredDeleted = Purgia.Core.Recovery.ShadowCopies.Restore(onlyDeleted.First(f => f.RelativePath == "deleted.txt"), null);
    var restoredOlder = Purgia.Core.Recovery.ShadowCopies.Restore(withOlder.First(f => f.RelativePath == "edited.txt"), null);
    Check(restoredDeleted == P("live", "Docs", "deleted.txt") && new FileInfo(restoredDeleted).Length == 100
          && File.GetLastWriteTimeUtc(restoredDeleted) == t0, "restore to the original place keeps the date");
    Check(restoredOlder != P("live", "Docs", "edited.txt") && new FileInfo(restoredOlder).Length == 70 && new FileInfo(P("live", "Docs", "edited.txt")).Length == 90,
          "restore never overwrites - the older version gets a dated name");
    var copies = Purgia.Core.Recovery.ShadowCopies.Parse("""
        [{"Id":"{a}","Device":"\\\\?\\GLOBALROOT\\Device\\HarddiskVolumeShadowCopy1","Created":"2026-11-01T10:00:00.0000000Z","Drive":"C:"},
         {"Id":"{b}","Device":"\\\\?\\GLOBALROOT\\Device\\HarddiskVolumeShadowCopy2","Created":"2026-11-20T10:00:00.0000000Z","Drive":"C:"}]
        """);
    Check(copies.Count == 2 && copies[0].Id == "{b}" && copies[0].Device == @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy2"
          && Purgia.Core.Recovery.ShadowCopies.MapToSnapshot(copies[0], @"C:\Users\me") == @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy2\Users\me"
          || !OperatingSystem.IsWindows() && copies.Count == 2 && copies[0].Id == "{b}", "shadow copy list parsing and path mapping");

    Console.WriteLine("Hard links, deletion history, disk forecast:");
    Mk(P("links", "keep.bin"), 70_000, fill: 9);
    Mk(P("links", "Sub", "copy.bin"), 70_000, fill: 9);
    Mk(P("links", "other.bin"), 70_000, fill: 8);
    long linked = Purgia.Core.IO.HardLinks.ReplaceWithLink(P("links", "keep.bin"), P("links", "Sub", "copy.bin"));
    File.AppendAllText(P("links", "keep.bin"), "x");
    Check(linked == 70_000 && new FileInfo(P("links", "Sub", "copy.bin")).Length == 70_001
          && Directory.GetFiles(P("links"), "*.purgia-*", SearchOption.AllDirectories).Length == 0,
          "duplicate replaced by a hard link (shared content, no leftovers)");
    bool refused = false;
    try { Purgia.Core.IO.HardLinks.ReplaceWithLink(P("links", "keep.bin"), P("links", "other.bin")); } catch (IOException) { refused = true; }
    Check(refused && File.ReadAllBytes(P("links", "other.bin")).All(b => b == 8), "different content is never linked and stays untouched");

    static byte[] UsnV2(ulong frn, ulong parent, long usn, DateTime t, uint reason, uint attrs, string name)
    {
        var nameBytes = System.Text.Encoding.Unicode.GetBytes(name);
        int len = (60 + nameBytes.Length + 7) & ~7;
        var b = new byte[len];
        BitConverter.GetBytes(len).CopyTo(b, 0);
        BitConverter.GetBytes((ushort)2).CopyTo(b, 4);
        BitConverter.GetBytes(frn).CopyTo(b, 8);
        BitConverter.GetBytes(parent).CopyTo(b, 16);
        BitConverter.GetBytes(usn).CopyTo(b, 24);
        BitConverter.GetBytes(t.ToFileTimeUtc()).CopyTo(b, 32);
        BitConverter.GetBytes(reason).CopyTo(b, 40);
        BitConverter.GetBytes(attrs).CopyTo(b, 52);
        BitConverter.GetBytes((ushort)nameBytes.Length).CopyTo(b, 56);
        BitConverter.GetBytes((ushort)60).CopyTo(b, 58);
        nameBytes.CopyTo(b, 60);
        return b;
    }
    const uint Del = 0x200, Old = 0x1000, New = 0x2000, Close = 0x80000000, Create = 0x100;
    var tu = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
    var journal = Cat(
        UsnV2(100, 5, 1, tu.AddMinutes(1), Create | Close, 0x10, "Photos"),
        UsnV2(300, 100, 2, tu.AddMinutes(2), Del | Close, 0x20, "a.jpg"),
        UsnV2(400, 100, 3, tu.AddMinutes(3), Old, 0x20, "b.docx"),
        UsnV2(400, 200, 4, tu.AddMinutes(4), New, 0x20, "$RX1.docx"),
        UsnV2(400, 200, 5, tu.AddMinutes(5), Old | New | Close, 0x20, "$RX1.docx"),
        UsnV2(400, 200, 6, tu.AddMinutes(6), Del | Close, 0x20, "$RX1.docx"),
        UsnV2(500, 200, 7, tu.AddMinutes(7), Del | Close, 0x20, "$IX1.docx"),
        UsnV2(100, 5, 8, tu.AddMinutes(8), Del | Close, 0x10, "Photos"));
    var usnRecords = Purgia.Core.Recovery.UsnJournal.ParseRecords(journal);
    var binDir = Path.Combine("R", "$Recycle.Bin", "S-1-5");
    var usnEvents = Purgia.Core.Recovery.UsnJournal.Build(usnRecords, frn => frn switch { 5 => "R", 200 => binDir, _ => null });
    Check(usnRecords.Count == 8 && usnRecords[1].Name == "a.jpg" && usnRecords[1].TimeUtc == tu.AddMinutes(2), "change journal records parsed (V2)");
    Check(usnEvents.Count == 4
          && usnEvents[0] is { Action: Purgia.Core.Recovery.UsnAction.Deleted, Name: "Photos", IsDirectory: true, Folder: "R" }
          && usnEvents[1] is { Action: Purgia.Core.Recovery.UsnAction.EmptiedFromRecycleBin, Name: "b.docx" } && usnEvents[1].Folder == Path.Combine("R", "Photos")
          && usnEvents[2] is { Action: Purgia.Core.Recovery.UsnAction.MovedToRecycleBin, Name: "b.docx" }
          && usnEvents[3] is { Action: Purgia.Core.Recovery.UsnAction.Deleted, Name: "a.jpg" } && usnEvents[3].Folder == Path.Combine("R", "Photos"),
          "deletion history: deleted, moved to and emptied from the Recycle Bin with the original name, path of a deleted folder");
    Check(Purgia.Core.Recovery.UsnJournal.IsNoise(new Purgia.Core.Recovery.UsnEvent(tu, Purgia.Core.Recovery.UsnAction.Deleted, "x.dat", @"C:\Users\me\AppData\Local\App", false, 1))
          && !Purgia.Core.Recovery.UsnJournal.IsNoise(new Purgia.Core.Recovery.UsnEvent(tu, Purgia.Core.Recovery.UsnAction.Deleted, "thesis.docx", @"C:\Users\me\Documents", false, 1)),
          "deletion history hides app data churn, keeps documents");

    var fh = new List<Purgia.Core.Analysis.FreeSpaceSample>();
    var today = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc);
    for (int d = 10; d >= 0; d--) Purgia.Core.Analysis.DiskForecast.Add(fh, "C:", (40L << 30) - (10 - d) * (1L << 30), 500L << 30, today.AddDays(-d));
    for (int d = 10; d >= 0; d--) Purgia.Core.Analysis.DiskForecast.Add(fh, "D:", 100L << 30, 500L << 30, today.AddDays(-d));
    Purgia.Core.Analysis.DiskForecast.Add(fh, "C:", 30L << 30, 500L << 30, today.AddHours(15)); // same day replaces
    var daysFull = Purgia.Core.Analysis.DiskForecast.DaysUntilFull(fh, "C:", 30L << 30, today);
    Check(fh.Count(x => x.Drive == "C:") == 11 && daysFull is > 29 and < 31
          && Purgia.Core.Analysis.DiskForecast.DaysUntilFull(fh, "D:", 100L << 30, today) is null
          && Purgia.Core.Analysis.DiskForecast.DaysUntilFull(fh.Take(3), "C:", 30L << 30, today) is null,
          $"disk-full forecast: 1 GB a day -> ~30 days, stable drive and too little data -> none (got {daysFull:0.0})");

    Console.WriteLine("Fast paths keep the same answers:");
    {
        var filter = new PathFilter(new[] { P("pf", "keep") + Path.DirectorySeparatorChar, P("pf", "x", "..", "other"), "", "  " });
        Check(filter.Contains(P("pf", "keep")) && filter.Contains(P("pf", "KEEP", "a.txt")) && filter.Contains(P("pf", "other", "b"))
              && !filter.Contains(P("pf", "keep2")) && !filter.Contains(P("pf")) && !new PathFilter(Array.Empty<string>()).Contains(root),
              "prepared exclusions: whole folder names, any case, trailing separator, ..");

        Mk(P("pf", "keep", "deep", "big.bin"), 5000);
        Mk(P("pf", "keep2", "big.bin"), 4000);
        var entered = new List<string>();
        var walkedFiles = SafeWalker.EnumerateFiles(P("pf"), "*", true, default, entered.Add, filter).Select(f => f.Length).ToList();
        Check(walkedFiles.SequenceEqual(new long[] { 4000 }) && !entered.Any(d => d.Contains("deep")), "excluded folders are not even entered");

        for (int n = 0; n < 40; n++) Directory.CreateDirectory(P("ef", "all", $"a{n}", "b", "c"));
        for (int n = 0; n < 40; n++) Directory.CreateDirectory(P("ef", "mixed", $"a{n}", "b"));
        Mk(P("ef", "mixed", "a7", "file.txt"));
        Mk(P("ef", "junk", "desktop.ini"));
        Directory.CreateDirectory(P("ef", "excl", "inside"));
        var emptyFound = EmptyFolderFinder.Find(P("ef"), true, new[] { P("ef", "excl", "inside") }, new(), default);
        Check(emptyFound.Count == 1 + 39 + 1 + 1 && emptyFound.Contains(P("ef", "all")) && emptyFound.Contains(P("ef", "junk"))
              && emptyFound.Contains(P("ef", "mixed", "a7", "b")) && emptyFound.Contains(P("ef", "mixed", "a8")) && !emptyFound.Any(d => d.Contains("excl")),
              $"empty folders: only the top-most ones ({emptyFound.Count})");

        Mk(P("an", "a.TXT"), 100); Mk(P("an", "b.txt"), 200); Mk(P("an", "noext"), 50); Mk(P("an", "sub", "c.bin"), 3000);
        var analyzed = DiskAnalyzer.Analyze(P("an"), 1000, new(), default);
        Check(analyzed.Root.Size == 3350 && analyzed.Root.FileCount == 4 && analyzed.Root.DirCount == 1 && analyzed.Extensions.Count == 3
              && analyzed.Extensions.Single(x => x.Extension.Equals(".txt", StringComparison.OrdinalIgnoreCase)) is { Bytes: 300, Count: 2 }
              && analyzed.Root.Children.Single(c => c.Kind == NodeKind.SmallFiles) is { Size: 350, FileCount: 3 }
              && analyzed.Root.Children.Single(c => c.Name == "sub").Children.Single() is { Kind: NodeKind.File, Name: "c.bin", Size: 3000 },
              "analyzer: totals, extensions in any case, small files merged");
    }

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

    Console.WriteLine("Free up space:");
    {
        const long G = 1L << 30;
        PlanStep S(string id, PlanRisk risk, long gb, bool back = false) => new(id, risk, PlanAction.Clean, id, "", gb * G) { ComesBack = back };
        var all = new[] { S("old", PlanRisk.Decide, 50), S("bin", PlanRisk.Review, 8), S("back", PlanRisk.Safe, 9, true), S("dl", PlanRisk.Review, 3), S("cache", PlanRisk.Safe, 4) };
        string Needed(long gb) => string.Join(",", SpacePlan.Build(all, gb * G) is var r ? r.Steps.Where(s => r.Needed.Contains(s.Id)).Select(s => s.Id) : []);
        Check(string.Join(",", SpacePlan.Build(all, G).Steps.Select(s => s.Id)) == "cache,back,bin,dl,old", "plan: safest first, returning caches after the lasting ones");
        Check(Needed(3) == "cache" && Needed(10) == "cache,back" && Needed(20) == "cache,back,bin" && Needed(24) == "cache,back,bin,dl" && Needed(30).EndsWith("old"),
              "plan: no riskier step while a safer one is enough");
        var same = new[] { S("a", PlanRisk.Review, 5), S("b", PlanRisk.Review, 4), S("c", PlanRisk.Review, 2) };
        Check(SpacePlan.Build(same, 6 * G).Needed.SetEquals(new[] { "a", "b" }) && SpacePlan.Build(same, 100 * G) is { Missing: var miss } && miss == 89 * G, "plan: what is missing to the goal");
        Check(SpacePlan.SuggestGb(500 * G, 20 * G) == 55 && SpacePlan.SuggestGb(500 * G, 400 * G) == 5 && SpacePlan.SuggestGb(8000 * G, 0) == 200, "plan: suggested goal");

        var years = DateTime.UtcNow.AddDays(-400);
        Mk(P("fs", "movie.MKV"), 5000, years); Mk(P("fs", "new.mkv"), 5000); Mk(P("fs", "small.mkv"), 10, years); Mk(P("fs", "data.db"), 5000, years);
        Mk(P("fs", "steamapps", "common", "game", "intro.mp4"), 5000, years); Mk(P("fs", "keep", "a.iso"), 5000, years); Mk(P("fs", "dl", "setup.exe"), 5000, years);
        var forgotten = SpacePlan.ForgottenFiles(P("fs"), DateTime.UtcNow, new[] { P("fs", "keep") }, new HashSet<string> { P("fs", "dl", "setup.exe") }, new(), default, 1000);
        Check(forgotten.Select(x => x.Name).SequenceEqual(new[] { "movie.MKV" }), "plan: old videos and archives, no games, exclusions or files counted before");

        Mk(P("plan", "cache", "x"), 60 << 20, old);
        var planCat = new CleanCategory { Id = "p1", Group = CleanGroup.Custom, Name = "Cache", Targets = { new CleanTarget { Directory = P("plan", "cache") } } };
        var warned = new CleanCategory { Id = "p2", Group = CleanGroup.Privacy, Name = "History", Warning = "!", Targets = { new CleanTarget { Directory = P("plan", "cache") } } };
        List<PlanStep> Plan(Dictionary<string, bool> sel, AdvisorMemory mem) =>
            SpacePlan.Find(root, 1, new CleanOptions(), sel, new[] { planCat, warned }, mem, () => [], false, new(), default);
        var comesBack = new AdvisorMemory();
        comesBack.Categories["p1"] = new CategoryMemory { CameBack = true, CameBackDays = 2, OutcomeUtc = DateTime.UtcNow };
        Check(Plan(new(), new()).Single() is { Id: "cache", Bytes: 60 << 20, Categories.Count: 1 } && Plan(new() { ["p1"] = false }, new()).Count == 0
              && Plan(new(), comesBack).Single() is { ComesBack: true }, "plan: only safe ticked categories, returning ones apart");
    }

    Console.WriteLine("Fast scan of NTFS drives:");
    if (!OperatingSystem.IsWindows() || !Admin.IsElevated) Console.WriteLine("  SKIP needs Windows and administrator rights (images are tested in Purgia.Recovery.NtfsTest)");
    else if (LocalDrives.Get(fresh: true).FirstOrDefault(d => root.StartsWith(d.Letter, StringComparison.OrdinalIgnoreCase)) is not { Format: "NTFS" } testDrive)
        Console.WriteLine("  SKIP the temporary folder is not on an NTFS drive");
    else
    {
        Mk(P("mft", "sub", "big.bin"), 300_000, old); Mk(P("mft", "small.txt"), 5); Mk(P("mft", "gone.bin"), 200_000);
        List<string> Seen()
        {
            if (MftIndex.TryOpen(testDrive.Name, out _, null, default) is not { } index || index.FindFolder(P("mft")) is not { } f) return ["index not available"];
            return index.Files(f, 0).Select(x => $"{x.Path}|{x.Length}|{x.LastWriteUtc:O}").Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        List<string> Walked() => SafeWalker.EnumerateFiles(P("mft")).Select(x => $"{x.Path}|{x.Length}|{x.LastWriteUtc:O}").Order(StringComparer.OrdinalIgnoreCase).ToList();
        var first = Seen();
        Check(first.SequenceEqual(Walked(), StringComparer.OrdinalIgnoreCase), $"files written a moment ago are there ({string.Join(", ", first.Take(3))})");
        if (MftIndex.TryOpen(testDrive.Name, out _, null, default, withLayout: true) is { } laidOut && laidOut.FindFolder(P("mft")) is { } mftFolder)
        {
            var bigName = laidOut.Names(mftFolder, n => laidOut.Name(n).SequenceEqual("big.bin"), null, default).Single();
            var bigExtents = Defragmenter.GetExtents(P("mft", "sub", "big.bin"));
            Check(laidOut.Layout(bigName).Fragments == Defragmenter.CountFragments(bigExtents) && laidOut.Layout(bigName).Start == bigExtents.Where(e => e.Lcn >= 0).Min(e => e.Lcn)
                  && laidOut.Layout(bigName).Clusters == bigExtents.Where(e => e.Lcn >= 0).Sum(e => e.Length), "place on the disk is the one Windows reports");
        }
        else Check(false, "index with the place of files");
        File.Delete(P("mft", "gone.bin"));
        Check(Seen().SequenceEqual(Walked(), StringComparer.OrdinalIgnoreCase), "a deleted file is gone right away");
    }
    Check(!MftIndex.IsWorthIt(P("a", "b", "c", "d")) && MftIndex.IsWorthIt(Path.GetPathRoot(root)!), "small folders are read the normal way");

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

    Console.WriteLine("Recommendations:");
    {
        const long gb = 1L << 30;
        var adv0 = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        var ok = new AdviceInputs { SystemTotalBytes = 500 * gb, SystemFreeBytes = 250 * gb, WorstDiskLevel = 0, StartupEnabled = 4, Elevated = true };

        Check(Advisor.Evaluate(ok, new(), adv0) is { Items.Count: 0, Hidden: 0, Note: "" }, "healthy PC -> nothing to do");
        Check(Advisor.Evaluate(new AdviceInputs(), new(), adv0).Items.Count == 0, "nothing measured -> no made-up advice");

        // learning how fast a cache comes back
        var mem = new AdvisorMemory();
        mem.RecordClean("teams", 6 * gb, 6 * gb, adv0);
        Check(!mem.Observe("teams", 2 * gb, adv0.AddDays(2)) && mem.CameBackIn("teams", adv0.AddDays(2)) is null, "a third back after two days -> too early to say");
        Check(mem.Observe("teams", 5 * gb, adv0.AddDays(5)) && mem.CameBackIn("teams", adv0.AddDays(5)) is 5, "back within a week -> learned");
        Check(mem.CameBackIn("teams", adv0.AddDays(5 + 91)) is null, "an old observation expires");
        mem.RecordClean("teams", 5 * gb, 5 * gb, adv0.AddDays(6));
        Check(mem.Observe("teams", gb, adv0.AddDays(16)) && mem.CameBackIn("teams", adv0.AddDays(16)) is null, "stays small after the next cleanup -> unlearned");
        mem.RecordClean("npm", 4 * gb, 4 * gb, adv0);
        Check(mem.Observe("npm", 4 * gb, adv0.AddDays(40)) && mem.CameBackIn("npm", adv0.AddDays(40)) is null, "full again after 40 unobserved days -> not called fast");
        mem.RecordClean("chrome", 3 * gb, gb, adv0);
        Check(!mem.Observe("chrome", 2 * gb, adv0.AddDays(1)), "files in use that stayed do not count as coming back");
        mem.RecordClean("tiny", 10 << 20, 10 << 20, adv0);
        Check(!mem.Categories.ContainsKey("tiny"), "tiny cleanups teach nothing");

        // what is counted in the recommendation
        var learned = new AdvisorMemory();
        learned.RecordClean("teams", 6 * gb, 6 * gb, adv0);
        learned.Observe("teams", 6 * gb, adv0.AddDays(3));
        var low = ok with
        {
            SystemFreeBytes = 40 * gb, DaysUntilFull = 9, BytesPerDay = -2.1 * gb, RecycleBinBytes = 2 * gb, Elevated = false,
            Junk = new AdviceJunk[] { new("teams", "Teams – cache", 6 * gb), new("temp", "Temp", 3 * gb), new("wu", "Windows Update", 4 * gb, NeedsAdmin: true) },
        };
        var lowRep = Advisor.Evaluate(low, learned, adv0.AddDays(4));
        Check(lowRep.Items[0] is { Id: "space", Severity: AdviceSeverity.Warning, Action: AdviceAction.Cleaner } sp && sp.Bytes == 5 * gb
              && sp.Title.Contains("9 days") && sp.Reason.Contains("administrator") && lowRep.Note.Contains("Teams"),
              "promises only what stays free and can be deleted; explains the rest");
        Check(Advisor.Evaluate(ok with { Junk = new AdviceJunk[] { new("teams", "Teams – cache", 6 * gb) } }, learned, adv0.AddDays(4)) is { Items.Count: 0, Note.Length: > 0 },
              "only a cache that comes back -> cleaning is not recommended");
        Check(Advisor.Evaluate(ok with { SystemFreeBytes = 20 * gb }, new(), adv0).Items[0] is { Action: AdviceAction.Analyzer, Target: "C:\\" }, "full drive without junk -> analyzer");

        // one card: the score and the stepsV must never contradict each otherV
        int combosV = 0, wrongV = 0;
        foreach (var freeV in new long[] { 10, 40, 80, 250 })
        foreach (var fullV in new double?[] { null, 3, 20, 90 })
        foreach (var junkGb in new long[] { 0, 2, 8 })
        foreach (var fastV in new[] { false, true })
        foreach (var stV in new int?[] { null, 8, 9, 20 })
        foreach (var diskV in new int?[] { null, 0, 1, 2 })
        foreach (var appsV in new int?[] { null, 2, 3, 11 })
        foreach (var otherV in new[] { Array.Empty<string>(), new[] { "D:" } })
        {
            var inpV = new AdviceInputs
            {
                SystemTotalBytes = 500 * gb, SystemFreeBytes = freeV * gb, DaysUntilFull = fullV, BytesPerDay = fullV is null ? null : -gb, StartupEnabled = stV,
                WorstDiskLevel = diskV, OutdatedApps = appsV, OtherLowDrives = otherV, Junk = new AdviceJunk[] { new(fastV ? "teams" : "temp", "X", junkGb * gb) },
            };
            var stepsV = Advisor.Evaluate(inpV, learned, adv0.AddDays(4)).Items;
            var healthV = HealthScore.Evaluate(inpV, learned, adv0.AddDays(4));
            combosV++;
            if ((healthV.Score < 100) != (stepsV.Count > 0) || healthV.Items.Any(x => x.Level is HealthLevel.Warning or HealthLevel.Bad) != (stepsV.Count > 0)) wrongV++;
        }
        Check(wrongV == 0, $"score below 100 exactly when a step is recommended ({combosV} states, {wrongV} contradictions)");

        // feedback
        var fb = new AdvisorMemory();
        var many = ok with { StartupEnabled = 12, OutdatedApps = 5 };
        Check(Advisor.Evaluate(many, fb, adv0).Items.Select(a => a.Id).SequenceEqual(new[] { "startup", "updates" }), "order by priority");
        fb.Dismiss("startup", AdviceSeverity.Info, adv0);
        Check(Advisor.Evaluate(many, fb, adv0.AddDays(6)) is { Hidden: 1, Items: [{ Id: "updates" }] }, "Not now hides for a week");
        Check(Advisor.Evaluate(many, fb, adv0.AddDays(8)).Items.Select(a => a.Id).SequenceEqual(new[] { "updates", "startup" }), "then it returns lower");
        Check(Advisor.Evaluate(many with { StartupEnabled = 20 }, fb, adv0.AddDays(1)).Items[0].Id == "startup", "a problem that got worse is shown again early");
        fb.Dismiss("startup", AdviceSeverity.Info, adv0.AddDays(8));
        Check(fb.IsHidden("startup", AdviceSeverity.Info, adv0.AddDays(30)) && !fb.IsHidden("startup", AdviceSeverity.Info, adv0.AddDays(39)), "the second time for a month");
        fb.Accept("startup");
        Check(!fb.IsHidden("startup", AdviceSeverity.Info, adv0.AddDays(9)) && Advisor.Evaluate(many, fb, adv0.AddDays(9)).Items[0].Id == "startup", "accepting brings it back up");
        for (int rep = 0; rep < 5; rep++) fb.Dismiss("disk", AdviceSeverity.Critical, adv0);
        Check(Advisor.Evaluate(many with { WorstDiskLevel = 2, SystemFreeBytes = gb }, fb, adv0).Items[0] is { Id: "disk", CanDismiss: false }, "a failing disk cannot be silenced and comes first");

        // real cleanup -> file on disk
        var oldPath = AdvisorStore.FilePath;
        AdvisorStore.FilePath = P("advisor", "advisor.json");
        CleanEngine.Cleaned += AdvisorStore.OnCleaned;
        try
        {
            Mk(P("advcache", "big.bin"), 101 << 20);
            var cat = new CleanCategory { Id = "adv", Group = CleanGroup.Apps, Name = "Adv", Targets = { new CleanTarget { Directory = P("advcache") } } };
            CleanEngine.Clean(CleanEngine.Scan(cat, new()), new());
            Check(AdvisorStore.Load().Categories.TryGetValue("adv", out var cm) && cm.FreedBytes == 101L << 20 && cm.CleanedUtc is not null, "a cleanup is remembered in advisor.json");
            Mk(P("advcache", "big.bin"), 101 << 20);
            AdvisorStore.Observe(new[] { ("adv", CleanEngine.Scan(cat, new()).TotalBytes) });
            Check(AdvisorStore.Load().CameBackIn("adv", DateTime.UtcNow) is not null, "the next analysis notices it is back");
            Parallel.For(0, 20, rep => AdvisorStore.Update(m => m.Accept("x")));
            Check(AdvisorStore.Load().Feedback["x"].Accepted == 20, "parallel updates are not lost");
            File.WriteAllText(AdvisorStore.FilePath, "{broken");
            Check(AdvisorStore.Load().Categories.Count == 0, "a corrupted file starts again");
            AdvisorStore.Forget();
            AdvisorStore.Learn = false;
            CleanEngine.Clean(CleanEngine.Scan(cat, new()), new());
            Check(!File.Exists(AdvisorStore.FilePath), "learning off -> nothing is written");
        }
        finally { AdvisorStore.Learn = true; CleanEngine.Cleaned -= AdvisorStore.OnCleaned; AdvisorStore.FilePath = oldPath; }
    }

    Console.WriteLine("File carving:");
    static byte[] Be32(long v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
    static byte[] Le32(long v) => new[] { (byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24) };
    static byte[] Cat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
    static byte[] Ascii(string t) => System.Text.Encoding.ASCII.GetBytes(t);
    var junk = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7 + 13)).ToArray();
    void Carve(string name, byte[] file, string ext, long? expected = null)
    {
        var hit = Purgia.Core.Recovery.CarveFormats.TryCarve(Purgia.Core.Recovery.CarveReader.FromBytes(Cat(file, junk)));
        bool head = Purgia.Core.Recovery.CarveFormats.LooksLikeHeader(Cat(file, junk).AsSpan(0, 32));
        Check(head && hit is { } h && h.Extension == ext && h.Length == (expected ?? file.Length),
            $"{name} → .{ext}, {expected ?? file.Length} B (got {(hit is { } x ? $".{x.Extension}, {x.Length} B" : "nothing")})");
    }

    static uint Crc(byte[] b)
    {
        uint c = 0xFFFFFFFF;
        foreach (var x in b) { c ^= x; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1; }
        return c ^ 0xFFFFFFFF;
    }
    byte[] PngChunk(string type, byte[] data) => Cat(Be32(data.Length), Ascii(type), data, Be32(Crc(Cat(Ascii(type), data))));
    Carve("PNG", Cat(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A },
        PngChunk("IHDR", new byte[13]), PngChunk("IDAT", new byte[300]), PngChunk("IEND", Array.Empty<byte>())), "png");

    var jpeg = Cat(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 16 }, Ascii("JFIF\0"), new byte[9],
        new byte[] { 0xFF, 0xE1, 0, 12 }, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9, 0, 0, 0, 0, 0, 0 }, // embedded thumbnail markers inside APP1
        new byte[] { 0xFF, 0xC0, 0, 11 }, new byte[9],
        new byte[] { 0xFF, 0xDA, 0, 8 }, new byte[6],
        new byte[] { 1, 2, 0xFF, 0x00, 3, 0xFF, 0xD3, 4, 5 },
        new byte[] { 0xFF, 0xD9 });
    Carve("JPEG (thumbnail + byte stuffing + RST)", jpeg, "jpg");

    var gif = Cat(Ascii("GIF89a"), new byte[] { 1, 0, 1, 0, 0x80, 0, 0 }, new byte[6],
        new byte[] { 0x21, 0xF9, 4, 0, 0, 0, 0, 0 },
        new byte[] { 0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x4C, 0x01, 0 }, new byte[] { 0x3B });
    Carve("GIF", gif, "gif");

    var bmpFile = Cat(Ascii("BM"), Le32(54 + 12), new byte[4], Le32(54), Le32(40), Le32(2), Le32(2), new byte[] { 1, 0, 24, 0 }, new byte[24], new byte[12]);
    Carve("BMP", bmpFile, "bmp");

    var pdf = Ascii("%PDF-1.7\n1 0 obj\n<<>>\nendobj\ntrailer\n<<>>\n%%EOF\n2 0 obj\n<<>>\nendobj\n%%EOF\r\n");
    Carve("PDF with an incremental update", pdf, "pdf");

    byte[] MakeZip(params string[] names)
    {
        using var ms = new MemoryStream();
        using (var z = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
            foreach (var n in names) { using var w = new StreamWriter(z.CreateEntry(n).Open()); w.Write("content of " + n); }
        return ms.ToArray();
    }
    byte[] MakeZipWith(params (string Name, string Text)[] parts)
    {
        using var ms = new MemoryStream();
        using (var z = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
            foreach (var (n, t) in parts) { using var w = new StreamWriter(z.CreateEntry(n).Open()); w.Write(t); }
        return ms.ToArray();
    }
    Carve("DOCX", MakeZip("[Content_Types].xml", "word/document.xml"), "docx");
    Carve("XLSX", MakeZip("[Content_Types].xml", "xl/workbook.xml"), "xlsx");
    Carve("ZIP", MakeZip("a.txt", "b/c.txt"), "zip");

    var wav = Cat(Ascii("RIFF"), Le32(4 + 8 + 16 + 8 + 100), Ascii("WAVE"), Ascii("fmt "), Le32(16), new byte[16], Ascii("data"), Le32(100), new byte[100]);
    Carve("WAV", wav, "wav");

    var mp4 = Cat(Be32(24), Ascii("ftypisom"), new byte[4], Ascii("isomiso2"),
        Be32(16), Ascii("moov"), new byte[8], Be32(208), Ascii("mdat"), new byte[200]);
    Carve("MP4 (ftyp + moov + mdat)", mp4, "mp4");

    // MP3: ID3v2.3 tag, 10 MPEG1 Layer III frames (128 kbps, 44.1 kHz = 417 B) and an ID3v1 tag
    var frame = Cat(new byte[] { 0xFF, 0xFB, 0x90, 0x00 }, new byte[413]);
    Carve("MP3 (ID3v2 + frames + ID3v1)", Cat(Ascii("ID3"), new byte[] { 3, 0, 0, 0, 0, 0, 20 }, new byte[20],
        Cat(Enumerable.Repeat(frame, 10).ToArray()), Ascii("TAG"), new byte[125]), "mp3");
    Check(Purgia.Core.Recovery.CarveFormats.TryCarve(Purgia.Core.Recovery.CarveReader.FromBytes(Cat(Ascii("ID3"), new byte[] { 3, 0, 0, 0, 0, 0, 0 }, frame, frame, junk))) is null,
        "MP3 with too few frames is rejected");

    byte[] RarBlock(byte[] header, byte[]? data = null)
    {
        var size = new[] { (byte)header.Length }; // < 128 - one byte vint
        return Cat(Le32(Crc(Cat(size, header))), size, header, data ?? Array.Empty<byte>());
    }
    Carve("RAR5", Cat(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00 },
        RarBlock(new byte[] { 1, 0, 0 }), RarBlock(new byte[] { 2, 2, 50, 0, 0, 0, 0, 0 }, new byte[50]), RarBlock(new byte[] { 5, 0, 0 })), "rar");

    byte[] Rar4Block(byte type, ushort flags, byte[] rest, byte[]? data = null)
    {
        var body = Cat(new[] { type, (byte)flags, (byte)(flags >> 8) }, new[] { (byte)(rest.Length + 7), (byte)((rest.Length + 7) >> 8) }, rest);
        uint c = Crc(body) & 0xFFFF;
        return Cat(new[] { (byte)c, (byte)(c >> 8) }, body, data ?? Array.Empty<byte>());
    }
    var rar4File = Cat(Le32(20), Le32(20), new byte[] { 2 }, new byte[8], new byte[] { 29, 0x30 }, new byte[] { 4, 0 }, new byte[4], Ascii("a.tx"));
    Carve("RAR4", Cat(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00 }, Rar4Block(0x73, 0, new byte[6]),
        Rar4Block(0x74, 0x8000, rar4File, new byte[20]), new byte[] { 0xC4, 0x3D, 0x7B, 0x00, 0x40, 0x07, 0x00 }), "rar");

    byte[] SqliteDb(int counter, int validFor)
    {
        var db = new byte[1536];
        Ascii("SQLite format 3\0").CopyTo(db, 0);
        db[16] = 2; db[17] = 0; // 512 B pages
        Be32(counter).CopyTo(db, 24);
        Be32(3).CopyTo(db, 28);
        Be32(validFor).CopyTo(db, 92);
        return db;
    }
    Carve("SQLite (page count from the header)", SqliteDb(5, 5), "sqlite");
    Check(Purgia.Core.Recovery.CarveFormats.TryCarve(Purgia.Core.Recovery.CarveReader.FromBytes(Cat(SqliteDb(5, 4), junk))) is null,
        "SQLite with a stale page count is not guessed");

    var psd = Cat(Ascii("8BPS"), new byte[] { 0, 1 }, new byte[6], new byte[] { 0, 3 }, Be32(2), Be32(3), new byte[] { 0, 8, 0, 3 },
        Be32(0), Be32(4), new byte[4], Be32(0), new byte[] { 0, 1 }, Cat(Enumerable.Repeat(new byte[] { 0, 3 }, 6).ToArray()), new byte[18]);
    Carve("PSD (RLE image data)", psd, "psd");

    static byte[] Le16(int v) => new[] { (byte)v, (byte)(v >> 8) };
    byte[] TiffEntry(int tag, int type, long count, long value) => Cat(Le16(tag), Le16(type), Le32(count), Le32(value));
    byte[] MakeTiff(bool withMake) => withMake
        ? Cat(Ascii("II"), Le16(42), Le32(8), Le16(5),
            TiffEntry(0x0100, 3, 1, 4), TiffEntry(0x0101, 3, 1, 4), TiffEntry(0x010F, 2, 6, 74),
            TiffEntry(0x0111, 4, 1, 80), TiffEntry(0x0117, 4, 1, 64), Le32(0), Ascii("NIKON\0"), new byte[64])
        : Cat(Ascii("II"), Le16(42), Le32(8), Le16(4),
            TiffEntry(0x0100, 3, 1, 4), TiffEntry(0x0101, 3, 1, 4), TiffEntry(0x0111, 4, 1, 62), TiffEntry(0x0117, 4, 1, 64), Le32(0), new byte[64]);
    Carve("NEF (TIFF with Make NIKON)", MakeTiff(true), "nef");
    Carve("TIFF (strips)", MakeTiff(false), "tif");

    Console.WriteLine("Unsaved work, rescue imaging:");
    string R(params string[] p) => Path.Combine(new[] { root, "uw", "roaming" }.Concat(p).ToArray());
    string Lc(params string[] p) => Path.Combine(new[] { root, "uw", "local" }.Concat(p).ToArray());
    Mk(R("Microsoft", "Word", "AutoRecovery save of Thesis.asd"), 3000);
    Mk(R("Microsoft", "Excel", "Budget12345", "Budget((Autosaved-1)).xlsb"), 2000);
    Mk(R("Microsoft", "Excel", "XLSTART", "PERSONAL.XLSB"), 2000);
    var tabDir = Lc("Packages", "Microsoft.WindowsNotepad_8wekyb3d8bbwe", "LocalState", "TabState");
    Directory.CreateDirectory(tabDir);
    File.WriteAllBytes(Path.Combine(tabDir, "a1b2.bin"), Cat(Ascii("NP"), new byte[] { 0, 1, 5, 0x83, 0x1A }, System.Text.Encoding.Unicode.GetBytes("Shopping list\r\nmilk\r\nbread"), new byte[] { 1, 0, 0, 0, 0x9A, 0x11 }));
    File.WriteAllBytes(Path.Combine(tabDir, "a1b2.0.bin"), Cat(Ascii("NP"), new byte[20]));
    Directory.CreateDirectory(R("Code", "Backups", "123", "untitled"));
    File.WriteAllText(R("Code", "Backups", "123", "untitled", "-7f3a"), "untitled:Untitled-1 {\"typeId\":\"\"}\nconsole.log('rescued');");
    var unsaved = Purgia.Core.Recovery.UnsavedWork.Find(Path.Combine(root, "uw", "roaming"), Path.Combine(root, "uw", "local"), Path.Combine(root, "uw", "docs"), default);
    var tab = unsaved.FirstOrDefault(u => u.IsNotepadTab);
    var code = unsaved.FirstOrDefault(u => u.App == "VS Code");
    Check(unsaved.Count == 4 && unsaved.Any(u => u.App == "Word") && unsaved.Any(u => u.App == "Excel" && u.Path.EndsWith(".xlsb"))
          && !unsaved.Any(u => u.Path.Contains("XLSTART")) && tab is { SuggestedName: "Shopping list.txt" } && code is { SuggestedName: "Untitled-1.txt" },
          $"unsaved work: Office AutoRecover, Notepad tab, VS Code backup, macro workbook skipped (got {string.Join(", ", unsaved.Select(u => u.App + ":" + u.SuggestedName))})");
    var outDir = P("uw", "out");
    var tabFile = tab is null ? "" : Purgia.Core.Recovery.UnsavedWork.Restore(tab, outDir);
    var codeFile = code is null ? "" : Purgia.Core.Recovery.UnsavedWork.Restore(code, outDir);
    Check(File.Exists(tabFile) && File.ReadAllText(tabFile).Replace("\r", "") == "Shopping list\nmilk\nbread" && File.ReadAllText(codeFile) == "console.log('rescued');",
          "unsaved work restored: Notepad text extracted, editor header removed");
    Directory.CreateDirectory(P("uw", "evil", "Code", "Backups", "1", "file"));
    File.WriteAllText(P("uw", "evil", "Code", "Backups", "1", "file", "abc"), "vscode-remote://ssh/home/a/..%2F..%2Foutside.bat {}\nhello");
    var evil = Purgia.Core.Recovery.UnsavedWork.Find(P("uw", "evil"), P("uw", "none"), P("uw", "none"), default).Single();
    var evilFile = Purgia.Core.Recovery.UnsavedWork.Restore(evil, outDir);
    var evilDirect = Purgia.Core.Recovery.UnsavedWork.Restore(evil with { SuggestedName = "../../up.txt" }, outDir);
    Check(evil is { SuggestedName: "outside.bat", IsText: true } && Path.GetDirectoryName(evilFile) == outDir && Path.GetDirectoryName(evilDirect) == outDir,
          "unsaved work: a name with folders in it stays inside the chosen folder");

    var source = new byte[20 << 20];
    new Random(7).NextBytes(source);
    var badStart = 5L << 20;
    int flakyHits = 0;
    int SimRead(long off, Span<byte> dst)
    {
        long end = off + dst.Length;
        if (off < badStart + 3 * 512 && end > badStart) return -1;                    // 3 dead sectors
        if (off <= (12L << 20) && end > (12L << 20) && dst.Length > 512) return -1;      // a slow area that reads one sector at a time
        if (off == (12L << 20) && flakyHits++ == 0) return -1;                          // fails once, then reads
        int n = (int)Math.Min(dst.Length, source.Length - off);
        source.AsSpan((int)off, n).CopyTo(dst);
        return n;
    }
    using var rescued = new MemoryStream();
    var ipr = new Purgia.Core.Recovery.ImageProgress();
    var badRanges = Purgia.Core.Recovery.ImageRescue.Copy(SimRead, source.Length, 512, rescued, ipr, default);
    var img = rescued.ToArray();
    var expectedImg = (byte[])source.Clone();
    Array.Clear(expectedImg, (int)badStart, 3 * 512);
    Check(badRanges.Count == 1 && badRanges[0] == (badStart, 3 * 512) && ipr.BadSectors == 3 && img.AsSpan().SequenceEqual(expectedImg),
          "rescue imaging: bad area skipped then read sector by sector, flaky sector retried, only dead sectors zeroed");
    int goneReads = 0;
    using var goneImage = new MemoryStream();
    var goneRanges = Purgia.Core.Recovery.ImageRescue.Copy((off, dst) =>
    {
        goneReads++;
        if (off >= 8L << 20) return Purgia.Core.Recovery.ImageRescue.Gone;
        source.AsSpan((int)off, dst.Length).CopyTo(dst);
        return dst.Length;
    }, 1L << 30, 512, goneImage, new Purgia.Core.Recovery.ImageProgress(), default);
    Check(goneReads < 20 && goneImage.Length == 1L << 30 && goneRanges.Count == 1 && goneRanges[0] == (8L << 20, (1L << 30) - (8L << 20)),
          $"rescue imaging: a drive that is gone is not asked forever ({goneReads} reads)");
    Check(Purgia.Core.Recovery.RecoveryTarget.IsOnSource("D:", @"D:\Saved", null) && !Purgia.Core.Recovery.RecoveryTarget.IsOnSource("D:", @"E:\Saved", null)
          && Purgia.Core.Recovery.RecoveryTarget.IsOnSource(@"\\.\PhysicalDrive1@1048576", @"E:\Saved", new[] { 0, 1 })
          && !Purgia.Core.Recovery.RecoveryTarget.IsOnSource(@"\\.\PhysicalDrive1@1048576", @"E:\Saved", new[] { 10 })
          && Purgia.Core.Recovery.RecoveryTarget.IsOnSource(@"\\.\PhysicalDrive1@1048576", @"E:\Saved", null)
          && !Purgia.Core.Recovery.RecoveryTarget.IsOnSource(@"\\.\PhysicalDrive1@1048576", @"\\nas\share", null)
          && !Purgia.Core.Recovery.RecoveryTarget.IsOnSource(@"E:\old.img", @"E:\Saved", new[] { 0 }), "recovery: saving to the searched disk is noticed, also for a lost partition");

    Console.WriteLine("Driver updates:");
    var drvUpdates = Purgia.Core.SystemTools.DriverUpdates.ParseUpdates("""
        [{"Id":"6f1a","Title":"Intel - Display - 31.0.101.5590","Manufacturer":"Intel","Model":"Intel(R) Iris(R) Xe","Class":"Display","Date":"2024-06-12T00:00:00.0000000","Size":512000000}]
        """);
    var single = Purgia.Core.SystemTools.DriverUpdates.ParseUpdates("""{"Id":"aa","Title":"Realtek - Net","Manufacturer":"Realtek","Model":"","Class":"Net","Date":"","Size":1000}""");
    var drvInstalled = Purgia.Core.SystemTools.DriverUpdates.ParseInstalled("""
        [{"Device":"Old Scanner","Class":"Image","Manufacturer":"Acme","Version":"1.0","Date":"2015-03-01T00:00:00.0000000Z","Signed":false,"Inf":"oem5.inf"},
         {"Device":"Wi-Fi","Class":"Net","Manufacturer":"Intel","Version":"23.0","Date":"2026-05-01T00:00:00.0000000Z","Signed":true,"Inf":"oem9.inf"}]
        """);
    var (drvResults, drvReboot) = Purgia.Core.SystemTools.DriverUpdates.ParseInstallResult("Downloading 2 driver(s)...\nInstalling...\n{\"Results\":[{\"Id\":\"6f1a\",\"Code\":2},{\"Id\":\"aa\",\"Code\":4}],\"Reboot\":true}");
    Check(drvUpdates is [{ Class: "Display", Size: 512000000, Date.Year: 2024 }] && single is [{ Date: null }]
          && drvInstalled.Count == 2 && drvInstalled.First(d => d.Device == "Old Scanner") is { Signed: false, AgeYears: > 10 }
          && drvResults.Count == 2 && drvResults[0].Succeeded && !drvResults[1].Succeeded && drvReboot,
          "Windows Update driver list, installed drivers and install results parsed");

    Console.WriteLine("Move to another drive, compression:");
    var game = P("mv", "Game");
    Mk(Path.Combine(game, "game.exe"), 50_000, fill: 3);
    Mk(Path.Combine(game, "data", "level1.pak"), 120_000, fill: 4);
    Mk(Path.Combine(game, "data", "readme.txt"), 500, fill: 5);
    File.SetAttributes(Path.Combine(game, "data", "readme.txt"), FileAttributes.ReadOnly);
    var store = P("mv2");
    Directory.CreateDirectory(store);
    var movedGame = Purgia.Core.IO.FolderMover.Move(game, store, null, null, default, allowSameDrive: true);
    var gameDir = new DirectoryInfo(game);
    Check(movedGame.Size == 170_500 && Directory.Exists(Path.Combine(store, "Game")) && (gameDir.Attributes & FileAttributes.ReparsePoint) != 0
          && File.ReadAllBytes(Path.Combine(game, "data", "level1.pak")).Length == 120_000 && !Directory.Exists(game + ".purgia-moving"),
          "folder moved to the other drive, the old path is a link and still works, the original is gone");
    Check(Purgia.Core.IO.FolderMover.Refusal(game, P("mv3"), allowSameDrive: true) is { } again && again.Contains("link")
          && Purgia.Core.IO.FolderMover.Refusal(P("mv2"), P("mv2", "Game"), allowSameDrive: true) is not null,
          "a link is not moved again, the target cannot be inside the folder");
    File.SetAttributes(Path.Combine(store, "Game", "data", "readme.txt"), FileAttributes.Normal);
    Purgia.Core.IO.FolderMover.MoveBack(movedGame, null, default);
    Check((new DirectoryInfo(game).Attributes & FileAttributes.ReparsePoint) == 0 && File.Exists(Path.Combine(game, "game.exe"))
          && new FileInfo(Path.Combine(game, "data", "level1.pak")).Length == 120_000 && !Directory.Exists(Path.Combine(store, "Game")),
          "folder moved back, the link replaced by the real folder");

    // a program writes into the folder while it is being copied
    File.WriteAllText(Path.Combine(game, "save.dat"), "old");
    string? moveError = null;
    try
    {
        Purgia.Core.IO.FolderMover.Move(game, store, null, l => { if (l.StartsWith("Checking")) File.WriteAllText(Path.Combine(game, "save.dat"), "new"); }, default, allowSameDrive: true);
    }
    catch (IOException ex) { moveError = ex.Message; }
    Check(moveError?.Contains("save.dat") == true && File.ReadAllText(Path.Combine(game, "save.dat")) == "new" && new DirectoryInfo(game).LinkTarget is null
          && !Directory.Exists(Path.Combine(store, "Game")) && !Directory.Exists(game + ".purgia-moving"), "a file changed during the move is not lost, the folder stays where it was");
    var movedAgain = Purgia.Core.IO.FolderMover.Move(game, store, null, null, default, allowSameDrive: true);
    moveError = null;
    try { Purgia.Core.IO.FolderMover.MoveBack(movedAgain, new Instantly(p => { if (p.Done == p.Total) File.WriteAllText(Path.Combine(store, "Game", "save.dat"), "NEW"); }), default); }
    catch (IOException ex) { moveError = ex.Message; }
    Check(moveError?.Contains("save.dat") == true && File.ReadAllText(Path.Combine(game, "save.dat")) == "NEW" && new DirectoryInfo(game).LinkTarget is not null
          && !Directory.Exists(game + ".purgia-returning"), "a file changed while moving back is not lost, the link still works");
    Purgia.Core.IO.FolderMover.MoveBack(movedAgain, null, default);
    Check(new DirectoryInfo(game).LinkTarget is null && File.ReadAllText(Path.Combine(game, "save.dat")) == "NEW" && !Directory.EnumerateFileSystemEntries(store).Any(), "the next try moves it back");

    var cf = P("compress");
    File.WriteAllText(Path.Combine(Directory.CreateDirectory(cf).FullName, "log.txt"), string.Concat(Enumerable.Repeat("2026-12-06 INFO everything is fine\n", 4000)));
    Mk(Path.Combine(cf, "photo.jpg"), 100_000);
    var est = Purgia.Core.Analysis.FolderCompression.Estimate(cf, default);
    Check(est.Files == 2 && est.Savings > 100_000 && est.EstimatedOnDisk >= 100_000
          && Purgia.Core.Analysis.FolderCompression.Refusal(Path.GetPathRoot(cf)!) is not null,
          $"compression estimate: text shrinks, JPEG counted as is, whole drive refused (saves {est.Savings:N0} B)");

    Console.WriteLine("File repair, downloads tidy, photo privacy:");
    var longJpeg = Cat(jpeg[..^2], Enumerable.Range(0, 200).Select(i => (byte)(i % 200 + 1)).ToArray(), new byte[] { 0xFF, 0xD9 });
    var fixedJpeg = Purgia.Core.Recovery.FileRepair.Repair(longJpeg[..^60]); // cut inside the image data
    Check(Purgia.Core.Recovery.FileRepair.Repair(longJpeg) is null && fixedJpeg is { } fj && fj.Data[^2] == 0xFF && fj.Data[^1] == 0xD9
          && Purgia.Core.Recovery.CarveFormats.TryCarve(Purgia.Core.Recovery.CarveReader.FromBytes(fj.Data)) is { Extension: "jpg" },
          "cut-off JPEG gets a proper end, a complete one is left alone");

    byte[] MakePng(int w, int h)
    {
        var raw = new byte[h * (1 + w * 3)];
        for (int y = 0; y < h; y++) for (int x = 0; x < w * 3; x++) raw[y * (1 + w * 3) + 1 + x] = (byte)((x * 7 + y * 13) ^ (x * x * y % 251));
        using var zs = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(zs, System.IO.Compression.CompressionLevel.Optimal, true)) z.Write(raw);
        var ihdr = Cat(Be32(w), Be32(h), new byte[] { 8, 2, 0, 0, 0 });
        return Cat(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, PngChunk("IHDR", ihdr), PngChunk("IDAT", zs.ToArray()), PngChunk("IEND", Array.Empty<byte>()));
    }
    var fullPng = MakePng(64, 64);
    var fixedPng = Purgia.Core.Recovery.FileRepair.Repair(fullPng[..(fullPng.Length / 2)]);
    Check(Purgia.Core.Recovery.FileRepair.Repair(fullPng) is null && fixedPng is { } fp
          && Purgia.Core.Recovery.CarveFormats.TryCarve(Purgia.Core.Recovery.CarveReader.FromBytes(fp.Data)) is { Extension: "png" } && fp.Message.Contains("of 64 rows"),
          "cut-off PNG is re-encoded with the surviving rows " + fixedPng?.Message);

    var docx = MakeZip("[Content_Types].xml", "word/document.xml", "word/styles.xml", "docProps/core.xml");
    var fixedZip = Purgia.Core.Recovery.FileRepair.Repair(docx[..(docx.Length - 60)]); // central directory gone
    int rebuiltEntries = -1;
    if (fixedZip is { } fz) using (var za = new System.IO.Compression.ZipArchive(new MemoryStream(fz.Data))) rebuiltEntries = za.Entries.Count;
    Check(Purgia.Core.Recovery.FileRepair.Repair(docx) is null && rebuiltEntries == 4, "document without its central directory is rebuilt from intact parts");

    Check(Purgia.Core.Analysis.DownloadsTidy.Words("VSCodeUserSetup-x64-1.95.2").SetEquals(new[] { "vs", "code" })
          && Purgia.Core.Analysis.DownloadsTidy.MatchInstalled(new[] { "Microsoft Visual Studio Code" },
              new[] { ("Microsoft Visual C++ 2015 Redistributable", Purgia.Core.Analysis.DownloadsTidy.Words("Microsoft Visual C++ 2015 Redistributable")),
                      ("Microsoft Visual Studio Code (User)", Purgia.Core.Analysis.DownloadsTidy.Words("Microsoft Visual Studio Code (User)")) }) == "Microsoft Visual Studio Code (User)",
          "installer name matching (all words must match)");
    var dl = P("dl");
    var dlOld = DateTime.UtcNow.AddDays(-5);
    Mk(Path.Combine(dl, "DiscordSetup.exe"), 3000, dlOld);
    Mk(Path.Combine(dl, "UnknownToolSetup.exe"), 3000, dlOld);
    Mk(Path.Combine(dl, "movie.mp4.crdownload"), 5000, dlOld);
    Mk(Path.Combine(dl, "report.pdf"), 4000, fill: 5);
    Mk(Path.Combine(dl, "report (1).pdf"), 4000, fill: 5);
    Mk(Path.Combine(dl, "notes (2).txt"), 100, fill: 1);
    File.WriteAllBytes(Path.Combine(dl, "photos.zip"), MakeZip("a.txt", "sub/b.txt"));
    foreach (var e in new[] { "a.txt", Path.Combine("sub", "b.txt") })
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dl, "photos", e))!);
        File.WriteAllText(Path.Combine(dl, "photos", e), "content of " + e.Replace('\\', '/'));
    }
    var tidy = Purgia.Core.Analysis.DownloadsTidy.Find(dl, new[] { "Discord", "Google Chrome" }, default);
    string? Why(string name) => tidy.FirstOrDefault(t => Path.GetFileName(t.Path) == name)?.Reason.ToString();
    Check(tidy.Count == 4 && Why("DiscordSetup.exe") == "InstallerOfInstalledApp" && Why("photos.zip") == "AlreadyExtracted"
          && Why("report (1).pdf") == "DownloadedTwice" && Why("movie.mp4.crdownload") == "UnfinishedDownload",
          $"downloads tidy: installer, extracted archive, downloaded twice, unfinished (got {string.Join(", ", tidy.Select(t => Path.GetFileName(t.Path) + "=" + t.Reason))})");

    Mk(Path.Combine(dl, "Tool", "Discord.exe"), 3000, dlOld);
    Mk(Path.Combine(dl, "Tool", "tool.dll"), 100, dlOld);
    Mk(Path.Combine(dl, "Tool", "DiscordSetup.exe"), 3000, dlOld);
    Check(Purgia.Core.Analysis.DownloadsTidy.Find(dl, new[] { "Discord" }, default).Count(t => t.Reason == Purgia.Core.Analysis.TidyReason.InstallerOfInstalledApp) == 2,
          "downloads tidy: a portable program in its own folder is not an installer");
    var bigZip = P("bigzip", "many.zip");
    Directory.CreateDirectory(P("bigzip", "many"));
    using (var za = System.IO.Compression.ZipFile.Open(bigZip, System.IO.Compression.ZipArchiveMode.Create))
        for (int n = 0; n < 5010; n++)
        {
            za.CreateEntry($"{n}.txt");
            if (n != 5005) File.WriteAllBytes(P("bigzip", "many", $"{n}.txt"), []);
        }
    var half = Purgia.Core.Analysis.DownloadsTidy.ExtractedTo(bigZip);
    File.WriteAllBytes(P("bigzip", "many", "5005.txt"), []);
    Check(half is null && Purgia.Core.Analysis.DownloadsTidy.ExtractedTo(bigZip) is not null, "downloads tidy: every file of a big archive is checked");

    static byte[] Le16b(int v) => new[] { (byte)v, (byte)(v >> 8) };
    byte[] Ifd(int tag, int type, int count, int value) => Cat(Le16b(tag), Le16b(type), Le32(count), Le32(value));
    var tiffExif = Cat(Ascii("II"), Le16b(42), Le32(8),
        Le16b(2), Ifd(0x010F, 2, 6, 38), Ifd(0x8825, 4, 1, 44), Le32(0), Ascii("Canon\0"),
        Le16b(4), Ifd(1, 2, 2, 'N'), Ifd(2, 5, 3, 98), Ifd(3, 2, 2, 'E'), Ifd(4, 5, 3, 122), Le32(0),
        Le32(48), Le32(1), Le32(9), Le32(1), Le32(0), Le32(1),
        Le32(17), Le32(1), Le32(6), Le32(1), Le32(36), Le32(1));
    var app1 = Cat(new byte[] { 0xFF, 0xE1 }, new[] { (byte)((tiffExif.Length + 8) >> 8), (byte)(tiffExif.Length + 8) }, Ascii("Exif\0\0"), tiffExif);
    var scan = Cat(new byte[] { 0xFF, 0xDA, 0, 8 }, new byte[6], new byte[] { 1, 2, 3, 0xFF, 0x00, 4 }, new byte[] { 0xFF, 0xD9 });
    var photo = Cat(new byte[] { 0xFF, 0xD8 }, app1, new byte[] { 0xFF, 0xC0, 0, 11 }, new byte[9], scan);
    var pi = Purgia.Core.Analysis.PhotoMetadata.Inspect(photo, "x.jpg", photo.Length, DateTime.UtcNow);
    var noLoc = Purgia.Core.Analysis.PhotoMetadata.RemoveLocation(photo);
    var noAll = Purgia.Core.Analysis.PhotoMetadata.RemoveAll(photo);
    var piLoc = noLoc is null ? null : Purgia.Core.Analysis.PhotoMetadata.Inspect(noLoc, "x.jpg", noLoc.Length, DateTime.UtcNow);
    var piAll = noAll is null ? null : Purgia.Core.Analysis.PhotoMetadata.Inspect(noAll, "x.jpg", noAll.Length, DateTime.UtcNow);
    Check(pi is { HasLocation: true, Camera: "Canon" } && Math.Abs(pi.Latitude!.Value - 48.15) < 1e-9 && Math.Abs(pi.Longitude!.Value - 17.11) < 1e-9,
          "photo GPS location and camera are read");
    Check(piLoc is { HasLocation: false, Camera: "Canon" } && noLoc!.Length == photo.Length && noLoc.AsSpan(noLoc.Length - scan.Length).SequenceEqual(scan)
          && Purgia.Core.Analysis.PhotoMetadata.RemoveLocation(noLoc) is null, "location removed in place, camera and picture untouched");
    Check(piAll is { HasLocation: false, Camera: "", HasMetadata: false } && noAll!.AsSpan(noAll.Length - scan.Length).SequenceEqual(scan),
          "all metadata removed losslessly");

    // what hides behind the picture, and metadata that is longer than the first part of the file
    bool Located(byte[] d) => Purgia.Core.Analysis.PhotoMetadata.Inspect(d, "x.jpg", d.Length, DateTime.UtcNow) is { HasLocation: true };
    var mpf = Cat(new byte[] { 0xFF, 0xE2, 0, 6 }, Ascii("MPF\0"));
    var head = photo[..^scan.Length];
    var twoPictures = Cat(head, mpf, scan, photo);
    var secondOnly = Cat(noLoc![..^scan.Length], mpf, scan, photo);
    var two1 = Purgia.Core.Analysis.PhotoMetadata.RemoveLocation(twoPictures);
    var two2 = Purgia.Core.Analysis.PhotoMetadata.RemoveAll(twoPictures);
    Check(Located(secondOnly) && two1 is not null && two1.Length == twoPictures.Length && !Located(two1) && !Located(two1[^photo.Length..])
          && Purgia.Core.Analysis.PhotoMetadata.RemoveLocation(two1) is null, "location of a second picture inside the photo is found and removed in place");
    Check(two2 is not null && two2.AsSpan().SequenceEqual(noAll), "removing all metadata also removes the pictures behind the photo");
    var twoFile = P("photo2.jpg");
    File.WriteAllBytes(twoFile, secondOnly);
    Check(Purgia.Core.Analysis.PhotoMetadata.Inspect(twoFile) is { HasLocation: true } && Purgia.Core.Analysis.PhotoMetadata.Apply(twoFile, false)
          && Purgia.Core.Analysis.PhotoMetadata.Inspect(twoFile) is { HasLocation: false } && Directory.GetFiles(root, "photo2*").Length == 1, "second picture: the file on the disk");

    var video = Cat(Le32(0), Ascii("ftypmp42"), new byte[] { 0, 26, 0xA9 }, Ascii("xyz"), new byte[] { 0, 18, 0x15, 0xC7 }, Ascii("+48.1500+017.1100/"), Ascii("frames 123"));
    var motion = Cat(noLoc, video);
    var still = Purgia.Core.Analysis.PhotoMetadata.RemoveLocation(motion);
    Check(Located(motion) && still is not null && still.Length == motion.Length && !Located(still) && System.Text.Encoding.Latin1.GetString(still).Contains("+00.0000+000.0000/frames 123"),
          "location in the video of a motion photo is blanked, the video stays");
    byte[] XmpSegment(string xml)
    {
        var body = Cat(Ascii("http://ns.adobe.com/xap/1.0/\0"), Ascii(xml));
        return Cat(new byte[] { 0xFF, 0xE1, (byte)((body.Length + 2) >> 8), (byte)(body.Length + 2) }, body);
    }
    var xmpPhoto = Cat(new byte[] { 0xFF, 0xD8 }, XmpSegment("<x:xmpmeta><rdf:Description exif:GPSLatitude=\"48,9N\" exif:GPSLongitude=\"17,6E\" xmp:Rating=\"5\"/><exif:GPSAltitude>12</exif:GPSAltitude></x:xmpmeta>"), scan);
    var xmpNoLoc = Purgia.Core.Analysis.PhotoMetadata.RemoveLocation(xmpPhoto);
    Check(Located(xmpPhoto) && xmpNoLoc is not null && xmpNoLoc.Length == xmpPhoto.Length && !Located(xmpNoLoc)
          && System.Text.Encoding.Latin1.GetString(xmpNoLoc) is var xt && !xt.Contains("GPS") && xt.Contains("xmp:Rating=\"5\""), "location in XMP is blanked, the rating stays");
    var filler = Cat(new byte[] { 0xFF, 0xE2, 0xFF, 0xFF }, new byte[65533]);
    var longFile = P("long.jpg");
    File.WriteAllBytes(longFile, Cat(new[] { new byte[] { 0xFF, 0xD8 }, app1 }.Concat(Enumerable.Repeat(filler, 17)).Append(scan).ToArray()));
    Check(Purgia.Core.Analysis.PhotoMetadata.Inspect(longFile) is { HasLocation: true }, "a photo with more than 1 MB of metadata is listed");
    var album = Cat(Enumerable.Repeat(noLoc, 299).Append(photo).ToArray());
    var albumTime = System.Diagnostics.Stopwatch.StartNew();
    var albumClean = Purgia.Core.Analysis.PhotoMetadata.RemoveLocation(album);
    Check(Located(album) && albumClean is not null && albumClean.Length == album.Length && !Located(albumClean) && albumTime.Elapsed.TotalSeconds < 10,
          "a file with 300 pictures in a row is read once, not again for every picture");
    using (var bomb = new MemoryStream())
    {
        using (var z = new System.IO.Compression.ZLibStream(bomb, System.IO.Compression.CompressionLevel.Fastest, true))
            for (int i = 0; i < 100; i++) z.Write(new byte[1 << 20]);
        bomb.Position = 0;
        bool tooBig = false;
        try { using var z = new System.IO.Compression.ZLibStream(bomb, System.IO.Compression.CompressionMode.Decompress); Purgia.Core.Analysis.DocumentMetadata.ReadLimited(z); }
        catch (InvalidDataException) { tooBig = true; }
        File.WriteAllText(P("numbers.pdf"), "%PDF-1.4\n1 0 obj << /Type /ObjStm /N 1 /First 99999999999 /Filter /FlateDecode >> stream\nx\nendstream endobj\ntrailer << /Info 99999999999 0 R /Info 5 0 R >>\n%%EOF");
        Check(Purgia.Core.Analysis.DocumentMetadata.Inspect(P("numbers.pdf")) is { Error: null }, "PDF with impossible numbers does not stop the search");
        Check(tooBig, "metadata that unpacks into a huge amount of data is refused");
    }

    Console.WriteLine("Documents with unusual metadata:");
    var bomDoc = P("bom.docx");
    using (var za = System.IO.Compression.ZipFile.Open(bomDoc, System.IO.Compression.ZipArchiveMode.Create))
    using (var s = za.CreateEntry("docProps/core.xml").Open())
        s.Write(Cat(new byte[] { 0xEF, 0xBB, 0xBF }, Ascii("<?xml version=\"1.0\" encoding=\"utf-8\"?><cp xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:creator>Jana</dc:creator></cp>")));
    bool bomSeen = Purgia.Core.Analysis.DocumentMetadata.Inspect(bomDoc) is { HasPersonal: true };
    Check(bomSeen && Purgia.Core.Analysis.DocumentMetadata.Clean(bomDoc).Changed && Purgia.Core.Analysis.DocumentMetadata.Inspect(bomDoc) is { HasPersonal: false },
          "docx whose properties start with a byte order mark");

    var refPdf = P("ref.pdf");
    File.WriteAllText(refPdf, "%PDF-1.4\n1 0 obj\n<< /Author 2 0 R /Creator 4 0 R /Title (x) >>\nendobj\n2 0 obj\n(Jana \\(N\\) Nova)\nendobj\n4 0 obj <4A616E61>\nendobj\n12 0 obj\n(other)\nendobj\ntrailer << /Info 1 0 R >>\n%%EOF");
    long refLength = new FileInfo(refPdf).Length;
    bool refSeen = Purgia.Core.Analysis.DocumentMetadata.Inspect(refPdf) is { HasPersonal: true };
    var refClean = Purgia.Core.Analysis.DocumentMetadata.Clean(refPdf);
    var refText = File.ReadAllText(refPdf);
    Check(refSeen && refClean.Changed && !refText.Contains("Jana") && !refText.Contains("4A616E61") && refText.Contains("(other)") && new FileInfo(refPdf).Length == refLength
          && Purgia.Core.Analysis.DocumentMetadata.Inspect(refPdf) is { HasPersonal: false }, "pdf author stored as an object of its own is found and blanked");

    byte[] Flate(string text)
    {
        using var ms = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionLevel.Optimal, true)) z.Write(Ascii(text));
        return ms.ToArray();
    }
    byte[] XmpPdf(byte[] packed, string filter) => Cat(Ascii($"%PDF-1.5\n3 0 obj\n<< /Type /Metadata /Subtype /XML /Filter {filter} /Length {packed.Length} >>\nstream\n"), packed, Ascii("\nendstream\nendobj\n%%EOF"));
    var packedXmp = Flate("<x:xmpmeta xmlns:x='a'><dc:creator xmlns:dc='http://purl.org/dc/elements/1.1/'>Jana Nova</dc:creator></x:xmpmeta>");
    var xmpPdf = P("xmp.pdf");
    File.WriteAllBytes(xmpPdf, XmpPdf(packedXmp, "/FlateDecode"));
    long xmpLength = new FileInfo(xmpPdf).Length;
    bool packedSeen = Purgia.Core.Analysis.DocumentMetadata.Inspect(xmpPdf) is { HasPersonal: true };
    var packedClean = Purgia.Core.Analysis.DocumentMetadata.Clean(xmpPdf);
    Check(packedSeen && packedClean.Changed && new FileInfo(xmpPdf).Length == xmpLength && Purgia.Core.Analysis.DocumentMetadata.Inspect(xmpPdf) is { HasPersonal: false },
          "pdf with compressed XMP is read and cleaned " + packedClean);
    File.WriteAllBytes(xmpPdf, XmpPdf(Ascii("something"), "/LZWDecode"));
    Check(Purgia.Core.Analysis.DocumentMetadata.Inspect(xmpPdf) is { Warnings.Count: > 0 }, "pdf metadata Purgia cannot read is said, not passed over");
    var lockedDoc = P("readonly.pdf");
    File.WriteAllText(lockedDoc, "old");
    File.SetAttributes(lockedDoc, FileAttributes.ReadOnly);
    bool readOnlyKept = false;
    try { SafeReplace.Write(lockedDoc, Ascii("new")); } catch (UnauthorizedAccessException) { readOnlyKept = true; }
    File.SetAttributes(lockedDoc, FileAttributes.Normal);
    Check(readOnlyKept && File.ReadAllText(lockedDoc) == "old" && !File.Exists(SafeReplace.TempFor(lockedDoc)), "a read-only file is not replaced and no temporary file stays");

    Console.WriteLine("Unfinished work of an earlier run:");
    var wipeRoot = P("wiperoot");
    string Unfinished(string name, params string[] files)
    {
        var d = Path.Combine(wipeRoot, name);
        foreach (var f in files) Mk(Path.Combine(d, f), 2000);
        return d;
    }
    var restA = Unfinished("PurgiaWipe_ab12cd34", "00000.tmp", "00001.tmp");
    var restB = Unfinished("PurgiaWipe_zz12cd34", "00000.tmp", "photo.jpg");
    var restC = Unfinished("PurgiaWipe_my backup", "00000.tmp");
    Check(Wiper.RemoveUnfinished(wipeRoot) == 0 && Directory.Exists(restA), "an erase that is just starting is left alone");
    if (OperatingSystem.IsWindows())
    {
        foreach (var d in new[] { restA, restB, restC }) Directory.SetCreationTimeUtc(d, DateTime.UtcNow.AddHours(-1));
        using (new FileStream(Path.Combine(restA, "wipe.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            Check(Wiper.RemoveUnfinished(wipeRoot) == 0 && Directory.Exists(restA), "an erase that is running is left alone");
        Check(Wiper.RemoveUnfinished(wipeRoot) == 4000, "the rest of an interrupted free space erase is removed");
    }
    Check(File.Exists(Path.Combine(restB, "photo.jpg")) && File.Exists(Path.Combine(restC, "00000.tmp")), "folders with other files or names are never removed");

    var cipher = P("cipher");
    Mk(Path.Combine(cipher, "EFSTMPWP", "fil1A2B.tmp"), 100);
    SystemToolCatalog.RemoveCipherFiles(cipher);
    Mk(Path.Combine(cipher, "2", "EFSTMPWP", "mine.txt"), 100);
    SystemToolCatalog.RemoveCipherFiles(Path.Combine(cipher, "2"));
    Check(!Directory.Exists(Path.Combine(cipher, "EFSTMPWP")) && File.Exists(Path.Combine(cipher, "2", "EFSTMPWP", "mine.txt")), "files of a cancelled cipher /w are removed, others stay");
    Check(SystemToolCatalog.Build().Single(t => t.Id == "wu.deep").Finally.Count == 2, "Windows Update services are started again in any case");

    string MoveNote(bool back, string name) { var o = P("mv", name); MoveJournal.Start(back, o, o + "-target").LeaveForTest(); return o; }
    Mk(Path.Combine(P("mv", "a.purgia-moving"), "x"), 10);      // renamed, no link yet
    Mk(Path.Combine(P("mv", "a-target"), "x"), 10);
    var mvA = MoveNote(false, "a");
    Mk(Path.Combine(P("mv", "b.purgia-returning"), "x"), 10);   // link removed, copy not renamed yet
    Mk(Path.Combine(P("mv", "b-target.purgia-moving"), "x"), 10);
    var mvB = MoveNote(true, "b");
    Mk(Path.Combine(P("mv", "c"), "x"), 10);                    // still copying
    Mk(Path.Combine(P("mv", "c-target"), "half"), 10);
    var mvC = MoveNote(false, "c");
    var undone = MoveJournal.Recover();
    Check(undone.Count == 3 && File.Exists(Path.Combine(mvA, "x")) && File.Exists(Path.Combine(mvB, "x")) && File.Exists(Path.Combine(mvC, "x"))
          && undone.Count(u => u.Returned is not null) == 1 && undone.All(u => u.Moved is null), "interrupted moves: every folder is back where programs look for it");
    Check(Directory.Exists(P("mv", "a-target")) && Directory.Exists(P("mv", "b-target.purgia-moving")) && Directory.Exists(P("mv", "c-target"))
          && MoveJournal.Recover().Count == 0, "interrupted moves: nothing is deleted, and it is reported once");
    using (MoveJournal.Start(false, P("mv", "d"), P("mv", "d-target")))
        Check(!OperatingSystem.IsWindows() || MoveJournal.Recover().Count == 0, "a move that is running is left alone");

    Console.WriteLine("Other fixes:");
    var older = new[] { ("Python 3.10.4 (64-bit)", "3.10.4150.0") };
    var pyDir = P("pydl");
    Mk(Path.Combine(pyDir, "python-3.14.0-installer.exe"), 3000, dlOld);
    Mk(Path.Combine(pyDir, "python-3.10.4-installer.exe"), 3000, dlOld);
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

    Console.WriteLine("Recycle Bin names, lost partitions, thumbnail cache, content search:");
    byte[] IFileV2(string path, long size)
    {
        var name = System.Text.Encoding.Unicode.GetBytes(path + "\0");
        return Cat(BitConverter.GetBytes(2L), BitConverter.GetBytes(size), BitConverter.GetBytes(new DateTime(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc).ToFileTimeUtc()),
            BitConverter.GetBytes(name.Length / 2), name);
    }
    byte[] IFileV1(string path, long size)
    {
        var name = new byte[520];
        System.Text.Encoding.Unicode.GetBytes(path).CopyTo(name, 0);
        return Cat(BitConverter.GetBytes(1L), BitConverter.GetBytes(size), BitConverter.GetBytes(0L), name);
    }
    var bin = @"\$Recycle.Bin\S-1-5-21-1";
    var binFiles = new List<Purgia.Core.Recovery.DeletedFile>
    {
        new() { Name = "$IAB12CD.xlsx", Folder = bin, Size = IFileV2(@"C:\Users\me\Documents\Budget 2026.xlsx", 5000).Length },
        new() { Name = "$RAB12CD.xlsx", Folder = bin, Size = 5000 },
        new() { Name = "$IXY99ZZ", Folder = bin, Size = 544 },
        new() { Name = "photo.jpg", Folder = bin + @"\$RXY99ZZ\2025", Size = 7000 },
        new() { Name = "$RQQ11QQ.txt", Folder = bin, Size = 10 },
        new() { Name = "normal.docx", Folder = @"\Users\me", Size = 10 },
    };
    var binData = new Dictionary<string, byte[]>
    {
        ["$IAB12CD.xlsx"] = IFileV2(@"C:\Users\me\Documents\Budget 2026.xlsx", 5000),
        ["$IXY99ZZ"] = IFileV1(@"D:\Photos\Holiday", 0),
    };
    int renamedBin = Purgia.Core.Recovery.RecycleBinNames.Apply(binFiles, f => binData.TryGetValue(f.Name, out var b) ? b : Array.Empty<byte>());
    Check(renamedBin == 2 && binFiles.Count == 4
          && binFiles.Any(f => f.Name == "Budget 2026.xlsx" && f.Folder == @"\Users\me\Documents" && f.Note!.Contains("Recycle Bin"))
          && binFiles.Any(f => f.Name == "photo.jpg" && f.Folder == @"\Photos\Holiday\2025")
          && binFiles.Any(f => f.Name == "$RQQ11QQ.txt"),
          "emptied Recycle Bin: original names and folders restored from $I files (v1 and v2)");

    var disk = new byte[6 << 20];
    disk[510] = 0x55; disk[511] = 0xAA;
    disk[446 + 4] = 0x07; BitConverter.GetBytes(2048u).CopyTo(disk, 446 + 8); // MBR entry: NTFS at 1 MiB
    void Boot(int at, Action<byte[]> fill) { var b = new byte[512]; fill(b); b[510] = 0x55; b[511] = 0xAA; b.CopyTo(disk, at); }
    Boot(1 << 20, b => { b[0] = 0xEB; Ascii("NTFS    ").CopyTo(b, 3); BitConverter.GetBytes((ushort)512).CopyTo(b, 11); b[13] = 8;
        BitConverter.GetBytes(2048L).CopyTo(b, 40); BitConverter.GetBytes(4L).CopyTo(b, 48); });
    Ascii("FILE").CopyTo(disk, (1 << 20) + 4 * 4096);
    Boot(3 << 20, b => { b[0] = 0xEB; Ascii("MSDOS5.0").CopyTo(b, 3); BitConverter.GetBytes((ushort)512).CopyTo(b, 11); b[13] = 8;
        BitConverter.GetBytes((ushort)32).CopyTo(b, 14); b[16] = 2; BitConverter.GetBytes(4096u).CopyTo(b, 32); Ascii("FAT32   ").CopyTo(b, 82); });
    var diskPath = P("disk.img");
    File.WriteAllBytes(diskPath, disk);
    var parts = Purgia.Core.Recovery.PartitionFinder.Scan(diskPath, null, default);
    Check(parts.Count == 2 && parts[0] is { FileSystem: "NTFS", Offset: 1 << 20, InTable: true, Size: 1 << 20 }
          && parts[1] is { FileSystem: "FAT32", Offset: 3 << 20, InTable: false } && parts[1].Source == diskPath + "@3145728"
          && Purgia.Core.Recovery.RecoveryVolume.ParseSource(parts[1].Source) == (diskPath, 3L << 20),
          $"lost partition finder: listed NTFS and a lost FAT32 (got {string.Join(", ", parts.Select(p => $"{p.FileSystem}@{p.Offset}/{p.InTable}"))})");

    // logical partition behind an extended one, a table that counts in 4K sectors, and a boot sector with impossible numbers
    void PartitionEntry(byte[] d, int at, byte type, uint lba) { d[at + 4] = type; BitConverter.GetBytes(lba).CopyTo(d, at + 8); }
    var fatBoot = disk.AsSpan(3 << 20, 512).ToArray();
    var logical = new byte[6 << 20];
    logical[510] = 0x55; logical[511] = 0xAA; PartitionEntry(logical, 446, 0x0F, 2048);
    logical[(1 << 20) + 510] = 0x55; logical[(1 << 20) + 511] = 0xAA; PartitionEntry(logical, (1 << 20) + 446, 0x0B, 2048); PartitionEntry(logical, (1 << 20) + 462, 0x05, 4096);
    logical[(3 << 20) + 510] = 0x55; logical[(3 << 20) + 511] = 0xAA; PartitionEntry(logical, (3 << 20) + 446, 0x0B, 2048);
    fatBoot.CopyTo(logical, 2 << 20); fatBoot.CopyTo(logical, 4 << 20);
    File.WriteAllBytes(P("logical.img"), logical);
    var logicalParts = Purgia.Core.Recovery.PartitionFinder.Scan(P("logical.img"), null, default);
    var bigSector = new byte[4 << 20];
    bigSector[510] = 0x55; bigSector[511] = 0xAA; PartitionEntry(bigSector, 446, 0xEE, 1);
    Ascii("EFI PART").CopyTo(bigSector, 4096); BitConverter.GetBytes(2L).CopyTo(bigSector, 4096 + 72); BitConverter.GetBytes(4).CopyTo(bigSector, 4096 + 80); BitConverter.GetBytes(128).CopyTo(bigSector, 4096 + 84);
    bigSector[8192] = 1; BitConverter.GetBytes(256L).CopyTo(bigSector, 8192 + 32);
    fatBoot.CopyTo(bigSector, 1 << 20);
    File.WriteAllBytes(P("big.img"), bigSector);
    var bigParts = Purgia.Core.Recovery.PartitionFinder.Scan(P("big.img"), null, default);
    var brokenDisk = (byte[])disk.Clone();
    BitConverter.GetBytes(0x0008000000000001L).CopyTo(brokenDisk, (1 << 20) + 48);
    File.WriteAllBytes(P("broken.img"), brokenDisk);
    var brokenParts = Purgia.Core.Recovery.PartitionFinder.Scan(P("broken.img"), null, default);
    Check(logicalParts.Count == 2 && logicalParts.All(p => p.InTable) && bigParts is [{ InTable: true }] && brokenParts is [{ FileSystem: "FAT32" }],
          $"lost partition finder: logical partitions and 4K sectors are listed, a damaged boot sector does not stop it (got {logicalParts.Count}, {bigParts.Count}, {brokenParts.Count})");

    var bad7z = new byte[4096];
    new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0, 4 }.CopyTo(bad7z, 0);
    BitConverter.GetBytes(long.MaxValue - 10).CopyTo(bad7z, 12); BitConverter.GetBytes(100L).CopyTo(bad7z, 20);
    var rawImage = new byte[1 << 20];
    bad7z.CopyTo(rawImage, 8192); longJpeg.CopyTo(rawImage, 65536);
    File.WriteAllBytes(P("raw.img"), rawImage);
    using (var rawVolume = Purgia.Core.Recovery.RecoveryVolume.Open(P("raw.img")))
    {
        var deep = new Purgia.Core.Recovery.DeepScanProgress();
        var deepFiles = rawVolume.DeepScan(deep, default);
        Check(Purgia.Core.Recovery.CarveFormats.TryCarve(Purgia.Core.Recovery.CarveReader.FromBytes(bad7z)) is null
              && deepFiles.Count == 1 && deep.Files.Count == 1, $"deep scan: a damaged 7z header is skipped, found files are kept in the progress (got {deepFiles.Count})");
    }

    var smallPng = MakePng(8, 8);
    var cache = Cat(Ascii("CMMM"), new byte[60], smallPng, Ascii("BM"), new byte[40], Ascii("CMMM"), new byte[52], longJpeg, junk);
    var thumbs = Purgia.Core.Recovery.ThumbCache.Find("thumbcache_96.db", cache);
    Check(thumbs.Count == 2 && thumbs[0] is { Extension: "png", Offset: 64 } && thumbs[0].Length == smallPng.Length
          && thumbs[1].Extension == "jpg" && thumbs[1].Length == longJpeg.Length,
          "thumbnail cache: embedded PNG and JPEG previews extracted, junk skipped");

    var docXml = MakeZipWith(("word/document.xml", "<w:p><w:r><w:t>Faktúra č. </w:t></w:r><w:r><w:t>INV</w:t></w:r><w:r><w:t>-2026</w:t></w:r></w:p>"));
    using var pdfStream = new MemoryStream();
    using (var z = new System.IO.Compression.ZLibStream(pdfStream, System.IO.Compression.CompressionLevel.Optimal, true))
        z.Write(Ascii("BT /F1 12 Tf [(Con)-20(fidential)] TJ ET"));
    var pdfDoc = Cat(Ascii("%PDF-1.4\n1 0 obj << /Filter /FlateDecode >>\nstream\n"), pdfStream.ToArray(), Ascii("\nendstream\nendobj\n%%EOF"));
    Check(Purgia.Core.Recovery.ContentSearch.Contains(System.Text.Encoding.Unicode.GetBytes("Hello password list"), "PASSWORD")
          && Purgia.Core.Recovery.ContentSearch.Contains(docXml, "inv-2026") && Purgia.Core.Recovery.ContentSearch.Contains(docXml, "faktúra")
          && Purgia.Core.Recovery.ContentSearch.Contains(pdfDoc, "confidential")
          && !Purgia.Core.Recovery.ContentSearch.Contains(docXml, "salary"),
          "content search: UTF-16 text, Word with split runs and accents, compressed PDF text");


    var mkv = Cat(new byte[] { 0x1A, 0x45, 0xDF, 0xA3, 0x80 | 8 }, new byte[] { 0x42, 0x82, 0x84 }, Ascii("webm"), new byte[1],
        new byte[] { 0x18, 0x53, 0x80, 0x67, 0x40, 100 }, new byte[100]);
    Carve("WebM", mkv, "webm");

    var sevenZip = Cat(new byte[] { (byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C, 0, 4 }, new byte[4],
        Le32(50), new byte[4], Le32(10), new byte[4], new byte[4], new byte[60]);
    Carve("7Z", sevenZip, "7z");

    byte[] MakeOle()
    {
        var b = new byte[512 * 5];
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(b, 0);
        b[0x1E] = 9; b[0x2C] = 1; b[0x30] = 1;
        for (int i = 0x4C; i < 512; i++) b[i] = 0xFF;
        BitConverter.GetBytes(0).CopyTo(b, 0x4C);
        var fat = new uint[] { 0xFFFFFFFD, 0xFFFFFFFE, 3, 0xFFFFFFFE };
        for (int i = 0; i < 128; i++) BitConverter.GetBytes(i < fat.Length ? fat[i] : 0xFFFFFFFF).CopyTo(b, 512 + i * 4);
        void Entry(int idx, string name)
        {
            var n = System.Text.Encoding.Unicode.GetBytes(name + "\0");
            n.CopyTo(b, 1024 + idx * 128);
            BitConverter.GetBytes((ushort)n.Length).CopyTo(b, 1024 + idx * 128 + 64);
        }
        Entry(0, "Root Entry"); Entry(1, "WordDocument");
        return b;
    }
    Carve("DOC (OLE2 compound file)", MakeOle(), "doc");

    var badPng = Cat(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A },
        PngChunk("IHDR", new byte[13]), Cat(Be32(300), Ascii("IDAT"), new byte[300], new byte[4]), PngChunk("IEND", Array.Empty<byte>()));
    Check(Purgia.Core.Recovery.CarveFormats.TryCarve(Purgia.Core.Recovery.CarveReader.FromBytes(Cat(badPng, junk))) is null,
        "PNG with a wrong chunk CRC is rejected");
    Check(Purgia.Core.Recovery.CarveFormats.Verify(Purgia.Core.Recovery.CarveReader.FromBytes(jpeg), "jpg", jpeg.Length) == Purgia.Core.Recovery.IntegrityState.Valid
          && Purgia.Core.Recovery.CarveFormats.Verify(Purgia.Core.Recovery.CarveReader.FromBytes(jpeg), "png", jpeg.Length) == Purgia.Core.Recovery.IntegrityState.Damaged
          && Purgia.Core.Recovery.CarveFormats.Verify(Purgia.Core.Recovery.CarveReader.FromBytes(jpeg.Take(40).ToArray()), "jpg", 40) == Purgia.Core.Recovery.IntegrityState.Damaged
          && Purgia.Core.Recovery.CarveFormats.Verify(Purgia.Core.Recovery.CarveReader.FromBytes(Ascii("hello")), "txt", 5) == Purgia.Core.Recovery.IntegrityState.Unknown,
        "integrity check: valid / wrong type / truncated / unknown type");

    var notJpeg = Cat(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 16 }, new byte[14], new byte[] { 0x12, 0x34 });
    Check(Purgia.Core.Recovery.CarveFormats.TryCarve(Purgia.Core.Recovery.CarveReader.FromBytes(Cat(notJpeg, junk))) is null,
        "broken JPEG structure is rejected (no false positive)");
    var midZip = Cat(Ascii("PK"), new byte[] { 3, 4 }, new byte[22], new byte[] { 5, 0, 0, 0 }, Ascii("x.txt"), junk);
    Check(Purgia.Core.Recovery.CarveFormats.TryCarve(Purgia.Core.Recovery.CarveReader.FromBytes(midZip)) is null,
        "ZIP fragment without a matching central directory is rejected");

    // ---- performance optimizer (app sleep)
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

    // ---- uninstaller: names, leftover folders, shortcuts, tracing
    {
        Check(Purgia.Core.SystemTools.Leftovers.CleanName("7-Zip 23.01 (x64)") == "7-Zip"
              && Purgia.Core.SystemTools.Leftovers.CleanName("Mozilla Firefox (x64 en-US)") == "Mozilla Firefox"
              && Purgia.Core.SystemTools.Leftovers.CleanName("Notepad++ (64-bit x64)") == "Notepad++"
              && Purgia.Core.SystemTools.Leftovers.CleanName("Zoom Workplace 6.2.11") == "Zoom Workplace",
            "uninstall: program name without version and architecture");
        var nk = Purgia.Core.SystemTools.Leftovers.NameKeys("Mozilla Firefox (x64 en-US)", "Mozilla");
        Check(nk.Contains("mozillafirefox") && nk.Contains("firefox") && !nk.Contains("mozilla")
              && Purgia.Core.SystemTools.Leftovers.NameKeys("Python 3.12.1 (64-bit)", "Python Software Foundation").All(k => k != "python")
              && Purgia.Core.SystemTools.Leftovers.PublisherKey("Igor Pavlov") == "igorpavlov"
              && Purgia.Core.SystemTools.Leftovers.PublisherKey("Acme Software Ltd.") == "acmesoftware"
              && Purgia.Core.SystemTools.Leftovers.PublisherKey("Microsoft Corporation") == "",
            "uninstall: name keys skip generic names, publisher suffixes removed");

        var ur = Path.Combine(root, "uninst");
        var pf = Path.Combine(ur, "ProgramFiles"); var ad = Path.Combine(ur, "AppData");
        foreach (var d in new[] { Path.Combine(pf, "Tool Pro"), Path.Combine(pf, "Shared Suite", "bin"), Path.Combine(pf, "Acme", "Gizmo"), Path.Combine(pf, "Acme", "Other"),
                                  Path.Combine(ad, "Gizmo"), Path.Combine(ad, "Tool Pro", "cache"), Path.Combine(ad, "Unrelated"), Path.Combine(pf, "Tool Pro Plugins") })
            Directory.CreateDirectory(d);
        File.WriteAllBytes(Path.Combine(ad, "Tool Pro", "cache", "a.bin"), new byte[1234]);
        var roots = new[] { new Purgia.Core.SystemTools.Leftovers.Root(pf, true), new Purgia.Core.SystemTools.Leftovers.Root(ad, false) };
        var tool = new Purgia.Core.SystemTools.LeftoverTarget { Name = "Tool Pro 2.4 (x64)", Publisher = "ToolCo", InstallLocation = Path.Combine(pf, "Tool Pro") };
        var tf = Purgia.Core.SystemTools.Leftovers.FindFolders(tool, roots, new[] { Path.Combine(pf, "Shared Suite") });
        Check(tf.Count == 2
              && tf.Any(l => l.Path == Path.Combine(pf, "Tool Pro") && l.Confidence == Purgia.Core.SystemTools.LeftoverConfidence.High)
              && tf.Any(l => l.Path == Path.Combine(ad, "Tool Pro") && l.Confidence == Purgia.Core.SystemTools.LeftoverConfidence.Medium && l.Size == 1234),
            "uninstall: install folder sure, same-named AppData folder likely, similar names ignored");
        var giz = new Purgia.Core.SystemTools.LeftoverTarget { Name = "Gizmo", Publisher = "Acme Inc." };
        var gf = Purgia.Core.SystemTools.Leftovers.FindFolders(giz, roots, Array.Empty<string>());
        Check(gf.Any(l => l.Path == Path.Combine(pf, "Acme", "Gizmo")) && gf.Any(l => l.Path == Path.Combine(ad, "Gizmo")) && !gf.Any(l => l.Path == Path.Combine(pf, "Acme")),
            "uninstall: program folder found inside its publisher's folder, publisher folder kept");
        var shared = new Purgia.Core.SystemTools.LeftoverTarget { Name = "Suite Tool", InstallLocation = pf, Exes = { Path.Combine(pf, "Shared Suite", "bin", "x.exe") } };
        var sf = Purgia.Core.SystemTools.Leftovers.FindFolders(shared, roots, new[] { Path.Combine(pf, "Shared Suite", "bin", "y.exe") });
        Check(sf.Count == 0, "uninstall: never a root folder or a folder holding another program");

        foreach (var d in new[] { "Mine", Path.Combine("Above", "saves"), "Gone" })
        {
            Directory.CreateDirectory(Path.Combine(ur, "excl", d));
            File.WriteAllText(Path.Combine(ur, "excl", d, "f.txt"), "x");
        }
        File.WriteAllText(Path.Combine(ur, "excl", "Mine", "app.lnk"), "x");
        Purgia.Core.SystemTools.Leftover Lo(Purgia.Core.SystemTools.LeftoverKind k, params string[] p) =>
            new() { Kind = k, Path = Path.Combine([ur, "excl", .. p]), Confidence = Purgia.Core.SystemTools.LeftoverConfidence.High };
        var keepThese = new PathFilter(new[] { Path.Combine(ur, "excl", "Mine"), Path.Combine(ur, "excl", "Above", "saves") });
        var rem = await Purgia.Core.SystemTools.Leftovers.RemoveAsync(new[]
        {
            Lo(Purgia.Core.SystemTools.LeftoverKind.Folder, "Mine"), Lo(Purgia.Core.SystemTools.LeftoverKind.File, "Mine", "app.lnk"),
            Lo(Purgia.Core.SystemTools.LeftoverKind.Folder, "Above"), Lo(Purgia.Core.SystemTools.LeftoverKind.Folder, "Gone"),
        }, keepThese, null, CancellationToken.None, WipeMethods.Get("nist"));
        Check(rem is { Removed: 1, Failed: 3 } && File.Exists(Path.Combine(ur, "excl", "Mine", "app.lnk")) && File.Exists(Path.Combine(ur, "excl", "Mine", "f.txt"))
              && File.Exists(Path.Combine(ur, "excl", "Above", "saves", "f.txt")) && !Directory.Exists(Path.Combine(ur, "excl", "Gone")),
            $"uninstall: excluded folders and the folders above them are kept ({rem.Removed} removed, {rem.Failed} kept)");

        // .lnk with LinkInfo (local base path + suffix)
        var target = @"C:\Apps\Tool\tool.exe";
        var li = new List<byte>();
        void U32(List<byte> b, uint v) => b.AddRange(BitConverter.GetBytes(v));
        var basePath = System.Text.Encoding.Latin1.GetBytes(target + "\0");
        U32(li, (uint)(0x1C + basePath.Length + 1)); U32(li, 0x1C); U32(li, 1); U32(li, 0x1C); U32(li, 0x1C); U32(li, 0); U32(li, (uint)(0x1C + basePath.Length));
        li.AddRange(basePath); li.Add(0);
        var lnk = new byte[0x4C]; BitConverter.GetBytes(0x4Cu).CopyTo(lnk, 0); BitConverter.GetBytes(0x2u).CopyTo(lnk, 0x14);
        Check(Purgia.Core.SystemTools.Leftovers.ShortcutTarget(lnk.Concat(li).ToArray()) == target
              && Purgia.Core.SystemTools.Leftovers.ShortcutTarget(new byte[10]) is null,
            "uninstall: shortcut target read from the .lnk file");

        var before = new Purgia.Core.SystemTools.InstallTracer.Snapshot();
        var after = new Purgia.Core.SystemTools.InstallTracer.Snapshot();
        foreach (var f in new[] { @"C:\PF\Old", @"C:\PF\Vendor" }) { before.Folders.Add(f); after.Folders.Add(f); }
        foreach (var f in new[] { @"C:\PF\New", @"C:\PF\New\sub", @"C:\PF\Vendor\App" }) after.Folders.Add(f);
        after.Files.Add(@"C:\Desk\App.lnk"); after.Files.Add(@"C:\PF\New\x.lnk");
        before.Keys.Add(@"HKCU\Software\Vendor"); after.Keys.Add(@"HKCU\Software\Vendor"); after.Keys.Add(@"HKCU\Software\Vendor\App"); after.Keys.Add(@"HKCU\Software\Vendor\App\Sub");
        after.Values.Add(@"HKCU\Run|AppTray"); after.Services.Add("AppSvc"); after.Tasks.Add(@"\AppUpdate");
        after.UninstallKeys.Add(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\App");
        var tr = Purgia.Core.SystemTools.InstallTracer.Diff(before, after, "App", "setup.exe");
        var painter = new Purgia.Core.SystemTools.LeftoverTarget { Name = "Painter 5", Publisher = "Brushworks s.r.o." };
        bool Sure(string path, string? value = null) => Purgia.Core.SystemTools.Leftovers.TraceConfidence(painter, path, value) == Purgia.Core.SystemTools.LeftoverConfidence.High;
        Check(Sure(@"C:\PF\Brushworks\Core") && Sure(@"C:\Desk\Painter.lnk") && Sure(@"HKCU\Software\Run", "PainterTray") && !Sure(@"C:\PF\Vivaldi") && !Sure(@"\VivaldiUpdate"),
            "uninstall: what another program added during a tracked install is not ticked");
        Check(tr.Count(Purgia.Core.SystemTools.LeftoverKind.Folder) == 2 && tr.Items.Any(x => x.Path == @"C:\PF\Vendor\App")
              && tr.Count(Purgia.Core.SystemTools.LeftoverKind.File) == 1 && tr.Count(Purgia.Core.SystemTools.LeftoverKind.RegistryKey) == 1
              && tr.Items.Any(x => x.Kind == Purgia.Core.SystemTools.LeftoverKind.RegistryValue && x.ValueName == "AppTray")
              && tr.Count(Purgia.Core.SystemTools.LeftoverKind.Service) == 1 && tr.Count(Purgia.Core.SystemTools.LeftoverKind.Task) == 1 && tr.UninstallKeys.Count == 1,
            "uninstall: install tracking keeps only what is new (top-most folders and keys)");

        var msi = new Purgia.Core.SystemTools.InstalledApp { Name = "M", IsMsi = true, UninstallString = "MsiExec.exe /X{11111111-2222-3333-4444-555555555555}",
            KeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{11111111-2222-3333-4444-555555555555}" };
        var nsis = new Purgia.Core.SystemTools.InstalledApp { Name = "N", UninstallString = "\"" + Path.Combine(ur, "missing", "uninst.exe") + "\"" };
        Check(Purgia.Core.SystemTools.AppUninstaller.QuietCommand(msi) == "msiexec.exe /x {11111111-2222-3333-4444-555555555555} /qb /norestart"
              && Purgia.Core.SystemTools.AppUninstaller.QuietCommand(nsis) is null && nsis.UninstallerMissing && !msi.UninstallerMissing
              && Purgia.Core.SystemTools.AppUninstaller.IsSetupProcessName("Au_") && Purgia.Core.SystemTools.AppUninstaller.IsSetupProcessName("_iu14D2N")
              && Purgia.Core.SystemTools.AppUninstaller.IsSetupProcessName("unins000") && !Purgia.Core.SystemTools.AppUninstaller.IsSetupProcessName("explorer")
              && !Purgia.Core.SystemTools.AppUninstaller.IsSetupProcessName("msiexec"),
            "uninstall: silent command, missing uninstaller, waiting for setup helpers");
    }

    // ---- uninstaller extras: old leftovers, owner of a file, browser extensions
    {
        var apps = new List<Purgia.Core.SystemTools.InstalledApp>
        {
            new() { Name = "Visual Studio Code", Publisher = "Microsoft Corporation", InstallLocation = @"C:\Users\u\AppData\Local\Programs\Microsoft VS Code\" },
            new() { Name = "7-Zip 23.01 (x64)", Publisher = "Igor Pavlov", InstallLocation = @"C:\Program Files\7-Zip\", DisplayIcon = @"C:\Program Files\7-Zip\7zFM.exe" },
        };
        var known = Purgia.Core.SystemTools.Leftovers.KnownNames(apps);
        Check(Purgia.Core.SystemTools.Leftovers.IsKnownName("Code", known) && Purgia.Core.SystemTools.Leftovers.IsKnownName("7-Zip", known)
              && Purgia.Core.SystemTools.Leftovers.IsKnownName("Microsoft VS Code", known) && Purgia.Core.SystemTools.Leftovers.IsKnownName("Igor Pavlov", known)
              && Purgia.Core.SystemTools.Leftovers.IsKnownName("WindowsPowerShell", known) && Purgia.Core.SystemTools.Leftovers.IsKnownName("NVIDIA Corporation", known)
              && !Purgia.Core.SystemTools.Leftovers.IsKnownName("OldGame Studio", known) && !Purgia.Core.SystemTools.Leftovers.IsKnownName("Fooview", known),
            "old leftovers: names of installed programs, publishers and Windows are known");

        var orr = Path.Combine(root, "oldleft");
        var opf = Path.Combine(orr, "PF"); var oad = Path.Combine(orr, "AD");
        foreach (var d in new[] { Path.Combine(opf, "Fooview"), Path.Combine(opf, "Barplayer", "bin"), Path.Combine(opf, "Emptyapp"), Path.Combine(opf, "7-Zip"),
                                  Path.Combine(oad, "Fooview"), Path.Combine(oad, "Activeapp"), Path.Combine(oad, "Code") })
            Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(opf, "Fooview", "settings.ini"), "x");
        File.WriteAllText(Path.Combine(opf, "Barplayer", "bin", "bar.exe"), "MZ");
        var oldFile = Path.Combine(oad, "Fooview", "data.db"); File.WriteAllText(oldFile, "oldF");
        File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-400));
        File.WriteAllText(Path.Combine(oad, "Activeapp", "now.db"), "new");
        File.WriteAllText(Path.Combine(oad, "Code", "oldF.json"), "x"); File.SetLastWriteTimeUtc(Path.Combine(oad, "Code", "oldF.json"), DateTime.UtcNow.AddDays(-400));
        var oroots = new[] { new Purgia.Core.SystemTools.Leftovers.Root(opf, true), new Purgia.Core.SystemTools.Leftovers.Root(oad, false) };
        var oldF = Purgia.Core.SystemTools.Leftovers.FindOldFolders(oroots, known, Array.Empty<string>(), TimeSpan.FromDays(180), DateTime.UtcNow);
        string OP(string p) => Purgia.Core.IO.PathSafety.Normalize(p);
        Check(oldF.Count == 3
              && oldF.Any(l => l.Path == OP(Path.Combine(opf, "Emptyapp")) && l.Confidence == Purgia.Core.SystemTools.LeftoverConfidence.High)
              && oldF.Any(l => l.Path == OP(Path.Combine(opf, "Fooview")) && l.Confidence == Purgia.Core.SystemTools.LeftoverConfidence.Medium)
              && oldF.Any(l => l.Path == OP(Path.Combine(oad, "Fooview")))
              && !oldF.Any(l => l.Path.Contains("Barplayer") || l.Path.Contains("Activeapp") || l.Path.EndsWith("Code") || l.Path.EndsWith("7-Zip")),
            "old leftovers: exe-less and empty program folders, long unused data; portable, active and installed ones kept");

        var fpf = Path.Combine(root, "ownerPF");
        var ownApps = new List<Purgia.Core.SystemTools.InstalledApp>
        {
            new() { Name = "Zipper", InstallLocation = Path.Combine(fpf, "Zipper") },
            new() { Name = "Viewer", DisplayIcon = Path.Combine(fpf, "Viewer", "bin", "view.exe") + ",0" },
            new() { Name = "Broken", InstallLocation = fpf },
        };
        var owner = Purgia.Core.SystemTools.AppUninstaller.FindOwner(ownApps, Path.Combine(fpf, "Zipper", "zg.exe"), new[] { fpf });
        var owner2 = Purgia.Core.SystemTools.AppUninstaller.FindOwner(ownApps, Path.Combine(fpf, "Viewer", "bin", "helper.exe"), new[] { fpf });
        var none = Purgia.Core.SystemTools.AppUninstaller.FindOwner(ownApps, Path.Combine(fpf, "Other", "x.exe"), new[] { fpf });
        Check(owner?.Name == "Zipper" && owner2?.Name == "Viewer" && none is null, "context menu: program found from its exe (never from a root folder)");

        // Chromium profile with one store extension (localized name) and one sideloaded all-sites extension, plus a component
        var cud = Path.Combine(root, "chromium", "User Data", "Default");
        string Ext(string id, string ver, string manifest)
        {
            var d = Path.Combine(cud, "Extensions", id, ver);
            Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(d, "manifest.json"), manifest);
            return d;
        }
        var a = new string('a', 32); var b = new string('b', 32); var c = new string('c', 32);
        var ad1 = Ext(a, "1.2_0", """{"name":"__MSG_appName__","version":"1.2","default_locale":"en","update_url":"https://clients2.google.com/service/update2/crx","permissions":["storage"]}""");
        Directory.CreateDirectory(Path.Combine(ad1, "_locales", "en"));
        File.WriteAllText(Path.Combine(ad1, "_locales", "en", "messages.json"), """{"appName":{"message":"Nice Helper"}}""");
        Ext(b, "0.9_0", """{"name":"Coupon Finder","version":"0.9","host_permissions":["<all_urls>"]}""");
        Ext(c, "1.0", """{"name":"Hidden Component","version":"1.0"}""");
        File.WriteAllText(Path.Combine(cud, "Preferences"), """{"profile":{"name":"Work"},"extensions":{"settings":{"BBB":{"state":0,"location":4},"CCC":{"location":5}}}}""".Replace("BBB", b).Replace("CCC", c));
        var exts = Purgia.Core.SystemTools.BrowserExtensions.ReadChromiumProfile(new("Chrome", Path.GetDirectoryName(cud)!, "", "chrome"), cud);
        Check(exts.Count == 2 && exts.Any(e => e.Name == "Nice Helper" && e.Enabled && !e.OutsideStore && !e.AllSites && e.Profile == "Work")
              && exts.Any(e => e.Name == "Coupon Finder" && !e.Enabled && e.OutsideStore && e.AllSites && e.PageUrl == $"chrome://extensions/?id={b}"),
            "browser extensions: Chromium names, state, store origin and all-sites access; components hidden");

        var ffp = Path.Combine(root, "ff", "abcd.default-release");
        Directory.CreateDirectory(ffp);
        var xpi = Path.Combine(ffp, "extensions", "x@y.xpi"); Directory.CreateDirectory(Path.GetDirectoryName(xpi)!); File.WriteAllBytes(xpi, new byte[77]);
        File.WriteAllText(Path.Combine(ffp, "extensions.json"), """
            {"addons":[{"id":"x@y","type":"extension","location":"app-profile","version":"3.1","active":true,"signedState":2,"path":XPI,
              "defaultLocale":{"name":"Tab Saver"},"userPermissions":{"origins":["<all_urls>"]}},
             {"id":"sys@mozilla","type":"extension","location":"app-system-defaults","version":"1"}]}
            """.Replace("XPI", System.Text.Json.JsonSerializer.Serialize(xpi)));
        var ffx = Purgia.Core.SystemTools.BrowserExtensions.ReadFirefoxProfile(ffp, "");
        Check(ffx.Count == 1 && ffx[0].Name == "Tab Saver" && ffx[0].AllSites && !ffx[0].OutsideStore && ffx[0].Size == 77 && ffx[0].Profile == "default-release",
            "browser extensions: Firefox user add-ons, system add-ons hidden");
    }

    // ---- estimated time left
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

    // ---- secure erase and deep leftover scan
    {
        var W = Purgia.Core.IO.WipeMethods.All;
        int PassesOf(string id) => Purgia.Core.IO.WipeMethods.Get(id).Passes.Count;
        var g = Purgia.Core.IO.WipeMethods.Get("gutmann").Passes;
        Check(PassesOf("gutmann") == 35 && PassesOf("dod-ece") == 7 && PassesOf("rcmp") == 7 && PassesOf("schneier") == 7 && PassesOf("vsitr") == 7 && PassesOf("dod-e") == 3 && PassesOf("hmg-enhanced") == 3
              && PassesOf("af5020") == 3 && PassesOf("ar380") == 3 && PassesOf("gost") == 2 && PassesOf("hmg-baseline") == 1 && PassesOf("random") == 1 && Purgia.Core.IO.WipeMethods.Get("headtail").HeadAndTailOnly
              && g[4].Pattern.SequenceEqual(new byte[] { 0x55 }) && g[6].Pattern.SequenceEqual(new byte[] { 0x92, 0x49, 0x24 }) && g[9].Pattern[0] == 0x00 && g[24].Pattern[0] == 0xFF
              && g[30].Pattern.SequenceEqual(new byte[] { 0xDB, 0x6D, 0xB6 }) && g[0].Kind == Purgia.Core.IO.PassKind.Random && g[34].Kind == Purgia.Core.IO.PassKind.Random
              && W.Select(m => m.Id).Distinct().Count() == W.Count,
            "secure erase: standards have the right passes (Gutmann 35 with its patterns, DoD, RCMP, VSITR, GOST...)");

        var verified = W.Where(m => m.Verify && m.Id != "random-verify").ToList();
        Check(verified.Count == 8 && W.Count == 23 && Purgia.Core.IO.WipeMethods.Default is { Id: "nist", Verify: true } && verified.All(m =>
              {
                  var plain = Purgia.Core.IO.WipeMethods.Get(m.Id + "-noverify");
                  return plain.Id == m.Id + "-noverify" && !plain.Verify && plain.Passes.SequenceEqual(m.Passes) && plain.Name == m.Name && m.Display.EndsWith(", verified)") && !plain.Display.Contains("verified")
                         && Purgia.Core.IO.Wiper.Planned(1000, plain) == 1000 * m.Passes.Count;
              }) && W.Select(m => m.Display).Distinct().Count() == W.Count, "secure erase: every verified method also comes without the read-back, only the verified one says so");

        using (var rs = new Purgia.Core.IO.RandomStream())
        {
            var a1 = new byte[100]; var a2 = new byte[60]; var a3 = new byte[40];
            rs.Fill(a1, 100, 1000); rs.Fill(a2, 60, 1000); rs.Fill(a3, 40, 1060);
            Check(a1.Take(60).SequenceEqual(a2) && a1.Skip(60).SequenceEqual(a3) && a1.Any(b => b != 0),
                "secure erase: random data can be produced again for any offset (so it can be verified)");
        }

        var mem = new byte[10000];
        var dod = Purgia.Core.IO.WipeMethods.Get("dod-e");
        var regions = Purgia.Core.IO.Wiper.Regions(mem.Length, dod);
        bool ok = Purgia.Core.IO.Wiper.Overwrite((pos, b, n) => Array.Copy(b, 0, mem, pos, n), (pos, b, n) => { Array.Copy(mem, pos, b, 0, n); return n; }, () => { }, regions, dod, null, CancellationToken.None, chunk: 4096);
        var nist = Purgia.Core.IO.WipeMethods.Get("nist");
        bool okNist = Purgia.Core.IO.Wiper.Overwrite((pos, b, n) => Array.Copy(b, 0, mem, pos, n), (pos, b, n) => { Array.Copy(mem, pos, b, 0, n); return n; }, () => { }, regions, nist, null, CancellationToken.None, chunk: 4096);
        bool zeros = mem.All(b => b == 0);
        bool bad = Purgia.Core.IO.Wiper.Overwrite((pos, b, n) => { }, (pos, b, n) => { Array.Copy(mem, pos, b, 0, n); b[0] ^= 1; return n; }, () => { }, regions, nist, null, CancellationToken.None, chunk: 4096);
        var plainPasses = new List<byte>(); int readBacks = 0;
        bool plainOk = Purgia.Core.IO.Wiper.Overwrite((pos, b, n) => { if (pos == 0) plainPasses.Add(b[0]); Array.Copy(b, 0, mem, pos, n); }, (_, _, n) => { readBacks++; return n; }, () => { },
            regions, Purgia.Core.IO.WipeMethods.Get("rcmp-noverify"), null, CancellationToken.None, chunk: 4096);
        Check(plainOk && readBacks == 0 && plainPasses.Count == 7 && plainPasses.Take(6).SequenceEqual(new byte[] { 0, 0xFF, 0, 0xFF, 0, 0xFF }) && mem.Distinct().Count() > 100,
            "secure erase: without verification every pass is still written, nothing is read back");
        var vsitr = Purgia.Core.IO.WipeMethods.Get("vsitr");
        Purgia.Core.IO.Wiper.Overwrite((pos, b, n) => Array.Copy(b, 0, mem, pos, n), null, () => { }, regions, vsitr, null, CancellationToken.None, chunk: 4096);
        var ht = Purgia.Core.IO.Wiper.Regions(100_000, Purgia.Core.IO.WipeMethods.Get("headtail"));
        Check(ok && okNist && zeros && !bad && mem.All(b => b == 0xAA) && ht.Count == 2 && ht[1].Start == 100_000 - 16384
              && Purgia.Core.IO.Wiper.Planned(1000, dod) == 4000 && Purgia.Core.IO.Wiper.Planned(1000, vsitr) == 7000,
            "secure erase: every pass written, last pass read back, a wrong read-back is caught");

        var wr = Path.Combine(root, "wipe");
        var keep = Path.Combine(root, "wipekeep");
        Directory.CreateDirectory(Path.Combine(wr, "sub", "deep")); Directory.CreateDirectory(keep);
        File.WriteAllText(Path.Combine(wr, "a.txt"), "secret one");
        File.WriteAllBytes(Path.Combine(wr, "sub", "deep", "b.bin"), new byte[70_000]);
        File.WriteAllText(Path.Combine(keep, "outside.txt"), "must survive");
        string? wLinkKind = CreateDirectoryLink(Path.Combine(wr, "sub", "link"), keep);
        var wSingle = Path.Combine(root, "single.doc"); File.WriteAllText(wSingle, "top secret");
        bool fileOk = Purgia.Core.IO.Wiper.WipeFile(wSingle, dod, null, CancellationToken.None, out var ferr, checkSafety: false);
        var fr = Purgia.Core.IO.Wiper.WipeFolder(wr, nist, null, CancellationToken.None, checkSafety: false);
        Check(fileOk && ferr is null && !File.Exists(wSingle) && !Directory.Exists(wr) && fr.Files == 2 && fr.Failed == 0
              && File.Exists(Path.Combine(keep, "outside.txt")) && File.ReadAllText(Path.Combine(keep, "outside.txt")) == "must survive",
            $"secure erase: file and folder tree erased, link target untouched ({wLinkKind ?? "no link"})");

        var wAuto = Path.Combine(root, "autowipe.tmp"); File.WriteAllText(wAuto, "cache");
        Purgia.Core.IO.Deleter.SecureMethod = Purgia.Core.IO.WipeMethods.Get("random");
        var dres = new Purgia.Core.IO.DeleteResult();
        bool autoOk = Purgia.Core.IO.Deleter.TryDeleteFile(wAuto, 5, dres);
        Purgia.Core.IO.Deleter.SecureMethod = null;
        Check(autoOk && !File.Exists(wAuto) && dres.FilesDeleted == 1, "secure erase: everything Purgia deletes can be overwritten automatically");

        // hard links: another name shares the data
        foreach (var way in new[] { "wipe", "delete", "folder", "noverify" })
        {
            Directory.CreateDirectory(Path.Combine(root, "hl", way));
            var one = Path.Combine(root, "hl", way, "one.txt"); var two = Path.Combine(root, "hl", way + "-two.txt");
            File.WriteAllText(one, "shared data");
            Purgia.Core.IO.HardLinks.Create(two, one);
            int elsewhere = 1;
            if (way == "wipe") Purgia.Core.IO.Wiper.WipeFile(one, nist, null, CancellationToken.None, out _, checkSafety: false);
            else if (way == "noverify") Purgia.Core.IO.Wiper.WipeFile(one, Purgia.Core.IO.WipeMethods.Get("nist-noverify"), null, CancellationToken.None, out _, checkSafety: false);
            else if (way == "folder") elsewhere = Purgia.Core.IO.Wiper.WipeFolder(Path.GetDirectoryName(one)!, nist, null, CancellationToken.None, checkSafety: false).KeptElsewhere;
            else Purgia.Core.IO.SecureDelete.OverwriteAndDelete(one, 1, CancellationToken.None, out _);
            Check(!File.Exists(one) && File.ReadAllText(two) == "shared data" && elsewhere == 1, $"secure erase: the other name of a hard link keeps its data ({way})");
        }
        var pair = Path.Combine(root, "hl", "pair"); Directory.CreateDirectory(pair);
        File.WriteAllText(Path.Combine(pair, "1"), "x"); Purgia.Core.IO.HardLinks.Create(Path.Combine(pair, "2"), Path.Combine(pair, "1"));
        var pairResult = Purgia.Core.IO.Wiper.WipeFolder(pair, nist, null, CancellationToken.None, checkSafety: false);
        Check(pairResult is { Files: 2, KeptElsewhere: 0 } && !Directory.Exists(pair), "secure erase: with all its names selected the data is overwritten");

        // read-back from the drive, sizes around the sector and the buffer
        foreach (var size in new[] { 0, 1, 4095, 4096, 5000, (1 << 20) + 7, (3 << 20) + 4097 })
        {
            var f = Path.Combine(root, "raw.bin"); File.WriteAllBytes(f, Enumerable.Repeat((byte)7, size).ToArray());
            foreach (var id in new[] { "dod-e", "headtail" })
            {
                if (!File.Exists(f)) File.WriteAllBytes(f, new byte[size]);
                var method = Purgia.Core.IO.WipeMethods.Get(id) with { Verify = true };
                bool erased = Purgia.Core.IO.Wiper.WipeFile(f, method, null, CancellationToken.None, out var why, checkSafety: false);
                Check(erased && why is null && !File.Exists(f), $"secure erase: {size} B verified with {id}");
            }
        }

        // duplicates are compared again before one is deleted
        string Dup(string n, string text) { var f = Path.Combine(root, "dup-" + n); File.WriteAllText(f, text); return f; }
        var d1 = Dup("1", "same"); var d2 = Dup("2", "same"); var d3 = Dup("3", "diff");
        Check(Purgia.Core.IO.HardLinks.HasOtherCopy(d1, new[] { d3, d2 }) && !Purgia.Core.IO.HardLinks.HasOtherCopy(d1, new[] { d3 })
              && !Purgia.Core.IO.HardLinks.HasOtherCopy(d1, new[] { d1, Path.Combine(root, "missing") }), "duplicates: the last copy is not deleted");

        var wDisks = Purgia.Core.IO.Wiper.ParseDisks("""
            [{"Number":0,"Name":"Samsung 990","Size":1000204886016,"Bus":"NVMe","IsSystem":true,"IsBoot":true,"Media":"SSD","Letters":["C"]},
             {"Number":2,"Name":"USB Stick","Size":32000000000,"Bus":"USB","IsSystem":false,"IsBoot":false,"Media":"Unspecified","Letters":"E"}]
            """);
        Check(wDisks.Count == 2 && Purgia.Core.IO.Wiper.DiskRefusal(wDisks[0]) is not null && wDisks[0].IsSsd && wDisks[1].Letters.Single() == "E"
              && wDisks[1].Display.Contains("USB Stick") && !wDisks[1].IsSsd,
            "secure erase: disks listed, the Windows disk refused");
        var stick = wDisks[1];
        Check(stick.IsSameAs(stick with { Letters = new() { "E" } }) && !stick.IsSameAs(stick with { Name = "Backup disk" }) && !stick.IsSameAs(stick with { Serial = "123" })
              && !stick.IsSameAs(stick with { Letters = new() { "F" } }), "secure erase: another disk with the same number is recognized");

        var refs = new List<(string Path, Purgia.Core.SystemTools.LeftoverConfidence Confidence)> { (@"C:\Program Files\Tool\", Purgia.Core.SystemTools.LeftoverConfidence.High), (@"C:\Users\u\AppData\Roaming\Tool\", Purgia.Core.SystemTools.LeftoverConfidence.Medium) };
        Check(Purgia.Core.SystemTools.Leftovers.References("\"C:\\Program Files\\Tool\\tool.exe\" --open \"%1\"", refs) == Purgia.Core.SystemTools.LeftoverConfidence.High
              && Purgia.Core.SystemTools.Leftovers.References(@"c:\program files\tool", refs) == Purgia.Core.SystemTools.LeftoverConfidence.High
              && Purgia.Core.SystemTools.Leftovers.References(@"C:\Users\u\AppData\Roaming\Tool\cfg.ini", refs) == Purgia.Core.SystemTools.LeftoverConfidence.Medium
              && Purgia.Core.SystemTools.Leftovers.References(@"C:\Program Files\Toolbox\x.exe", refs) is null
              && Purgia.Core.SystemTools.Leftovers.References(null, refs) is null,
            "deep scan: registry values pointing into the program's folders are recognized (not similar names)");
        var dr = Path.Combine(root, "deeproots"); var dpf = Path.Combine(dr, "PF");
        Directory.CreateDirectory(Path.Combine(dpf, "Gone"));
        var tgt = new Purgia.Core.SystemTools.LeftoverTarget { Name = "Gone", InstallLocation = Path.Combine(dpf, "Gone2"), Exes = { Path.Combine(dpf, "Gone2", "bin", "g.exe") } };
        var rp = Purgia.Core.SystemTools.Leftovers.ReferencePaths(tgt,
            new[] { new Purgia.Core.SystemTools.Leftover { Kind = Purgia.Core.SystemTools.LeftoverKind.Folder, Path = Path.Combine(dpf, "Gone"), Confidence = Purgia.Core.SystemTools.LeftoverConfidence.Medium } },
            new[] { dpf }, new[] { Path.Combine(dpf, "Gone2", "bin", "shared.exe") });
        Check(rp.Count == 1 && rp[0].Path.EndsWith("Gone" + "\\") && rp[0].Confidence == Purgia.Core.SystemTools.LeftoverConfidence.Medium,
            "deep scan: reference folders include found folders, never a folder holding another program");
    }

    // ---- document metadata: Office, OpenDocument, PDF, 97-2003, PNG, WebP
    {
        var md = Path.Combine(root, "meta"); Directory.CreateDirectory(md);
        void Zip(string file, params (string Name, string Text)[] entries)
        {
            using var fs = File.Create(file);
            using var z = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create);
            foreach (var (n, t) in entries)
            {
                var e = z.CreateEntry(n, n == "mimetype" ? System.IO.Compression.CompressionLevel.NoCompression : System.IO.Compression.CompressionLevel.Optimal);
                using var w = new StreamWriter(e.Open(), new System.Text.UTF8Encoding(false)); w.Write(t);
            }
        }
        string ZipText(string file, string name)
        {
            using var z = System.IO.Compression.ZipFile.OpenRead(file);
            var e = z.GetEntry(name); if (e is null) return "<missing>";
            using var r = new StreamReader(e.Open()); return r.ReadToEnd();
        }
        var mDocx = Path.Combine(md, "report.docx");
        Zip(mDocx,
            ("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>"),
            ("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"word/document.xml\" Type=\"x\"/><Relationship Id=\"rId2\" Target=\"docProps/thumbnail.jpeg\" Type=\"t\"/></Relationships>"),
            ("docProps/core.xml", "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\"><dc:creator>John Smith</dc:creator><cp:lastModifiedBy>Jane Doe</cp:lastModifiedBy><dc:title>Budget</dc:title><dcterms:created>2024-01-02T03:04:05Z</dcterms:created></cp:coreProperties>"),
            ("docProps/app.xml", "<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/extended-properties\"><Application>Microsoft Office Word</Application><Company>ACME Corp</Company><TotalTime>42</TotalTime></Properties>"),
            ("docProps/custom.xml", "<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/custom-properties\"><property name=\"Client\"><vt:lpwstr xmlns:vt=\"v\">Mega Bank</vt:lpwstr></property></Properties>"),
            ("docProps/thumbnail.jpeg", "jpegdata"),
            ("word/document.xml", "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:ins w:author=\"Jane Doe\" w:id=\"1\"><w:r><w:t>Secret plan</w:t></w:r></w:ins></w:p></w:body></w:document>"),
            ("word/comments.xml", "<w:comments xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:comment w:author=\"Bob Lee\" w:initials=\"BL\"><w:p/></w:comment></w:comments>"));
        var dm = Purgia.Core.Analysis.DocumentMetadata.Inspect(mDocx)!;
        string F(Purgia.Core.Analysis.DocMeta m, string name) => m.Fields.FirstOrDefault(f => f.Name == name)?.Value ?? "";
        bool beforeOk = F(dm, "Author") == "John Smith" && F(dm, "Last saved by") == "Jane Doe" && F(dm, "Company") == "ACME Corp" && F(dm, "Custom: Client") == "Mega Bank"
            && F(dm, "Comment and change authors").Contains("Bob Lee") && F(dm, "Comment and change authors").Contains("Jane Doe") && dm.Warnings.Any(w => w.Contains("preview"));
        var (dchanged, _) = Purgia.Core.Analysis.DocumentMetadata.Clean(mDocx);
        var dm2 = Purgia.Core.Analysis.DocumentMetadata.Inspect(mDocx)!;
        Check(beforeOk && dchanged && dm2.Error is null && !dm2.HasPersonal && F(dm2, "Created").StartsWith("2024") && ZipText(mDocx, "docProps/thumbnail.jpeg") == "<missing>"
              && !ZipText(mDocx, "_rels/.rels").Contains("thumbnail") && ZipText(mDocx, "word/document.xml").Contains("Secret plan") && ZipText(mDocx, "word/document.xml").Contains("w:author=\"Author\""),
            "metadata: Word author, company, custom fields, comment and change authors and preview removed; text kept");

        var odt = Path.Combine(md, "letter.odt");
        Zip(odt,
            ("mimetype", "application/vnd.oasis.opendocument.text"),
            ("META-INF/manifest.xml", "<manifest:manifest xmlns:manifest=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0\"><manifest:file-entry manifest:full-path=\"/\"/><manifest:file-entry manifest:full-path=\"Thumbnails/thumbnail.png\"/></manifest:manifest>"),
            ("meta.xml", "<office:document-meta xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:meta=\"urn:oasis:names:tc:opendocument:xmlns:meta:1.0\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><office:meta><meta:initial-creator>Eva Novak</meta:initial-creator><dc:creator>Eva Novak</dc:creator><meta:generator>LibreOffice/7.6</meta:generator></office:meta></office:document-meta>"),
            ("content.xml", "<office:document-content xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><office:annotation><dc:creator>Peter Kral</dc:creator></office:annotation></office:document-content>"),
            ("Thumbnails/thumbnail.png", "png"));
        var om = Purgia.Core.Analysis.DocumentMetadata.Inspect(odt)!;
        bool obefore = F(om, "Author") == "Eva Novak" && F(om, "Comment and change authors") == "Peter Kral";
        Purgia.Core.Analysis.DocumentMetadata.Clean(odt);
        var om2 = Purgia.Core.Analysis.DocumentMetadata.Inspect(odt)!;
        using (var oz = System.IO.Compression.ZipFile.OpenRead(odt))
            Check(obefore && !om2.HasPersonal && oz.Entries[0].FullName == "mimetype" && oz.Entries[0].CompressedLength == oz.Entries[0].Length
                  && ZipText(odt, "Thumbnails/thumbnail.png") == "<missing>" && !ZipText(odt, "META-INF/manifest.xml").Contains("Thumbnails") && F(om2, "Application").StartsWith("LibreOffice"),
                "metadata: OpenDocument author, comment authors and preview removed; mimetype stays first and stored");

        var mPdf = Path.Combine(md, "contract.pdf");
        var pdfText = "%PDF-1.7\n1 0 obj\n<< /Type /Catalog /Metadata 3 0 R >>\nendobj\n" +
            "2 0 obj\n<< /Author (John \\(JS\\) Smith) /Title <FEFF0042007500640067006500740020> /Producer (Acrobat) /CreationDate (D:20240131120000+01'00') >>\nendobj\n" +
            "3 0 obj\n<< /Type /Metadata /Subtype /XML /Length 300 >>\nstream\n<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
            "<rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\" xmlns:pdfaid=\"http://www.aiim.org/pdfa/ns/id/\" xmp:CreatorTool=\"Word\" pdfaid:part=\"2\">" +
            "<dc:creator><rdf:Seq><rdf:li>John Smith</rdf:li></rdf:Seq></dc:creator></rdf:Description></rdf:RDF></x:xmpmeta>\nendstream\nendobj\n" +
            "trailer\n<< /Root 1 0 R /Info 2 0 R >>\n%%EOF\n";
        File.WriteAllText(mPdf, pdfText, System.Text.Encoding.Latin1);
        var pm = Purgia.Core.Analysis.DocumentMetadata.Inspect(mPdf)!;
        bool pbefore = F(pm, "Author") == "John (JS) Smith" && F(pm, "Title") == "Budget" && F(pm, "Created") == "2024-01-31 12:00" && F(pm, "Author (XMP)") == "John Smith";
        long plen = new FileInfo(mPdf).Length;
        var (pchanged, _) = Purgia.Core.Analysis.DocumentMetadata.Clean(mPdf);
        var after = File.ReadAllText(mPdf, System.Text.Encoding.Latin1);
        var pm2 = Purgia.Core.Analysis.DocumentMetadata.Inspect(mPdf)!;
        Check(pbefore && pchanged && new FileInfo(mPdf).Length == plen && !after.Contains("Smith") && !after.Contains("Acrobat") && after.Contains("pdfaid:part=\"2\"")
              && after.Contains("/Author (") && after.IndexOf("3 0 obj") == pdfText.IndexOf("3 0 obj") && !pm2.HasPersonal,
            "metadata: PDF author, title and XMP blanked in place - same length, objects stay where the index says, PDF/A mark kept");

        // Word 97-2003: a minimal compound file with a summary stream in the mini stream
        static byte[] PropSet(params (int Id, uint Type, byte[] Value)[] props)
        {
            var set = new List<byte>();
            int headerLen = 8 + props.Length * 8;
            var values = new List<byte>(); var offsets = new List<int>();
            foreach (var p in props)
            {
                offsets.Add(headerLen + values.Count);
                values.AddRange(BitConverter.GetBytes(p.Type)); values.AddRange(p.Value);
                while (values.Count % 4 != 0) values.Add(0);
            }
            set.AddRange(BitConverter.GetBytes(headerLen + values.Count)); set.AddRange(BitConverter.GetBytes(props.Length));
            for (int kk = 0; kk < props.Length; kk++) { set.AddRange(BitConverter.GetBytes(props[kk].Id)); set.AddRange(BitConverter.GetBytes(offsets[kk])); }
            set.AddRange(values);
            var s = new List<byte> { 0xFE, 0xFF, 0, 0, 0, 0, 0, 0 }; s.AddRange(new byte[16]); s.AddRange(BitConverter.GetBytes(1));
            s.AddRange(new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9").ToByteArray()); s.AddRange(BitConverter.GetBytes(48));
            s.AddRange(set);
            return s.ToArray();
        }
        static byte[] Lpstr(string t) { var b = System.Text.Encoding.Latin1.GetBytes(t + "\0"); return BitConverter.GetBytes(b.Length).Concat(b).ToArray(); }
        var summary = PropSet((1, 2, BitConverter.GetBytes((short)1252).Concat(new byte[2]).ToArray()), (2, 30, Lpstr("Offer")), (4, 30, Lpstr("Karol Maly")), (8, 30, Lpstr("Zuzana Velka")),
            (12, 64, BitConverter.GetBytes(new DateTime(2023, 5, 6, 7, 8, 0, DateTimeKind.Utc).ToFileTimeUtc())));
        int miniSectors = (summary.Length + 63) / 64;
        var cfb = new byte[512 * 5];
        void W32(int at, uint v) => BitConverter.GetBytes(v).CopyTo(cfb, at);
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(cfb, 0);
        BitConverter.GetBytes((ushort)0x3E).CopyTo(cfb, 0x18); BitConverter.GetBytes((ushort)3).CopyTo(cfb, 0x1A); BitConverter.GetBytes((ushort)0xFFFE).CopyTo(cfb, 0x1C);
        BitConverter.GetBytes((ushort)9).CopyTo(cfb, 0x1E); BitConverter.GetBytes((ushort)6).CopyTo(cfb, 0x20);
        W32(0x2C, 1); W32(0x30, 1); W32(0x38, 4096); W32(0x3C, 2); W32(0x40, 1); W32(0x44, 0xFFFFFFFE); W32(0x48, 0);
        for (int kk = 0; kk < 109; kk++) W32(0x4C + kk * 4, kk == 0 ? 0u : 0xFFFFFFFF);
        int sec(int n) => 512 * (n + 1);
        for (int kk = 0; kk < 128; kk++) W32(sec(0) + kk * 4, 0xFFFFFFFF);
        W32(sec(0), 0xFFFFFFFD); W32(sec(0) + 4, 0xFFFFFFFE); W32(sec(0) + 8, 0xFFFFFFFE); W32(sec(0) + 12, 0xFFFFFFFE);
        void Dir(int idx, string name, byte type, uint start, uint size)
        {
            int e = sec(1) + idx * 128;
            var nb = System.Text.Encoding.Unicode.GetBytes(name + "\0"); nb.CopyTo(cfb, e);
            BitConverter.GetBytes((ushort)nb.Length).CopyTo(cfb, e + 0x40); cfb[e + 0x42] = type;
            W32(e + 0x44, 0xFFFFFFFF); W32(e + 0x48, 0xFFFFFFFF); W32(e + 0x4C, idx == 0 ? 1u : 0xFFFFFFFF); W32(e + 0x74, start); W32(e + 0x78, size);
        }
        Dir(0, "Root Entry", 5, 3, (uint)(miniSectors * 64)); Dir(1, "\u0005SummaryInformation", 2, 0, (uint)summary.Length);
        for (int kk = 0; kk < 128; kk++) W32(sec(2) + kk * 4, kk < miniSectors - 1 ? (uint)(kk + 1) : kk == miniSectors - 1 ? 0xFFFFFFFE : 0xFFFFFFFF);
        summary.CopyTo(cfb, sec(3));
        var doc = Path.Combine(md, "old.doc"); File.WriteAllBytes(doc, cfb);
        var wm = Purgia.Core.Analysis.DocumentMetadata.Inspect(doc)!;
        bool wbefore = F(wm, "Author") == "Karol Maly" && F(wm, "Last saved by") == "Zuzana Velka" && F(wm, "Title") == "Offer" && F(wm, "Created").StartsWith("2023-05-06");
        Purgia.Core.Analysis.DocumentMetadata.Clean(doc);
        var wm2 = Purgia.Core.Analysis.DocumentMetadata.Inspect(doc)!;
        Check(wbefore && wm2.Error is null && F(wm2, "Author") == "" && F(wm2, "Last saved by") == "" && F(wm2, "Title") == "Offer" && new FileInfo(doc).Length == cfb.Length,
            $"metadata: Word 97-2003 author and last saved by blanked in place ({wm.Error ?? "ok"})");

        byte[] Chunk(string type, byte[] data) => BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(data.Length)).Concat(System.Text.Encoding.ASCII.GetBytes(type)).Concat(data).Concat(new byte[4]).ToArray();
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.Concat(Chunk("IHDR", new byte[13])).Concat(Chunk("tEXt", System.Text.Encoding.Latin1.GetBytes("Author\0Lukas")))
            .Concat(Chunk("IDAT", new byte[] { 1, 2, 3 })).Concat(Chunk("IEND", Array.Empty<byte>())).ToArray();
        var pngm = new Purgia.Core.Analysis.DocMeta { Path = "x.png", Kind = "PNG" };
        Purgia.Core.Analysis.DocumentMetadata.InspectPng(png, pngm);
        var cleanPng = Purgia.Core.Analysis.DocumentMetadata.CleanPng(png)!;
        byte[] Riff(string type, byte[] data) => System.Text.Encoding.ASCII.GetBytes(type).Concat(BitConverter.GetBytes(data.Length)).Concat(data).Concat(data.Length % 2 == 1 ? new byte[1] : Array.Empty<byte>()).ToArray();
        var body = System.Text.Encoding.ASCII.GetBytes("WEBP").Concat(Riff("VP8X", new byte[] { 0x0C, 0, 0, 0, 0, 0, 0, 0, 0, 0 })).Concat(Riff("VP8 ", new byte[] { 9, 9, 9 }))
            .Concat(Riff("EXIF", new byte[] { 1, 2 })).Concat(Riff("XMP ", new byte[] { 3 })).ToArray();
        var webp = System.Text.Encoding.ASCII.GetBytes("RIFF").Concat(BitConverter.GetBytes(body.Length)).Concat(body).ToArray();
        var cleanWebp = Purgia.Core.Analysis.DocumentMetadata.CleanWebp(webp)!;
        Check(F(pngm, "Author") == "Lukas" && cleanPng.Length == png.Length - 24 && !System.Text.Encoding.Latin1.GetString(cleanPng).Contains("Lukas") && System.Text.Encoding.Latin1.GetString(cleanPng).Contains("IDAT")
              && (cleanWebp[20] & 0x0C) == 0 && BitConverter.ToInt32(cleanWebp, 4) == cleanWebp.Length - 8 && !System.Text.Encoding.ASCII.GetString(cleanWebp).Contains("EXIF")
              && System.Text.Encoding.ASCII.GetString(cleanWebp).Contains("VP8 "),
            "metadata: PNG text chunks and WebP EXIF/XMP removed, picture data untouched");
    }

    // ---- manufacturer drivers and Driver Store cleanup
    {
        Check(Purgia.Core.SystemTools.VendorDrivers.NvidiaVersion("32.0.15.6094") == "560.94" && Purgia.Core.SystemTools.VendorDrivers.NvidiaVersion("31.0.15.5222") == "552.22"
              && Purgia.Core.SystemTools.VendorDrivers.NvidiaVersion("10.0.1") is null
              && Purgia.Core.SystemTools.VendorDrivers.IsNewer("621.47", "560.94") && !Purgia.Core.SystemTools.VendorDrivers.IsNewer("560.94", "560.94"),
            "vendor drivers: Windows driver version maps to the NVIDIA version");
        var nvJson = """{"Success":"1","IDS":[{"downloadInfo":{"Success":"1","Name":"GeForce%20Game%20Ready%20Driver","Version":"621.47","ReleaseDateTime":"Tue Dec 01, 2026","DetailsURL":"https://www.nvidia.com/x","DownloadURL":"https://us.download.nvidia.com/Windows/621.47/621.47-desktop-win10-win11-64bit-international-dch-whql.exe","series":[{"seriesname":"GeForce%20RTX%2040%20Series","products":[{"productName":"GeForce%20RTX%204070"},{"productName":"GeForce%20RTX%204090"}]}]}}]}""";
        var nv = Purgia.Core.SystemTools.VendorDrivers.ParseNvidia(nvJson)!;
        var lap = new Purgia.Core.SystemTools.GpuInfo("NVIDIA GeForce RTX 4070 Laptop GPU", "NVIDIA", "32.0.15.6094", null, "PCI\\VEN_10DE&DEV_2860");
        var quadro = new Purgia.Core.SystemTools.GpuInfo("NVIDIA RTX A2000", "NVIDIA", "32.0.15.6094", null, "PCI\\VEN_10DE&DEV_2531");
        Check(nv.Version == "621.47" && nv.Released == new DateTime(2026, 12, 1) && nv.Name == "GeForce Game Ready Driver" && lap.IsLaptop
              && Purgia.Core.SystemTools.VendorDrivers.Supports(nv, lap) && !Purgia.Core.SystemTools.VendorDrivers.Supports(nv, quadro)
              && Purgia.Core.SystemTools.VendorDrivers.IsOfficialDownload(nv.DownloadUrl)
              && !Purgia.Core.SystemTools.VendorDrivers.IsOfficialDownload("https://download.nvidia.com.evil.example/x.exe")
              && !Purgia.Core.SystemTools.VendorDrivers.IsOfficialDownload("http://us.download.nvidia.com/x.exe")
              && Purgia.Core.SystemTools.VendorDrivers.VendorOf("PCI\\VEN_1002&DEV_73BF", "") == "AMD" && Purgia.Core.SystemTools.VendorDrivers.VendorOf("PCI\\VEN_8086&DEV_A780", "") == "Intel",
            "vendor drivers: NVIDIA answer parsed, card support checked, only official https download servers accepted");

        var storeJson = """
            {"Packages":[
             {"Inf":"oem10.inf","Original":"C:\\Windows\\System32\\DriverStore\\FileRepository\\nvlt.inf_amd64_a\\nvlt.inf","Provider":"NVIDIA","Class":"Display","Version":"32.0.15.5222","Boot":false,"Date":"2024-03-01T00:00:00"},
             {"Inf":"oem11.inf","Original":"C:\\Windows\\System32\\DriverStore\\FileRepository\\nvlt.inf_amd64_b\\nvlt.inf","Provider":"NVIDIA","Class":"Display","Version":"32.0.15.6094","Boot":false,"Date":"2024-09-01T00:00:00"},
             {"Inf":"oem12.inf","Original":"C:\\Windows\\System32\\DriverStore\\FileRepository\\usbser.inf_amd64_c\\phone.inf","Provider":"Samsung","Class":"Ports","Version":"2.17.0.0","Boot":false,"Date":"2020-01-01T00:00:00"},
             {"Inf":"oem13.inf","Original":"C:\\Windows\\System32\\DriverStore\\FileRepository\\prn.inf_amd64_d\\prn.inf","Provider":"HP","Class":"Printer","Version":"1.0.0.0","Boot":false,"Date":"2019-01-01T00:00:00"},
             {"Inf":"oem14.inf","Original":"C:\\Windows\\System32\\DriverStore\\FileRepository\\ext.inf_amd64_e\\ext.inf","Provider":"Realtek","Class":"Extension","Version":"1.0.0.0","Boot":false,"Date":"2022-01-01T00:00:00"},
             {"Inf":"oem15.inf","Original":"C:\\Windows\\System32\\DriverStore\\FileRepository\\stor.inf_amd64_f\\stor.inf","Provider":"Intel","Class":"SCSIAdapter","Version":"18.0.0.0","Boot":true,"Date":"2021-01-01T00:00:00"},
             {"Inf":"oem16.inf","Original":"C:\\Windows\\System32\\DriverStore\\FileRepository\\stor.inf_amd64_g\\stor.inf","Provider":"Intel","Class":"SCSIAdapter","Version":"19.0.0.0","Boot":true,"Date":"2023-01-01T00:00:00"}],
             "Devices":[
             {"Id":"PCI\\VEN_10DE&DEV_2860\\4&1","Name":"NVIDIA GeForce RTX 4070","Present":true,"Inf":"oem11.inf"},
             {"Id":"USB\\VID_04E8&PID_6860\\R58","Name":"SAMSUNG Mobile USB Modem","Present":false,"Inf":"oem12.inf"},
             {"Id":"PCI\\VEN_8086&DEV_A77F\\3&1","Name":"Intel RST","Present":true,"Inf":"oem16.inf"}]}
            """.Replace("\n", "").Replace("\r", "");
        var (pkgs, devs) = Purgia.Core.SystemTools.DriverStore.Parse("WARNING: something\n" + storeJson);
        var cand = Purgia.Core.SystemTools.DriverStore.Analyze(pkgs, devs, p => p.Inf == "oem10.inf" ? 900_000_000 : 1000);
        Purgia.Core.SystemTools.StoreCandidate? C(string inf) => cand.FirstOrDefault(c => c.Package.Inf == inf);
        Check(pkgs.Count == 7 && devs.Count == 3 && pkgs[0].OriginalName == "nvlt.inf"
              && C("oem10.inf") is { Reason: Purgia.Core.SystemTools.StoreReason.OlderVersion, Recommended: true, Size: 900_000_000 }
              && C("oem11.inf") is null && C("oem16.inf") is null
              && C("oem12.inf") is { Reason: Purgia.Core.SystemTools.StoreReason.DeviceDisconnected, Recommended: false } && C("oem12.inf")!.GhostDevices.Count == 1
              && C("oem13.inf") is { Reason: Purgia.Core.SystemTools.StoreReason.NotUsed, Recommended: false }
              && C("oem14.inf") is null
              && C("oem15.inf") is { Reason: Purgia.Core.SystemTools.StoreReason.OlderVersion, Recommended: false }
              && cand[0].Package.Inf == "oem10.inf",
            "driver store: old versions pre-selected (not boot drivers), disconnected and unused offered unchecked, drivers in use and extensions left alone");
    }

    // ------------------------------------------------------------ deep scan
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

    // ------------------------------------------------------------ safeguards (Safeguards.cs)
    Console.WriteLine("Safeguards:");
    Safeguards.Run(P("safeguard"), Check, CreateDirectoryLink);

    // ------------------------------------------------------------ memory cleaner (pure logic)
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

    // ------------------------------------------------------------ surface test (pure logic)
    Console.WriteLine("Surface test:");
    {
        byte[] Head() => new byte[FileSystemProbe.HeadBytes];
        void StLe16(byte[] b, int o, int v) => BitConverter.TryWriteBytes(b.AsSpan(o), (ushort)v);
        void StLe32(byte[] b, int o, long v) => BitConverter.TryWriteBytes(b.AsSpan(o), (uint)v);
        void StLe64(byte[] b, int o, long v) => BitConverter.TryWriteBytes(b.AsSpan(o), v);
        void StAscii(byte[] b, int o, string t) => System.Text.Encoding.ASCII.GetBytes(t).CopyTo(b, o);

        var ntfs = Head(); StAscii(ntfs, 3, "NTFS    "); StLe16(ntfs, 11, 512); ntfs[13] = 8; StLe64(ntfs, 40, 2_000_000);
        var fsN = FileSystemProbe.Detect(ntfs);
        Check(fsN is { Name: "NTFS", BlockSize: 4096, Size: 1_024_000_000 }, "probe: NTFS with cluster and size");

        var fat = Head(); fat[0] = 0xEB; fat[510] = 0x55; fat[511] = 0xAA;
        StLe16(fat, 11, 512); fat[13] = 8; StLe16(fat, 14, 32); fat[16] = 2; StLe32(fat, 32, 4_000_000); StLe32(fat, 36, 3900);
        fat[66] = 0x29; StAscii(fat, 71, "USBSTICK   ");
        var fsF = FileSystemProbe.Detect(fat);
        Check(fsF is { Name: "FAT32", BlockSize: 4096, Label: "USBSTICK" } && fsF.DataOffset == (32 + 2 * 3900) * 512L, "probe: FAT32 data area offset and label");

        var exfat = Head(); StAscii(exfat, 3, "EXFAT   "); StLe64(exfat, 72, 1 << 20); StLe32(exfat, 88, 2048); exfat[108] = 9; exfat[109] = 8;
        Check(FileSystemProbe.Detect(exfat) is { Name: "exFAT", BlockSize: 131072, DataOffset: 2048 * 512 }, "probe: exFAT cluster heap");

        var extSb = Head(); StLe16(extSb, 1024 + 56, 0xEF53); StLe32(extSb, 1024 + 24, 2); StLe32(extSb, 1024 + 4, 1000); StLe32(extSb, 1024 + 96, 0x40); StAscii(extSb, 1024 + 120, "rootfs");
        Check(FileSystemProbe.Detect(extSb) is { Name: "ext4", Family: "Linux", BlockSize: 4096, Label: "rootfs" }, "probe: ext4 with label");
        var ext3 = Head(); StLe16(ext3, 1024 + 56, 0xEF53); StLe32(ext3, 1024 + 92, 0x4);
        Check(FileSystemProbe.Detect(ext3)?.Name == "ext3", "probe: ext3 (journal, no extents)");

        var btrfs = Head(); StAscii(btrfs, 0x10040, "_BHRfS_M"); StLe32(btrfs, 0x10000 + 0x90, 4096); StAscii(btrfs, 0x10000 + 0x12B, "data");
        Check(FileSystemProbe.Detect(btrfs) is { Name: "Btrfs", Label: "data" }, "probe: Btrfs");
        var xfs = Head(); StAscii(xfs, 0, "XFSB"); xfs[6] = 0x10; // block size 4096 big-endian
        Check(FileSystemProbe.Detect(xfs) is { Name: "XFS", BlockSize: 4096 }, "probe: XFS (big-endian)");
        var apfs = Head(); StAscii(apfs, 32, "NXSB"); StLe32(apfs, 36, 4096);
        Check(FileSystemProbe.Detect(apfs)?.Name == "APFS", "probe: APFS");
        var hfs = Head(); StAscii(hfs, 1024, "H+"); hfs[1027] = 4;
        Check(FileSystemProbe.Detect(hfs)?.Name == "HFS+", "probe: HFS+");
        var swap = Head(); StAscii(swap, 4096 - 10, "SWAPSPACE2");
        Check(FileSystemProbe.Detect(swap)?.Name == "Linux swap", "probe: Linux swap");
        var luks = Head(); StAscii(luks, 0, "LUKS"); luks[4] = 0xBA; luks[5] = 0xBE;
        Check(FileSystemProbe.Detect(luks)?.Family == "Container", "probe: LUKS is a container");
        var bl = Head(); StAscii(bl, 3, "-FVE-FS-");
        Check(FileSystemProbe.Detect(bl)?.Name == "BitLocker", "probe: BitLocker");
        var refs = Head(); StAscii(refs, 3, "ReFS");
        Check(FileSystemProbe.Detect(refs)?.Name == "ReFS", "probe: ReFS");
        var iso = Head(); StAscii(iso, 0x8001, "CD001");
        Check(FileSystemProbe.Detect(iso)?.Name == "ISO 9660", "probe: ISO 9660");
        Check(FileSystemProbe.Detect(Head()) is null, "probe: zeroes are not a file system");
        Check(FileSystemProbe.GptTypeName(new Guid("0FC63DAF-8483-4772-8E79-3D69D8477DE4")) == "Linux file system" && FileSystemProbe.MbrTypeName(0x83) == "Linux",
            "partition type names (GPT and MBR)");

        // IOCTL_DISK_GET_DRIVE_LAYOUT_EX buffer: GPT with two partitions
        var layout = new byte[48 + 3 * 144];
        StLe32(layout, 0, 1); StLe32(layout, 4, 3);
        void Entry(int i, long off, long len, int num, Guid type, string name)
        {
            int o = 48 + i * 144;
            StLe32(layout, o, 1); StLe64(layout, o + 8, off); StLe64(layout, o + 16, len); StLe32(layout, o + 24, num);
            type.ToByteArray().CopyTo(layout, o + 32);
            System.Text.Encoding.Unicode.GetBytes(name).CopyTo(layout, o + 72);
        }
        Entry(0, 1L << 20, 100L << 20, 1, new Guid("C12A7328-F81F-11D2-BA4B-00A0C93EC93B"), "EFI system partition");
        Entry(1, 200L << 20, 800L << 20, 2, new Guid("0FC63DAF-8483-4772-8E79-3D69D8477DE4"), "home");
        Entry(2, 0, 0, 3, Guid.Empty, ""); // empty slot
        var (style, entries) = DiskInventory.ParseLayout(layout);
        Check(style == "GPT" && entries.Count == 2 && entries[1].Name == "home" && entries[1].Offset == 200L << 20, "layout: GPT entries, names, empty slots skipped");

        var mbr = new byte[48 + 3 * 144];
        StLe32(mbr, 0, 0); StLe32(mbr, 4, 3);
        void MbrEntry(int i, long off, long len, byte type) { int o = 48 + i * 144; StLe64(mbr, o + 8, off); StLe64(mbr, o + 16, len); StLe32(mbr, o + 24, i + 1); mbr[o + 32] = type; }
        MbrEntry(0, 1L << 20, 50L << 20, 0x07); MbrEntry(1, 60L << 20, 500L << 20, 0x0F); MbrEntry(2, 61L << 20, 100L << 20, 0x83);
        var (mstyle, mentries) = DiskInventory.ParseLayout(mbr);
        Check(mstyle == "MBR" && mentries.Count == 2 && mentries.Any(e => e.MbrType == 0x83), "layout: MBR extended container skipped, logical partition kept");

        var stParts = entries.Select(e => new DiskArea { Kind = AreaKind.Partition, Number = e.Number, Offset = e.Offset, Length = e.Length }).ToList();
        long diskSize = (1000L << 20) + 16 * 1024;
        var areas = DiskInventory.ComputeAreas(stParts, diskSize, "GPT");
        Check(areas.Count == 5 && areas[0].Kind == AreaKind.PartitionTable && areas[2].Kind == AreaKind.Unallocated && areas[4].Kind == AreaKind.PartitionTable
              && areas.Sum(a => a.Length) == diskSize, "areas: table, gap and backup GPT cover the whole disk");
        var dmap = new DiskMap { Disk = new DiskInfo(1, "Test", "", "SATA", diskSize, 512, 4096, false, false), Style = "GPT", Areas = areas };
        Check(dmap.Find(150L << 20)?.Kind == AreaKind.Unallocated && dmap.Find(300L << 20)?.Number == 2 && dmap.Find(0)?.Kind == AreaKind.PartitionTable,
            "disk map finds the area of an offset");

        // bad sector mapping without Windows: unallocated, partition table, foreign file system with a hint
        areas[3].Fs = new FsInfo("ext4", "Linux", null, 4096);
        var mapped = BadSectorMapper.Map(dmap, new[] { new BadSector(150L << 20, 4096, 23), new BadSector((200L << 20) + 8192, 4096, 23), new BadSector(512, 512, 27) }, null, CancellationToken.None);
        Check(mapped.Count == 3 && mapped[0].Impact == Impact.Metadata && mapped[1].Impact == Impact.None, "mapping: GPT header is critical, unallocated harmless");
        Check(mapped[2].What.Contains("block 2") && mapped[2].Hint!.Contains("icheck 2"), "mapping: ext4 block number and debugfs hint");

        Check(SurfaceScanner.Classify(3) == BlockClass.Under5ms && SurfaceScanner.Classify(160) == BlockClass.Under500ms && SurfaceScanner.Classify(900) == BlockClass.Over500ms,
            "latency classes");
        var stMerged = SurfaceScanner.Merge(new[] { new BadSector(8192, 4096, 23), new BadSector(0, 4096, 23), new BadSector(4096, 4096, 27), new BadSector(65536, 512, 23) });
        Check(stMerged.Count == 2 && stMerged[0] is { Offset: 0, Length: 12288 } && stMerged[1].Offset == 65536, "adjacent bad runs merge");

        // FSCTL_LOOKUP_STREAM_FROM_CLUSTER output
        var look = new byte[256];
        StLe32(look, 0, 12); StLe32(look, 4, 2);
        var n1 = System.Text.Encoding.Unicode.GetBytes("\\Users\\a.txt::$DATA\0");
        StLe32(look, 12, 24 + n1.Length); StLe32(look, 16, 0x01000000); StLe64(look, 28, 77); n1.CopyTo(look, 36);
        int e2 = 12 + 24 + n1.Length;
        var n2 = System.Text.Encoding.Unicode.GetBytes("\\pagefile.sys::$DATA\0");
        StLe32(look, e2, 0); StLe32(look, e2 + 4, 0x1); StLe64(look, e2 + 16, 78); n2.CopyTo(look, e2 + 24);
        var found = BadSectorMapper.ParseLookupOutput(look);
        Check(found.Count == 2 && found[0] is { Cluster: 77, Name: "\\Users\\a.txt::$DATA" } && found[1].Flags == 1, "NTFS cluster lookup output parsed");
    }

}
catch (Exception ex)
{
    failed++;
    Console.WriteLine("EXCEPTION: " + ex);
}
finally
{
    try { Directory.Delete(root, true); } catch { }
}

Console.WriteLine($"\n{passed} OK, {failed} FAIL");
return failed == 0 ? 0 : 1;

// symlinks need admin/Developer Mode on Windows; junctions don't
static string? CreateDirectoryLink(string link, string target)
{
    try { Directory.CreateSymbolicLink(link, target); return "symlink"; }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    if (!OperatingSystem.IsWindows()) return null;
    try
    {
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = System.Diagnostics.Process.Start(psi)!;
        p.WaitForExit(10_000);
        return Directory.Exists(link) ? "junction" : null;
    }
    catch { return null; }
}

/// <summary>Reports at once, unlike Progress</summary>
sealed class Instantly(Action<(long Done, long Total)> report) : IProgress<(long Done, long Total)>
{
    public void Report((long Done, long Total) value) => report(value);
}
