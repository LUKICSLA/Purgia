/// <summary>Files made in memory</summary>
static partial class TestKit
{
    /// <summary>Bytes that belong to no file type</summary>
    public static readonly byte[] junk = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7 + 13)).ToArray();

    /// <summary>A small complete JPEG</summary>
    public static readonly byte[] jpeg = Cat(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 16 }, Ascii("JFIF\0"), new byte[9],
        new byte[] { 0xFF, 0xE1, 0, 12 }, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9, 0, 0, 0, 0, 0, 0 }, // embedded thumbnail markers inside APP1
        new byte[] { 0xFF, 0xC0, 0, 11 }, new byte[9],
        new byte[] { 0xFF, 0xDA, 0, 8 }, new byte[6],
        new byte[] { 1, 2, 0xFF, 0x00, 3, 0xFF, 0xD3, 4, 5 },
        new byte[] { 0xFF, 0xD9 });

    public static readonly byte[] longJpeg = Cat(jpeg[..^2], Enumerable.Range(0, 200).Select(i => (byte)(i % 200 + 1)).ToArray(), new byte[] { 0xFF, 0xD9 });

    /// <summary>The file is found in front of other data, with its type and exact length</summary>
    public static void Carve(string name, byte[] file, string ext, long? expected = null)
    {
        var hit = Purgia.Core.Recovery.CarveFormats.TryCarve(Purgia.Core.Recovery.CarveReader.FromBytes(Cat(file, junk)));
        bool head = Purgia.Core.Recovery.CarveFormats.LooksLikeHeader(Cat(file, junk).AsSpan(0, 32));
        Check(head && hit is { } h && h.Extension == ext && h.Length == (expected ?? file.Length),
            $"{name} → .{ext}, {expected ?? file.Length} B (got {(hit is { } x ? $".{x.Extension}, {x.Length} B" : "nothing")})");
    }

    public static byte[] Be32(long v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

    public static byte[] Le32(long v) => new[] { (byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24) };

    public static byte[] Cat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    public static byte[] Ascii(string t) => System.Text.Encoding.ASCII.GetBytes(t);

    public static uint Crc(byte[] b)
    {
        uint c = 0xFFFFFFFF;
        foreach (var x in b) { c ^= x; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1; }
        return c ^ 0xFFFFFFFF;
    }

    public static byte[] PngChunk(string type, byte[] data) => Cat(Be32(data.Length), Ascii(type), data, Be32(Crc(Cat(Ascii(type), data))));

    public static byte[] MakeZip(params string[] names)
    {
        using var ms = new MemoryStream();
        using (var z = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
            foreach (var n in names) { using var w = new StreamWriter(z.CreateEntry(n).Open()); w.Write("content of " + n); }
        return ms.ToArray();
    }

    public static byte[] MakeZipWith(params (string Name, string Text)[] parts)
    {
        using var ms = new MemoryStream();
        using (var z = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
            foreach (var (n, t) in parts) { using var w = new StreamWriter(z.CreateEntry(n).Open()); w.Write(t); }
        return ms.ToArray();
    }

    public static byte[] Le16(int v) => new[] { (byte)v, (byte)(v >> 8) };

    public static byte[] MakePng(int w, int h)
    {
        var raw = new byte[h * (1 + w * 3)];
        for (int y = 0; y < h; y++) for (int x = 0; x < w * 3; x++) raw[y * (1 + w * 3) + 1 + x] = (byte)((x * 7 + y * 13) ^ (x * x * y % 251));
        using var zs = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(zs, System.IO.Compression.CompressionLevel.Optimal, true)) z.Write(raw);
        var ihdr = Cat(Be32(w), Be32(h), new byte[] { 8, 2, 0, 0, 0 });
        return Cat(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, PngChunk("IHDR", ihdr), PngChunk("IDAT", zs.ToArray()), PngChunk("IEND", Array.Empty<byte>()));
    }

    public static byte[] MakeOle()
    {
        var b = new byte[512 * 5];
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(b, 0);
        b[0x1E] = 9; b[0x2C] = 1; b[0x30] = 1;
        for (int i = 0x4C; i < 512; i++) b[i] = 0xFF;
        BitConverter.GetBytes(0).CopyTo(b, 0x4C);
        var fat = new uint[] { 0xFFFFFFFD, 0xFFFFFFFE, 3, 0xFFFFFFFE };
        for (int i = 0; i < 128; i++) BitConverter.GetBytes(i < fat.Length ? fat[i] : 0xFFFFFFFF).CopyTo(b, 512 + i * 4);
        void Entry(int idx, string name)
        {
            var n = System.Text.Encoding.Unicode.GetBytes(name + "\0");
            n.CopyTo(b, 1024 + idx * 128);
            BitConverter.GetBytes((ushort)n.Length).CopyTo(b, 1024 + idx * 128 + 64);
        }
        Entry(0, "Root Entry"); Entry(1, "WordDocument");
        return b;
    }
}
