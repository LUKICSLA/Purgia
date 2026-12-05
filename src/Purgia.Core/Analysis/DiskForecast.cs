namespace Purgia.Core.Analysis;

/// <summary>Free space of a drive on one day</summary>
public sealed class FreeSpaceSample
{
    public string Drive { get; set; } = "";
    public DateTime DateUtc { get; set; }
    public long Free { get; set; }
    public long Total { get; set; }
}

/// <summary>When will the drive be full at the current pace (linear trend of daily samples)</summary>
public static class DiskForecast
{
    public const int KeepDays = 120;
    private const int TrendDays = 30;
    /// <summary>Slower shrinking is treated as stable</summary>
    private const long MinBytesPerDay = 50L << 20;

    /// <summary>One sample per drive and day (the latest wins); old samples are dropped</summary>
    public static void Add(List<FreeSpaceSample> history, string drive, long free, long total, DateTime nowUtc)
    {
        var day = nowUtc.Date;
        history.RemoveAll(s => s.Drive.Equals(drive, StringComparison.OrdinalIgnoreCase) && s.DateUtc.Date == day);
        history.Add(new FreeSpaceSample { Drive = drive, DateUtc = day, Free = free, Total = total });
        history.RemoveAll(s => s.DateUtc < day.AddDays(-KeepDays));
    }

    /// <summary>Samples every fixed drive</summary>
    public static void RecordAll(List<FreeSpaceSample> history, DateTime nowUtc)
    {
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.IsReady && d.DriveType == DriveType.Fixed) Add(history, d.Name[..2], d.AvailableFreeSpace, d.TotalSize, nowUtc);
            }
            catch { /* drive disconnected */ }
        }
    }

    /// <summary>Change of free space in bytes per day (negative = filling up), null without enough data</summary>
    public static double? BytesPerDay(IEnumerable<FreeSpaceSample> samples, string drive, DateTime nowUtc)
    {
        var from = nowUtc.Date.AddDays(-TrendDays);
        var pts = samples.Where(s => s.Drive.Equals(drive, StringComparison.OrdinalIgnoreCase) && s.DateUtc >= from)
            .OrderBy(s => s.DateUtc).ToList();
        if (pts.Count < 4 || (pts[^1].DateUtc - pts[0].DateUtc).TotalDays < 5) return null;
        // least squares over days since the first sample
        double n = pts.Count, sx = 0, sy = 0, sxx = 0, sxy = 0;
        foreach (var p in pts)
        {
            double x = (p.DateUtc - pts[0].DateUtc).TotalDays, y = p.Free;
            sx += x; sy += y; sxx += x * x; sxy += x * y;
        }
        double den = n * sxx - sx * sx;
        return den <= 0 ? null : (n * sxy - sx * sy) / den;
    }

    /// <summary>Days until no free space is left, null when the drive is not filling up</summary>
    public static double? DaysUntilFull(IEnumerable<FreeSpaceSample> samples, string drive, long freeNow, DateTime nowUtc)
    {
        if (BytesPerDay(samples, drive, nowUtc) is not { } slope || slope > -MinBytesPerDay) return null;
        double days = freeNow / -slope;
        return days > 3650 ? null : days;
    }
}
