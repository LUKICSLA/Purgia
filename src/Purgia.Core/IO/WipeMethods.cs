using System.Security.Cryptography;

namespace Purgia.Core.IO;

public enum PassKind { Random, Pattern }

/// <summary>One overwrite pass: random data or a repeating byte pattern</summary>
public sealed record WipePass(PassKind Kind, byte[] Pattern)
{
    public static WipePass Rnd() => new(PassKind.Random, Array.Empty<byte>());
    public static WipePass Fill(params byte[] pattern) => new(PassKind.Pattern, pattern);

    public string Text => Kind == PassKind.Random ? "random data" : "0x" + Convert.ToHexString(Pattern);

    /// <summary>Fills a buffer for the given offset (patterns keep their phase; random data comes from the keyed stream so it can be verified)</summary>
    public void FillBuffer(byte[] buffer, int count, long offset, RandomStream? random)
    {
        if (Kind == PassKind.Random) { (random ?? new RandomStream()).Fill(buffer, count, offset); return; }
        if (Pattern.Length == 1) { buffer.AsSpan(0, count).Fill(Pattern[0]); return; }
        int phase = (int)(offset % Pattern.Length);
        for (int i = 0; i < count; i++) buffer[i] = Pattern[(phase + i) % Pattern.Length];
    }
}

/// <summary>Cryptographically random bytes that can be produced again for any offset: AES-256 of a counter under a fresh key</summary>
public sealed class RandomStream : IDisposable
{
    private readonly Aes _aes = Aes.Create();
    private byte[] _counter = Array.Empty<byte>(), _block = Array.Empty<byte>();

    public RandomStream() { _aes.KeySize = 256; _aes.GenerateKey(); }

    /// <summary>Bytes [offset, offset + count) of the stream</summary>
    public void Fill(byte[] buffer, int count, long offset)
    {
        long first = offset / 16, last = (offset + count + 15) / 16;
        int blocks = (int)(last - first);
        if (_counter.Length < blocks * 16) { _counter = new byte[blocks * 16]; _block = new byte[blocks * 16]; }
        for (int i = 0; i < blocks; i++) BitConverter.TryWriteBytes(_counter.AsSpan(i * 16, 8), first + i);
        _aes.EncryptEcb(_counter.AsSpan(0, blocks * 16), _block.AsSpan(0, blocks * 16), PaddingMode.None);
        _block.AsSpan((int)(offset - first * 16), count).CopyTo(buffer);
    }

    public void Dispose() => _aes.Dispose();
}

/// <summary>An erase standard</summary>
public sealed record WipeMethod(string Id, string Name, IReadOnlyList<WipePass> Passes, bool Verify, string Note, bool HeadAndTailOnly = false)
{
    public string Display => $"{Name} ({(HeadAndTailOnly ? "first and last 16 KB" : Passes.Count == 1 ? "1 pass" : $"{Passes.Count} passes")}{(Verify ? ", verified" : "")})";
    public override string ToString() => Display;
}

/// <summary>Overwrite standards; one verified pass is enough for hard drives of the last 20 years (NIST SP 800-88)</summary>
public static class WipeMethods
{
    private static readonly WipePass Z = WipePass.Fill(0x00), O = WipePass.Fill(0xFF), R = WipePass.Rnd();

