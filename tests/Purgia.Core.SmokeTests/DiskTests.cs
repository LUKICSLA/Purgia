using Purgia.Core.Defrag;
using Purgia.Core.DiskTest;
using Purgia.Core.IO;
using static TestKit;

static class DiskTests
{
    public static void DefragmentationAndSecureDelete()
    {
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
        Check(!Defragmenter.SideEffects(0).Contains("estore point") && Defragmenter.SideEffects(null).Contains("Restore points") && Defragmenter.SideEffects(3).Contains("has 3 restore points"),
            "defragmentation tells about restore points on the drive");
        Check(new DefragRunResult().Until() == "" && new DefragRunResult { Candidates = 5, Defragmented = 2, MovedToEnd = 1 }.Until() is var until && until.Contains("2 of 5") && until.Contains("1 large"),
            "a stopped defragmentation says what was moved until then");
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
        string[] boot = ["autocheck autochk *"], plan = [@"autocheck autochk /r \??\D:", "autocheck autochk *"];
        Check(Purgia.Core.DiskTest.ChkdskRunner.IsPlanned("D:", boot, plan) && !Purgia.Core.DiskTest.ChkdskRunner.IsPlanned("D:", boot, boot)
              && Purgia.Core.DiskTest.ChkdskRunner.IsPlanned("D:", plan, plan) && !Purgia.Core.DiskTest.ChkdskRunner.IsPlanned("E:", plan, plan), "chkdsk: a check planned for the next start is told from other questions");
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
        Check(Wiper.WipeFile(P("shred", "secret.txt"), WipeMethods.Get("random"), null, default, out var shredErr) && !File.Exists(P("shred", "secret.txt"))
              && Directory.GetFiles(P("shred")).Length == 0, "secure delete (overwrite, rename, delete) " + shredErr);
    }

