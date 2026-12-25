using Purgia.Core.Recovery;
using static TestKit;

static class RecoveryTests
{
    public static void Shadows()
    {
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
    }

    public static void LinksHistoryForecast()
    {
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
    }

    public static void UnsavedWorkAndImaging()
    {
        Console.WriteLine("Unsaved work, rescue imaging:");
        string R(params string[] p) => Path.Combine(new[] { Root, "uw", "roaming" }.Concat(p).ToArray());
        string Lc(params string[] p) => Path.Combine(new[] { Root, "uw", "local" }.Concat(p).ToArray());
        Mk(R("Microsoft", "Word", "AutoRecovery save of Thesis.asd"), 3000);
        Mk(R("Microsoft", "Excel", "Budget12345", "Budget((Autosaved-1)).xlsb"), 2000);
        Mk(R("Microsoft", "Excel", "XLSTART", "PERSONAL.XLSB"), 2000);
        var tabDir = Lc("Packages", "Microsoft.WindowsNotepad_8wekyb3d8bbwe", "LocalState", "TabState");
        Directory.CreateDirectory(tabDir);
        File.WriteAllBytes(Path.Combine(tabDir, "a1b2.bin"), Cat(Ascii("NP"), new byte[] { 0, 1, 5, 0x83, 0x1A }, System.Text.Encoding.Unicode.GetBytes("Shopping list\r\nmilk\r\nbread"), new byte[] { 1, 0, 0, 0, 0x9A, 0x11 }));
        File.WriteAllBytes(Path.Combine(tabDir, "a1b2.0.bin"), Cat(Ascii("NP"), new byte[20]));
        Directory.CreateDirectory(R("Code", "Backups", "123", "untitled"));
        File.WriteAllText(R("Code", "Backups", "123", "untitled", "-7f3a"), "untitled:Untitled-1 {\"typeId\":\"\"}\nconsole.log('rescued');");
        var unsaved = Purgia.Core.Recovery.UnsavedWork.Find(Path.Combine(Root, "uw", "roaming"), Path.Combine(Root, "uw", "local"), Path.Combine(Root, "uw", "docs"), default);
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
    }

    public static void DiskStructures()
    {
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
              && Purgia.Core.Recovery.ContentSearch.Contains(MakeZipWith(("word/document.xml", "<w:t>Novák &amp; syn</w:t>")), "novák & syn")
              && Purgia.Core.Recovery.ContentSearch.Contains([0x9E, 0x6C, 0x74, 0xFD, 0x20, 0x6B, 0xF4, 0xF2], "Žltý kôň")
              && !Purgia.Core.Recovery.ContentSearch.Contains(docXml, "salary"),
              "content search: UTF-16 text, Word with split runs, accents and &, Windows-1250 text, compressed PDF text");
    }

    public static void DamagedRecords()
    {
        Console.WriteLine("Damaged NTFS records:");
        var record = new byte[1024];
        Ascii("FILE").CopyTo(record, 0);
        BitConverter.GetBytes((ushort)1016).CopyTo(record, 0x14); // the first attribute starts 8 bytes before the end
        BitConverter.GetBytes(0x80u).CopyTo(record, 1016);
        BitConverter.GetBytes(8u).CopyTo(record, 1020);
        Check(NtfsVolume.FindAttribute(record, 0x80, true) is null, "an attribute that does not fit into its record ends the reading");

        // attribute header, then runs: 16 clusters at 100, 8 sparse ones, 4 clusters 60 back, then a length nobody can have
        var attribute = Cat(new byte[0x20], new byte[] { 0x22, 0 }, new byte[] { 0x11, 16, 100, 0x01, 8, 0x11, 4, 0xC4, 0x0F });
        var runs = new List<(long, long)>();
        var reader = new NtfsRuns(attribute);
        while (reader.Next(out long lcn, out long length)) runs.Add((lcn, length));
        Check(runs.SequenceEqual(new[] { (100L, 16L), (-1L, 8L), (40L, 4L) }), $"data runs: forward, sparse, backward, damaged end (got {string.Join(" ", runs)})");
    }

    public static void EmojiAndFolders()
    {
        Console.WriteLine("Notepad emoji, ZIP folders:");
        static byte[] Tab(string text)
        {
            var b = new List<byte> { (byte)'N', (byte)'P', 0, 0, 1 };
            void Length(int v) { do { var x = (byte)(v & 0x7F); v >>= 7; b.Add(v > 0 ? (byte)(x | 0x80) : x); } while (v > 0); }
            Length(text.Length); Length(text.Length);
            b.AddRange(new byte[] { 1, 0, 0, 0 });
            Length(text.Length);
            b.AddRange(System.Text.Encoding.Unicode.GetBytes(text));
            b.AddRange(new byte[] { 1, 0x11, 0x22, 0x33, 0x44 });
            return b.ToArray();
        }
        const string text = "Shopping list \U0001F600 bread, milk and butter, second half of the note.";
        File.WriteAllBytes(P("emoji.bin"), Tab(text));
        Check(UnsavedWork.NotepadText(P("emoji.bin")) == text, "unsaved Notepad text with an emoji is read whole");

        using var ms = new MemoryStream();
        using (var z = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
        {
            z.CreateEntry("folder/");
            using var w = new StreamWriter(z.CreateEntry("folder/a.txt").Open());
            w.Write("hello hello hello");
        }
        Check(FileRepair.Repair(ms.ToArray()) is null, "a healthy ZIP with a folder entry has nothing to repair");
    }
}
