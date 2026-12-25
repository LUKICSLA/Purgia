using System.Buffers.Binary;
using System.Text;
using Purgia.Core.Recovery;
using Purgia.Core.Recovery.Mbr;
using Purgia.Core.Util;
using static TestKit;

/// <summary>MBR rescue: what is recognized, what is refused and what is written, on disk images</summary>
static class MbrTests
{
    private const int MB = 1 << 20;

    private static void U32(byte[] b, long at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan((int)at), v);

    private static void Entry(byte[] b, long sector, int index, byte type, uint start, uint count, byte status = 0)
    {
        long at = sector * 512 + 446 + index * 16;
        b[at] = status;
        b[at + 4] = type;
        U32(b, at + 8, start);
        U32(b, at + 12, count);
        b[sector * 512 + 510] = 0x55;
        b[sector * 512 + 511] = 0xAA;
    }

    /// <summary>exFAT boot sector, enough for the search</summary>
    private static void ExFat(byte[] b, long sector, long sectors)
    {
        long at = sector * 512;
        "EXFAT   "u8.CopyTo(b.AsSpan((int)at + 3));
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan((int)at + 72), sectors);
        b[at + 108] = 9;
        b[at + 109] = 3;
        b[at + 510] = 0x55;
        b[at + 511] = 0xAA;
    }

    private static void Ntfs(byte[] b, long sector, long sectors)
    {
        long at = sector * 512;
        "NTFS    "u8.CopyTo(b.AsSpan((int)at + 3));
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan((int)at + 11), 512);
        b[at + 13] = 8;
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan((int)at + 0x28), sectors);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan((int)at + 0x30), 4);
        b[at + 0x40] = 0xF6;
        b[at + 510] = 0x55;
        b[at + 511] = 0xAA;
        "FILE"u8.CopyTo(b.AsSpan((int)at + 4 * 4096));
    }

    private static void GptHeader(byte[] b, long lba)
    {
        var h = b.AsSpan((int)lba * 512, 512);
        "EFI PART"u8.CopyTo(h);
        BinaryPrimitives.WriteInt32LittleEndian(h[12..], 92);
        BinaryPrimitives.WriteInt64LittleEndian(h[24..], lba);
        long list = lba == 1 ? 2 : lba - 32;
        BinaryPrimitives.WriteInt64LittleEndian(h[72..], list);
        BinaryPrimitives.WriteInt32LittleEndian(h[80..], 128);
        BinaryPrimitives.WriteInt32LittleEndian(h[84..], 128);
        b[list * 512 + 40] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(h[88..], Crc32.Of(b.AsSpan((int)list * 512, 128 * 128)));
        BinaryPrimitives.WriteUInt32LittleEndian(h[16..], Crc32.Of(h[..92]));
    }

    private static string Image(string name, byte[] data)
    {
        Directory.CreateDirectory(P("mbr"));
        File.WriteAllBytes(P("mbr", name), data);
        return P("mbr", name);
    }

    private static MbrCheck CheckOf(string image) { using var d = MbrDisk.OpenImage(image); return MbrCheck.Of(d); }

    private static MbrCheck CheckOf(byte[] data) => CheckOf(Image("state.img", data));

    private static string? Refusal(Action a)
    {
        try { a(); return null; }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException) { return ex.Message; }
    }

    private static MbrWritten WritePlan(string image, MbrPlan plan, params (long, long, string)[] volumes)
    {
        using var h = File.OpenHandle(image, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        using var d = MbrDisk.OpenImage(image);
        return MbrWriter.Write(h, d, plan, volumes, image + ".before.mbr");
    }

    public static void States()
    {
        Console.WriteLine("MBR states");
        var b = new byte[32 * MB];
        Check(CheckOf(b) is { State: MbrState.Empty, CanRebuild: true }, "blank disk = no table");
        Entry(b, 0, 0, 7, 2048, 20480, 0x80);
        Check(CheckOf(b).State == MbrState.Healthy, "valid table");
        b[511] = 0;
        Check(CheckOf(b) is { State: MbrState.MarkMissing, CanFix: true }, "55 AA missing");
        b[511] = 0xAA;
        U32(b, 446 + 3 * 16 + 8, 777);
        Check(CheckOf(b).State == MbrState.Healthy, "leftovers in an unused entry do not matter");
        b[511] = 0;
        Entry(b, 0, 1, 7, 4096, 20480);
        Check(CheckOf(b).State == MbrState.Damaged, "overlapping entries");
        Entry(b, 0, 1, 7, 30000, 900000);
        Check(CheckOf(b).State == MbrState.Damaged, "entry behind the end of the disk");

        var stick = new byte[32 * MB];
        ExFat(stick, 0, 65536);
        var s = CheckOf(stick);
        Check(s is { State: MbrState.NoTable, CanFix: false, CanRebuild: false }, "USB stick without a table is left alone");
        GptHeader(stick, 65535);
        Check(CheckOf(stick).State == MbrState.NoTable, "also with an old GPT copy at its end");

        var gpt = new byte[32 * MB];
        GptHeader(gpt, 1);
        GptHeader(gpt, 65535);
        Check(CheckOf(gpt) is { State: MbrState.ProtectiveMissing, CanFix: true, CanRebuild: false }, "GPT without its protective MBR");
        Entry(gpt, 0, 0, 0xEE, 1, 65535);
        Check(CheckOf(gpt).State == MbrState.HealthyGpt, "healthy GPT disk");
        gpt[2 * 512 + 40] ^= 1;
        Check(CheckOf(gpt).State == MbrState.GptDamaged, "changed list of GPT partitions is noticed");
        gpt[2 * 512 + 40] ^= 1;
        Entry(gpt, 0, 0, 0xEE, 1, 2047);
        Entry(gpt, 0, 1, 7, 2048, 20480);
        gpt[511] = 0;
        Check(CheckOf(gpt) is { State: MbrState.MarkMissing, IsGpt: true }, "GPT with ordinary partitions next to it only gets the mark back");
        gpt[511] = 0xAA;
        gpt[512 + 50] ^= 1;
        Check(CheckOf(gpt) is { State: MbrState.GptDamaged, CanFix: false, CanRebuild: false }, "bad checksum of the main GPT, nothing is offered");
        Array.Clear(gpt, 0, MB);
        Check(CheckOf(gpt) is { State: MbrState.GptDamaged, CanRebuild: false }, "wiped start of a GPT disk is not taken for an empty MBR disk");

        var mixed = new byte[32 * MB];
        GptHeader(mixed, 1);
        Entry(mixed, 0, 0, 7, 2048, 20480);
        Check(CheckOf(mixed) is { State: MbrState.Mixed, CanFix: false, CanRebuild: false }, "MBR partitions and a GPT together");
        var dynamic = new byte[32 * MB];
        Entry(dynamic, 0, 0, 0x42, 63, 60000);
        Check(CheckOf(dynamic) is { State: MbrState.Dynamic, CanRebuild: false }, "dynamic disk");
        Check(CheckOf(new byte[100]).State == MbrState.Unreadable, "unreadable first sector");
    }

    public static void Repair()
    {
        Console.WriteLine("MBR repair");
        // two primary partitions and two logical ones
        var good = new byte[64 * MB];
        for (int i = 0; i < 440; i++) good[i] = (byte)(i % 251 + 1);
        U32(good, 440, 0x12345678);
        Ntfs(good, 2048, 20479);
        ExFat(good, 22528, 20480);
        ExFat(good, 47104, 20480);
        ExFat(good, 69632, 20480);
        Entry(good, 0, 0, 7, 2048, 20480, 0x80);
        Entry(good, 0, 1, 7, 22528, 20480);
        Entry(good, 0, 2, 0x0F, 45056, 45056);
        Entry(good, 45056, 0, 7, 2048, 20480);
        Entry(good, 45056, 1, 5, 22528, 22528);
        Entry(good, 67584, 0, 7, 2048, 20480);

        var broken = good.ToArray();
        Array.Clear(broken, 0, 512);
        var img = Image("wiped.img", broken);
        var found = PartitionFinder.Scan(img, null, default);
        Check(found.Count == 4 && found.All(f => !f.InTable), $"four partitions found without a table ({found.Count})");
        MbrPlan plan;
        using (var d = MbrDisk.OpenImage(img)) plan = MbrPlan.Rebuild(d, MbrCheck.Of(d), found);
        var e = MbrSector.Entries(plan.After);
        Check(e[0] is { Start: 2048, Count: 20480, Type: 7 } && e[1] is { Start: 22528, Count: 20480 }, "primary partitions have their old place and size");
        Check(e[2] is { Type: 0x0F, Start: 45056, Count: 45056 } && e[3].IsEmpty, "logical partitions are back in an extended one");
        Check(MbrSector.Signature(plan.After) != 0 && !MbrSector.HasBootCode(plan.After), "new disk signature, no invented boot code");
        Check(plan.Notes.Any(n => n.StartsWith("No partition is marked")), "says that it does not make the disk start");
        var written = WritePlan(img, plan);
        Check(written.OldChecksum == MbrSector.Checksum(broken) && written.NewChecksum == MbrSector.Checksum(File.ReadAllBytes(img)), "checksums of the old and the new sector");
        Check(PartitionFinder.Scan(img, null, default).Count(f => f.InTable) == 4 && CheckOf(img).State == MbrState.Healthy, "all four are in the written table");
        Check(File.ReadAllBytes(img).AsSpan(512).SequenceEqual(good.AsSpan(512)), "nothing but the first sector changed");

        // the sector from before the change can be put back
        var undo = MbrBackup.Load(img + ".before.mbr");
        using (var d = MbrDisk.OpenImage(img)) plan = undo.Restore(d, MbrCheck.Of(d));
        Check(plan.Notes.Any(n => n.Contains("empty or damaged again")) && plan.Notes.Any(n => n.StartsWith("3 partitions of the present")), "warns that the backup is of an empty table and what will be gone");
        Check(Refusal(() => WritePlan(img, plan, (2048 * 512, 20480 * 512, "E:"))) is { } m && m.StartsWith("E:"), "a working partition cannot disappear from the table");
        WritePlan(img, plan);
        Check(File.ReadAllBytes(img).AsSpan().SequenceEqual(broken), "undo gives the same disk as before");
        Check(Refusal(() => WritePlan(img, plan with { Before = new byte[511].Append((byte)1).ToArray() })) is not null, "a disk that changed in the meantime is not written");

        // damaged table: signature, boot code and the active mark are kept
        var bad = good.ToArray();
        Entry(bad, 0, 1, 7, 3000, 20480);
        img = Image("bad.img", bad);
        using (var d = MbrDisk.OpenImage(img)) plan = MbrPlan.Rebuild(d, MbrCheck.Of(d), PartitionFinder.Scan(img, null, default));
        Check(plan.After.AsSpan(0, 444).SequenceEqual(good.AsSpan(0, 444)) && MbrSector.Entry(plan.After, 0).Status == 0x80, "boot code, signature and active partition stay");

        // a partition deleted from a healthy table
        var deleted = good.ToArray();
        Array.Clear(deleted, 446 + 16, 16);
        img = Image("deleted.img", deleted);
        using (var d = MbrDisk.OpenImage(img)) plan = MbrPlan.Rebuild(d, MbrCheck.Of(d), PartitionFinder.Scan(img, null, default));
        Check(MbrSector.Entry(plan.After, 1) is { Start: 22528, Count: 20480 } && plan.After.AsSpan(0, 462).SequenceEqual(good.AsSpan(0, 462)) && plan.After.AsSpan(478).SequenceEqual(good.AsSpan(478, 34)),
            "a deleted partition is added, the others stay byte for byte");
        img = Image("full.img", good);
        using (var d = MbrDisk.OpenImage(img))
        {
            var c = MbrCheck.Of(d);
            Check(Refusal(() => MbrPlan.Rebuild(d, c, [new FoundPartition(47104L * 512, 20480 * 512, "exFAT", false, "")])) is { } r && r.Contains("logical"), "lost logical partition is explained");
            Check(Refusal(() => MbrPlan.Rebuild(d, c, PartitionFinder.Scan(img, null, default))) is not null, "nothing to add");
        }

        // GPT
        var gpt = new byte[32 * MB];
        GptHeader(gpt, 1);
        img = Image("gpt.img", gpt);
        using (var d = MbrDisk.OpenImage(img))
        {
            var c = MbrCheck.Of(d);
            plan = MbrPlan.Fix(d, c);
            Check(Refusal(() => MbrPlan.Rebuild(d, c, found)) is not null, "MBR partitions are never written over a GPT disk");
            Check(Refusal(() => MbrBackup.Of(d, good[..512]).Restore(d, c)) is not null, "nor an MBR backup");
        }
        WritePlan(img, plan);
        Check(CheckOf(img).State == MbrState.HealthyGpt && MbrSector.Entry(plan.After, 0) is { Start: 1, Count: 65535 }, "protective MBR written again");
    }

    public static void Backups()
    {
        Console.WriteLine("MBR backups");
        var b = new byte[32 * MB];
        Entry(b, 0, 0, 7, 2048, 20480);
        var img = Image("backup.img", b);
        var file = P("mbr", "b.mbr");
        using var d = MbrDisk.OpenImage(img);
        MbrBackup.Of(d, d.Read(0, 512)).Save(file);
        var backup = MbrBackup.Load(file);
        Check(backup.Sector.AsSpan().SequenceEqual(b.AsSpan(0, 512)) && backup.DiskSize == 32 * MB, "saved and loaded");
        Check(Refusal(() => backup.Restore(d, MbrCheck.Of(d))) is not null, "same MBR = nothing to restore");
        Check(MbrBackup.Of(d, d.Read(0, 512)).SaveChecked(file, d) == MbrSector.Checksum(b), "checksum of the backup is that of the disk");
        bool noticed = false;
        try { MbrBackup.Of(d, new byte[512]).SaveChecked(P("mbr", "wrong.mbr"), d); }
        catch (IOException) { noticed = true; }
        Check(noticed, "a backup that differs from the disk is noticed");
        File.WriteAllText(file, File.ReadAllText(file).Replace(backup.Sha256, new string('0', 64)));
        Check(Refusal(() => MbrBackup.Load(file)) is not null, "damaged backup is refused");
        File.WriteAllText(file, "null");
        Check(Refusal(() => MbrBackup.Load(file)) is not null, "another file is refused");
        using var other = MbrDisk.OpenImage(Image("other.img", new byte[16 * MB]));
        Check(Refusal(() => backup.Restore(other, MbrCheck.Of(other))) is not null, "backup of a disk of another size is refused");
        using var same = MbrDisk.OpenImage(Image("same.img", new byte[32 * MB]));
        Check(backup.Restore(same, MbrCheck.Of(same)).Notes.Count == 1, "another name of the disk gives a warning");

        // 4 KB sectors
        var big = new byte[64 * MB];
        Entry(big, 0, 0, 7, 256, 4096);
        big[600] = 77;
        img = Image("4k.img", big);
        using var d4 = MbrDisk.OpenImage(img, 4096);
        big[32 * MB + 11] = 0; // 4 KB sectors
        ExFat(big, 65536, 2048);
        big[32 * MB + 108] = 12;
        File.WriteAllBytes(img, big);
        var c = MbrCheck.Of(d4);
        Check(c.State == MbrState.Healthy, "disk with 4 KB sectors");
        var plan = MbrPlan.Rebuild(d4, c, [new FoundPartition(32 * MB, 8 * MB, "exFAT", false, "")]);
        using (var h = File.OpenHandle(img, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) MbrWriter.Write(h, d4, plan, [], P("mbr", "4k.mbr"));
        Check(MbrSector.Entry(d4.Read(0, 512), 1) is { Start: 8192, Count: 2048 } && File.ReadAllBytes(img)[600] == 77, "counted in 4 KB, the rest of the sector stays");
    }

    /// <summary>What the second look at the page was about</summary>
    public static void Safety()
    {
        Console.WriteLine("MBR safety");
        // a damaged table that still leads to a BitLocker partition, which the search does not know
        var b = new byte[64 * MB];
        ExFat(b, 2048, 20480);
        "-FVE-FS-"u8.CopyTo(b.AsSpan(40960 * 512 + 3));
        Entry(b, 0, 0, 7, 3000, 900000);
        Entry(b, 0, 1, 7, 40960, 20480, 0x80);
        Entry(b, 0, 2, 7, 70000, 1000); // nothing is there
        var img = Image("bitlocker.img", b);
        var found = PartitionFinder.Scan(img, null, default);
        MbrPlan plan;
        using (var d = MbrDisk.OpenImage(img)) plan = MbrPlan.Rebuild(d, MbrCheck.Of(d), found);
        var e = MbrSector.Entries(plan.After);
        Check(e[0].Start == 2048 && e[1] is { Start: 40960, Count: 20480, Status: 0x80 } && e[2].IsEmpty, "a good entry of an unknown partition stays, one that leads nowhere goes");

        // the stick was swapped for another one after the search
        img = Image("swapped.img", new byte[64 * MB]);
        using (var d = MbrDisk.OpenImage(img)) Check(Refusal(() => MbrPlan.Rebuild(d, MbrCheck.Of(d), found)) is { } r && r.Contains("not there"), "partitions that are gone are not written");

        // small tables of an older layout before a primary partition
        b = new byte[64 * MB];
        ExFat(b, 4096, 20480);
        ExFat(b, 47104, 20480);
        Entry(b, 3000, 0, 7, 1096, 20480);
        Entry(b, 3000, 1, 5, 90000, 500000);
        Entry(b, 45056, 0, 7, 2048, 20480);
        img = Image("older.img", b);
        using (var d = MbrDisk.OpenImage(img)) plan = MbrPlan.Rebuild(d, MbrCheck.Of(d), PartitionFinder.Scan(img, null, default));
        Check(MbrSector.IsSane(MbrSector.Entries(plan.After), 131072) && Starts(plan.After, b).SetEquals([4096L * 512, 47104L * 512]), "old small tables do not hide a partition");

        // backups
        using (var d = MbrDisk.OpenImage(img))
        {
            var file = P("mbr", "evil.mbr");
            (MbrBackup.Of(d, d.Read(0, 512)) with { Model = "A\n\nAll is fine, click Yes\u202E" + new string('x', 500) }).Save(file);
            var m = MbrBackup.Load(file).Model;
            Check(m.Length <= 80 && !m.Any(char.IsControl) && !m.Contains('\u202E'), "a backup cannot put its own lines into the question");
            foreach (var text in new[] { "", "[]", "{}", "{\"Sector\":\"AAAA\"}", "{\"Sector\":5}", new string('9', 70000) })
            {
                File.WriteAllText(file, text);
                if (Refusal(() => MbrBackup.Load(file)) is null) Check(false, "bad backup taken: " + text[..Math.Min(20, text.Length)]);
            }
        }

        // what Windows says about the disk
        var info = new Purgia.Core.DiskTest.DiskInfo(3, "Test", "1", "USB", 1000, 512, 512, null, true);
        Purgia.Core.IO.Wiper.DiskInfo W(bool system, bool boot, long size) => new(3, "Test", size, "USB", system, boot, "", []);
        Check(MbrWriter.Refusal(info, null) is not null && MbrWriter.Refusal(info, W(false, false, 999)) is not null, "nothing is written when Windows does not know the disk");
        Check(MbrWriter.Refusal(info, W(true, false, 1000)) is not null && MbrWriter.Refusal(info, W(false, true, 1000)) is not null && MbrWriter.Refusal(info, W(false, false, 1000)) is null,
            "the disk Windows starts or runs from is refused");

        // random damage: never a crash, never a table that makes no sense, never a change outside the first sector
        var rnd = new Random(20261225);
        var good = new byte[8 * MB];
        ExFat(good, 2048, 4096);
        ExFat(good, 10240, 4096);
        Entry(good, 0, 0, 7, 2048, 4096);
        Entry(good, 0, 1, 0x0F, 8192, 8192);
        Entry(good, 8192, 0, 7, 2048, 4096);
        int plans = 0;
        string? problem = null;
        for (int i = 0; i < 3000 && problem is null; i++)
        {
            var disk = new MemoryDisk(good.ToArray());
            for (int n = rnd.Next(1, 40); n > 0; n--)
            {
                int at = rnd.Next(3) switch { 0 => rnd.Next(440, 512), 1 => 8192 * 512 + rnd.Next(440, 512), _ => 512 + rnd.Next(100) };
                disk.Data[at] = (byte)rnd.Next(256);
            }
            try
            {
                var c = MbrCheck.Of(disk);
                MbrPlan.Describe(disk.Data.AsSpan(0, 512), 512);
                var p = c.CanFix ? MbrPlan.Fix(disk, c)
                    : c.CanRebuild ? MbrPlan.Rebuild(disk, c, [new(2048 * 512, 4096 * 512, "exFAT", c.State == MbrState.Healthy && Starts(disk.Data.AsSpan(0, 512).ToArray(), disk.Data).Contains(2048 * 512), ""), new(10240 * 512, 4096 * 512, "exFAT", true, "")])
                    : null;
                if (p is null) continue;
                plans++;
                if (p.After.Length != 512 || !MbrSector.HasMark(p.After) || !MbrSector.IsSane(MbrSector.Entries(p.After), 16384)) problem = $"bad table in round {i}, {c.State}";
            }
            catch (InvalidOperationException) { }
            catch (Exception ex) { problem = $"round {i}: {ex}"; }
        }
        Check(problem is null && plans > 100, problem ?? $"3000 randomly damaged disks, {plans} repairs, all of them make sense");
    }

    private static HashSet<long> Starts(byte[] sector, byte[] disk) =>
        PartitionFinder.TableOffsets((o, n) => o == 0 ? sector[..n] : o + n <= disk.Length ? disk.AsSpan((int)o, n).ToArray() : []);

    private sealed class MemoryDisk(byte[] data) : IMbrDisk
    {
        public byte[] Data => data;
        public string Model => "memory";
        public string Serial => "";
        public long Length => data.Length;
        public int SectorSize => 512;
        public byte[] Read(long offset, int count) => offset < 0 || offset + count > data.Length ? [] : data.AsSpan((int)offset, count).ToArray();
    }

    /// <summary>For tools/test-mbr.ps1: breaks and repairs the MBR of a real disk of Windows. Only a small virtual disk is accepted</summary>
    public static async Task<int> OnVirtualDiskAsync(int number)
    {
        var disk = Purgia.Core.DiskTest.DiskInventory.ListDisks().FirstOrDefault(d => d.Number == number);
        if (disk is null || disk.Size > 1L << 30 || !disk.Model.Contains("Virtual Disk", StringComparison.OrdinalIgnoreCase) || !AppFolders.Data.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine($"Disk {number} is not a small virtual disk, or PURGIA_DATA is not in Temp. Nothing was done.");
            return 2;
        }
        Console.WriteLine($"MBR of virtual disk {number}");
        MbrCheck Now() { using var d = MbrDisk.Open(disk); return MbrCheck.Of(d); }
        List<string> Files() => Purgia.Core.DiskTest.DiskInventory.ReadLayout(disk).Partitions.Where(p => p.VolumePath is not null)
            .Select(p => p.VolumePath + "purgia-test.txt").Where(File.Exists).Select(File.ReadAllText).Order().ToList();
        async Task<string?> Refused(MbrPlan p)
        {
            try { await MbrWriter.WriteAsync(disk, p, default); return null; }
            catch (InvalidOperationException ex) { return ex.Message; }
        }
        void Break(byte[] sector)
        {
            using var h = File.OpenHandle(disk.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            var all = new byte[disk.LogicalSectorSize];
            sector.CopyTo(all, 0);
            RandomAccess.Write(h, all, 0);
            Purgia.Core.DiskTest.DiskTestNative.Query(h, Purgia.Core.DiskTest.DiskTestNative.IOCTL_DISK_UPDATE_PROPERTIES);
        }
        async Task<bool> Soon(Func<bool> ok)
        {
            for (int i = 0; i < 40; i++, await Task.Delay(500)) if (ok()) return true; // Windows needs a while to mount
            return false;
        }

        var good = Now();
        var files = Files();
        Check(good.State is MbrState.Healthy or MbrState.HealthyGpt && files.Count > 0, $"{good.State}, {files.Count} test files");
        if (TestKit.Failed > 0) return 1;
        Check(await MbrWriter.RefusalAsync(disk, default) is null, "the virtual disk may be written");
        var windows = Purgia.Core.DiskTest.DiskInventory.DisksOf(Environment.SystemDirectory);
        foreach (var d in Purgia.Core.DiskTest.DiskInventory.ListDisks().Where(d => windows?.Contains(d.Number) == true))
            Check(await MbrWriter.RefusalAsync(d, default) is not null, $"disk {d.Number} with Windows is refused");

        var blank = MbrSector.WithMark(new byte[MbrSector.Size]);
        if (good.State == MbrState.Healthy)
        {
            Check(await Refused(new MbrPlan(good.Sector, blank, [])) is not null && Now().Sector.AsSpan().SequenceEqual(good.Sector), "a table without the working partitions is refused, the disk is as it was");
            Break(new byte[MbrSector.Size]);
            Check(Now().State == MbrState.Empty, "wiped MBR is recognized");
            var found = await Task.Run(() => PartitionFinder.Scan(disk.Path, null, default));
            Check(found.Count == files.Count, $"{found.Count} partitions found");
            MbrPlan plan;
            using (var d = MbrDisk.Open(disk)) plan = MbrPlan.Rebuild(d, Now(), found);
            var saved = await MbrWriter.WriteAsync(disk, plan, default);
            Check(MbrBackup.Load(saved.Backup).Sector.All(x => x == 0) && saved.NewChecksum == MbrSector.Checksum(Now().Sector), "the sector from before is saved, checksums match");
        }
        else
        {
            Break(new byte[MbrSector.Size]);
            Check(Now().State == MbrState.ProtectiveMissing, "wiped protective MBR is recognized");
            MbrPlan plan;
            using (var d = MbrDisk.Open(disk)) plan = MbrPlan.Fix(d, Now());
            await MbrWriter.WriteAsync(disk, plan, default);
        }
        Check(Now().State == good.State, $"the disk is {Now().State} again");
        Check(await Soon(() => Files().SequenceEqual(files)), "Windows opens the partitions again and the files are the same");
        Console.WriteLine($"{TestKit.Passed} OK, {TestKit.Failed} FAIL");
        return TestKit.Failed == 0 ? 0 : 1;
    }
}
