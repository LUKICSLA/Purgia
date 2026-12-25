namespace Purgia.Core.Recovery;

/// <summary>PDF document, with everything added by later saves</summary>
internal sealed class PdfFormat : CarveFormat
{
    public override string Name => "PDF";
    public override string[] Extensions { get; } = ["pdf"];

    public override bool IsHeader(ReadOnlySpan<byte> b) => b.StartsWith("%PDF"u8);

    public override CarveHit? Read(CarveReader r)
    {
        var head = r.Ascii(0, 8);
        if (!head.StartsWith("%PDF-") || !char.IsAsciiDigit(head[5])) return null;
        long max = Math.Min(r.Limit, MaxDocument);
        var eof = "%%EOF"u8.ToArray();
        var pdf = "%PDF-"u8.ToArray();
        long e = r.IndexOf(eof, 8, max);
        if (e < 0) return null;
        long end = e + 5;
        // follow incremental-update %%EOF markers
        while (true)
        {
            long window = Math.Min(max, end + (1 << 20));
            long next = r.IndexOf(eof, end, window);
            if (next < 0) break;
            long other = r.IndexOf(pdf, end, next);
            if (other >= 0) break;
            end = next + 5;
        }
        for (int i = 0; i < 2 && (r[end] == '\r' || r[end] == '\n'); i++) end++;
        return new CarveHit("pdf", "PDF document", end);
    }
}
