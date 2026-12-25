namespace Purgia.Core.Recovery;

/// <summary>File carving: header + exact length from the structure (few false positives)</summary>
public static class CarveFormats
{
    private const int HeaderBytes = 16;

    private static readonly CarveFormat[] All =
    [
        new JpegFormat(),
        new PngFormat(),
        new GifFormat(),
        new BmpFormat(),
        new PdfFormat(),
        new ZipFormat(),
        new OleFormat(),
        new RiffFormat(),
        new IsoMediaFormat(),
        new MatroskaFormat(),
        new SevenZipFormat(),
        new RarFormat(),
        new Mp3Format(),
        new TiffFormat(),
        new PsdFormat(),
        new SqliteFormat(),
    ];

    private static readonly Dictionary<string, CarveFormat> ByExtension = All
        .SelectMany(f => f.Extensions.Select(e => (Extension: e, Format: f)))
        .ToDictionary(x => x.Extension, x => x.Format, StringComparer.OrdinalIgnoreCase);

    /// <summary>Supported formats (shown in the UI)</summary>
    public static IEnumerable<string> SupportedNames => All.Select(f => f.Name);

    /// <summary>Fast header test - the first bytes of a cluster</summary>
    public static bool LooksLikeHeader(ReadOnlySpan<byte> b) => FormatOf(b) is not null;

    public static bool CanVerify(string ext) => ByExtension.ContainsKey(ext);

    /// <summary>Both extensions belong to one format, e.g. docx and zip</summary>
    public static bool SameFamily(string a, string b) => ByExtension.TryGetValue(a, out var fa) && ByExtension.TryGetValue(b, out var fb) && fa == fb;

    /// <summary>Checks the content has a complete structure of type <paramref name="ext"/></summary>
    public static IntegrityState Verify(CarveReader r, string ext, long size)
    {
        if (!ByExtension.TryGetValue(ext, out var format) || size > format.MaxSize) return IntegrityState.Unknown;
        try
        {
            var hit = Read(() => format.IsHeader(Head(r)) ? format.Read(r) : format.ReadUnusual(r));
            return hit is { } h && h.Length <= size ? IntegrityState.Valid : IntegrityState.Damaged;
        }
        catch (UnknownVariantException) { return IntegrityState.Unknown; }
    }

    public static CarveHit? TryCarve(CarveReader r)
    {
        try { return Read(() => FormatOf(Head(r))?.Read(r)); }
        catch (UnknownVariantException) { return null; }
    }

    private static CarveFormat? FormatOf(ReadOnlySpan<byte> b)
    {
        if (b.Length < HeaderBytes) return null;
        foreach (var f in All)
            if (f.IsHeader(b)) return f;
        return null;
    }

    /// <summary>Zeros when the file is shorter, which no format starts with</summary>
    private static ReadOnlySpan<byte> Head(CarveReader r) => r.ReadBytes(0, HeaderBytes) is { Length: HeaderBytes } b ? b : new byte[HeaderBytes];

    private static CarveHit? Read(Func<CarveHit?> read)
    {
        try { return read() is { Length: > 0 } hit ? hit : null; } // a damaged header can claim any length
        catch (Exception ex) when (ex is not UnknownVariantException) { return null; } // damaged structure
    }
}
