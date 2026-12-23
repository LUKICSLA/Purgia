using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;
using Purgia.Core.DiskTest;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>What a drive says about itself; null = it does not say</summary>
public sealed record SmartReading
{
    /// <summary>Used share of the rated life in %, may exceed 100</summary>
    public int? Wear { get; init; }
    public long? BytesWritten { get; init; }
    public int? Temperature { get; init; }
    public long? PowerOnHours { get; init; }
    /// <summary>Where the wear comes from (for the log)</summary>
    public string Source { get; init; } = "";

    /// <summary>The drive predicts its own failure (SMART status)</summary>
    public bool Failing { get; init; }
    /// <summary>NVMe: 1 spare low, 2 temperature, 4 unreliable, 8 read only, 16 backup of the cache failed</summary>
    public int CriticalWarning { get; init; }
    /// <summary>Spare cells left and the limit of the manufacturer, %</summary>
    public int? Spare { get; init; }
    public int? SpareLimit { get; init; }
    /// <summary>Bad sectors replaced by spare ones</summary>
    public long? Reallocated { get; init; }
    /// <summary>Sectors the drive cannot read now and will replace on the next write</summary>
    public long? Pending { get; init; }
    /// <summary>Data the drive could not read or repair</summary>
    public long? Uncorrectable { get; init; }
    /// <summary>Damaged transfers between the drive and the PC (SATA cable)</summary>
    public long? CableErrors { get; init; }
    public long? PowerCycles { get; init; }
    public long? UnsafeShutdowns { get; init; }
    /// <summary>Minutes above the warning temperature, and minutes the drive slowed itself down</summary>
    public long? HotMinutes { get; init; }
    public long? ThrottledMinutes { get; init; }
    /// <summary>SATA generation: 1 = 1.5, 2 = 3, 3 = 6 Gb/s</summary>
    public int? SataSpeed { get; init; }
    public int? SataMaxSpeed { get; init; }
    /// <summary>The last self-test found a fault</summary>
    public bool SelfTestFailed { get; init; }
}

/// <summary>
/// Asks the drive itself. Windows' own wear counter is 0 for many SATA drives that do not fill it, which looks like a new drive.
/// Only reads: NVMe health log, ATA device statistics, SMART attributes.
/// </summary>
public static class SmartReader
{
    internal const uint ReadWrite = DiskTestNative.GENERIC_READ | 0x40000000;
    private const uint IOCTL_ATA_PASS_THROUGH = 0x0004D02C;
    private const int Sector = 512;

    /// <summary>Intel RST and similar drivers report RAID for both kinds</summary>
    internal static bool MayBeNvme(string busType) => busType is "NVMe" or "RAID";
    internal static bool MayBeAta(string busType) => busType is "SATA" or "ATA" or "RAID";

    internal static SafeFileHandle Open(int disk, uint access) => DiskTestNative.Open(@"\\.\PhysicalDrive" + disk, access);

