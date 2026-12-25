using static TestKit;

static class PhotoTests
{
    public static void SimilarPhotos()
    {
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

        var bench = Purgia.Core.SystemTools.DiskBenchmark.Run(Root, 16L << 20, new Purgia.Core.SystemTools.BenchmarkProgress(), default);
        Check(bench.SeqWriteMBps > 0 && bench.SeqReadMBps > 0 && bench.RandomReadIops > 0 && !Directory.EnumerateFiles(Root, "~purgia-speedtest*").Any(),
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
    }

    public static void RepairTidyPrivacy()
    {
        Console.WriteLine("File repair, downloads tidy, photo privacy:");
        var fixedJpeg = Purgia.Core.Recovery.FileRepair.Repair(longJpeg[..^60]); // cut inside the image data
        Check(Purgia.Core.Recovery.FileRepair.Repair(longJpeg) is null && fixedJpeg is { } fj && fj.Data[^2] == 0xFF && fj.Data[^1] == 0xD9
              && Purgia.Core.Recovery.CarveFormats.TryCarve(Purgia.Core.Recovery.CarveReader.FromBytes(fj.Data)) is { Extension: "jpg" },
              "cut-off JPEG gets a proper end, a complete one is left alone");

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
        Check(piAll is { HasLocation: false, Camera: "", HasMetadata: false } && noAll is not null && noAll.AsSpan(noAll.Length - scan.Length).SequenceEqual(scan),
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
              && Purgia.Core.Analysis.PhotoMetadata.Inspect(twoFile) is { HasLocation: false } && Directory.GetFiles(Root, "photo2*").Length == 1, "second picture: the file on the disk");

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
    }
}
