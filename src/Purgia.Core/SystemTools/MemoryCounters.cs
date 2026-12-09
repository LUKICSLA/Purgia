using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Purgia.Core.Memory;

/// <summary>
/// Performance counters read through PDH (no extra package): dedicated video memory (VRAM) and the standby cache.
/// Not thread-safe - call from one thread at a time
/// </summary>
public sealed class MemoryCounters : IDisposable
{
    private const uint FmtLarge = 0x00000400;
    private const int MoreData = unchecked((int)0x800007D2);

    [StructLayout(LayoutKind.Explicit)]
    private struct PdhFmtCounterValue
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public long LargeValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PdhFmtCounterValue value);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr buffer);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr query);

    private readonly IntPtr _query;
    private readonly IntPtr _vram;
    private readonly List<IntPtr> _standby = new();

    public MemoryCounters()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) { _query = IntPtr.Zero; return; }
            // wildcard instance: one value per GPU adapter (Windows 10 1709+ with a WDDM 2.x driver)
            if (PdhAddEnglishCounterW(_query, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _vram) != 0) _vram = IntPtr.Zero;
            foreach (var name in new[] { "Standby Cache Normal Priority Bytes", "Standby Cache Reserve Bytes", "Standby Cache Core Bytes" })
                if (PdhAddEnglishCounterW(_query, @"\Memory\" + name, IntPtr.Zero, out var c) == 0) _standby.Add(c);
            PdhCollectQueryData(_query);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { _query = IntPtr.Zero; }
        VramTotal = ReadVramTotal();
    }

    /// <summary>The GPU counters exist on this system</summary>
    public bool VramAvailable => _vram != IntPtr.Zero;

    /// <summary>Dedicated video memory of the largest adapter (registry), 0 = unknown</summary>
    public long VramTotal { get; private set; }

    /// <summary>Reads fresh values: VRAM used (largest adapter) and the standby cache, null where a counter is missing</summary>
    public (long? VramUsed, long? Standby) Read()
    {
        if (_query == IntPtr.Zero) return (null, null);
        if (PdhCollectQueryData(_query) != 0) return (null, null);

        long? vram = null;
        if (_vram != IntPtr.Zero)
        {
            long max = 0;
            foreach (var v in ReadArray(_vram)) max = Math.Max(max, v);
            vram = max;
            if (max > VramTotal && VramTotal > 0) VramTotal = max;
        }

        long? standby = null;
        foreach (var c in _standby)
            if (PdhGetFormattedCounterValue(c, FmtLarge, out _, out var value) == 0 && value.CStatus == 0)
                standby = (standby ?? 0) + value.LargeValue;
        return (vram, standby);
    }

    /// <summary>PDH_FMT_COUNTERVALUE_ITEM_W is 24 bytes on x86 and x64: name pointer (padded to 8), status at 8, value at 16</summary>
    private static List<long> ReadArray(IntPtr counter)
    {
        var values = new List<long>();
        uint size = 0;
        int st = PdhGetFormattedCounterArrayW(counter, FmtLarge, ref size, out _, IntPtr.Zero);
        if (st != MoreData || size == 0) return values;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, FmtLarge, ref size, out var count, buffer) != 0) return values;
            for (int i = 0; i < count; i++)
            {
                var item = buffer + i * 24;
                if (Marshal.ReadInt32(item, 8) == 0) values.Add(Marshal.ReadInt64(item, 16));
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return values;
    }

    private static long ReadVramTotal()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        long best = 0;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (k is null) return 0;
            foreach (var sub in k.GetSubKeyNames())
            {
                try
                {
                    using var s = k.OpenSubKey(sub);
                    long val = s?.GetValue("HardwareInformation.qwMemorySize") switch
                    {
                        long l => l,
                        int i => (uint)i,
                        byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0),
                        byte[] b when b.Length >= 4 => BitConverter.ToUInt32(b, 0),
                        _ => 0,
                    };
                    best = Math.Max(best, val);
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return best;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
    }
}
