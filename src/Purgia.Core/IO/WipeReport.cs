using Purgia.Core.Util;

namespace Purgia.Core.IO;

/// <summary>How an erase ended, in words. Says plainly when something may still be recoverable</summary>
public static class WipeReport
{
    internal const string CompressedNote = "Windows unpacks such a file to a new place before it can be overwritten, so the old data can stay in the free space: erase the free space of the drive too.";
    private const string NotVerified = " - the read-back did not match everywhere.";

    public static string Files(WipeResult r) =>
        $"Erased {r.Files} files ({ByteSize.Format(r.Bytes)})" + (r.Failed > 0 ? $", {r.Failed} could not be erased." : ".") +
        (r.KeptElsewhere > 0 ? $" {r.KeptElsewhere} of them have another name on the drive (hard link), so their content stays there." : "") +
        (r.WereCompressed > 0 ? $" {r.WereCompressed} of them were compressed. {CompressedNote}" : "") +
        (r.NotOverwritten > 0 ? $" {NotOverwritten(r.NotOverwritten)}" : "");

    /// <param name="why">How it ended, e.g. "Cancelled."</param>
    public static string Stopped(string why, WipeResult r) =>
        $"{why} Until then: {Files(r)}" + (r.Interrupted is { } path && System.IO.File.Exists(path) ? $" “{path}” was being erased and is probably damaged." : "");

    internal static string NotOverwritten(int files) =>
        $"{files:N0} of them were only deleted, not overwritten: their content is online-only (OneDrive and similar) or Windows keeps it somewhere else.";

    /// <summary>The user has to see more than the status line</summary>
    public static bool NeedsAttention(WipeResult r) => r.Failed > 0 || r.VerifyFailed || r.KeptElsewhere > 0 || r.WereCompressed > 0 || r.NotOverwritten > 0;

    /// <summary>The free space was not overwritten whole</summary>
    public static bool IsPartial(WipeResult r) => r.Failed > 0 || r.NotReached > 0;

    public static string FreeSpace(char drive, WipeResult r) => IsPartial(r)
        ? $"Free space of {drive}: was NOT completely overwritten. Written {ByteSize.Format(r.Bytes)}, not reached {ByteSize.Format(r.NotReached)}."
        : $"Free space of {drive}: overwritten ({ByteSize.Format(r.Bytes)})" + (r.VerifyFailed ? NotVerified : ".");

    /// <param name="formatted">Null = it was not asked for</param>
    public static string Partition(char drive, bool verified, bool? formatted) =>
        $"Partition {drive}: erased" + (verified ? "." : NotVerified) + formatted switch
        {
            null => " Format it before use.",
            true => " It was formatted again.",
            false => " It was not formatted, do it in Windows before use.",
        };

    /// <param name="prepared">Null = it was not asked for</param>
    public static string Disk(int number, bool verified, bool? prepared) =>
        $"Disk {number} erased" + (verified ? "." : NotVerified) + prepared switch
        {
            null => " Initialize it in Disk Management before use.",
            true => " It has one new empty partition.",
            false => " The new partition was not created, do it in Disk Management before use.",
        };
}
