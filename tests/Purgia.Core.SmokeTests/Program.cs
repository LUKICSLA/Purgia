// Core smoke tests (also run outside Windows)
using Purgia.Core.Analysis;
using Purgia.Core.Cleaning;
using Purgia.Core.IO;
using Purgia.Core.RegistryCleaning;
using Purgia.Core.SystemTools;
using Purgia.Core.Defrag;
using Purgia.Core.Util;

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
void Mk(string path, int bytes = 10, DateTime? mtime = null, byte fill = 1)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    var data = new byte[bytes];
    Array.Fill(data, fill);
    File.WriteAllBytes(path, data);
    if (mtime is { } t) File.SetLastWriteTimeUtc(path, t);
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
        WorstDiskLevel = 0, OutdatedApps = 0, LastCleanUtc = now.AddDays(-3),
    }, now);
    Check(healthy.Score == 100 && healthy.Grade == "Excellent", $"healthy PC = 100 ({healthy.Score})");
    var sick = Purgia.Core.Analysis.HealthScore.Evaluate(new()
    {
        SystemTotalBytes = 500L << 30, SystemFreeBytes = 15L << 30, JunkBytes = 8L << 30, StartupEnabled = 20,
        WorstDiskLevel = 2, OutdatedApps = 12, LastCleanUtc = null, OtherLowDrives = new[] { "D:" },
    }, now);
    Check(sick.Score == 0 && sick.Grade == "Poor" && sick.Items[0].Level == Purgia.Core.Analysis.HealthLevel.Bad && sick.Items[0].Penalty == 35,
        $"failing disk first, score clamped to 0 ({sick.Score})");
    var mid = Purgia.Core.Analysis.HealthScore.Evaluate(new()
    {
        SystemTotalBytes = 100L << 30, SystemFreeBytes = 15L << 30, JunkBytes = 2L << 30, StartupEnabled = 10,
        WorstDiskLevel = 3, OutdatedApps = null, LastCleanUtc = now.AddDays(-45),
    }, now);
    Check(mid.Score == 100 - 8 - 8 - 6 - 5 && mid.Items.Count(i => i.Level == Purgia.Core.Analysis.HealthLevel.Unknown) == 2,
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
    Carve("DOCX", MakeZip("[Content_Types].xml", "word/document.xml"), "docx");
    Carve("XLSX", MakeZip("[Content_Types].xml", "xl/workbook.xml"), "xlsx");
    Carve("ZIP", MakeZip("a.txt", "b/c.txt"), "zip");

    var wav = Cat(Ascii("RIFF"), Le32(4 + 8 + 16 + 8 + 100), Ascii("WAVE"), Ascii("fmt "), Le32(16), new byte[16], Ascii("data"), Le32(100), new byte[100]);
    Carve("WAV", wav, "wav");

    var mp4 = Cat(Be32(24), Ascii("ftypisom"), new byte[4], Ascii("isomiso2"),
        Be32(16), Ascii("moov"), new byte[8], Be32(208), Ascii("mdat"), new byte[200]);
    Carve("MP4 (ftyp + moov + mdat)", mp4, "mp4");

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
