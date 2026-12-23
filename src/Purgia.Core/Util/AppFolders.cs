namespace Purgia.Core.Util;

/// <summary>Where Purgia keeps its own data. The PURGIA_DATA variable moves everything into one folder,
/// so the self-test and tools/run-clean.ps1 never touch the data of the person using the PC.</summary>
public static class AppFolders
{
    public const string Variable = "PURGIA_DATA";

    private static readonly string? Custom = Environment.GetEnvironmentVariable(Variable) is { } v && Path.IsPathFullyQualified(v) ? v : null;

    /// <summary>%AppData%\Purgia - settings</summary>
    public static string Settings { get; } = Custom is null ? Default(Environment.SpecialFolder.ApplicationData) : Path.Combine(Custom, "settings");

    /// <summary>%LocalAppData%\Purgia - logs, snapshots, backups</summary>
    public static string Data { get; } = Custom is null ? Default(Environment.SpecialFolder.LocalApplicationData) : Path.Combine(Custom, "data");

    private static string Default(Environment.SpecialFolder folder) => Path.Combine(Environment.GetFolderPath(folder), "Purgia");
}