    public static void CloudFilesAndFreeMap()
    {
        Console.WriteLine("Secure delete of cloud files, map of the free space:");
        Check(Reparse.FromTag(0x9000001A) == ReparseKind.Cloud && Reparse.FromTag(0x9000601A) == ReparseKind.Cloud && Reparse.FromTag(0xA000000C) == ReparseKind.Link
              && Reparse.FromTag(0xA0000003) == ReparseKind.Link && Reparse.FromTag(0x80000013) == ReparseKind.Other, "cloud files are told from links and junctions");

        // a link plays the cloud file: whatever is overwritten shows in the file it leads to
        string cloud = P("cloud", "OneDrive"), data = P("cloud", "data");
        Mk(Path.Combine(data, "a.txt"), 5000, fill: 42); Mk(Path.Combine(data, "b.txt"), 5000, fill: 42); Mk(Path.Combine(data, "c.txt"), 5000, fill: 42);
        Mk(Path.Combine(data, "sub", "d.txt"), 5000, fill: 42); Mk(Path.Combine(data, "elsewhere", "e.txt"), 5000, fill: 42);
        Directory.CreateDirectory(cloud);
        bool Same(params string[] p) => File.ReadAllBytes(Path.Combine([data, .. p])) is { Length: 5000 } b && b.All(x => x == 42);
        try
        {
            File.CreateSymbolicLink(Path.Combine(cloud, "here.txt"), Path.Combine(data, "a.txt"));
            File.CreateSymbolicLink(Path.Combine(cloud, "link.txt"), Path.Combine(data, "b.txt"));
            File.CreateSymbolicLink(Path.Combine(cloud, "other.txt"), Path.Combine(data, "c.txt"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine("  (links need Developer Mode, skipped)"); cloud = ""; }
        if (cloud.Length > 0 && !OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(Path.Combine(cloud, "folder"), Path.Combine(data, "sub"));
            Directory.CreateSymbolicLink(Path.Combine(cloud, "junction"), Path.Combine(data, "elsewhere"));
            Reparse.TestTag = p => Path.GetFileName(p) switch { "here.txt" or "folder" => 0x9000001Au, "other.txt" => 0x80000013u, _ => 0xA000000Cu };
            try
            {
                var all = Wiper.WipeFolder(cloud, WipeMethods.Get("random"), null, default, checkSafety: false);
                Check(!Same("a.txt") && !File.Exists(Path.Combine(data, "sub", "d.txt")), "secure delete: a downloaded cloud file is overwritten, also in a cloud folder");
                Check(Same("b.txt") && Same("elsewhere", "e.txt") && !File.Exists(Path.Combine(cloud, "link.txt")) && !Directory.Exists(Path.Combine(cloud, "junction")), "secure delete: links are removed, what they lead to stays");
                Check(Same("c.txt") && all is { NotOverwritten: 1, Files: 3 } && WipeReport.NeedsAttention(all) && WipeReport.Files(all).Contains("not overwritten"), $"secure delete: says what was only deleted ({all.Files} files, {all.NotOverwritten} not overwritten)");
            }
            finally { Reparse.TestTag = null; }
        }

        var bits = new byte[8];
        var map = new FreeSpaceMap();
        map.Set("C:", bits, 64);
        map.Use(3, 30);
        bool exact = Enumerable.Range(0, 64).All(c => ((bits[c >> 3] >> (c & 7)) & 1) == (c is >= 3 and < 33 ? 1 : 0));
        Check(exact && map.IsCurrent("c:") && !map.IsCurrent("D:") && map.Find(4, 0) == 33 && map.Find(3, 62) == 0, "map of the free space: ranges, search from a place and around");
        map.Use(-5, 7); map.Use(60, 100);
        Check(map.Find(4, 0) == 33 && map.Find(28, 0) == -1 && map.Find(27, 0) == 33, "map of the free space: ranges over the ends of the drive");
    }

    public static void SecureErase()
    {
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

            var wr = Path.Combine(Root, "wipe");
            var keep = Path.Combine(Root, "wipekeep");
            Directory.CreateDirectory(Path.Combine(wr, "sub", "deep")); Directory.CreateDirectory(keep);
            File.WriteAllText(Path.Combine(wr, "a.txt"), "secret one");
            File.WriteAllBytes(Path.Combine(wr, "sub", "deep", "b.bin"), new byte[70_000]);
            File.WriteAllText(Path.Combine(keep, "outside.txt"), "must survive");
            string? wLinkKind = CreateDirectoryLink(Path.Combine(wr, "sub", "link"), keep);
            var wSingle = Path.Combine(Root, "single.doc"); File.WriteAllText(wSingle, "top secret");
            bool fileOk = Purgia.Core.IO.Wiper.WipeFile(wSingle, dod, null, CancellationToken.None, out var ferr, checkSafety: false);
            var fr = Purgia.Core.IO.Wiper.WipeFolder(wr, nist, null, CancellationToken.None, checkSafety: false);
            Check(fileOk && ferr is null && !File.Exists(wSingle) && !Directory.Exists(wr) && fr.Files == 2 && fr.Failed == 0
                  && File.Exists(Path.Combine(keep, "outside.txt")) && File.ReadAllText(Path.Combine(keep, "outside.txt")) == "must survive",
                $"secure erase: file and folder tree erased, link target untouched ({wLinkKind ?? "no link"})");

            var wAuto = Path.Combine(Root, "autowipe.tmp"); File.WriteAllText(wAuto, "cache");
            Purgia.Core.IO.Deleter.SecureMethod = Purgia.Core.IO.WipeMethods.Get("random");
            var dres = new Purgia.Core.IO.DeleteResult();
            bool autoOk = Purgia.Core.IO.Deleter.TryDeleteFile(wAuto, 5, dres);
            Purgia.Core.IO.Deleter.SecureMethod = null;
            Check(autoOk && !File.Exists(wAuto) && dres.FilesDeleted == 1, "secure erase: everything Purgia deletes can be overwritten automatically");

            // hard links: another name shares the data
            foreach (var way in new[] { "wipe", "paths", "folder", "noverify" })
            {
                Directory.CreateDirectory(Path.Combine(Root, "hl", way));
                var one = Path.Combine(Root, "hl", way, "one.txt"); var two = Path.Combine(Root, "hl", way + "-two.txt");
                File.WriteAllText(one, "shared data");
                Purgia.Core.IO.HardLinks.Create(two, one);
                int elsewhere = 1;
                if (way == "wipe") Purgia.Core.IO.Wiper.WipeFile(one, nist, null, CancellationToken.None, out _, checkSafety: false);
                else if (way == "noverify") Purgia.Core.IO.Wiper.WipeFile(one, Purgia.Core.IO.WipeMethods.Get("nist-noverify"), null, CancellationToken.None, out _, checkSafety: false);
                else if (way == "folder") elsewhere = Purgia.Core.IO.Wiper.WipeFolder(Path.GetDirectoryName(one)!, nist, null, CancellationToken.None, checkSafety: false).KeptElsewhere;
                else elsewhere = Purgia.Core.IO.Wiper.WipePaths(new[] { one }, nist, null, CancellationToken.None).KeptElsewhere;
                Check(!File.Exists(one) && File.ReadAllText(two) == "shared data" && elsewhere == 1, $"secure erase: the other name of a hard link keeps its data ({way})");
            }
            var pair = Path.Combine(Root, "hl", "pair"); Directory.CreateDirectory(pair);
            File.WriteAllText(Path.Combine(pair, "1"), "x"); Purgia.Core.IO.HardLinks.Create(Path.Combine(pair, "2"), Path.Combine(pair, "1"));
            var pairResult = Purgia.Core.IO.Wiper.WipeFolder(pair, nist, null, CancellationToken.None, checkSafety: false);
            Check(pairResult is { Files: 2, KeptElsewhere: 0 } && !Directory.Exists(pair), "secure erase: with all its names selected the data is overwritten");

            // read-back from the drive, sizes around the sector and the buffer
            foreach (var size in new[] { 0, 1, 4095, 4096, 5000, (1 << 20) + 7, (3 << 20) + 4097 })
            {
                var f = Path.Combine(Root, "raw.bin"); File.WriteAllBytes(f, Enumerable.Repeat((byte)7, size).ToArray());
                foreach (var id in new[] { "dod-e", "headtail" })
                {
                    if (!File.Exists(f)) File.WriteAllBytes(f, new byte[size]);
                    var method = Purgia.Core.IO.WipeMethods.Get(id) with { Verify = true };
                    bool erased = Purgia.Core.IO.Wiper.WipeFile(f, method, null, CancellationToken.None, out var why, checkSafety: false);
                    Check(erased && why is null && !File.Exists(f), $"secure erase: {size} B verified with {id}");
                }
            }

            // duplicates are compared again before one is deleted
            string Dup(string n, string text) { var f = Path.Combine(Root, "dup-" + n); File.WriteAllText(f, text); return f; }
            var d1 = Dup("1", "same"); var d2 = Dup("2", "same"); var d3 = Dup("3", "diff");
            Check(Purgia.Core.IO.HardLinks.HasOtherCopy(d1, new[] { d3, d2 }) && !Purgia.Core.IO.HardLinks.HasOtherCopy(d1, new[] { d3 })
                  && !Purgia.Core.IO.HardLinks.HasOtherCopy(d1, new[] { d1, Path.Combine(Root, "missing") }), "duplicates: the last copy is not deleted");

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
            var dr = Path.Combine(Root, "deeproots"); var dpf = Path.Combine(dr, "PF");
            Directory.CreateDirectory(Path.Combine(dpf, "Gone"));
            var tgt = new Purgia.Core.SystemTools.LeftoverTarget { Name = "Gone", InstallLocation = Path.Combine(dpf, "Gone2"), Exes = { Path.Combine(dpf, "Gone2", "bin", "g.exe") } };
            var rp = Purgia.Core.SystemTools.Leftovers.ReferencePaths(tgt,
                new[] { new Purgia.Core.SystemTools.Leftover { Kind = Purgia.Core.SystemTools.LeftoverKind.Folder, Path = Path.Combine(dpf, "Gone"), Confidence = Purgia.Core.SystemTools.LeftoverConfidence.Medium } },
                new[] { dpf }, new[] { Path.Combine(dpf, "Gone2", "bin", "shared.exe") });
            Check(rp.Count == 1 && rp[0].Path.EndsWith("Gone" + "\\") && rp[0].Confidence == Purgia.Core.SystemTools.LeftoverConfidence.Medium,
                "deep scan: reference folders include found folders, never a folder holding another program");
        }
    }

    public static void Surface()
    {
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

    public static void WipeResults()
    {
        Console.WriteLine("Secure erase, results:");
        // the reason of a failure is not guessed from its text, which contains the name of the file
        var locked = P("wr", "the read-back notes.txt");
        Mk(locked);
        WipeResult failed;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None)) // another program has it open
            failed = Wiper.WipePaths(new[] { locked }, WipeMethods.Get("random"), null, default);
        Check(failed is { Failed: 1, Files: 0, VerifyFailed: false } && failed.Errors.Count == 1 && File.Exists(locked), "a file in use named \"read-back\" is a failure, not a failed check of the data");
        var done = Wiper.WipePaths(new[] { locked }, WipeMethods.Get("random"), null, default);
        Check(done is { Failed: 0, Files: 1, VerifyFailed: false, KeptElsewhere: 0 } && !File.Exists(locked), "and is erased once it is closed");

        // folders excluded in Settings
        string parent = P("wr", "parent"), keep = P("wr", "parent", "keep"), other = P("wr", "other");
        Mk(Path.Combine(keep, "a.txt")); Mk(Path.Combine(parent, "b.txt")); Mk(Path.Combine(other, "c.txt"));
        var kept = Wiper.WipePaths(new[] { parent, Path.Combine(keep, "a.txt"), other }, WipeMethods.Get("random"), null, default, new PathFilter(new[] { keep }));
        Check(kept is { Files: 1, Failed: 2 } && kept.Errors.All(e => e.Contains("excluded in Settings")) && File.Exists(Path.Combine(keep, "a.txt")) && File.Exists(Path.Combine(parent, "b.txt")) && !Directory.Exists(other),
            "an excluded folder is not erased, and neither is a folder with one inside");

        // cancelled in the second file
        string one = P("wr", "stop", "1.bin"), two = P("wr", "stop", "2.bin");
        Mk(one, 1000); Mk(two, 40_000_000);
        using var cancel = new CancellationTokenSource();
        var progress = new WipeProgress();
        var result = new WipeResult();
        var erase = Task.Run(() => Wiper.WipePaths(new[] { one, two }, WipeMethods.Get("gutmann"), progress, cancel.Token, null, result));
        SpinWait.SpinUntil(() => progress.Done > 8_000_000 || erase.IsCompleted, 60_000);
        cancel.Cancel();
        bool cancelled = false;
        try { erase.GetAwaiter().GetResult(); } catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled && result is { Files: 1, Bytes: 1000 } && result.Interrupted == two && File.Exists(two) && !File.Exists(one), "a cancelled erase knows what it erased and which file it stopped in");
        Check(WipeReport.Stopped("Cancelled.", result) is var text && text.StartsWith("Cancelled. Until then: Erased 1 files", StringComparison.Ordinal) && text.Contains("2.bin"), "and says it");
    }
}
