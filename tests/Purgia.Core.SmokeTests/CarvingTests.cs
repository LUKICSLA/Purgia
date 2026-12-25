using Purgia.Core.Recovery;
using static TestKit;

static class CarvingTests
{
    public static void Formats()
    {
        Console.WriteLine("File carving:");
        Carve("PNG", Cat(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A },
            PngChunk("IHDR", new byte[13]), PngChunk("IDAT", new byte[300]), PngChunk("IEND", Array.Empty<byte>())), "png");

        Carve("JPEG (thumbnail + byte stuffing + RST)", jpeg, "jpg");

        var gif = Cat(Ascii("GIF89a"), new byte[] { 1, 0, 1, 0, 0x80, 0, 0 }, new byte[6],
            new byte[] { 0x21, 0xF9, 4, 0, 0, 0, 0, 0 },
            new byte[] { 0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x4C, 0x01, 0 }, new byte[] { 0x3B });
        Carve("GIF", gif, "gif");

        var bmpFile = Cat(Ascii("BM"), Le32(54 + 12), new byte[4], Le32(54), Le32(40), Le32(2), Le32(2), new byte[] { 1, 0, 24, 0 }, new byte[24], new byte[12]);
        Carve("BMP", bmpFile, "bmp");

        var pdf = Ascii("%PDF-1.7\n1 0 obj\n<<>>\nendobj\ntrailer\n<<>>\n%%EOF\n2 0 obj\n<<>>\nendobj\n%%EOF\r\n");
        Carve("PDF with an incremental update", pdf, "pdf");

        Carve("DOCX", MakeZip("[Content_Types].xml", "word/document.xml"), "docx");
        Carve("XLSX", MakeZip("[Content_Types].xml", "xl/workbook.xml"), "xlsx");
        Carve("ZIP", MakeZip("a.txt", "b/c.txt"), "zip");

        var wav = Cat(Ascii("RIFF"), Le32(4 + 8 + 16 + 8 + 100), Ascii("WAVE"), Ascii("fmt "), Le32(16), new byte[16], Ascii("data"), Le32(100), new byte[100]);
        Carve("WAV", wav, "wav");

        var mp4 = Cat(Be32(24), Ascii("ftypisom"), new byte[4], Ascii("isomiso2"),
            Be32(16), Ascii("moov"), new byte[8], Be32(208), Ascii("mdat"), new byte[200]);
        Carve("MP4 (ftyp + moov + mdat)", mp4, "mp4");

        // MP3: ID3v2.3 tag, 10 MPEG1 Layer III frames (128 kbps, 44.1 kHz = 417 B) and an ID3v1 tag
        var frame = Cat(new byte[] { 0xFF, 0xFB, 0x90, 0x00 }, new byte[413]);
        Carve("MP3 (ID3v2 + frames + ID3v1)", Cat(Ascii("ID3"), new byte[] { 3, 0, 0, 0, 0, 0, 20 }, new byte[20],
            Cat(Enumerable.Repeat(frame, 10).ToArray()), Ascii("TAG"), new byte[125]), "mp3");
        Check(Purgia.Core.Recovery.CarveFormats.TryCarve(Purgia.Core.Recovery.CarveReader.FromBytes(Cat(Ascii("ID3"), new byte[] { 3, 0, 0, 0, 0, 0, 0 }, frame, frame, junk))) is null,
            "MP3 with too few frames is rejected");

