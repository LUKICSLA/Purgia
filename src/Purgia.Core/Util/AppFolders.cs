namespace Purgia.Core.Util;

/// <summary>Where Purgia keeps its own data. The PURGIA_DATA variable moves everything into one folder,
/// so the self-test and tools/run-clean.ps1 never touch the data of the person using the PC.</summary>
public static class AppFolders
{
    public const string Variable = "PURGIA_DATA";

    private static readonly string? Custom = Environment.GetEnvironmentVariable(Variable) is { } v && Path.IsPathFullyQualified(v) ? v : null;

    /// <summary>%AppData%\Purgia - settings</summary>
    public static string Settings { get; } = Custom is null ? Default(Environment.SpecialFolder.ApplicationData, "Purgia") : Path.Combine(Custom, "settings");

    /// <summary>%LocalAppData%\PurgiaData - logs, snapshots, backups. Not %LocalAppData%\Purgia: that is where Setup.exe installs the program,
    /// and it deletes the whole folder when it is run again or uninstalled</summary>
    public static string Data { get; } = Custom is null ? Default(Environment.SpecialFolder.LocalApplicationData, "PurgiaData") : Path.Combine(Custom, "data");

    private static string Default(Environment.SpecialFolder folder, string name) => Path.Combine(Environment.GetFolderPath(folder), name);

    /// <summary>What versions up to 1.0.15 kept next to the program</summary>
    private static readonly string[] OldData = { "registry-backups", "logs", "snapshots", "traces", "activity.json" };

    /// <summary>Moves the data of an older version to <see cref="Data"/>. Call before anything is logged</summary>
    public static void MoveOldData()
    {
        if (Custom is not null) return;
        var old = Default(Environment.SpecialFolder.LocalApplicationData, "Purgia");
        if (MoveData(old, Data)) Log.Write($"DATA moved from {old} to {Data}");
    }

    /// <summary>Nothing is overwritten; what cannot be moved now (open in another program) stays and is tried again at the next start</summary>
    /// <returns>Was there anything to move?</returns>
    internal static bool MoveData(string from, string to)
    {
        bool found = false;
        foreach (var name in OldData)
        {
            string source = Path.Combine(from, name), target = Path.Combine(to, name);
            if (!Directory.Exists(source) && !File.Exists(source)) continue;
            found = true;
            Try(() => Directory.CreateDirectory(to));
            if (File.Exists(source)) MoveFile(source, target);
            else MoveFolder(source, target);
        }
        return found;
    }

    private static void MoveFolder(string from, string to)
    {
        if (!Directory.Exists(to) && Try(() => Directory.Move(from, to))) return;
        // some of it is there already, a file is open, or the folder lies on another drive
        Try(() =>
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(from)) MoveFile(file, Path.Combine(to, Path.GetFileName(file)));
            foreach (var folder in Directory.GetDirectories(from)) MoveFolder(folder, Path.Combine(to, Path.GetFileName(folder)));
            if (!Directory.EnumerateFileSystemEntries(from).Any()) Directory.Delete(from);
        });
    }

    private static void MoveFile(string from, string to)
    {
        if (!File.Exists(to)) Try(() => File.Move(from, to));
    }

    private static bool Try(Action action)
    {
        try { action(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