    /// <param name="disk">N of \\.\PhysicalDriveN</param>
    public static SmartReading? Read(int disk, string model, string busType, bool hdd)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            if (MayBeNvme(busType))
            {
                foreach (var access in new[] { 0u, ReadWrite })
                {
                    using var h = Open(disk, access);
                    if (!h.IsInvalid && NvmeLog(h, 2) is { } log && ParseNvme(log) is { } r)
                        return r with { SelfTestFailed = DiskSelfTest.ParseNvme(NvmeLog(h, 6)) is { Failed: true } };
                }
            }
            if (MayBeAta(busType))
            {
                using var h = Open(disk, ReadWrite); // admin
                if (h.IsInvalid) return null;
                var smart = Ata(h, SmartReadData)?.Data;
                // SMART RETURN STATUS answers in the registers: C2 4F fine, 2C F4 failing
                bool failing = Ata(h, new byte[] { 0xDA, 0, 0, 0x4F, 0xC2, 0xA0, 0xB0, 0 }, data: false) is { } s && s.Registers[3] == 0xF4 && s.Registers[4] == 0x2C;
                var identify = Ata(h, new byte[] { 0, 1, 0, 0, 0, 0xA0, 0xEC, 0 })?.Data;
                // READ LOG EXT, log 04h
                var r = FromAta(model, hdd, smart, identify, page => Ata(h, new byte[] { 0, 1, 0x04, (byte)page, 0, 0x40, 0x2F, 0 }, ext: true)?.Data);
                return smart is null && identify is null ? null : r with { Failing = failing };
            }
        }
        catch (Exception ex) { Log.Write($"SMART disk {disk}: {ex.Message}"); }
        return null;
    }

    // ------------------------------------------------------------------ NVMe

    /// <summary>First 512 B of a log page</summary>
    internal static byte[]? NvmeLog(SafeFileHandle h, int page) => NvmeLog(h, page, 50) ?? NvmeLog(h, page, 49);

    /// <param name="property">StorageDeviceProtocolSpecificProperty (50) or the adapter one (49)</param>
    private static byte[]? NvmeLog(SafeFileHandle h, int page, int property)
    {
        const int query = 8, data = 40; // STORAGE_PROPERTY_QUERY header, STORAGE_PROTOCOL_SPECIFIC_DATA
        var q = new byte[query + data + Sector];
        void Set(int at, int v) => BinaryPrimitives.WriteInt32LittleEndian(q.AsSpan(at), v);
        Set(0, property);
        Set(query, 3);          // ProtocolTypeNvme
        Set(query + 4, 2);      // NVMeDataTypeLogPage
        Set(query + 8, page);
        Set(query + 16, data);  // data offset
        Set(query + 20, Sector);
        var r = DiskTestNative.Query(h, DiskTestNative.IOCTL_STORAGE_QUERY_PROPERTY, q, q.Length, q.Length);
        if (r is null || r.Length < query + data) return null;
        long start = query + (long)BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(query + 16));
        return start >= query + data && start + Sector <= r.Length ? r.AsSpan((int)start, Sector).ToArray() : null;
    }

    /// <summary>SMART / health information (log 02h)</summary>
    public static SmartReading? ParseNvme(ReadOnlySpan<byte> log)
    {
        if (log.Length < Sector || log.IndexOfAnyExcept((byte)0) < 0) return null;
        // 128-bit counters; anything above the lower half is nonsense
        static long? Counter(ReadOnlySpan<byte> l, int at) =>
            BinaryPrimitives.ReadUInt64LittleEndian(l[at..]) is < long.MaxValue / 512_000 and var v ? (long)v : null;
        static long Minutes(ReadOnlySpan<byte> l, int at) => BinaryPrimitives.ReadUInt32LittleEndian(l[at..]);
        int kelvin = BinaryPrimitives.ReadUInt16LittleEndian(log[1..]);
        return new SmartReading
        {
            CriticalWarning = log[0],
            Temperature = kelvin is > 273 and < 423 ? kelvin - 273 : null,
            Spare = log[3], SpareLimit = log[4],
            Wear = log[5],
            BytesWritten = Counter(log, 48) * 512_000, // thousands of 512 B
            PowerCycles = Counter(log, 112),
            PowerOnHours = Counter(log, 128),
            UnsafeShutdowns = Counter(log, 144),
            Uncorrectable = Counter(log, 160),
            HotMinutes = Minutes(log, 192) + Minutes(log, 196),
            ThrottledMinutes = (Minutes(log, 224) + Minutes(log, 228)) / 60, // light and heavy, seconds
            Source = "NVMe health log",
        };
    }

    // ------------------------------------------------------------------ SATA

    internal static readonly byte[] SmartReadData = { 0xD0, 1, 1, 0x4F, 0xC2, 0xA0, 0xB0, 0 };

    public static SmartReading FromAta(string model, bool hdd, byte[]? smart, byte[]? identify, Func<int, byte[]?> statistics)
    {
        var pages = StatisticsPages(statistics(0));
        long? Stat(int page, int offset) => pages.Contains(page) ? Statistic(statistics(page), page, offset) : null;

        int? wear = null;
        var source = "";
        if (!hdd)
        {
            if (Stat(7, 8) is { } used) (wear, source) = ((int)(used & 0xFF), "ATA device statistics");
            else if (AttributeWear(model, smart) is { } a) (wear, source) = (a, "SMART attribute");
        }
        // the numbers have a common meaning on hard drives; SSDs are read only where it is known
        int kind = WearAttribute(model);
        bool known = hdd || kind > 0;
        long? Raw(int id, long mask = 0xFFFF_FFFF) => known ? Attribute(smart, id)?.Raw & mask : null;

        var (max, now) = SataLink(identify);
        return new SmartReading
        {
            Wear = wear, Source = source,
            BytesWritten = Stat(1, 24) * Sector ?? kind switch
            {
                177 => Raw(241, long.MaxValue) * Sector,
                202 => Raw(246, long.MaxValue) * Sector,
                _ => null, // the unit is not known
            },
            Reallocated = Raw(5, 0xFFFF) ?? Stat(3, 32),
            // on SSDs 197 and 198 differ by firmware (one well-known model always shows 1)
            Pending = hdd ? Raw(197) : null,
            Uncorrectable = Max(hdd ? Raw(198) : null, Raw(187, 0xFFFF)) ?? Stat(4, 8),
            CableErrors = Raw(199),
            PowerCycles = Raw(12),
            UnsafeShutdowns = kind switch { 177 => Raw(235), 202 or 233 => Raw(174), _ => null },
            SataMaxSpeed = max, SataSpeed = now,
            SelfTestFailed = DiskSelfTest.ParseAta(smart) is { Failed: true },
        };
    }

    private static long? Max(long? a, long? b) => a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);

    internal sealed record AtaAnswer(byte[] Registers, byte[] Data);

    /// <param name="registers">Features, count, LBA low, mid, high, device, command, reserved</param>
    internal static AtaAnswer? Ata(SafeFileHandle h, byte[] registers, bool ext = false, bool data = true)
    {
        // ATA_PASS_THROUGH_EX has a pointer-sized field in the middle
        int offsetField = IntPtr.Size == 8 ? 24 : 20, header = offsetField + IntPtr.Size + 16, length = data ? Sector : 0;
        var b = new byte[header + length];
        BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)header);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), (ushort)(0x01 | (data ? 0x02 : 0) | (ext ? 0x08 : 0))); // ready required, data in, 48-bit
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(8), length);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(12), 10); // seconds, a sleeping hard drive has to spin up
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(offsetField), data ? header : 0);
        int current = header - 8;
        registers.CopyTo(b, current);
        var r = DiskTestNative.Query(h, IOCTL_ATA_PASS_THROUGH, b, b.Length, b.Length);
        if (r is null || r.Length < header + length || (r[current + 6] & 0x01) != 0) return null; // status: error
        return new AtaAnswer(r.AsSpan(current, 8).ToArray(), r.AsSpan(header, length).ToArray());
    }

    /// <summary>Highest and current SATA generation (IDENTIFY words 76 and 77)</summary>
    public static (int? Max, int? Now) SataLink(byte[]? identify)
    {
        if (identify is not { Length: >= Sector }) return (null, null);
        int can = BinaryPrimitives.ReadUInt16LittleEndian(identify.AsSpan(152)), now = BinaryPrimitives.ReadUInt16LittleEndian(identify.AsSpan(154));
        if (can is 0 or 0xFFFF) return (null, null);
        int? max = (can & 8) != 0 ? 3 : (can & 4) != 0 ? 2 : (can & 2) != 0 ? 1 : null;
        return (max, (now >> 1 & 7) is >= 1 and <= 3 and var g ? g : null);
    }

    /// <summary>Page 0 lists the pages the drive has</summary>
    public static IReadOnlyList<int> StatisticsPages(byte[]? page0)
    {
        if (page0 is null || page0.Length < Sector || page0[2] != 0 || page0[0] == 0) return Array.Empty<int>();
        return page0.AsSpan(9, Math.Min((int)page0[8], Sector - 9)).ToArray().Select(p => (int)p).ToList();
    }

    /// <summary>A statistic is 7 bytes and flags: 80h supported, 40h valid</summary>
    public static long? Statistic(byte[]? data, int page, int offset) =>
        data is { Length: >= Sector } && data[2] == page && (data[offset + 7] & 0xC0) == 0xC0
            ? BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(offset)) & 0xFFFF_FFFF_FFFF : null;

    /// <summary>
    /// Attribute whose normalized value counts down from 100 to 0 with wear. The numbers mean something else for every manufacturer
    /// (231 is a temperature elsewhere), so only known ones are read - no value is better than a wrong one.
    /// </summary>
    private static int WearAttribute(string model)
    {
        bool Is(params string[] starts) => starts.Any(s => model.TrimStart().StartsWith(s, StringComparison.OrdinalIgnoreCase));
        return Is("Samsung SSD", "Samsung MZ", "MZ") ? 177
             : Is("Crucial", "CT", "Micron", "MTFD") ? 202
             : Is("INTEL") ? 233
             : Is("KINGSTON", "SK hynix", "HFS") ? 231
             : 0;
    }

    public static int? AttributeWear(string model, byte[]? smart) =>
        WearAttribute(model) is > 0 and var id && Attribute(smart, id) is { Value: >= 1 and <= 100 } a ? 100 - a.Value : null;

    private static (int Value, long Raw)? Attribute(byte[]? smart, int id)
    {
        if (smart is not { Length: >= Sector }) return null;
        for (int at = 2; at < 2 + 30 * 12; at += 12)
            if (smart[at] == id) return (smart[at + 3], BinaryPrimitives.ReadInt64LittleEndian(smart.AsSpan(at + 5)) & 0xFFFF_FFFF_FFFF);
        return null;
    }
}
