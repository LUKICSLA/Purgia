// Recovery integration test (images from run-ntfs-test.sh)
// Usage: <image> <sha> <out> [<carve.img> <carve.sha> [<image> <sha>]...]
using System.Security.Cryptography;
using Purgia.Core.Analysis;
using Purgia.Core.Cleaning;
using Purgia.Core.IO;
using Purgia.Core.Recovery;
using Purgia.Core.Util;

LiveLog.Enabled = false;
Log.Enabled = false;
int ok = 0, fail = 0;
void Report(bool cond, string text) { Console.WriteLine($"{(cond ? "OK  " : "FAIL")} {text}"); if (cond) ok++; else fail++; }
static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
static Dictionary<string, string> ReadSha(string file) => File.ReadAllLines(file)
    .Select(l => l.Split("  ", 2)).ToDictionary(p => Path.GetFileName(p[1]), p => p[0]);

// ---------------------------------------------------------------- 0) the file table against a normal walk of the mounted volume
if (args[0] == "--table")
{
    var (img, mount) = (args[1], Path.GetFullPath(args[2]));
    var none = new PathFilter([]);
    var index = MftIndex.Open(img, mount);
    int top = index.FindFolder(mount)!.Value;
    static List<string> Lines(IEnumerable<FsEntry> files) => files.Select(f => $"{f.Path}|{f.Length}|{f.LastWriteUtc:O}").Order(StringComparer.Ordinal).ToList();
    var wof = Path.Combine(mount, "wof");
    Report(index.Files(top, 0).SingleOrDefault(f => f.Name == "compressed.exe").Length == 3000, "file compressed by Windows is a normal file");
    void Same(string what, List<string> table, List<string> walk)
    {
        Report(table.SequenceEqual(walk), $"{what}: {table.Count:N0} files from the table, {walk.Count:N0} from the walk");
        foreach (var x in table.Except(walk).Take(5)) Console.WriteLine("     only table: " + x);
        foreach (var x in walk.Except(table).Take(5)) Console.WriteLine("     only walk:  " + x);
    }
    Same("all files", Lines(index.Files(top, 0, (_, path) => path != wof)), Lines(SafeWalker.EnumerateFiles(mount)));
    foreach (var dir in Directory.GetDirectories(mount).Where(d => d != wof && !SafeWalker.IsReparseDirectory(d)))
        Same(Path.GetFileName(dir), Lines(index.Files(index.FindFolder(dir)!.Value, 1000)), Lines(SafeWalker.EnumerateFiles(dir).Where(f => f.Length >= 1000)));
    var closed = new PathFilter([Path.Combine(mount, "tree", "d1")]);
    Same("excluded folder", Lines(index.Files(top, 1, (_, path) => path != wof && !closed.Contains(path))), Lines(BigFiles.Walk(mount, 1, (_, path) => path != wof && !closed.Contains(path), _ => { }, _ => { }, default)));

    static List<string> Tree(DirNode n) => n.Children.SelectMany(Tree).Prepend($"{n.FullPath}|{n.Name}|{n.Kind}|{n.Size}|{n.FileCount}|{n.DirCount}|{n.LastWriteUtc:O}").Order(StringComparer.Ordinal).ToList();
    if (index.FindFolder(Path.Combine(mount, "tree")) is { } tree)
    foreach (long small in new[] { 0L, 5000L })
    {
        var fast = DiskAnalyzer.Analyze(Path.Combine(mount, "tree"), small, new(), default, (index, tree));
        var slow = DiskAnalyzer.Analyze(Path.Combine(mount, "tree"), small, new(), default);
        Same($"analyzer tree (small files < {small})", Tree(fast.Root), Tree(slow.Root));
        Report(fast.FromTable && !slow.FromTable && fast.Extensions.OrderBy(e => e.Extension, StringComparer.OrdinalIgnoreCase).Select(e => $"{e.Bytes}/{e.Count}")
            .SequenceEqual(slow.Extensions.OrderBy(e => e.Extension, StringComparer.OrdinalIgnoreCase).Select(e => $"{e.Bytes}/{e.Count}")), "file types");
    }
    Report(index.FindFolder(Path.Combine(mount, "no such folder")) is null && index.FindFolder(Path.Combine(mount, "junction")) is null, "missing folder and junction are refused");
    Report(index.BadRecords == 0, "no unreadable records");

    // every search twice: over the table and the normal way
    void Both(string what, Func<IEnumerable<string>> search)
    {
        List<string> table;
        using (MftIndex.Share(index, mount)) table = search().Order(StringComparer.Ordinal).ToList();
        var walk = search().Order(StringComparer.Ordinal).ToList();
        Same(what, table, walk);
        if (walk.Count == 0) Report(false, what + ": nothing to compare");
    }
    string[] keep = [Path.Combine(mount, "empty", "keep"), wof];
    static IEnumerable<string> Text(IEnumerable<FsEntry> files) => files.Select(f => $"{f.Path}|{f.Length}|{f.LastWriteUtc:O}");
    Both("large files", () => Text(LargeFileFinder.Find(mount, 60_000, 100_000, keep, new(), default)));
    Both("duplicates", () => DuplicateFinder.Find(mount, 60_000, keep, new(), default).SelectMany(g => Text(g.Files).Select(t => g.Size + "|" + t)));
    Both("similar photos", () => SimilarImageFinder.Find(mount, 1, keep, path => (ulong)new FileInfo(path).Length, 0, new(), default).SelectMany(g => Text(g.Files)));
    Both("empty folders", () => EmptyFolderFinder.Find(mount, true, keep, new(), default));
    Both("projects", () => ProjectArtifactFinder.Find(mount, keep, new(), default).Select(a => $"{a.Path}|{a.Kind}|{a.Bytes}|{a.Files}|{a.NewestUtc:O}"));
    Both("photos with metadata", () => { var seen = new List<string>(); PhotoMetadata.Scan(Path.Combine(mount, "photos"), true, default, seen.Add); return seen.Where(s => s.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)).Distinct(); });
    Both("deep scan", () => DeepScan.Run([], new DeepScanOptions { Drives = [mount], AppDataRoots = [Path.Combine(mount, "appdata")], Exclusions = keep })
        .SelectMany(r => Text(r.Files).Select(t => r.Category.Id + "|" + t)));
    foreach (var dir in new[] { mount, Path.Combine(mount, "tree") })
        Report(index.Measure(index.FindFolder(dir)!.Value, dir, default) is var a && SafeWalker.MeasureTree(dir) is var b && (dir != mount ? a == b : a.Files == b.Files + 1), $"size of {dir}");

    // place on the disk
    var placed = MftIndex.Open(img, mount, withLayout: true);
    int layoutTop = placed.FindFolder(mount)!.Value;
    var files2 = placed.Names(layoutTop, _ => true, null, default).DistinctBy(placed.Record).Select(n => (Name: placed.Name(n).ToString(), Size: placed.Size(n), At: placed.Layout(n))).ToList();
    var solid = files2.Where(f => f.At.Clusters > 0 && f.Name != "sparse.bin").ToList();
    Report(solid.Count > 1000 && solid.All(f => f.At.Clusters == (f.Size + 4095) / 4096), $"clusters of {solid.Count:N0} files match their size");
    var whole = solid.Where(f => f.At.Fragments == 1).OrderBy(f => f.At.Start).ToList();
    Report(whole.All(f => f.At.End - f.At.Start == f.At.Clusters) && whole.Zip(whole.Skip(1)).All(p => p.First.At.End <= p.Second.At.Start), $"{whole.Count:N0} files in one piece do not overlap");
    var pieces = files2.Single(f => f.Name == "pieces.bin").At;
    Report(pieces.Fragments > 100, $"fragmented file: {pieces.Fragments} fragments");
    if (args.Length > 3) Report(pieces.Fragments == int.Parse(args[3]), $"ntfs-3g counts {args[3]}");
    Console.WriteLine($"{ok} OK, {fail} FAIL");
    return fail == 0 ? 0 : 1;
}

