using Purgia.Core.Analysis;
using Purgia.Core.IO;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using static TestKit;

static class FilesTests
{
    public static void Links()
    {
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
    }

    public static void PathProtection()
    {
        Console.WriteLine("Path protection:");
        Check(PathSafety.IsProtectedDirectory(Path.GetPathRoot(Root)!), "drive root is protected");
        Check(PathSafety.IsProtectedDirectory(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), "profile is protected");
        Check(PathSafety.IsProtectedDirectory(Path.GetTempPath()), "TEMP itself is protected");
        Check(!PathSafety.IsProtectedDirectory(P("outside")), "regular folder is not protected");
        Check(PathSafety.IsSameOrUnder(P("a", "b"), P("a")) && !PathSafety.IsSameOrUnder(P("ab"), P("a")), "IsSameOrUnder distinguishes name prefixes");
    }

    public static void Duplicates()
    {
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
    }

    public static void EmptyFolders()
    {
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
    }

    public static void ProjectFolders()
    {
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
    }

    public static void AnalyzerAndLargeFiles()
    {
        Console.WriteLine("Analyzer and large files:");
        var progress = new AnalyzeProgress();
        var an = DiskAnalyzer.Analyze(P("proj"), 1000, progress, default);
        long expected = SafeWalker.EnumerateFiles(P("proj")).Sum(f => f.Length);
        Check(an.Root.Size == expected, $"sum of sizes matches ({an.Root.Size} B)");
        Check(an.Root.Children[0].Name == "Game", "largest folder is first");
        Check(an.Root.Children.Sum(c => c.Size) == an.Root.Size, "children total = parent");
        var webNode = an.Root.Children.First(c => c.Name == "Web");
        Check(webNode.Children.Any(c => c.Kind == NodeKind.SmallFiles), "small files merged");

        var largest = LargeFileFinder.Find(Root, 1000, 3, Array.Empty<string>(), new FinderProgress(), default);
        Check(largest.Count == 3 && largest[0].Length >= largest[1].Length && largest[0].Length == 300_000, "top 3 large files, sorted");
    }

    public static void SkippedFolders()
    {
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
    }

    public static void MoveAndCompress()
    {
        Console.WriteLine("Move to another drive, compression:");
        var game = P("mv", "Game");
        Mk(Path.Combine(game, "game.exe"), 50_000, fill: 3);
        Mk(Path.Combine(game, "data", "level1.pak"), 120_000, fill: 4);
        Mk(Path.Combine(game, "data", "readme.txt"), 500, fill: 5);
        File.SetAttributes(Path.Combine(game, "data", "readme.txt"), FileAttributes.ReadOnly);
        var store = P("mv2");
        Directory.CreateDirectory(store);
        Directory.CreateDirectory(game + ".purgia-moving");
        Check(Purgia.Core.IO.FolderMover.Refusal(game, store, allowSameDrive: true) is { } leftover && leftover.Contains(".purgia-moving"), "move: the rest of an earlier move is found before anything is copied");
        Directory.Delete(game + ".purgia-moving");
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
        try { Purgia.Core.IO.FolderMover.MoveBack(movedAgain, new SyncProgress<(long Done, long Total)>(p => { if (p.Done == p.Total) File.WriteAllText(Path.Combine(store, "Game", "save.dat"), "NEW"); }), default); }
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
    }

    public static void UnfinishedWork()
    {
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
    }
}
