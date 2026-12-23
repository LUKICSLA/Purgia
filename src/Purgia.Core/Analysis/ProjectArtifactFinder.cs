using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.Analysis;

public sealed class ArtifactItem
{
    public required string Path { get; init; }
    public required string Kind { get; init; }
    public required string ProjectDir { get; init; }
    public long Bytes { get; set; }
    public long Files { get; set; }
    public DateTime NewestUtc { get; set; }
}

/// <summary>Build artifacts (bin/obj, node_modules...), only next to a project file</summary>
public static class ProjectArtifactFinder
{
    private sealed record Rule(string DirName, string Kind, Func<ProjectContext, bool> Applies);

    private sealed class ProjectContext
    {
        public required string Dir { get; init; }
        public required HashSet<string> FileNames { get; init; }
        public required HashSet<string> DirNames { get; init; }
        public bool HasFile(string name) => FileNames.Contains(name);
        public bool HasDir(string name) => DirNames.Contains(name);
        public bool HasExt(params string[] exts) =>
            FileNames.Any(f => exts.Any(e => f.EndsWith(e, StringComparison.OrdinalIgnoreCase)));
    }

    private static readonly Rule[] Rules =
    {
        new("bin", ".NET build output", c => c.HasExt(".csproj", ".vbproj", ".fsproj")),
        new("obj", ".NET intermediate output", c => c.HasExt(".csproj", ".vbproj", ".fsproj")),
        new(".vs", "Visual Studio cache", c => c.HasExt(".sln", ".slnx") || c.HasExt(".csproj")),
        new("node_modules", "npm dependencies", c => c.HasFile("package.json")),
        new(".next", "Next.js build", c => c.HasFile("package.json")),
        new(".nuxt", "Nuxt build", c => c.HasFile("package.json")),
        new(".angular", "Angular cache", c => c.HasFile("angular.json")),
        new(".parcel-cache", "Parcel cache", c => c.HasFile("package.json")),
        new(".turbo", "Turborepo cache", c => c.HasFile("package.json")),
        new("target", "Rust/Maven build", c => c.HasFile("Cargo.toml") || c.HasFile("pom.xml")),
        new("build", "Gradle build", c => c.HasFile("build.gradle") || c.HasFile("build.gradle.kts")),
        new(".gradle", "Gradle cache projektu", c => c.HasFile("build.gradle") || c.HasFile("build.gradle.kts") || c.HasFile("settings.gradle") || c.HasFile("settings.gradle.kts")),
        new("__pycache__", "Python bytecode", _ => true),
        new(".pytest_cache", "pytest cache", _ => true),
        new(".mypy_cache", "mypy cache", _ => true),
        new(".ruff_cache", "ruff cache", _ => true),
        new(".tox", "tox environments", c => c.HasFile("tox.ini") || c.HasFile("pyproject.toml")),
        // Unity
        new("Library", "Unity Library", IsUnity),
        new("Temp", "Unity Temp", IsUnity),
        new("obj", "Unity obj", IsUnity),
        new("Logs", "Unity logs", IsUnity),
        // Godot
        new(".godot", "Godot cache", c => c.HasFile("project.godot")),
        new(".import", "Godot 3 import cache", c => c.HasFile("project.godot")),
        // Unreal
        new("Intermediate", "Unreal Intermediate", c => c.HasExt(".uproject", ".uplugin")),
        new("DerivedDataCache", "Unreal DDC", c => c.HasExt(".uproject")),
    };

    /// <summary>Usual folders with projects that exist on this PC</summary>
    public static List<string> DefaultRoots()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[] { Path.Combine(profile, "source", "repos"), Path.Combine(profile, "Projects"), Path.Combine(profile, "Documents", "GitHub"), Path.Combine(profile, "repos") }
            .Where(Directory.Exists).ToList();
    }

    private static bool IsUnity(ProjectContext c) => c.HasDir("Assets") && c.HasDir("ProjectSettings");

    public static List<ArtifactItem> Find(string root, IReadOnlyList<string> exclusions, FinderProgress progress, CancellationToken ct)
    {
        progress.Phase = "Searching for projects";
        LiveLog.Section($"Project artifacts: {root}");
        var excluded = new PathFilter(exclusions);
        var found = new List<ArtifactItem>();
        var reader = FolderReader.Open(root, s => progress.CurrentPath = s, ct);
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            progress.CurrentPath = dir;
            Interlocked.Increment(ref progress.Scanned);
            LiveLog.Scan(dir);

            var entries = reader.Read(dir, (_, _, _) => true);
            ProjectContext? ctx = null; // most folders hold nothing a rule asks about
            ProjectContext Context() => ctx ??= new ProjectContext
            {
                Dir = dir,
                FileNames = entries.Where(e => !e.IsDirectory).Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase),
                DirNames = entries.Where(e => e.IsDirectory).Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase),
            };

            foreach (var e in entries)
            {
                if (!e.IsDirectory || SafeWalker.IsReparsePoint(e.Attributes)) continue;
                if (e.Name is ".git" or ".svn" or ".hg") continue;
                if (ScanTuning.IsSkipped(e.Path)) continue;

                var rule = Rules.FirstOrDefault(r => string.Equals(r.DirName, e.Name, StringComparison.OrdinalIgnoreCase) && r.Applies(Context()));
                if (rule is not null)
                {
                    if (excluded.Contains(e.Path) || !PathSafety.CanUserDelete(e.Path, true, out _)) continue;
                    found.Add(new ArtifactItem { Path = e.Path, Kind = rule.Kind, ProjectDir = dir });
                    LiveLog.Info($"Found  {rule.Kind}  {e.Path}");
                    continue; // do not enter the artifact
                }

                // orphan node_modules is not traversed either
                if (string.Equals(e.Name, "node_modules", StringComparison.OrdinalIgnoreCase)) continue;
                stack.Push(e.Path);
            }
        }

        progress.Phase = "Calculating sizes";
        progress.Total = found.Count;
        progress.Processed = 0;
        Parallel.ForEach(found, ScanTuning.Parallel(ct), item =>
        {
            progress.CurrentPath = item.Path;
            var (bytes, files, newest) = reader.Measure(item.Path, ct);
            item.Bytes = bytes;
            item.Files = files;
            item.NewestUtc = newest;
            Interlocked.Increment(ref progress.Processed);
        });

        var list = found.Where(f => f.Bytes > 0 || f.Files > 0).OrderByDescending(f => f.Bytes).ToList();
        LiveLog.Done($"Done: {list.Count:N0} artifacts, {ByteSize.Format(list.Sum(f => f.Bytes))} in total");
        return list;
    }
}