Directory.CreateDirectory(args[2]);

// ---------------------------------------------------------------- 1) MFT scan + recovery
List<DeletedFile> files;
if (args[0] != "-")
using (var vol = NtfsVolume.Open(args[0]))
{
    Console.WriteLine("== MFT scan");
    var expected = ReadSha(args[1]);
    files = vol.Scan(new RecoveryProgress(), default);
    foreach (var (name, hash) in expected)
    {
        var f = files.FirstOrDefault(x => x.Name == name);
        if (f is null) { Report(false, $"{name}: not found"); continue; }
        var target = Path.Combine(args[2], name);
        if (File.Exists(target)) File.Delete(target);
        vol.Recover(f, target, default);
        Report(Sha(File.ReadAllBytes(target)) == hash, $"{f.FullPath} ({f.Size:N0} B, {f.Chance})");

        var preview = vol.ReadContent(f, 4096);
        Report(preview.AsSpan().SequenceEqual(File.ReadAllBytes(target).AsSpan(0, Math.Min(4096, (int)f.Size))), $"preview of {name}");
    }

    var trimmed = files.FirstOrDefault(x => x.Name == "trimmed.bin");
    Report(trimmed is not null && vol.IsZeroed(trimmed) && vol.CheckIntegrity(trimmed) == IntegrityState.Damaged && trimmed.Note!.Contains("zeros"),
        "content erased to zeros (like SSD TRIM) is recognized");

    // saved scan: reopen and recover without scanning again
    var sessionFile = Path.Combine(args[2], "scan" + RecoverySessions.Extension);
    RecoverySessions.Save(sessionFile, vol, files);
    var (session, loaded) = RecoverySessions.Load(sessionFile);
    var fromSession = loaded.First(x => x.Name == "holiday.jpg");
    Report(RecoverySessions.Mismatch(vol, session) is null && loaded.Count == files.Count
           && Sha(vol.ReadContent(fromSession, (int)fromSession.Size)) == expected["holiday.jpg"],
        $"saved scan reopened ({loaded.Count} files, {new FileInfo(sessionFile).Length:N0} B) and a file recovered from it");

    var overwritten = files.FirstOrDefault(x => x.Name == "overwritten.docx");
    Report(overwritten is { Chance: RecoveryChance.Overwritten or RecoveryChance.Partial },
        $"overwritten file detected ({overwritten?.OverwrittenShare:P0})");

    // ------------------------------------------------------------ 3) drive image
    Console.WriteLine("== Drive image");
    var img = Path.Combine(args[2], "copy.img");
    if (File.Exists(img)) File.Delete(img);
    var ip = new ImageProgress();
    vol.CreateImage(img, ip, default);
    using var a = File.OpenRead(args[0]);
    using var b = File.OpenRead(img);
    Report(Convert.ToHexString(SHA256.HashData(a)) == Convert.ToHexString(SHA256.HashData(b)) && ip.BadSectors == 0,
        $"image identical to the source ({ip.BytesDone:N0} B)");
    using var fromImage = NtfsVolume.Open(img);
    Report(fromImage.Scan(new RecoveryProgress(), default).Count == files.Count, "the image can be scanned like the drive");
}

