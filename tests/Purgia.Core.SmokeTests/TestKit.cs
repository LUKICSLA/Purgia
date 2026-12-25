using System.Diagnostics;

/// <summary>What every group of checks uses: a folder of its own in Temp and the count of passed checks</summary>
static partial class TestKit
{
    public static readonly string Root = Path.Combine(Path.GetTempPath(), "purgia_smoke_" + Guid.NewGuid().ToString("N")[..8]);

    /// <summary>Five days ago</summary>
    public static readonly DateTime old = DateTime.UtcNow.AddDays(-5);

    public static int Passed { get; private set; }
    public static int Failed { get; private set; }

    public static void Check(bool cond, string name)
    {
        if (cond) Passed++;
        else Failed++;
        Console.WriteLine($"  {(cond ? "OK  " : "FAIL")} {name}");
    }

    public static string P(params string[] parts) => Path.Combine(new[] { Root }.Concat(parts).ToArray());

    /// <summary>Creates a file with its folders</summary>
    public static void Mk(string path, int bytes = 10, DateTime? mtime = null, byte fill = 1)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = new byte[bytes];
        Array.Fill(data, fill);
        File.WriteAllBytes(path, data);
        if (mtime is { } t) { File.SetLastWriteTimeUtc(path, t); File.SetCreationTimeUtc(path, t); } // the later of the two is the age of a file
    }

    /// <summary>What was created, null = nothing. Symlinks need admin/Developer Mode on Windows; junctions don't</summary>
    public static string? CreateDirectoryLink(string link, string target)
    {
        try { Directory.CreateSymbolicLink(link, target); return "symlink"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            p.WaitForExit(10_000);
            return Directory.Exists(link) ? "junction" : null;
        }
        catch { return null; }
    }
}
