namespace Purgia.Core.Memory;

public enum ProcState { Candidate, Protected, Small }

/// <summary>Live data of one process, updated by every scan (owned by <see cref="MemoryCleaner"/>, read only through snapshots)</summary>
internal sealed class ProcData
{
    public int Pid;
    public string Name = "";
    public DateTime Start;
    public long WorkingSet, Private;
    public int Handles;
    public double Cpu;
    public TimeSpan LastCpu;
    public DateTime LastTimeUtc;
    public bool HasCpu, CpuKnown, Hung, Foreground, HasWindow;
    public bool Hard;
    public bool CritChecked, IsCritical;
    public int IdleTicks;
    public int Session;
    public readonly List<long> History = new();
    public ProcState State;
    public string Reason = "";
    public string Warning = "";
    public string Category = ProcessCategories.Other;
    public DateTime LastTrimUtc = DateTime.MinValue;
    public DateTime Seen = DateTime.Now;
    public DateTime LastActive = DateTime.MinValue;
    public long LastBefore, LastAfter;

    public string Key => MemoryCleaner.Key(Pid, Start);
}

/// <summary>Immutable copy of a process for the UI</summary>
public sealed record ProcSnapshot(
    int Pid, string Name, DateTime Start, long WorkingSet, long Private, double Cpu, bool CpuKnown, int Handles,
    ProcState State, string Reason, string Warning, string Category, bool Hard, bool Foreground,
    DateTime Seen, DateTime LastActive)
{
    public string Key => MemoryCleaner.Key(Pid, Start);
    public bool IsProtected => State == ProcState.Protected;

    /// <summary>Start, run time, last activity and inactivity - the tooltip of a process</summary>
    public string Detail()
    {
        var now = DateTime.Now;
        var lines = new List<string> { $"{Name} (PID {Pid})" };
        lines.Add(Start != DateTime.MinValue
            ? $"Started: {Start:yyyy-MM-dd HH:mm:ss}   (running {Duration(now - Start)})"
            : "Started: unknown (no access to this process)");
        lines.Add(Foreground ? "Last active: right now (foreground window)"
            : LastActive != DateTime.MinValue ? $"Last active: {LastActive:HH:mm:ss}   ({Duration(now - LastActive)} ago)"
            : "Last active: not active since monitoring started");
        var since = LastActive != DateTime.MinValue ? LastActive : Seen;
        lines.Add("Inactive for: " + (Foreground ? "not inactive" : (LastActive == DateTime.MinValue ? "at least " : "") + Duration(now - since)));
        lines.Add($"(active = CPU 0.5 % or more, or the foreground window; watched since {Seen:HH:mm:ss})");
        if (Reason.Length > 0) lines.Add("Protected: " + Reason);
        if (Warning.Length > 0) lines.Add("Warning: " + Warning);
        return string.Join("\n", lines);
    }

    public static string Duration(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays} d {t.Hours} h {t.Minutes} min";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} h {t.Minutes} min";
        if (t.TotalMinutes >= 1) return $"{(int)t.TotalMinutes} min {t.Seconds} s";
        return $"{(int)t.TotalSeconds} s";
    }
}

/// <summary>What one cleaning does</summary>
public sealed class MemoryCleanOptions
{
    public bool WorkingSets { get; set; } = true;
    /// <summary>Purgia runs the .NET garbage collector on itself and trims its own working set</summary>
    public bool OwnMemory { get; set; } = true;
    public bool ModifiedList { get; set; }
    /// <summary>Purges the low-priority part of the standby list (ignored when <see cref="FullStandbyList"/> is set)</summary>
    public bool StandbyList { get; set; }

    // deep cleaning (administrator)
    /// <summary>Empties the working sets of all processes, Windows and services included</summary>
    public bool AllWorkingSets { get; set; }
    /// <summary>Purges the whole standby list (all priorities)</summary>
    public bool FullStandbyList { get; set; }
    /// <summary>Drops the system file cache</summary>
    public bool FileCache { get; set; }
    /// <summary>Merges identical memory pages (Windows 10+)</summary>
    public bool CombinePages { get; set; }
    /// <summary>Writes the registry cache to disk</summary>
    public bool RegistryCache { get; set; }
    /// <summary>Set only after the user confirmed both questions; the engine refuses to clean without it</summary>
    public bool Confirmed { get; set; }

    public bool Deep => AllWorkingSets || FullStandbyList || FileCache || CombinePages || RegistryCache;
    public bool Any => WorkingSets || OwnMemory || ModifiedList || StandbyList || Deep;
}

public sealed record MemoryCleanItem(int Pid, string Name, string Category, long Before, long After)
{
    public long Freed => Before - After;
}

public enum PreflightLevel { Ok, Warning, Blocked }

public sealed record PreflightItem(PreflightLevel Level, string Text);

public sealed class SweepResult
{
    public int Protected, Candidates, Trimmed;
    public long FreedBytes, OwnFreed;
    public DateTime Time = DateTime.Now;
    public MemoryCleanOptions Options = new();
    public bool Aborted;
    public string AbortReason = "";
    /// <summary>The user cancelled and something of the selection was left out</summary>
    public bool Cancelled;
    public List<MemoryCleanItem> Items { get; } = new();
    public string ModifiedInfo = "not selected", StandbyInfo = "not selected";
    /// <summary>Result of every deep cleaning operation that ran, in order</summary>
    public List<(string Name, string Result)> DeepResults { get; } = new();
}

/// <summary>Sorts processes into the groups of the review list</summary>
public static class ProcessCategories
{
    public const string Other = "Other";

    public static readonly string[] Order =
        { "Browsers", "Communication", "Games & launchers", "Development", "Media", "Office & cloud", Other };

    // an entry ending with * is a prefix
    private static readonly string[][] Rules =
    {
        new[] { "chrome", "msedge", "msedgewebview2", "firefox", "opera", "opera_gx", "brave", "vivaldi", "iexplore" },
        new[] { "discord", "teams", "ms-teams", "slack", "skype", "telegram", "whatsapp", "zoom", "signal", "viber" },
        new[] { "steam", "steamwebhelper", "epicgameslauncher", "battle.net", "galaxyclient", "riotclientservices", "riotclientux", "upc", "eadesktop", "ubisoftconnect" },
        new[] { "devenv", "code", "cursor", "rider64", "idea64", "pycharm64", "webstorm64", "studio64", "node", "java", "javaw", "dotnet", "msbuild", "servicehub*", "docker*", "git*" },
        new[] { "spotify", "vlc", "wmplayer", "obs64", "itunes", "musicbee", "foobar2000" },
        new[] { "winword", "excel", "powerpnt", "outlook", "onenote", "acrord32", "acrobat", "onedrive", "dropbox", "googledrivefs", "notepad++" },
    };

    public static string Of(string processName)
    {
        var n = processName.ToLowerInvariant();
        for (int i = 0; i < Rules.Length; i++)
            foreach (var r in Rules[i])
                if (r.EndsWith('*') ? n.StartsWith(r[..^1], StringComparison.Ordinal) : n == r)
                    return Order[i];
        return Other;
    }
}
