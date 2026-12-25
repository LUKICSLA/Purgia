using Microsoft.Win32;

namespace Purgia.Core.RegistryCleaning;

public enum RegIssueKind
{
    /// <summary>Delete the whole key</summary>
    DeleteKey,
    /// <summary>Delete one value in the key</summary>
    DeleteValue,
    /// <summary>Empty the key (values and subkeys) - MRU history</summary>
    ClearKey,
}

/// <summary>One problem found in the registry</summary>
public sealed class RegIssue
{
    public required string CategoryId { get; init; }
    public required string CategoryName { get; init; }
    public required RegistryHive Hive { get; init; }
    public required string KeyPath { get; init; }
    public string? ValueName { get; init; }
    public required RegIssueKind Kind { get; init; }
    public required string Problem { get; init; }
    public string? Data { get; init; }

    public string HiveName => Hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU";
    public string FullKey => $"{HiveName}\\{KeyPath}";
    public bool RequiresAdmin => Hive == RegistryHive.LocalMachine;
}

/// <summary>Registry check category</summary>
public sealed class RegCategory
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public bool DefaultEnabled { get; init; } = true;
    public bool TouchesLocalMachine { get; init; }
    internal Func<CancellationToken, IEnumerable<RegIssue>> Scan { get; init; } = _ => Array.Empty<RegIssue>();

    /// <summary>Roots this category may delete under</summary>
    internal (RegistryHive Hive, string Path)[] Roots { get; init; } = Array.Empty<(RegistryHive, string)>();
}

public sealed class RegFixResult
{
    public int Fixed { get; set; }
    public int Failed { get; set; }
    public int SkippedNoBackup { get; set; }
    /// <summary>Repaired by something else since the check, so nothing was changed</summary>
    public int AlreadyFine { get; set; }
    public bool Cancelled { get; set; }
    /// <summary>What is not in the registry any more, or needs no fix any more</summary>
    public HashSet<RegIssue> Gone { get; } = new(ReferenceEqualityComparer.Instance);
    public string? BackupFile { get; set; }
    public List<string> Errors { get; } = new();
}
