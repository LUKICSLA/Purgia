namespace Purgia.Core.Analysis;

/// <summary>One metadata value; Personal = names a person, a company, a place or a path</summary>
public sealed record MetaField(string Name, string Value, bool Personal);

/// <summary>Metadata found in a document or picture</summary>
public sealed class DocMeta
{
    public required string Path { get; init; }
    public required string Kind { get; init; }
    public long Size { get; init; }
    public DateTime LastWriteUtc { get; init; }
    public List<MetaField> Fields { get; } = new();
    public List<string> Warnings { get; } = new();
    public bool CanClean { get; set; } = true;
    /// <summary>Has a digital signature, which any change of the file makes invalid</summary>
    public bool Signed { get; private set; }
    public string? Error { get; set; }

    internal void MarkSigned()
    {
        Signed = true;
        Warnings.Add("Digitally signed - cleaning makes the signature invalid");
    }

    public bool HasPersonal => Fields.Any(f => f.Personal);

    /// <summary>"Author, Company, 2 comment authors" - what the file gives away</summary>
    public string Reveals
    {
        get
        {
            var names = Fields.Where(f => f.Personal).Select(f => f.Name).Distinct().ToList();
            return names.Count == 0 ? (Fields.Count > 0 ? "only software and dates" : "") : string.Join(", ", names.Take(5)) + (names.Count > 5 ? $" +{names.Count - 5}" : "");
        }
    }
}
