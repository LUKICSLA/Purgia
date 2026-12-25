using Purgia.Core.IO;
using Purgia.Core.Memory;
using Purgia.Core.Recovery;
using static TestKit;

/// <summary>What the pages let the core do: recovering a selection, filters, previews, erasing and the words about the result</summary>
static class JobTests
{
    public static void Recovery()
    {
        Console.WriteLine("Recovering a selection:");
        var png = MakePng(40, 40);
        var image = new byte[1 << 20];
        longJpeg.CopyTo(image, 16384);
        png.CopyTo(image, 65536);
        MakeZipWith(("word/document.xml", "<w:t>invoice 2026</w:t>")).CopyTo(image, 131072);
        File.WriteAllBytes(P("job.img"), image);
        using var volume = RecoveryVolume.Open(P("job.img"));
        var files = volume.DeepScan(new DeepScanProgress(), default);
        Check(files.Count == 3, $"three files to recover ({string.Join(", ", files.Select(f => f.Name))})");

        foreach (bool memory in new[] { false, true })
        {
            var target = P("job-" + memory);
            var job = new RecoveryJob(volume, files, new RecoveryOptions(target, KeepFolders: false, InMemory: memory));
            job.Run(default);
            var saved = Directory.GetFiles(target);
            Check(job is { Recovered: 3, Incomplete: 0, Share: 1 } && job.Errors.Count == 0 && saved.Length == 3
                  && saved.Any(f => File.ReadAllBytes(f).SequenceEqual(png)) && saved.Any(f => File.ReadAllBytes(f).SequenceEqual(longJpeg)),
                memory ? "through memory, for the same drive" : "straight from the disk");
            job = new RecoveryJob(volume, files, new RecoveryOptions(target, KeepFolders: false, InMemory: memory));
            job.Run(default);
            Check(Directory.GetFiles(target).Length == 6 && saved.All(File.Exists), "a second run overwrites nothing");
        }

        File.WriteAllText(P("job-blocked"), "a file, not a folder");
        var failed = new RecoveryJob(volume, files, new RecoveryOptions(P("job-blocked")));
        failed.Run(default);
        Check(failed is { Recovered: 0, Errors.Count: 3 } && failed.Status == "Recovered: 0, failed: 3", "an unusable target is counted as failed, not thrown");
        var cancelled = new RecoveryJob(volume, files, new RecoveryOptions(P("job-cancel")));
        bool thrown = false;
        try { cancelled.Run(new CancellationToken(true)); } catch (OperationCanceledException) { thrown = true; }
        Check(thrown && cancelled.Recovered == 0 && !Directory.Exists(P("job-cancel")), "cancelled before the first file: nothing is written");
        Check(new RecoveryJob(volume, files, new RecoveryOptions("x")).Report().Contains("generated names"), "the report says that deep scan names are generated");

        var hits = new HashSet<DeletedFile>();
        ContentSearch.Find(volume, files, "INVOICE", hits, null, default);
        Check(hits.Single().Extension == "docx", "content search returns the matching file");

        Mk(P("copy.img"), 10);
        volume.SaveImage(P("copy.img"), new ImageProgress(), default);
        Check(File.ReadAllBytes(P("copy.img")).AsSpan().SequenceEqual(image), "a drive image replaces an older one");

        var search = new LostPartitions();
        search.SearchAsync(LostPartitions.ImageOf(P("disk.img")), default).GetAwaiter().GetResult();
        Check(search.Found.Count == 2 && search.Lost.Single().Partition.FileSystem == "FAT32" && search.Share == 1, "lost partitions of an image");
        Check(RecoverySource.IsDrive("C:") && RecoverySource.NeedsAdmin(@"\\.\PhysicalDrive1@1048576") && RecoverySource.IsImage(P("disk.img"))
              && LostPartitions.ImageOf("C:") is null && LostPartitions.ImageOf(P("no-such.img")) is null, "drives, disks and images are told apart");
    }

