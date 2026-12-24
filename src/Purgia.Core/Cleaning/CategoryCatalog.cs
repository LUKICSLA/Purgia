using Microsoft.Win32;

namespace Purgia.Core.Cleaning;

/// <summary>Base paths for the rules (replaceable in tests)</summary>
public sealed record KnownPaths(
    string Local,
    string Roaming,
    string LocalLow,
    string UserProfile,
    string Windows,
    string ProgramData,
    string Temp,
    string SystemDrive,
    string? SteamPath)
{
    public static KnownPaths FromEnvironment()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var sysDrive = Path.GetPathRoot(string.IsNullOrEmpty(windows) ? profile : windows) ?? "C:\\";
        return new KnownPaths(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Path.Combine(profile, "AppData", "LocalLow"),
            profile,
            windows,
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Path.TrimEndingDirectorySeparator(Path.GetTempPath()),
            sysDrive,
            FindSteam());
    }

    private static string? FindSteam()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var p = key?.GetValue("SteamPath") as string;
            if (!string.IsNullOrWhiteSpace(p))
                return Path.GetFullPath(p.Replace('/', Path.DirectorySeparatorChar));
        }
        catch { }
        return null;
    }
}

/// <summary>All cleanup categories that exist on this PC</summary>
public static class CategoryCatalog
{
    private static readonly string[] ChromiumProfileCaches =
    {
        "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache",
        "Media Cache", Path.Combine("Service Worker", "CacheStorage"), Path.Combine("Service Worker", "ScriptCache"),
    };

    private static readonly string[] ChromiumUserDataCaches =
    {
        "ShaderCache", "GrShaderCache", "GraphiteDawnCache", Path.Combine("Crashpad", "reports"),
    };

    public static List<CleanCategory> Build() => Build(KnownPaths.FromEnvironment());

    /// <summary>Built-in categories + valid custom rules</summary>
    public static List<CleanCategory> Build(IEnumerable<CustomCleanRule>? custom)
    {
        var all = Build();
        if (custom is not null)
            all.AddRange(custom.Where(r => CustomRules.Validate(r) is null).Select(CustomRules.ToCategory));
        return all;
    }

