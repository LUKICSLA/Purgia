using Purgia.Core.Analysis;
using Purgia.Core.Defrag;
using Purgia.Core.IO;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using static TestKit;

static class SpeedTests
{
    public static void SameAnswers()
    {
        Console.WriteLine("Fast paths keep the same answers:");
        {
            var filter = new PathFilter(new[] { P("pf", "keep") + Path.DirectorySeparatorChar, P("pf", "x", "..", "other"), "", "  " });
            Check(filter.Contains(P("pf", "keep")) && filter.Contains(P("pf", "KEEP", "a.txt")) && filter.Contains(P("pf", "other", "b"))
                  && !filter.Contains(P("pf", "keep2")) && !filter.Contains(P("pf")) && !new PathFilter(Array.Empty<string>()).Contains(Root),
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
    }

    public static void NtfsScan()
    {
        Console.WriteLine("Fast scan of NTFS drives:");
        if (!OperatingSystem.IsWindows() || !Admin.IsElevated) Console.WriteLine("  SKIP needs Windows and administrator rights (images are tested in Purgia.Recovery.NtfsTest)");
        else if (LocalDrives.Get(fresh: true).FirstOrDefault(d => Root.StartsWith(d.Letter, StringComparison.OrdinalIgnoreCase)) is not { Format: "NTFS" } testDrive)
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
        Check(!MftIndex.IsWorthIt(P("a", "b", "c", "d")) && MftIndex.IsWorthIt(Path.GetPathRoot(Root)!), "small folders are read the normal way");
    }
}
