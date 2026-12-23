namespace Purgia.Core.Util;

/// <summary>One local drive as it was when it was read; <see cref="Ready"/> = false: no readable file system (then only name and type are known)</summary>
public sealed record LocalDrive(string Name, DriveType Type, bool Ready, string Format = "", string Label = "", long Total = 0, long Free = 0)
{
    /// <summary>"C:"</summary>
    public string Letter => Name.Length >= 2 && Name[1] == ':' ? Name[..2] : Name;
    public bool IsFixed => Type == DriveType.Fixed;
}

/// <summary>Fixed and removable drives. Network drives are never asked for anything: a mapped drive whose server is off
/// blocks for many seconds. The answer is shared for a moment, so opening the window wakes a sleeping disk only once.</summary>
public static class LocalDrives
{
    private const long ValidMs = 5000;
    private static readonly object Gate = new();
    private static IReadOnlyList<LocalDrive>? _last;
    private static long _readAt;

    /// <param name="fresh">Read again even when the last answer is only a moment old</param>
    public static IReadOnlyList<LocalDrive> Get(bool fresh = false)
    {
        lock (Gate) // a second caller waits for the first one instead of asking the disks too
        {
            if (!fresh && _last is not null && Environment.TickCount64 - _readAt < ValidMs) return _last;
            _last = Read();
            _readAt = Environment.TickCount64;
            return _last;
        }
    }

    private static List<LocalDrive> Read()
    {
        var list = new List<LocalDrive>();
        DriveInfo[] all;
        try { all = DriveInfo.GetDrives(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return list; }
        foreach (var d in all)
        {
            var type = DriveType.Unknown;
            try
            {
                type = d.DriveType; // known without touching the drive - has to come first
                if (type is not (DriveType.Fixed or DriveType.Removable)) continue;
                list.Add(d.IsReady
                    ? new LocalDrive(d.Name, type, true, d.DriveFormat, d.VolumeLabel, d.TotalSize, d.AvailableFreeSpace)
                    : new LocalDrive(d.Name, type, false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                list.Add(new LocalDrive(d.Name, type, false)); // disconnected right now or locked (BitLocker)
            }
        }
        return list;
    }
}
