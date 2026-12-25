using System.Text;

namespace Purgia.Core.Recovery;

/// <summary>ZIP archive and the documents that are one: Office, OpenDocument, EPUB</summary>
internal sealed class ZipFormat : CarveFormat
{
    public override string Name => "ZIP / DOCX / XLSX / PPTX / ODT / EPUB";
    public override string[] Extensions { get; } = ["zip", "docx", "xlsx", "pptx", "docm", "xlsm", "pptm", "odt", "ods", "odp", "epub", "jar", "apk", "vsdx"];

    public override bool IsHeader(ReadOnlySpan<byte> b) => b.StartsWith("PK\u0003\u0004"u8);

    public override CarveHit? Read(CarveReader r)
    {
        int nameLen = r.U16LE(26);
        if (nameLen is <= 0 or > 1024 || r.U16LE(4) > 63) return null;
        long max = Math.Min(r.Limit, MaxDocument);
        var eocdSig = new byte[] { 0x50, 0x4B, 0x05, 0x06 };
        long pos = 30;
        for (int tries = 0; tries < 16; tries++)
        {
            long e = r.IndexOf(eocdSig, pos, max);
            if (e < 0) return null;
            long cdSize = r.U32LE(e + 12), cdOffset = r.U32LE(e + 16);
            int comment = r.U16LE(e + 20);
            if (r.U32LE(e - 20) == 0x07064B50) throw new UnknownVariantException(); // ZIP64 (very large or many files)
            if (cdSize >= 0 && cdOffset >= 0 && comment >= 0 && cdOffset + cdSize == e)
            {
                long length = e + 22 + comment;
                var (ext, kind) = ZipKind(r, cdOffset, cdSize);
                return new CarveHit(ext, kind, length);
            }
            pos = e + 4;
        }
        return null;
    }

    private static (string Ext, string Kind) ZipKind(CarveReader r, long cdOffset, long cdSize)
    {
        // OpenDocument / EPUB: the first entry is an uncompressed "mimetype"
        if (r.Ascii(30, 8) == "mimetype")
        {
            var mime = r.Ascii(30 + 8 + r.U16LE(28), 80);
            if (mime.Contains("opendocument.text")) return ("odt", "OpenDocument text");
            if (mime.Contains("opendocument.spreadsheet")) return ("ods", "OpenDocument spreadsheet");
            if (mime.Contains("opendocument.presentation")) return ("odp", "OpenDocument presentation");
            if (mime.Contains("epub")) return ("epub", "EPUB e-book");
        }
        var cd = Encoding.ASCII.GetString(r.ReadBytes(cdOffset, (int)Math.Min(cdSize, 4 << 20)));
        if (cd.Contains("word/")) return ("docx", "Word document");
        if (cd.Contains("xl/")) return ("xlsx", "Excel workbook");
        if (cd.Contains("ppt/")) return ("pptx", "PowerPoint presentation");
        if (cd.Contains("AndroidManifest.xml")) return ("apk", "Android package");
        if (cd.Contains("META-INF/MANIFEST.MF")) return ("jar", "Java archive");
        return ("zip", "ZIP archive");
    }
}
