namespace Purgia.Core.SystemTools;

public enum LeftoverKind { Folder, File, RegistryKey, RegistryValue, Service, Task }

/// <summary>High = surely the app's (checked by default), Medium = matched by name only</summary>
public enum LeftoverConfidence { High, Medium }

/// <summary>Something an uninstalled program left behind</summary>
public sealed class Leftover
{
    public required LeftoverKind Kind { get; init; }
    /// <summary>Folder or file path, "HKLM\..." key, service name, or task path + name</summary>
    public required string Path { get; init; }
    public string? ValueName { get; init; }
    public required LeftoverConfidence Confidence { get; set; }
    public string Reason { get; init; } = "";
    public long Size { get; set; }

    public string Id => $"{Kind}|{Path}|{ValueName}".ToLowerInvariant();
    public bool RequiresAdmin => Kind is LeftoverKind.Service or LeftoverKind.Task
        || Path.StartsWith("HKLM", StringComparison.OrdinalIgnoreCase)
        || (Kind is LeftoverKind.Folder or LeftoverKind.File && !Leftovers.IsUserPath(Path));
}

/// <summary>What is known about a program whose leftovers are searched</summary>
public sealed class LeftoverTarget
{
    public required string Name { get; init; }
    public string Publisher { get; init; } = "";
    public string InstallLocation { get; init; } = "";
    /// <summary>Uninstall key "HKLM\..." / "HKCU\..." (empty when unknown)</summary>
    public string UninstallKey { get; init; } = "";
    /// <summary>Exes known to belong to the program (icon, uninstaller)</summary>
    public List<string> Exes { get; init; } = new();
    public InstallTrace? Trace { get; init; }

    public static LeftoverTarget FromApp(InstalledApp app, InstallTrace? trace) => new()
    {
        Name = app.Name, Publisher = app.Publisher, InstallLocation = app.InstallLocation, UninstallKey = app.KeyId, Trace = trace,
        Exes = new[] { app.DisplayIcon.Split(',')[0], app.IsMsi ? "" : app.UninstallerPath }
            .Where(e => e.Length > 0 && e.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToList(),
    };
}