    private static readonly WipeMethod[] Standards =
    {
        new("nist", "NIST SP 800-88 Clear", new[] { Z }, true,
            "Current US standard: one pass of zeros, read back to make sure every byte was written. As safe as multi-pass methods on modern drives, many times faster."),
        new("random", "Pseudorandom data", new[] { R }, false, "One pass of cryptographically random data."),
        new("random-verify", "Pseudorandom data", new[] { R }, true, "One random pass, read back and compared."),
        new("hmg-baseline", "British HMG IS5 (Baseline)", new[] { Z }, true, "One pass of zeros with verification."),
        new("gost", "Russian GOST R 50739-95", new[] { Z, R }, false, "Zeros, then random data."),
        new("dod-e", "US DoD 5220.22-M (8-306./E)", new[] { Z, O, R }, true, "Zeros, ones, random data, verified."),
        new("hmg-enhanced", "British HMG IS5 (Enhanced)", new[] { Z, O, R }, true, "Zeros, ones, random data, verified."),
        new("af5020", "US Air Force AFSSI-5020", new[] { Z, O, R }, true, "Zeros, ones, random data, verified."),
        new("ar380", "US Army AR 380-19", new[] { R, WipePass.Fill(0x96), WipePass.Fill(0x69) }, true, "Random data, a character and its complement, verified."),
        new("dod-ece", "US DoD 5220.22-M (8-306./E, C & E)", new[] { Z, O, R, WipePass.Fill(0x96), Z, O, R }, true, "DoD E, a random character, DoD E again."),
        new("rcmp", "RCMP TSSIT OPS-II", new[] { Z, O, Z, O, Z, O, R }, true, "Alternating zeros and ones six times, then random data, verified."),
        new("schneier", "Bruce Schneier", new[] { O, Z, R, R, R, R, R }, false, "Ones, zeros, five passes of random data."),
        new("vsitr", "German VSITR", new[] { Z, O, Z, O, Z, O, WipePass.Fill(0xAA) }, false, "Alternating zeros and ones six times, then 0xAA."),
        new("gutmann", "Peter Gutmann", Gutmann(), false,
            "35 passes designed in 1996 for old MFM/RLL drives. Brings nothing on modern drives and takes 35 times longer - prefer NIST."),
        new("headtail", "First/last 16 KB", new[] { R }, false,
            "Overwrites only the first and last 16 KB of each file: headers and indexes are destroyed fast, the rest of the data stays on the disk.", HeadAndTailOnly: true),
    };

    /// <summary>Every method; a verified one is followed by the same passes without the read-back</summary>
    public static IReadOnlyList<WipeMethod> All { get; } = Standards
        .SelectMany(m => m.Verify && m.Id != "random-verify" ? new[] { m, WithoutVerification(m) } : new[] { m }) // "random" already is that variant
        .ToList();

    /// <summary>Same name; only the verified one says so in the brackets of <see cref="WipeMethod.Display"/></summary>
    private static WipeMethod WithoutVerification(WipeMethod m) => m with
    {
        Id = m.Id + "-noverify",
        Verify = false,
        Note = $"The same {(m.Passes.Count == 1 ? "pass" : $"{m.Passes.Count} passes")} without reading the data back: faster, but Purgia cannot tell whether the drive really stored everything. " +
               "Choose the verified variant if you need to follow the standard.",
    };

    public static WipeMethod Default => All[0];

    public static WipeMethod Get(string? id) => All.FirstOrDefault(m => m.Id == id) ?? Default;

    /// <summary>Gutmann 1996: 4 random, 27 fixed patterns, 4 random</summary>
    private static WipePass[] Gutmann()
    {
        var p = new List<WipePass> { R, R, R, R, WipePass.Fill(0x55), WipePass.Fill(0xAA),
            WipePass.Fill(0x92, 0x49, 0x24), WipePass.Fill(0x49, 0x24, 0x92), WipePass.Fill(0x24, 0x92, 0x49) };
        for (int b = 0x00; b <= 0xFF; b += 0x11) p.Add(WipePass.Fill((byte)b));
        p.AddRange(new[] { WipePass.Fill(0x92, 0x49, 0x24), WipePass.Fill(0x49, 0x24, 0x92), WipePass.Fill(0x24, 0x92, 0x49),
            WipePass.Fill(0x6D, 0xB6, 0xDB), WipePass.Fill(0xB6, 0xDB, 0x6D), WipePass.Fill(0xDB, 0x6D, 0xB6), R, R, R, R });
        return p.ToArray();
    }
}
