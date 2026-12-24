namespace Purgia.Core.Cleaning;

public static partial class CategoryCatalog
{
    private sealed partial class Builder
    {
        public void Applications()
        {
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
                _all.Add(teams);
            }
            _all.Add(Electron("app.discord", "Discord", R("discord"), "Discord"));
            _all.Add(Electron("app.slack", "Slack", R("Slack"), "slack", extra: new[] { "logs" }));
            _all.Add(Electron("app.vscode", "Visual Studio Code", R("Code"), "Code",
                extra: new[] { "CachedData", "CachedExtensionVSIXs", "logs", Path.Combine("Crashpad", "reports") }));
            _all.Add(Electron("app.cursor", "Cursor", R("Cursor"), "Cursor", extra: new[] { "CachedData", "logs" }));
            _all.Add(new CleanCategory
            {
                Id = "app.spotify", Group = CleanGroup.Apps, Name = "Spotify – cache",
                Description = "Temporarily stored tracks.", Warning = "Also deletes tracks downloaded for offline listening.",
                Targets = { T(L("Spotify", "Storage")), T(L("Spotify", "Data")) },
                DefaultEnabled = false, ProcessNames = new[] { "Spotify" },
            });
            _all.Add(new CleanCategory
            {
                Id = "app.onedrive", Group = CleanGroup.Apps, Name = "OneDrive – logs",
                Targets = { T(L("Microsoft", "OneDrive", "logs")) }, UseAgeFilter = true,
            });
            _all.Add(new CleanCategory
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
                _all.Add(epic);
            }
            _all.Add(new CleanCategory
            {
                Id = "app.adobe", Group = CleanGroup.Apps, Name = "Adobe – media cache",
                Description = "Conformed audio and preview files of Premiere Pro, After Effects and Media Encoder. They are rebuilt when needed.",
                Targets = { T(R("Adobe", "Common", "Media Cache Files")), T(R("Adobe", "Common", "Media Cache")), T(R("Adobe", "Common", "Peak Files")) },
                ProcessNames = new[] { "Adobe Premiere Pro", "AfterFX", "Adobe Media Encoder", "Audition" },
            });
            if (k.SteamPath is { } steam)
            {
                _all.Add(new CleanCategory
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
                _all.Add(new CleanCategory
                {
                    Id = "app.steamshader", Group = CleanGroup.Graphics, Name = "Steam – game shader cache",
                    Description = "Precompiled game shaders. Steam downloads/compiles them again.",
                    Warning = "The first launch of games may be slower.",
                    Targets = { T(Path.Combine(steam, "steamapps", "shadercache")) },
                    DefaultEnabled = false, ProcessNames = new[] { "steam" },
                });
            }
        }

        public void Development()
        {
            _all.Add(new CleanCategory
            {
                Id = "dev.nugethttp", Group = CleanGroup.Developer, Name = "NuGet – HTTP cache",
                Targets = { T(L("NuGet", "v3-cache")), T(L("NuGet", "plugins-cache")) },
            });
            _all.Add(new CleanCategory
            {
                Id = "dev.nugetpkgs", Group = CleanGroup.Developer, Name = "NuGet – global packages",
                Description = @"%USERPROFILE%\.nuget\packages.", Warning = "Packages are downloaded again on the next build.",
                Targets = { T(U(".nuget", "packages")) }, DefaultEnabled = false, ProcessNames = new[] { "devenv", "dotnet" },
            });
            _all.Add(new CleanCategory
            {
                Id = "dev.vs", Group = CleanGroup.Developer, Name = "Visual Studio – component cache",
                Description = "ComponentModelCache – also fixes “broken” MEF errors in VS.",
                Targets = VsComponentCaches(L("Microsoft", "VisualStudio")), ProcessNames = new[] { "devenv" },
            });
            _all.Add(new CleanCategory
            {
                Id = "dev.npm", Group = CleanGroup.Developer, Name = "npm / Yarn – cache",
                Targets = { T(L("npm-cache", "_cacache")), T(L("npm-cache", "_logs")), T(L("Yarn", "Cache")) },
            });
            _all.Add(new CleanCategory
            {
                Id = "dev.pnpm", Group = CleanGroup.Developer, Name = "pnpm – store",
                Warning = "Projects using pnpm will need “pnpm install”.",
                Targets = { T(L("pnpm", "store")), T(L("pnpm-cache")) }, DefaultEnabled = false,
            });
            _all.Add(new CleanCategory
            {
                Id = "dev.pip", Group = CleanGroup.Developer, Name = "pip – cache",
                Targets = { T(L("pip", "cache")), T(L("pip", "Cache")) },
            });
            _all.Add(new CleanCategory
            {
                Id = "dev.go", Group = CleanGroup.Developer, Name = "Go – build cache",
                Targets = { T(L("go-build")) },
            });
            _all.Add(new CleanCategory
            {
                Id = "dev.electron", Group = CleanGroup.Developer, Name = "Electron / electron-builder – cache",
                Targets = { T(L("electron", "Cache")), T(L("electron-builder", "Cache")) },
            });
            _all.Add(new CleanCategory
            {
                Id = "dev.gradle", Group = CleanGroup.Developer, Name = "Gradle – cache",
                Warning = "Dependencies are downloaded again on the next build.",
                Targets = { T(U(".gradle", "caches")) }, DefaultEnabled = false, ProcessNames = new[] { "java" },
            });
            _all.Add(new CleanCategory
            {
                Id = "dev.maven", Group = CleanGroup.Developer, Name = "Maven – local repository",
                Warning = "Dependencies are downloaded again on the next build.",
                Targets = { T(U(".m2", "repository")) }, DefaultEnabled = false,
            });
            _all.Add(new CleanCategory
            {
                Id = "dev.cargo", Group = CleanGroup.Developer, Name = "Cargo – downloaded crates",
                Targets = { T(U(".cargo", "registry", "cache")) }, DefaultEnabled = false,
            });
            _all.Add(new CleanCategory
            {
                Id = "dev.jetbrains", Group = CleanGroup.Developer, Name = "JetBrains IDE – cache and logs",
                Warning = "The IDE will re-index the project the next time it is opened.",
                Targets = JetBrainsCaches(L("JetBrains")), DefaultEnabled = false,
                ProcessNames = new[] { "rider64", "idea64", "pycharm64", "webstorm64", "clion64", "goland64" },
            });
            _all.Add(new CleanCategory
            {
                Id = "dev.playwright", Group = CleanGroup.Developer, Name = "Playwright – downloaded browsers",
                Targets = { T(L("ms-playwright")) }, DefaultEnabled = false,
            });
            _all.Add(new CleanCategory
            {
                Id = "dev.unity", Group = CleanGroup.Developer, Name = "Unity – package and asset cache",
                Description = "Downloaded packages of Unity Package Manager and the Asset Store. Unity downloads them again.",
                Warning = "Downloaded Asset Store packages must be downloaded again.",
                Targets = { T(L("Unity", "cache")), T(R("Unity", "Asset Store-5.x")) }, DefaultEnabled = false,
                ProcessNames = new[] { "Unity", "Unity Hub" },
            });
        }

        private CleanCategory Electron(string id, string name, string root, string process, string[]? extra = null)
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
}
