using System.Globalization;

namespace Purgia.Core.Util;

public static class ByteSize
{
    private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB", "PB" };

    public static string Format(long bytes)
    {
        if (bytes < 0) return "-" + Format(-bytes);
        if (bytes < 1024) return $"{bytes} B";
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < Units.Length - 1) { v /= 1024; u++; }
        var fmt = v >= 100 ? "0" : v >= 10 ? "0.0" : "0.00";
        return v.ToString(fmt, CultureInfo.CurrentCulture) + " " + Units[u];
    }
}
