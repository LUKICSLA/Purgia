using System.Windows.Input;
using Purgia.Core.Analysis;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;

namespace Purgia.Wpf.ViewModels;

public sealed class ArtifactRowVm : CheckRowVm
{
    public ArtifactRowVm(ArtifactItem a, Action onChanged) : base(a.Path, true, a.Bytes, a.NewestUtc, onChanged)
    {
        Kind = a.Kind;
        Project = a.ProjectDir;
        Files = a.Files;
    }

    public string Kind { get; }
    public string Project { get; }
    public string ProjectName => System.IO.Path.GetFileName(Project);
    public long Files { get; }
    public string AgeText
    {
        get
        {
            if (LastWriteUtc == DateTime.MinValue) return "";
            var days = (int)(DateTime.UtcNow - LastWriteUtc).TotalDays;
            return days switch { 0 => "today", 1 => "yesterday", < 60 => $"{days} days ago", _ => $"{days / 30} months ago" };
        }
    }
    public int AgeDays => LastWriteUtc == DateTime.MinValue ? 0 : (int)(DateTime.UtcNow - LastWriteUtc).TotalDays;
}

public sealed class ProjectsViewModel : FinderPageViewModel<ArtifactRowVm>
{
    private int _olderThanDays = 30;

    public ProjectsViewModel() : base(GuessProjectsRoot())
    {
        CheckOldCommand = new RelayCommand(() => SetChecked(r => r.AgeDays >= OlderThanDays), () => IsIdle && Rows.Count > 0);
    }

    public override string Title => "Projects";

    protected override string[] CsvHeader => new[] { "Project", "Type", "Path", "Size (B)", "Size", "Files", "Last modified" };
    protected override string[] CsvRow(ArtifactRowVm r) => new[]
    {
        r.Project, r.Kind, r.Path, r.Size.ToString(), ByteSize.Format(r.Size), r.Files.ToString(),
        r.LastWriteUtc > DateTime.MinValue.AddDays(1) ? r.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "",
    };
    public override string Glyph => "\uE943";

    public int OlderThanDays { get => _olderThanDays; set => SetProperty(ref _olderThanDays, Math.Max(0, value)); }
    public ICommand CheckOldCommand { get; }

    protected override Task<List<ArtifactRowVm>> SearchAsync(string root, CancellationToken ct)
    {
        var excl = Exclusions;
        return Task.Run(() => ProjectArtifactFinder.Find(root, excl, Progress, ct)
            .Select(a => new ArtifactRowVm(a, UpdateSelection)).ToList(), ct);
    }

    private static string GuessProjectsRoot()
    {
        return ProjectArtifactFinder.DefaultRoots().FirstOrDefault() ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }
}