        byte[] RarBlock(byte[] header, byte[]? data = null)
        {
            var size = new[] { (byte)header.Length }; // < 128 - one byte vint
            return Cat(Le32(Crc(Cat(size, header))), size, header, data ?? Array.Empty<byte>());
        }
        Carve("RAR5", Cat(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00 },
            RarBlock(new byte[] { 1, 0, 0 }), RarBlock(new byte[] { 2, 2, 50, 0, 0, 0, 0, 0 }, new byte[50]), RarBlock(new byte[] { 5, 0, 0 })), "rar");

        byte[] Rar4Block(byte type, ushort flags, byte[] rest, byte[]? data = null)
        {
            var body = Cat(new[] { type, (byte)flags, (byte)(flags >> 8) }, new[] { (byte)(rest.Length + 7), (byte)((rest.Length + 7) >> 8) }, rest);
            uint c = Crc(body) & 0xFFFF;
            return Cat(new[] { (byte)c, (byte)(c >> 8) }, body, data ?? Array.Empty<byte>());
        }
        var rar4File = Cat(Le32(20), Le32(20), new byte[] { 2 }, new byte[8], new byte[] { 29, 0x30 }, new byte[] { 4, 0 }, new byte[4], Ascii("a.tx"));
        Carve("RAR4", Cat(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00 }, Rar4Block(0x73, 0, new byte[6]),
            Rar4Block(0x74, 0x8000, rar4File, new byte[20]), new byte[] { 0xC4, 0x3D, 0x7B, 0x00, 0x40, 0x07, 0x00 }), "rar");

        byte[] SqliteDb(int counter, int validFor)
        {
            var db = new byte[1536];
            Ascii("SQLite format 3\0").CopyTo(db, 0);
            db[16] = 2; db[17] = 0; // 512 B pages
            Be32(counter).CopyTo(db, 24);
            Be32(3).CopyTo(db, 28);
            Be32(validFor).CopyTo(db, 92);
            return db;
        }
        Carve("SQLite (page count from the header)", SqliteDb(5, 5), "sqlite");
        Check(Purgia.Core.Recovery.CarveFormats.TryCarve(Purgia.Core.Recovery.CarveReader.FromBytes(Cat(SqliteDb(5, 4), junk))) is null,
            "SQLite with a stale page count is not guessed");

        var psd = Cat(Ascii("8BPS"), new byte[] { 0, 1 }, new byte[6], new byte[] { 0, 3 }, Be32(2), Be32(3), new byte[] { 0, 8, 0, 3 },
            Be32(0), Be32(4), new byte[4], Be32(0), new byte[] { 0, 1 }, Cat(Enumerable.Repeat(new byte[] { 0, 3 }, 6).ToArray()), new byte[18]);
        Carve("PSD (RLE image data)", psd, "psd");

        byte[] TiffEntry(int tag, int type, long count, long value) => Cat(Le16(tag), Le16(type), Le32(count), Le32(value));
        byte[] MakeTiff(bool withMake) => withMake
            ? Cat(Ascii("II"), Le16(42), Le32(8), Le16(5),
                TiffEntry(0x0100, 3, 1, 4), TiffEntry(0x0101, 3, 1, 4), TiffEntry(0x010F, 2, 6, 74),
                TiffEntry(0x0111, 4, 1, 80), TiffEntry(0x0117, 4, 1, 64), Le32(0), Ascii("NIKON\0"), new byte[64])
            : Cat(Ascii("II"), Le16(42), Le32(8), Le16(4),
                TiffEntry(0x0100, 3, 1, 4), TiffEntry(0x0101, 3, 1, 4), TiffEntry(0x0111, 4, 1, 62), TiffEntry(0x0117, 4, 1, 64), Le32(0), new byte[64]);
        Carve("NEF (TIFF with Make NIKON)", MakeTiff(true), "nef");
        Carve("TIFF (strips)", MakeTiff(false), "tif");
    }

    public static void DamagedAndOtherTypes()
    {
        Console.WriteLine("File carving, damaged files:");
        var mkv = Cat(new byte[] { 0x1A, 0x45, 0xDF, 0xA3, 0x80 | 8 }, new byte[] { 0x42, 0x82, 0x84 }, Ascii("webm"), new byte[1],
            new byte[] { 0x18, 0x53, 0x80, 0x67, 0x40, 100 }, new byte[100]);
        Carve("WebM", mkv, "webm");

        var sevenZip = Cat(new byte[] { (byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C, 0, 4 }, new byte[4],
            Le32(50), new byte[4], Le32(10), new byte[4], new byte[4], new byte[60]);
        Carve("7Z", sevenZip, "7z");

        Carve("DOC (OLE2 compound file)", MakeOle(), "doc");

        var badPng = Cat(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A },
            PngChunk("IHDR", new byte[13]), Cat(Be32(300), Ascii("IDAT"), new byte[300], new byte[4]), PngChunk("IEND", Array.Empty<byte>()));
        Check(Purgia.Core.Recovery.CarveFormats.TryCarve(Purgia.Core.Recovery.CarveReader.FromBytes(Cat(badPng, junk))) is null,
            "PNG with a wrong chunk CRC is rejected");
        Check(Purgia.Core.Recovery.CarveFormats.Verify(Purgia.Core.Recovery.CarveReader.FromBytes(jpeg), "jpg", jpeg.Length) == Purgia.Core.Recovery.IntegrityState.Valid
              && Purgia.Core.Recovery.CarveFormats.Verify(Purgia.Core.Recovery.CarveReader.FromBytes(jpeg), "png", jpeg.Length) == Purgia.Core.Recovery.IntegrityState.Damaged
              && Purgia.Core.Recovery.CarveFormats.Verify(Purgia.Core.Recovery.CarveReader.FromBytes(jpeg.Take(40).ToArray()), "jpg", 40) == Purgia.Core.Recovery.IntegrityState.Damaged
              && Purgia.Core.Recovery.CarveFormats.Verify(Purgia.Core.Recovery.CarveReader.FromBytes(Ascii("hello")), "txt", 5) == Purgia.Core.Recovery.IntegrityState.Unknown,
            "integrity check: valid / wrong type / truncated / unknown type");

        var notJpeg = Cat(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 16 }, new byte[14], new byte[] { 0x12, 0x34 });
        Check(Purgia.Core.Recovery.CarveFormats.TryCarve(Purgia.Core.Recovery.CarveReader.FromBytes(Cat(notJpeg, junk))) is null,
            "broken JPEG structure is rejected (no false positive)");
        var midZip = Cat(Ascii("PK"), new byte[] { 3, 4 }, new byte[22], new byte[] { 5, 0, 0, 0 }, Ascii("x.txt"), junk);
        Check(Purgia.Core.Recovery.CarveFormats.TryCarve(Purgia.Core.Recovery.CarveReader.FromBytes(midZip)) is null,
            "ZIP fragment without a matching central directory is rejected");
    }

    /// <summary>A healthy file whose variant Purgia does not know must not be called damaged</summary>
    public static void UnknownVariants()
    {
        Console.WriteLine("File carving, unusual variants:");
        static IntegrityState Verify(byte[] d, string ext) => CarveFormats.Verify(CarveReader.FromBytes(d), ext, d.Length);
        static byte[] Mp3(int frames) => Cat(Enumerable.Repeat(Cat(new byte[] { 0xFF, 0xFB, 0x90, 0x00 }, new byte[413]), frames).ToArray());

        Check(Verify(Mp3(50), "mp3") == IntegrityState.Valid
              && CarveFormats.TryCarve(CarveReader.FromBytes(Mp3(50))) is null, "MP3 without a tag is valid, but not searched for");
        var oldMov = Cat(Be32(16), Ascii("mdat"), new byte[8], Be32(8), Ascii("moov"));
        Check(Verify(oldMov, "mov") == IntegrityState.Unknown, "MOV from before \"ftyp\" is unknown, not damaged");
        var openMp4 = Cat(Be32(16), Ascii("ftypisom"), new byte[4], Be32(0), Ascii("mdat"), new byte[100]);
        Check(Verify(openMp4, "mp4") == IntegrityState.Unknown, "MP4 whose last box has no size is unknown, not damaged");
        var liveMkv = Cat(new byte[] { 0x1A, 0x45, 0xDF, 0xA3, 0x80 | 8 }, new byte[] { 0x42, 0x82, 0x84 }, Ascii("webm"), new byte[1],
            new byte[] { 0x18, 0x53, 0x80, 0x67, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }, new byte[100]);
        Check(Verify(liveMkv, "webm") == IntegrityState.Unknown, "live-recorded WebM without a size is unknown, not damaged");
        Check(Verify(MakeZip("a.txt", "b.txt"), "zip") == IntegrityState.Valid && Verify(MakeZip("a.txt", "b.txt")[..^30], "zip") == IntegrityState.Damaged,
            "a cut-off ZIP is still damaged");

        var formats = typeof(CarveFormat).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(CarveFormat))).Select(t => (CarveFormat)Activator.CreateInstance(t)!).ToList();
        Check(formats.Count == CarveFormats.SupportedNames.Count() && formats.All(f => CarveFormats.SupportedNames.Contains(f.Name) && f.Extensions.All(CarveFormats.CanVerify)),
            "every format class is registered");
        Check(CarveFormats.SameFamily("DOCX", "zip") && !CarveFormats.SameFamily("jpg", "png") && !CarveFormats.SameFamily("txt", "txt"), "types of one family");
    }
}