// ---------------------------------------------------------------- 2) deep scan
if (args.Length >= 5 && args[3] != "-")
{
    Console.WriteLine("== Deep scan");
    var carveExpected = ReadSha(args[4]);
    using var vol = NtfsVolume.Open(args[3]);
    var normal = vol.Scan(new RecoveryProgress(), default);
    int visible = carveExpected.Keys.Count(n => normal.Any(f => f.Name == n && f.Chance == RecoveryChance.Excellent));
    Console.WriteLine($"     normal scan still sees {visible} of {carveExpected.Count} files (MFT records were reused)");

    var progress = new DeepScanProgress();
    var carved = vol.DeepScan(progress, default, normal);
    var outDir = Path.Combine(args[2], "carved");
    Directory.CreateDirectory(outDir);
    var hashes = new Dictionary<string, DeletedFile>();
    foreach (var c in carved)
    {
        var target = Path.Combine(outDir, c.Name);
        if (File.Exists(target)) File.Delete(target);
        vol.Recover(c, target, default);
        hashes[Sha(File.ReadAllBytes(target))] = c;
    }
    foreach (var (name, hash) in carveExpected)
    {
        bool viaMft = normal.Any(f => f.Name == name && f.Chance == RecoveryChance.Excellent);
        bool viaCarve = hashes.TryGetValue(hash, out var hit);
        Report(viaCarve || viaMft, $"{name}: " + (viaCarve ? $"carved as {hit!.Name} ({hit.Kind})" : viaMft ? "found by the normal scan (skipped by the deep scan)" : "NOT found"));
    }
    Report(progress.ClustersDone == progress.ClustersTotal, $"whole free space scanned · {carved.Count} files carved");
}