    public static List<CleanCategory> Build(KnownPaths k)
    {
        var all = new List<CleanCategory>();
        string L(params string[] p) => Path.Combine(new[] { k.Local }.Concat(p).ToArray());
        string R(params string[] p) => Path.Combine(new[] { k.Roaming }.Concat(p).ToArray());
        string LL(params string[] p) => Path.Combine(new[] { k.LocalLow }.Concat(p).ToArray());
        string U(params string[] p) => Path.Combine(new[] { k.UserProfile }.Concat(p).ToArray());
        string W(params string[] p) => Path.Combine(new[] { k.Windows }.Concat(p).ToArray());
        string PD(params string[] p) => Path.Combine(new[] { k.ProgramData }.Concat(p).ToArray());
        static CleanTarget T(string dir, string pattern = "*", bool recursive = true, bool removeEmpty = true) =>
            new() { Directory = dir, Pattern = pattern, Recursive = recursive, RemoveEmptyDirs = removeEmpty };

        // ------------------------------------------------------------------ Windows
        all.Add(new CleanCategory
        {
            Id = "win.usertemp", Group = CleanGroup.Windows, Name = "User temporary files",
            Description = "The %TEMP% folder. Only files older than the configured age are deleted.",
            Targets = { T(k.Temp) }, UseAgeFilter = true,
        });
        all.Add(new CleanCategory
        {
            Id = "win.systemp", Group = CleanGroup.Windows, Name = "Windows temporary files",
            Description = @"C:\Windows\Temp.", Targets = { T(W("Temp")) }, UseAgeFilter = true, RequiresAdmin = true,
        });
        all.Add(new CleanCategory
        {
            Id = "win.inetcache", Group = CleanGroup.Windows, Name = "Temporary Internet files (INetCache)",
            Description = "WinINet/WebView cache used by the system and older applications.",
            Targets = { T(L("Microsoft", "Windows", "INetCache")) },
        });
        all.Add(new CleanCategory
        {
            Id = "win.storeapps", Group = CleanGroup.Windows, Name = "Microsoft Store apps – temporary files",
            Description = "Temporary files and web caches of installed Store apps (TempState, AC\\Temp, AC\\INetCache of every app). Settings and app data are not touched.",
            Targets = StoreAppCaches(L("Packages")), UseAgeFilter = true,
        });
        all.Add(new CleanCategory
        {
            Id = "win.wucache", Group = CleanGroup.Windows, Name = "Downloaded Windows Update files",
            Description = @"SoftwareDistribution\Download – already installed updates. For a full cleanup also use Tools → Deep Windows Update cleanup.",
            Targets = { T(W("SoftwareDistribution", "Download")) }, RequiresAdmin = true, UseAgeFilter = true,
        });
        all.Add(new CleanCategory
        {
            Id = "win.docache", Group = CleanGroup.Windows, Name = "Delivery Optimization cache",
            Description = "Delivery Optimization – copies of updates shared with other PCs.",
            Targets = { T(W("ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache")) },
            RequiresAdmin = true,
        });
        all.Add(new CleanCategory
        {
            Id = "win.wer", Group = CleanGroup.Windows, Name = "Windows Error Reporting (WER)",
            Description = "Archived and queued application crash reports.",
            Targets =
            {
                T(PD("Microsoft", "Windows", "WER", "ReportArchive")),
                T(PD("Microsoft", "Windows", "WER", "ReportQueue")),
                T(PD("Microsoft", "Windows", "WER", "Temp")),
                T(L("Microsoft", "Windows", "WER", "ReportArchive")),
                T(L("Microsoft", "Windows", "WER", "ReportQueue")),
            },
        });
        all.Add(new CleanCategory
        {
            Id = "win.dumps", Group = CleanGroup.Windows, Name = "Crash memory dumps",
            Description = "MEMORY.DMP, minidumps and application CrashDumps. Only needed when debugging crashes.",
            Targets =
            {
                T(k.Windows, "MEMORY.DMP", recursive: false, removeEmpty: false),
                T(W("Minidump")),
                T(W("LiveKernelReports"), "*.dmp"),
                T(L("CrashDumps")),
            },
            RequiresAdmin = true,
        });
        all.Add(new CleanCategory
        {
            Id = "win.logs", Group = CleanGroup.Windows, Name = "System logs",
            Description = @"Old *.log and *.cab files in C:\Windows\Logs and setup logs.",
            Targets =
            {
                T(W("Logs"), "*.log"),
                T(W("Logs"), "*.cab"),
                T(W("Logs"), "*.etl"),
                T(W("Panther"), "*.log"),
                T(W("inf"), "setupapi.*.log", recursive: false, removeEmpty: false),
            },
            RequiresAdmin = true, UseAgeFilter = true,
        });
        all.Add(new CleanCategory
        {
            Id = "win.thumbcache", Group = CleanGroup.Windows, Name = "Thumbnail and icon cache",
            Description = "Explorer recreates them. Files in use by Explorer are skipped.",
            Targets =
            {
                T(L("Microsoft", "Windows", "Explorer"), "thumbcache_*.db", recursive: false, removeEmpty: false),
                T(L("Microsoft", "Windows", "Explorer"), "iconcache_*.db", recursive: false, removeEmpty: false),
            },
            DefaultEnabled = false,
        });
        all.Add(new CleanCategory
        {
            Id = "win.d3dcache", Group = CleanGroup.Windows, Name = "DirectX shader cache",
            Description = "D3DSCache – games and applications recompile their shaders.",
            Targets = { T(L("D3DSCache")) },
        });
        all.Add(new CleanCategory
        {
            Id = "win.defender", Group = CleanGroup.Windows, Name = "Defender scan history",
            Description = "Old scan records (not the quarantine).",
            Targets = { T(PD("Microsoft", "Windows Defender", "Scans", "History", "Service"), "*", true) },
            RequiresAdmin = true, DefaultEnabled = false, UseAgeFilter = true,
        });
        all.Add(new CleanCategory
        {
            Id = "win.recyclebin", Group = CleanGroup.Windows, Name = "Recycle Bin",
            Description = "Empties the Recycle Bin on all drives.",
            Kind = CategoryKind.RecycleBin,
        });

        // ------------------------------------------------------------------ Browsers
        AddChromium(all, "br.chrome", "Google Chrome", new[] { L("Google", "Chrome", "User Data") }, "chrome");
        AddChromium(all, "br.edge", "Microsoft Edge", new[] { L("Microsoft", "Edge", "User Data") }, "msedge");
        AddChromium(all, "br.brave", "Brave", new[] { L("BraveSoftware", "Brave-Browser", "User Data") }, "brave");
        AddChromium(all, "br.vivaldi", "Vivaldi", new[] { L("Vivaldi", "User Data") }, "vivaldi");
        AddChromium(all, "br.chromium", "Chromium", new[] { L("Chromium", "User Data") }, "chrome");
        AddOpera(all, "br.opera", "Opera", "Opera Stable", k);
        AddOpera(all, "br.operagx", "Opera GX", "Opera GX Stable", k);
        AddFirefox(all, k);

        // ------------------------------------------------------------------ Applications
        {
            var teams = new CleanCategory
            {
                Id = "app.teams", Group = CleanGroup.Apps, Name = "Microsoft Teams – cache",
                Description = "Cache of both the new and classic Teams. Sign-in and settings are kept.",
                ProcessNames = new[] { "ms-teams", "Teams" },
            };
            var newTeams = L("Packages", "MSTeams_8wekyb3d8bbwe", "LocalCache", "Microsoft", "MSTeams", "EBWebView");
            AddChromiumTargets(teams.Targets, newTeams);
            foreach (var d in new[] { "Cache", "Code Cache", "GPUCache", Path.Combine("Service Worker", "CacheStorage"), "tmp" })
                teams.Targets.Add(T(R("Microsoft", "Teams", d)));
            all.Add(teams);
        }
        all.Add(Electron("app.discord", "Discord", R("discord"), "Discord"));
        all.Add(Electron("app.slack", "Slack", R("Slack"), "slack", extra: new[] { "logs" }));
        all.Add(Electron("app.vscode", "Visual Studio Code", R("Code"), "Code",
            extra: new[] { "CachedData", "CachedExtensionVSIXs", "logs", Path.Combine("Crashpad", "reports") }));
        all.Add(Electron("app.cursor", "Cursor", R("Cursor"), "Cursor", extra: new[] { "CachedData", "logs" }));
        all.Add(new CleanCategory
        {
            Id = "app.spotify", Group = CleanGroup.Apps, Name = "Spotify – cache",
            Description = "Temporarily stored tracks.", Warning = "Also deletes tracks downloaded for offline listening.",
            Targets = { T(L("Spotify", "Storage")), T(L("Spotify", "Data")) },
            DefaultEnabled = false, ProcessNames = new[] { "Spotify" },
        });
        all.Add(new CleanCategory
        {
            Id = "app.onedrive", Group = CleanGroup.Apps, Name = "OneDrive – logs",
            Targets = { T(L("Microsoft", "OneDrive", "logs")) }, UseAgeFilter = true,
        });
        all.Add(new CleanCategory
        {
            Id = "app.zoom", Group = CleanGroup.Apps, Name = "Zoom – logs",
            Targets = { T(R("Zoom", "logs")) }, ProcessNames = new[] { "Zoom" },
        });
        {
            var epic = new CleanCategory
            {
                Id = "app.epic", Group = CleanGroup.Apps, Name = "Epic Games Launcher – cache and logs",
                Description = "Web cache of the launcher and its logs. Installed games are not touched.",
                ProcessNames = new[] { "EpicGamesLauncher", "EpicWebHelper" },
            };
            var saved = L("EpicGamesLauncher", "Saved");
            foreach (var d in SafeDirs(saved).Where(d => Path.GetFileName(d).StartsWith("webcache", StringComparison.OrdinalIgnoreCase)))
                epic.Targets.Add(T(d));
            epic.Targets.Add(T(Path.Combine(saved, "Logs")));
            all.Add(epic);
        }
        all.Add(new CleanCategory
        {
            Id = "app.adobe", Group = CleanGroup.Apps, Name = "Adobe – media cache",
            Description = "Conformed audio and preview files of Premiere Pro, After Effects and Media Encoder. They are rebuilt when needed.",
            Targets = { T(R("Adobe", "Common", "Media Cache Files")), T(R("Adobe", "Common", "Media Cache")), T(R("Adobe", "Common", "Peak Files")) },
            ProcessNames = new[] { "Adobe Premiere Pro", "AfterFX", "Adobe Media Encoder", "Audition" },
        });
        if (k.SteamPath is { } steam)
        {
            all.Add(new CleanCategory
            {
                Id = "app.steam", Group = CleanGroup.Apps, Name = "Steam – cache and logs",
                Description = "Client web cache, logs and crash dumps.",
                Targets =
                {
                    T(Path.Combine(steam, "appcache", "httpcache")),
                    T(Path.Combine(steam, "logs")),
                    T(Path.Combine(steam, "dumps")),
                    T(L("Steam", "htmlcache")),
                },
                ProcessNames = new[] { "steam", "steamwebhelper" },
            });
            all.Add(new CleanCategory
            {
                Id = "app.steamshader", Group = CleanGroup.Graphics, Name = "Steam – game shader cache",
                Description = "Precompiled game shaders. Steam downloads/compiles them again.",
                Warning = "The first launch of games may be slower.",
                Targets = { T(Path.Combine(steam, "steamapps", "shadercache")) },
                DefaultEnabled = false, ProcessNames = new[] { "steam" },
            });
        }

        // ------------------------------------------------------------------ Graphics
        all.Add(new CleanCategory
        {
            Id = "gfx.nvidia", Group = CleanGroup.Graphics, Name = "NVIDIA – shader cache",
            Targets =
            {
                T(L("NVIDIA", "DXCache")), T(L("NVIDIA", "GLCache")), T(L("NVIDIA", "OptixCache")),
                T(LL("NVIDIA", "PerDriverVersion", "DXCache")),
                T(PD("NVIDIA Corporation", "NV_Cache")),
            },
        });
        all.Add(new CleanCategory
        {
            Id = "gfx.amd", Group = CleanGroup.Graphics, Name = "AMD – shader cache",
            Targets = { T(L("AMD", "DxCache")), T(L("AMD", "DxcCache")), T(L("AMD", "GLCache")), T(L("AMD", "VkCache")), T(L("AMD", "OglCache")) },
        });
        all.Add(new CleanCategory
        {
            Id = "gfx.intel", Group = CleanGroup.Graphics, Name = "Intel – shader cache",
            Targets = { T(LL("Intel", "ShaderCache")), T(L("Intel", "ShaderCache")) },
        });
        all.Add(new CleanCategory
        {
            Id = "gfx.installers", Group = CleanGroup.Graphics, Name = "Extracted driver installers",
            Description = @"C:\NVIDIA and C:\AMD – files left on the disk after a driver installation.",
            Targets = { T(Path.Combine(k.SystemDrive, "NVIDIA")), T(Path.Combine(k.SystemDrive, "AMD")) },
            RequiresAdmin = true, DefaultEnabled = false,
        });

        // ------------------------------------------------------------------ Development
        all.Add(new CleanCategory
        {
            Id = "dev.nugethttp", Group = CleanGroup.Developer, Name = "NuGet – HTTP cache",
            Targets = { T(L("NuGet", "v3-cache")), T(L("NuGet", "plugins-cache")) },
        });
        all.Add(new CleanCategory
        {
            Id = "dev.nugetpkgs", Group = CleanGroup.Developer, Name = "NuGet – global packages",
            Description = @"%USERPROFILE%\.nuget\packages.", Warning = "Packages are downloaded again on the next build.",
            Targets = { T(U(".nuget", "packages")) }, DefaultEnabled = false, ProcessNames = new[] { "devenv", "dotnet" },
        });
        all.Add(new CleanCategory
        {
            Id = "dev.vs", Group = CleanGroup.Developer, Name = "Visual Studio – component cache",
            Description = "ComponentModelCache – also fixes “broken” MEF errors in VS.",
            Targets = VsComponentCaches(L("Microsoft", "VisualStudio")), ProcessNames = new[] { "devenv" },
        });
        all.Add(new CleanCategory
        {
            Id = "dev.npm", Group = CleanGroup.Developer, Name = "npm / Yarn – cache",
            Targets = { T(L("npm-cache", "_cacache")), T(L("npm-cache", "_logs")), T(L("Yarn", "Cache")) },
        });
        all.Add(new CleanCategory
        {
            Id = "dev.pnpm", Group = CleanGroup.Developer, Name = "pnpm – store",
            Warning = "Projects using pnpm will need “pnpm install”.",
            Targets = { T(L("pnpm", "store")), T(L("pnpm-cache")) }, DefaultEnabled = false,
        });
        all.Add(new CleanCategory
        {
            Id = "dev.pip", Group = CleanGroup.Developer, Name = "pip – cache",
            Targets = { T(L("pip", "cache")), T(L("pip", "Cache")) },
        });
        all.Add(new CleanCategory
        {
            Id = "dev.go", Group = CleanGroup.Developer, Name = "Go – build cache",
            Targets = { T(L("go-build")) },
        });
        all.Add(new CleanCategory
        {
            Id = "dev.electron", Group = CleanGroup.Developer, Name = "Electron / electron-builder – cache",
            Targets = { T(L("electron", "Cache")), T(L("electron-builder", "Cache")) },
        });
        all.Add(new CleanCategory
        {
            Id = "dev.gradle", Group = CleanGroup.Developer, Name = "Gradle – cache",
            Warning = "Dependencies are downloaded again on the next build.",
            Targets = { T(U(".gradle", "caches")) }, DefaultEnabled = false, ProcessNames = new[] { "java" },
        });
        all.Add(new CleanCategory
        {
            Id = "dev.maven", Group = CleanGroup.Developer, Name = "Maven – local repository",
            Warning = "Dependencies are downloaded again on the next build.",
            Targets = { T(U(".m2", "repository")) }, DefaultEnabled = false,
        });
        all.Add(new CleanCategory
        {
            Id = "dev.cargo", Group = CleanGroup.Developer, Name = "Cargo – downloaded crates",
            Targets = { T(U(".cargo", "registry", "cache")) }, DefaultEnabled = false,
        });
        all.Add(new CleanCategory
        {
            Id = "dev.jetbrains", Group = CleanGroup.Developer, Name = "JetBrains IDE – cache and logs",
            Warning = "The IDE will re-index the project the next time it is opened.",
            Targets = JetBrainsCaches(L("JetBrains")), DefaultEnabled = false,
            ProcessNames = new[] { "rider64", "idea64", "pycharm64", "webstorm64", "clion64", "goland64" },
        });
        all.Add(new CleanCategory
        {
            Id = "dev.playwright", Group = CleanGroup.Developer, Name = "Playwright – downloaded browsers",
            Targets = { T(L("ms-playwright")) }, DefaultEnabled = false,
        });
        all.Add(new CleanCategory
        {
            Id = "dev.unity", Group = CleanGroup.Developer, Name = "Unity – package and asset cache",
            Description = "Downloaded packages of Unity Package Manager and the Asset Store. Unity downloads them again.",
            Warning = "Downloaded Asset Store packages must be downloaded again.",
            Targets = { T(L("Unity", "cache")), T(R("Unity", "Asset Store-5.x")) }, DefaultEnabled = false,
            ProcessNames = new[] { "Unity", "Unity Hub" },
        });

        // ------------------------------------------------------------------ Privacy
        AddChromiumPrivacy(all, "chrome", "Google Chrome", new[] { L("Google", "Chrome", "User Data") }, null, "chrome");
        AddChromiumPrivacy(all, "edge", "Microsoft Edge", new[] { L("Microsoft", "Edge", "User Data") }, null, "msedge");
        AddChromiumPrivacy(all, "brave", "Brave", new[] { L("BraveSoftware", "Brave-Browser", "User Data") }, null, "brave");
        AddChromiumPrivacy(all, "vivaldi", "Vivaldi", new[] { L("Vivaldi", "User Data") }, null, "vivaldi");
        AddChromiumPrivacy(all, "opera", "Opera", Array.Empty<string>(), OperaProfiles(R("Opera Software", "Opera Stable")), "opera");
        AddChromiumPrivacy(all, "operagx", "Opera GX", Array.Empty<string>(), OperaProfiles(R("Opera Software", "Opera GX Stable")), "opera");
        AddFirefoxPrivacy(all, k);

        all.Add(new CleanCategory
        {
            Id = "priv.recent", Group = CleanGroup.Privacy, Name = "Recent documents and jump lists",
            Description = "List of recently opened files in Explorer and on the taskbar.",
            Targets =
            {
                T(R("Microsoft", "Windows", "Recent"), "*.lnk", recursive: false, removeEmpty: false),
                T(R("Microsoft", "Windows", "Recent", "AutomaticDestinations"), removeEmpty: false),
                T(R("Microsoft", "Windows", "Recent", "CustomDestinations"), removeEmpty: false),
            },
            DefaultEnabled = false,
        });

        return all.Where(c => c.Kind != CategoryKind.Files || c.Targets.Any(t => Directory.Exists(t.Directory))).ToList();

        // ---------------------------------------------------------------- local helpers

        CleanCategory Electron(string id, string name, string root, string process, string[]? extra = null)
        {
            var c = new CleanCategory
            {
                Id = id, Group = CleanGroup.Apps, Name = $"{name} – cache",
                ProcessNames = new[] { process },
            };
            foreach (var d in new[] { "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", Path.Combine("Service Worker", "CacheStorage"), Path.Combine("Service Worker", "ScriptCache") }
                         .Concat(extra ?? Array.Empty<string>()))
                c.Targets.Add(T(Path.Combine(root, d)));
            return c;
        }
    }

