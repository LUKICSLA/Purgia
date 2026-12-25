namespace Purgia.Core.Recovery;

/// <summary>SQLite database</summary>
internal sealed class SqliteFormat : CarveFormat
{
    public override string Name => "SQLite";
    public override string[] Extensions { get; } = ["sqlite", "sqlite3", "db3"];

    public override bool IsHeader(ReadOnlySpan<byte> b) => b.StartsWith("SQLite"u8);

    public override CarveHit? Read(CarveReader r)
    {
        if (r.Ascii(0, 16) != "SQLite format 3\0") return null;
        int pageSize = r.U16BE(16);
        if (pageSize == 1) pageSize = 65536;
        if (pageSize < 512 || (pageSize & (pageSize - 1)) != 0) return null;
        long pages = r.U32BE(28);
        // the page count in the header is valid only when written by the same version as the last change
        if (r.U32BE(92) != r.U32BE(24)) throw new UnknownVariantException();
        if (pages <= 0) return null;
        long total = pages * pageSize;
        return total <= Math.Min(r.Limit, MaxDocument) ? new CarveHit("sqlite", "SQLite database", total) : null;
    }
}
