using System.Buffers.Binary;
using Purgia.Core.DiskTest;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <param name="Percent">Done, only while running</param>
/// <param name="Failed">The test found a fault of the drive; an interrupted test is not a fault</param>
public sealed record SelfTestState(bool Running, int Percent, bool Failed, string Text);

/// <summary>The short test built into the drive (about 2 minutes). The drive tests itself, no data is changed and the PC can be used.</summary>
public static class DiskSelfTest
{
    private const uint IOCTL_STORAGE_PROTOCOL_COMMAND = 0x002DD3C0;

    /// <summary>Starts the test; returns why it could not be started, empty = started</summary>
    public static string Start(int disk, string busType)
    {
        if (!OperatingSystem.IsWindows()) return "Not available.";
        try
        {
            using var h = SmartReader.Open(disk, SmartReader.ReadWrite);
            if (h.IsInvalid) return "The drive could not be opened: " + DiskTestNative.LastError().Message;
            if (SmartReader.MayBeNvme(busType) && SmartReader.NvmeLog(h, 2) is not null)
            {
                var r = DiskTestNative.Query(h, IOCTL_STORAGE_PROTOCOL_COMMAND, NvmeCommand(), NvmeCommand().Length, NvmeCommand().Length);
                return r is null || r.Length < 20 ? NotSupported : BinaryPrimitives.ReadInt32LittleEndian(r.AsSpan(16)) switch
                {
                    1 => "",
                    5 => "The drive is busy. Try it again later.",
                    8 => "Windows allows this test only about once in 10 minutes. Try it again later.",
                    _ => NotSupported,
                };
            }
            if (SmartReader.MayBeAta(busType))
            {
                var smart = SmartReader.Ata(h, SmartReader.SmartReadData)?.Data;
                if (smart is null || (smart[367] & 0x10) == 0) return NotSupported;
                // SMART EXECUTE OFF-LINE IMMEDIATE, short test in the background
                return SmartReader.Ata(h, new byte[] { 0xD4, 0, 1, 0x4F, 0xC2, 0xA0, 0xB0, 0 }, data: false) is null ? NotSupported : "";
            }
            return NotSupported;
        }
        catch (Exception ex) { Log.Write($"SELF-TEST disk {disk}: {ex.Message}"); return ex.Message; }
    }

    private const string NotSupported = "The drive does not offer its own test.";

    /// <summary>State of the running test, or the last result; null = not known</summary>
    public static SelfTestState? Read(int disk, string busType)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var h = SmartReader.Open(disk, SmartReader.ReadWrite);
            if (h.IsInvalid) return null;
            if (SmartReader.MayBeNvme(busType) && ParseNvme(SmartReader.NvmeLog(h, 6)) is { } n) return n;
            return SmartReader.MayBeAta(busType) ? ParseAta(SmartReader.Ata(h, SmartReader.SmartReadData)?.Data) : null;
        }
        catch (Exception ex) { Log.Write($"SELF-TEST disk {disk}: {ex.Message}"); return null; }
    }

    /// <summary>STORAGE_PROTOCOL_COMMAND with Device Self-test (14h), short, all namespaces</summary>
    public static byte[] NvmeCommand()
    {
        const int command = 80, length = 64;
        var b = new byte[command + length];
        void Set(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), v);
        Set(0, 1);              // version
        Set(4, 84);             // sizeof(STORAGE_PROTOCOL_COMMAND)
        Set(8, 3);              // ProtocolTypeNvme
        Set(12, 0x80000000);    // adapter request
        Set(24, length);
        Set(40, 10);            // seconds
        Set(56, 1);             // admin command
        Set(command, 0x14);
        Set(command + 4, 0xFFFFFFFF);
        Set(command + 40, 1);   // CDW10: short test
        return b;
    }

    /// <summary>Device Self-test log (06h): running operation, then the results, newest first</summary>
    public static SelfTestState? ParseNvme(byte[]? log)
    {
        if (log is not { Length: >= 32 }) return null;
        if ((log[0] & 0x0F) != 0) return new(true, Math.Min(100, log[1] & 0x7F), false, "running");
        return (log[4] & 0x0F) switch
        {
            0 when log[4] == 0 => null, // never tested
            0 => new(false, 100, false, Passed),
            6 or 7 => new(false, 100, true, Broken),
            0x0F => null,
            _ => new(false, 100, false, Interrupted),
        };
    }

    /// <summary>Self-test execution status in the SMART data</summary>
    public static SelfTestState? ParseAta(byte[]? smart)
    {
        if (smart is not { Length: >= 512 }) return null;
        return (smart[363] >> 4) switch
        {
            0 => new(false, 100, false, Passed), // also when it never ran
            0x0F => new(true, 100 - Math.Min(10, smart[363] & 0x0F) * 10, false, "running"),
            >= 4 and <= 8 => new(false, 100, true, Broken),
            _ => new(false, 100, false, Interrupted),
        };
    }

    private const string Passed = "Passed – the drive found no fault.";
    private const string Broken = "Failed – the drive found a fault in itself. Back up your data.";
    private const string Interrupted = "The test was interrupted. Try it again.";
}