    private static void AddChromium(List<CleanCategory> all, string id, string name, IEnumerable<string> userDataDirs, string process)
    {
        var c = new CleanCategory
        {
            Id = id, Group = CleanGroup.Browsers, Name = $"{name} – cache",
            Description = "Page, script and GPU cache for all profiles. Passwords, history and cookies are kept.",
            ProcessNames = new[] { process },
        };
        foreach (var ud in userDataDirs) AddChromiumTargets(c.Targets, ud);
        all.Add(c);
    }

    /// <summary>Cache targets of a Chromium User Data folder</summary>
    private static void AddChromiumTargets(List<CleanTarget> targets, string userData)
    {
        if (!Directory.Exists(userData)) return;
        foreach (var d in ChromiumUserDataCaches)
            targets.Add(new CleanTarget { Directory = Path.Combine(userData, d) });

        foreach (var profile in ChromiumProfiles(userData))
            foreach (var d in ChromiumProfileCaches)
                targets.Add(new CleanTarget { Directory = Path.Combine(profile, d) });
    }

    private static IEnumerable<string> ChromiumProfiles(string userData)
    {
        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(userData).ToList(); }
        catch { yield break; }

        foreach (var d in dirs)
        {
            var name = Path.GetFileName(d);
            if (name == "Default" || name.StartsWith("Profile ", StringComparison.Ordinal) ||
                name is "Guest Profile" or "System Profile")
                yield return d;
        }
    }

    private static readonly string[] ChromiumHistoryFiles =
    {
        "History", "History-journal", "Visited Links", "Top Sites", "Top Sites-journal", "Shortcuts", "Shortcuts-journal",
        "Network Action Predictor", "Network Action Predictor-journal", "Media History", "Media History-journal",
        "Current Session", "Current Tabs", "Last Session", "Last Tabs",
    };

    private static readonly string[] ChromiumCookieFiles =
    {
        "Cookies", "Cookies-journal", Path.Combine("Network", "Cookies"), Path.Combine("Network", "Cookies-journal"),
    };

    /// <summary>Chromium history, sessions and cookies (off by default)</summary>
    private static void AddChromiumPrivacy(List<CleanCategory> all, string id, string name,
        IEnumerable<string> userDataDirs, IEnumerable<string>? profileRoots, string process)
    {
        var profiles = userDataDirs.SelectMany(ChromiumProfiles).Concat(profileRoots ?? Array.Empty<string>())
            .Where(Directory.Exists).ToList();
        if (profiles.Count == 0) return;

        var history = new CleanCategory
        {
            Id = $"priv.{id}.history", Group = CleanGroup.Privacy, Name = $"{name} – history and sessions",
            Description = "Browsing and download history, visited links, top sites and saved sessions (open tabs). Bookmarks, passwords and cookies are kept.",
            Warning = "Tabs from the previous session can no longer be restored after cleaning. The browser must be closed.",
            DefaultEnabled = false, ProcessNames = new[] { process },
        };
        var cookies = new CleanCategory
        {
            Id = $"priv.{id}.cookies", Group = CleanGroup.Privacy, Name = $"{name} – cookies",
            Description = "Cookies of all profiles.",
            Warning = "Signs you out of all websites. The browser must be closed.",
            DefaultEnabled = false, ProcessNames = new[] { process },
        };
        foreach (var p in profiles)
        {
            foreach (var f in ChromiumHistoryFiles)
                history.Targets.Add(new CleanTarget { Directory = p, Pattern = f, Recursive = false, RemoveEmptyDirs = false });
            history.Targets.Add(new CleanTarget { Directory = Path.Combine(p, "Sessions"), RemoveEmptyDirs = false });
            foreach (var f in ChromiumCookieFiles)
            {
                var dir = Path.GetDirectoryName(Path.Combine(p, f))!;
                cookies.Targets.Add(new CleanTarget { Directory = dir, Pattern = Path.GetFileName(f), Recursive = false, RemoveEmptyDirs = false });
            }
        }
        all.Add(history);
        all.Add(cookies);
    }

    private static void AddFirefoxPrivacy(List<CleanCategory> all, KnownPaths k)
    {
        var profiles = new[] { Path.Combine("Mozilla", "Firefox"), "Waterfox", "librewolf", "zen" }
            .SelectMany(v => SafeDirs(Path.Combine(k.Roaming, v, "Profiles"))).ToList();
        if (profiles.Count == 0) return;

        var sessions = new CleanCategory
        {
            Id = "priv.firefox.history", Group = CleanGroup.Privacy, Name = "Mozilla Firefox – sessions and form history",
            Description = "Saved sessions (open tabs) and form history. Firefox keeps browsing history in one file together with bookmarks, so it is not deleted.",
            Warning = "Tabs from the previous session can no longer be restored after cleaning. Firefox must be closed.",
            DefaultEnabled = false, ProcessNames = new[] { "firefox" },
        };
        var cookies = new CleanCategory
        {
            Id = "priv.firefox.cookies", Group = CleanGroup.Privacy, Name = "Mozilla Firefox – cookies",
            Description = "Cookies of all profiles.",
            Warning = "Signs you out of all websites. Firefox must be closed.",
            DefaultEnabled = false, ProcessNames = new[] { "firefox" },
        };
        foreach (var p in profiles)
        {
            foreach (var f in new[] { "sessionstore.jsonlz4", "formhistory.sqlite", "formhistory.sqlite-wal", "formhistory.sqlite-shm" })
                sessions.Targets.Add(new CleanTarget { Directory = p, Pattern = f, Recursive = false, RemoveEmptyDirs = false });
            sessions.Targets.Add(new CleanTarget { Directory = Path.Combine(p, "sessionstore-backups"), RemoveEmptyDirs = false });
            foreach (var f in new[] { "cookies.sqlite", "cookies.sqlite-wal", "cookies.sqlite-shm" })
                cookies.Targets.Add(new CleanTarget { Directory = p, Pattern = f, Recursive = false, RemoveEmptyDirs = false });
        }
        all.Add(sessions);
        all.Add(cookies);
    }

    /// <summary>The folder itself up to Opera 96, "Default" in it since then</summary>
    private static string[] OperaProfiles(string folder) => new[] { folder, Path.Combine(folder, "Default") };

    private static void AddOpera(List<CleanCategory> all, string id, string name, string folder, KnownPaths k)
    {
        var roaming = Path.Combine(k.Roaming, "Opera Software", folder);
        var local = Path.Combine(k.Local, "Opera Software", folder);
        var c = new CleanCategory
        {
            Id = id, Group = CleanGroup.Browsers, Name = $"{name} – cache",
            Description = "Page, script and GPU cache. Passwords, history and cookies are kept.",
            ProcessNames = new[] { "opera" },
        };
        foreach (var root in new[] { roaming, local })
        {
            if (!Directory.Exists(root)) continue;
            foreach (var d in ChromiumProfileCaches.Concat(ChromiumUserDataCaches))
                c.Targets.Add(new CleanTarget { Directory = Path.Combine(root, d) });
            // since Opera 97 the profile lies in "Default" like in Chrome
            foreach (var d in ChromiumProfileCaches)
                c.Targets.Add(new CleanTarget { Directory = Path.Combine(root, "Default", d) });
            // newer Opera versions also have sub-profiles in "_side_profiles"
            var side = Path.Combine(root, "_side_profiles");
            if (Directory.Exists(side))
                foreach (var p in SafeDirs(side))
                    foreach (var d in ChromiumProfileCaches)
                        c.Targets.Add(new CleanTarget { Directory = Path.Combine(p, d) });
        }
        all.Add(c);
    }

    private static void AddFirefox(List<CleanCategory> all, KnownPaths k)
    {
        var c = new CleanCategory
        {
            Id = "br.firefox", Group = CleanGroup.Browsers, Name = "Mozilla Firefox – cache",
            Description = "Page and thumbnail cache for all profiles. Passwords, history and cookies are kept.",
            ProcessNames = new[] { "firefox" },
        };
        foreach (var vendor in new[] { Path.Combine("Mozilla", "Firefox"), "Waterfox", "librewolf", "zen" })
        {
            var profiles = Path.Combine(k.Local, vendor, "Profiles");
            foreach (var p in SafeDirs(profiles))
                foreach (var d in new[] { "cache2", "startupCache", "thumbnails", "jumpListCache", "OfflineCache" })
                    c.Targets.Add(new CleanTarget { Directory = Path.Combine(p, d) });

            var roamingProfiles = Path.Combine(k.Roaming, vendor, "Profiles");
            foreach (var p in SafeDirs(roamingProfiles))
                foreach (var d in new[] { "shader-cache", Path.Combine("crashes", "events") })
                    c.Targets.Add(new CleanTarget { Directory = Path.Combine(p, d) });

            c.Targets.Add(new CleanTarget { Directory = Path.Combine(k.Roaming, vendor, "Crash Reports", "pending") });
        }
        all.Add(c);
    }

    private static List<CleanTarget> VsComponentCaches(string vsRoot)
    {
        var list = new List<CleanTarget>();
        foreach (var ver in SafeDirs(vsRoot))
        {
            list.Add(new CleanTarget { Directory = Path.Combine(ver, "ComponentModelCache") });
            list.Add(new CleanTarget { Directory = Path.Combine(ver, "Designer", "ShadowCache") });
        }
        return list;
    }

    private static List<CleanTarget> JetBrainsCaches(string root)
    {
        var list = new List<CleanTarget>();
        foreach (var product in SafeDirs(root))
        {
            list.Add(new CleanTarget { Directory = Path.Combine(product, "caches") });
            list.Add(new CleanTarget { Directory = Path.Combine(product, "log") });
            list.Add(new CleanTarget { Directory = Path.Combine(product, "tmp") });
        }
        return list;
    }

    /// <summary>Temporary data of Microsoft Store apps: TempState, AC\Temp and AC\INetCache of every package (never LocalState or settings)</summary>
    private static List<CleanTarget> StoreAppCaches(string packages)
    {
        var list = new List<CleanTarget>();
        foreach (var pkg in SafeDirs(packages))
        {
            list.Add(new CleanTarget { Directory = Path.Combine(pkg, "TempState") });
            list.Add(new CleanTarget { Directory = Path.Combine(pkg, "AC", "Temp") });
            list.Add(new CleanTarget { Directory = Path.Combine(pkg, "AC", "INetCache") });
        }
        return list;
    }

    private static List<string> SafeDirs(string path)
    {
        try { return Directory.Exists(path) ? Directory.EnumerateDirectories(path).ToList() : new List<string>(); }
        catch { return new List<string>(); }
    }
}