// ---------------------------------------------------------------- 4) other file systems / fragmented files
for (int i = 5; i + 1 < args.Length; i += 2)
{
    if (args[i + 1].EndsWith("lost.sha"))
    {
        Console.WriteLine($"== Lost partitions · {Path.GetFileName(args[i])}");
        var parts = PartitionFinder.Scan(args[i], null, default);
        Report(parts.Count == 2 && parts.All(p => !p.InTable) && parts[0] is { FileSystem: "NTFS", Offset: 1 << 20 } && parts[1] is { FileSystem: "FAT32", Offset: 80 << 20 },
            "found: " + string.Join(", ", parts.Select(p => $"{p.FileSystem} at {p.Offset / (1 << 20)} MiB ({p.Size / (1 << 20)} MiB, in table: {p.InTable})")));
        var expectedLost = ReadSha(args[i + 1]);
        foreach (var part in parts)
        {
            using var pv = RecoveryVolume.Open(part.Source);
            var pf = pv.Scan(new RecoveryProgress(), default);
            int renamedBin = pv.ApplyRecycleBinNames(pf);
            foreach (var (name, hash) in expectedLost)
            {
                var f = pf.FirstOrDefault(x => x.Name == name)
                     ?? pf.FirstOrDefault(x => x.Name.StartsWith("MFT record") && x.Size < 64 << 20 && Sha(pv.ReadContent(x, (int)x.Size)) == hash);
                if (f is null) continue;
                bool same = Sha(pv.ReadContent(f, (int)f.Size)) == hash;
                Report(same, $"{part.FileSystem} partition: {f.FullPath} ({f.Size:N0} B)" + (f.Note is null ? "" : $" · {f.Note}"));
                expectedLost.Remove(name);
            }
            if (part.FileSystem == "FAT32") Report(renamedBin == 1, $"Recycle Bin names restored: {renamedBin}");
        }
        foreach (var name in expectedLost.Keys) Report(false, $"{name}: not found in the lost partitions");
        continue;
    }
    using var vol = RecoveryVolume.Open(args[i]);
    Console.WriteLine($"== {(args[i + 1].EndsWith("deep.sha") ? "Deep" : "Quick")} scan · {vol.FileSystem} · {Path.GetFileName(args[i])}");
    bool deep = args[i + 1].EndsWith("deep.sha");
    var found = vol.Scan(new RecoveryProgress(), default);
    if (deep)
    {
        var carved = vol.DeepScan(new DeepScanProgress(), default, found);
        foreach (var (name, hash) in ReadSha(args[i + 1]))
        {
            Report(!found.Any(x => x.Name == name && x.Chance == RecoveryChance.Excellent), $"{name}: the quick scan cannot see it (MFT record destroyed)");
            var hit = carved.FirstOrDefault(c => Sha(vol.ReadContent(c, (int)c.Size)) == hash);
            Report(hit is not null, $"{name}: deep scan " + (hit is null ? "did NOT find it" : $"found {hit.Name} · {hit.Fragments} fragments · {hit.Note}"));
        }
        continue;
    }
    var outDir = Path.Combine(args[2], Path.GetFileNameWithoutExtension(args[i]));
    Directory.CreateDirectory(outDir);
    foreach (var (name, hash) in ReadSha(args[i + 1]))
    {
        // deleted 8.3 name lost its first char
        var f = found.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))
             ?? found.FirstOrDefault(x => x.Name.StartsWith('_') && string.Equals(x.Name[1..], name[1..], StringComparison.OrdinalIgnoreCase))
             // name removed (ntfs-3g) - match by content
             ?? found.FirstOrDefault(x => x.Name.StartsWith("MFT record") && x.Size < 64 << 20 && Sha(vol.ReadContent(x, (int)x.Size)) == hash);
        if (f is null) { Report(false, $"{name}: not found (found: {string.Join(", ", found.Select(x => x.Name).Take(12))})"); continue; }
        var target = Path.Combine(outDir, name);
        if (File.Exists(target)) File.Delete(target);
        vol.Recover(f, target, default);
        bool match = Sha(File.ReadAllBytes(target)) == hash;
        var integrity = vol.CheckIntegrity(f);
        Report(match, $"{f.FullPath} ({f.Size:N0} B, {f.Chance}, {f.Fragments} fragment(s), integrity {integrity})" + (f.Note is null ? "" : $" · {f.Note}"));
    }
}

Console.WriteLine($"\n{ok} OK, {fail} FAIL");
return fail == 0 ? 0 : 1;