    public static void FilterAndPreview()
    {
        Console.WriteLine("Recovery filter and preview:");
        var now = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
        DeletedFile File(string name, int days = 1, RecoveryChance chance = RecoveryChance.Excellent, bool carved = false) =>
            new() { Name = name, Folder = @"\Users\me\Pictures", ModifiedUtc = now.AddDays(-days), Chance = chance, IsCarved = carved };
        var photo = File("Holiday.JPG", 10);
        Check(new RecoveryFilter().Matches(photo, now) && !new RecoveryFilter().Matches(File("a.jpg", chance: RecoveryChance.Overwritten), now)
              && new RecoveryFilter { HideOverwritten = false }.Matches(File("a.jpg", chance: RecoveryChance.Overwritten), now), "overwritten files are hidden unless asked for");
        Check(new RecoveryFilter { Type = "Images" }.Matches(photo, now) && !new RecoveryFilter { Type = "Documents" }.Matches(photo, now)
              && !new RecoveryFilter { Type = RecoveryFilter.DeepScanOnly }.Matches(photo, now) && new RecoveryFilter { Type = RecoveryFilter.DeepScanOnly }.Matches(File("1.jpg", carved: true), now), "by type");
        Check(new RecoveryFilter { Date = "Last 30 days" }.Matches(photo, now) && !new RecoveryFilter { Date = "Last 7 days" }.Matches(photo, now)
              && !new RecoveryFilter { Date = "Last year" }.Matches(new DeletedFile { Name = "x", Chance = RecoveryChance.Excellent }, now), "by date, a file without one is left out");
        Check(new RecoveryFilter { Text = "holi" }.Matches(photo, now) && new RecoveryFilter { Text = "pictures" }.Matches(photo, now) && !new RecoveryFilter { Text = "work" }.Matches(photo, now), "by name and folder");

        var utf16 = Cat([0xFF, 0xFE], System.Text.Encoding.Unicode.GetBytes("Ahoj č"));
        Check(TextPreview.IsText("", utf16) && TextPreview.Decode(utf16) == "Ahoj č" && TextPreview.IsText("", Ascii("plain\r\ntext")) && !TextPreview.IsText("", [1, 0, 2, 0])
              && TextPreview.IsText("log", [1, 0]), "text is recognized by content or extension");
        Check(TextPreview.HexDump(Ascii("Hi\0"), 16).StartsWith("000000  48 69 00 ", StringComparison.Ordinal) && TextPreview.HexDump(Ascii("Hi\0"), 16).EndsWith(" Hi.\n", StringComparison.Ordinal), "other files as bytes");
    }

    public static void EraseAndMemory()
    {
        Console.WriteLine("Erasing a list, words about the result:");
        Mk(P("fs", "a.bin"), 1000); Mk(P("fs", "keep", "b.bin"), 1000);
        var shredder = new FileShredder(new PathFilter([P("fs", "keep")]));
        shredder.Run([(P("fs", "a.bin"), 1000), (P("fs", "keep", "b.bin"), 1000), (P("fs", "gone.bin"), 5)], default);
        Check(shredder.Gone.SequenceEqual([P("fs", "a.bin")]) && shredder is { FreedBytes: 1000, Errors.Count: 2, Share: 1 } && File.Exists(P("fs", "keep", "b.bin")) && !File.Exists(P("fs", "a.bin"))
              && shredder.Status == "Securely deleted: 1, failed: 2" && !shredder.Notes().Any(), "excluded and missing files are not counted as erased");
        Mk(P("fs", "one.bin"), 1000);
        HardLinks.Create(P("fs", "two.bin"), P("fs", "one.bin"));
        var linked = new FileShredder(new PathFilter([]));
        linked.Run([(P("fs", "one.bin"), 1000)], default);
        Check(linked is { FreedBytes: 0, Gone.Count: 1 } && linked.Status.Contains("another name: 1") && linked.Notes().Single().Contains("hard link") && File.ReadAllBytes(P("fs", "two.bin")).Length == 1000,
            "a hard link frees nothing and the user is told");

        var partial = new WipeResult { Bytes = 10, NotReached = 5 };
        Check(WipeReport.IsPartial(partial) && WipeReport.FreeSpace('D', partial).Contains("NOT completely") && !WipeReport.IsPartial(new WipeResult { Bytes = 10 })
              && WipeReport.NeedsAttention(new WipeResult { VerifyFailed = true }) && !WipeReport.NeedsAttention(new WipeResult { Files = 1 }), "an incomplete erase is never called complete");
        Check(WipeReport.Partition('E', true, null) == "Partition E: erased. Format it before use." && WipeReport.Partition('E', false, true) == "Partition E: erased - the read-back did not match everywhere. It was formatted again."
              && WipeReport.Disk(2, true, false).Contains("was not created"), "partition and disk");

        var all = new MemoryCleanOptions { StandbyList = true, FullStandbyList = true };
        Check(MemoryReport.Describe(all) == "working sets, Purgia itself, whole standby list" && MemoryReport.Describe(new() { WorkingSets = false, OwnMemory = false }) == "nothing", "memory: what is chosen");
        PreflightItem ok = new(PreflightLevel.Ok, "fine"), blocked = new(PreflightLevel.Blocked, "page file full");
        Check(MemoryReport.Question("S", [ok], all) is var ask && ask.Contains("[OK] fine") && ask.Contains("Deep cleaning") && ask.EndsWith("final confirmation?", StringComparison.Ordinal)
              && MemoryReport.IsBlocked([ok, blocked]) && !MemoryReport.Question("S", [ok, blocked], all).Contains("final confirmation"), "memory: blocked checks never lead to a confirmation");
        Check(MemoryReport.Result(new SweepResult { Trimmed = 1, FreedBytes = 1 << 20 }, -(1 << 20)) is var done && done.Contains("1 process,") && done.Contains("free RAM -"), "memory: the result says when there is less free RAM");
    }
}
