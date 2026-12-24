using System.Text.Json.Serialization;
using Purgia.Core.IO;

namespace Purgia.Core.Cleaning;

/// <summary>User cleanup rule: folder, masks, minimum age</summary>
public sealed class CustomCleanRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Folder { get; set; } = "";
    /// <summary>Masks separated by ';', e.g. "*.tmp;*.log"</summary>
    public string Masks { get; set; } = "*";
    public bool IncludeSubfolders { get; set; } = true;
    /// <summary>Only files older than this (0 = any)</summary>
    public int MinAgeDays { get; set; }

    [JsonIgnore]
    public string[] MaskList => Masks.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Path.GetFileName(Folder.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : Folder : Name;

    [JsonIgnore]
    public string Summary => $"{Folder} · {Masks}" + (IncludeSubfolders ? " · incl. subfolders" : "") +
                             (MinAgeDays > 0 ? $" · older than {MinAgeDays} d" : "");
}

public static class CustomRules
{
    /// <summary>Error text, or null when the rule is safe</summary>
    public static string? Validate(CustomCleanRule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.Folder) || !Path.IsPathFullyQualified(rule.Folder))
            return "Choose a folder with a full path.";
        if (rule.Folder.StartsWith(@"\\", StringComparison.Ordinal))
            return "Network folders are not supported.";
        if (PathSafety.IsProtectedDirectory(rule.Folder))
            return "This folder is protected (a drive root, Windows, user profiles…) and cannot be cleaned.";
        if (PathSafety.IsInSystemArea(rule.Folder))
            return "Folders in system areas (Windows, Program Files, ProgramData…) cannot be used.";
        if ((PathSafety.FinalPath(rule.Folder) ?? PathSafety.RealPath(rule.Folder)) is { } real && (PathSafety.IsProtectedDirectory(real) || PathSafety.IsInSystemArea(real)))
            return "This folder is a link to a protected or system folder and cannot be cleaned.";
        var masks = rule.MaskList;
        if (masks.Length == 0) return "Enter at least one file mask, e.g. *.tmp";
        foreach (var m in masks)
            if (m.IndexOfAny(new[] { '\\', '/', ':' }) >= 0 || m.IndexOfAny(Path.GetInvalidFileNameChars().Where(c => c is not '*' and not '?').ToArray()) >= 0)
                return $"Invalid file mask: {m}";
        if (rule.MinAgeDays is < 0 or > 3650) return "The minimum age must be between 0 and 3650 days.";
        return null;
    }

    public static CleanCategory ToCategory(CustomCleanRule rule) => new()
    {
        Id = "custom." + rule.Id,
        Group = CleanGroup.Custom,
        Name = rule.DisplayName,
        Description = "Your own rule: " + rule.Summary + ". Only files are deleted; empty subfolders are removed, the folder itself is kept.",
        Targets = rule.MaskList.Select(m => new CleanTarget
        {
            Directory = rule.Folder, Pattern = m, Recursive = rule.IncludeSubfolders, RemoveEmptyDirs = rule.IncludeSubfolders,
        }).ToList(),
        MinAgeHours = rule.MinAgeDays > 0 ? rule.MinAgeDays * 24 : null,
        DefaultEnabled = true,
    };
}
