namespace Purgia.Core.Recovery;

/// <summary>One file type the deep scan finds and the integrity check understands. A new type is a class like this one and a line in
/// <see cref="CarveFormats"/></summary>
internal abstract class CarveFormat
{
    protected const long MaxImage = 256L << 20, MaxDocument = 1L << 30, MaxMedia = 4L << 30;

    /// <summary>Shown in the list of supported types</summary>
    public abstract string Name { get; }

    /// <summary>In lower case, without the dot</summary>
    public abstract string[] Extensions { get; }

    /// <summary>Larger files are not read</summary>
    public virtual long MaxSize => MaxDocument;

    /// <summary>Fast test of the first bytes (at least 16) of a cluster</summary>
    public abstract bool IsHeader(ReadOnlySpan<byte> b);

    /// <summary>Follows the structure to its end: exact type and length, null = not this type or damaged</summary>
    public abstract CarveHit? Read(CarveReader r);

    /// <summary>For a file that has the right extension but another start than <see cref="IsHeader"/> looks for</summary>
    public virtual CarveHit? ReadUnusual(CarveReader r) => null;
}

/// <summary>The file may be fine, but its variant of the format does not say where it ends</summary>
internal sealed class UnknownVariantException : Exception;
