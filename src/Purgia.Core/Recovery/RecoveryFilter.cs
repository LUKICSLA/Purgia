namespace Purgia.Core.Recovery;

/// <summary>Which of the found files are shown</summary>
public sealed record RecoveryFilter
{
    public const string AllFiles = "All files", DeepScanOnly = "Deep scan only", AnyTime = "Any time";

    private static readonly Dictionary<string, string[]> TypeGroups = new()
    {
        [AllFiles] = [],
        ["Images"] = ["jpg", "jpeg", "png", "gif", "bmp", "heic", "heif", "avif", "webp", "tif", "tiff", "raw", "cr2", "cr3", "nef", "arw", "dng", "psd"],
        ["Documents"] = ["doc", "docx", "xls", "xlsx", "ppt", "pptx", "pdf", "txt", "odt", "ods", "odp", "rtf", "csv", "md", "epub"],
        ["Videos"] = ["mp4", "mov", "avi", "mkv", "wmv", "m4v", "webm", "3gp"],
        ["Music"] = ["mp3", "flac", "wav", "m4a", "ogg", "aac", "wma"],
        ["Archives"] = ["zip", "rar", "7z", "tar", "gz", "iso"],
        ["E-mails"] = ["pst", "ost", "eml", "msg"],
        [DeepScanOnly] = [],
    };

    private static readonly Dictionary<string, TimeSpan?> Ages = new()
    {
        [AnyTime] = null,
        ["Last 24 hours"] = TimeSpan.FromDays(1),
        ["Last 7 days"] = TimeSpan.FromDays(7),
        ["Last 30 days"] = TimeSpan.FromDays(30),
        ["Last year"] = TimeSpan.FromDays(365),
    };

    public static IEnumerable<string> Types => TypeGroups.Keys;
    public static IEnumerable<string> Dates => Ages.Keys;

    /// <summary>One of <see cref="Types"/></summary>
    public string Type { get; init; } = AllFiles;
    /// <summary>One of <see cref="Dates"/></summary>
    public string Date { get; init; } = AnyTime;
    /// <summary>Part of the name or the folder</summary>
    public string Text { get; init; } = "";
    public bool HideOverwritten { get; init; } = true;

    public bool Matches(DeletedFile f, DateTime nowUtc)
    {
        if (HideOverwritten && !f.CanRecover) return false;
        if (Type == DeepScanOnly && !f.IsCarved) return false;
        if (Ages.GetValueOrDefault(Date) is { } age && (f.ModifiedUtc <= DateTime.MinValue.AddDays(1) || f.ModifiedUtc < nowUtc - age)) return false;
        if (TypeGroups.GetValueOrDefault(Type) is { Length: > 0 } extensions && !extensions.Contains(f.Extension)) return false;
        return string.IsNullOrWhiteSpace(Text)
            || f.Name.Contains(Text, StringComparison.CurrentCultureIgnoreCase)
            || f.Folder.Contains(Text, StringComparison.CurrentCultureIgnoreCase);
    }
}
