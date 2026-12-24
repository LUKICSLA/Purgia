namespace Purgia.Core.Cleaning;

public static partial class CategoryCatalog
{
    private sealed partial class Builder
    {
        public void Browsers()
        {
            AddChromium(_all, "br.chrome", "Google Chrome", new[] { L("Google", "Chrome", "User Data") }, "chrome");
            AddChromium(_all, "br.edge", "Microsoft Edge", new[] { L("Microsoft", "Edge", "User Data") }, "msedge");
            AddChromium(_all, "br.brave", "Brave", new[] { L("BraveSoftware", "Brave-Browser", "User Data") }, "brave");
            AddChromium(_all, "br.vivaldi", "Vivaldi", new[] { L("Vivaldi", "User Data") }, "vivaldi");
            AddChromium(_all, "br.chromium", "Chromium", new[] { L("Chromium", "User Data") }, "chrome");
            AddOpera(_all, "br.opera", "Opera", "Opera Stable", k);
            AddOpera(_all, "br.operagx", "Opera GX", "Opera GX Stable", k);
            AddFirefox(_all, k);
        }

        public void Privacy()
        {
            AddChromiumPrivacy(_all, "chrome", "Google Chrome", new[] { L("Google", "Chrome", "User Data") }, null, "chrome");
            AddChromiumPrivacy(_all, "edge", "Microsoft Edge", new[] { L("Microsoft", "Edge", "User Data") }, null, "msedge");
            AddChromiumPrivacy(_all, "brave", "Brave", new[] { L("BraveSoftware", "Brave-Browser", "User Data") }, null, "brave");
            AddChromiumPrivacy(_all, "vivaldi", "Vivaldi", new[] { L("Vivaldi", "User Data") }, null, "vivaldi");
            AddChromiumPrivacy(_all, "opera", "Opera", Array.Empty<string>(), OperaProfiles(R("Opera Software", "Opera Stable")), "opera");
            AddChromiumPrivacy(_all, "operagx", "Opera GX", Array.Empty<string>(), OperaProfiles(R("Opera Software", "Opera GX Stable")), "opera");
            AddFirefoxPrivacy(_all, k);

            _all.Add(new CleanCategory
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
        }
    }

    private static readonly string[] ChromiumProfileCaches =
    {
        "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache",
        "Media Cache", Path.Combine("Service Worker", "CacheStorage"), Path.Combine("Service Worker", "ScriptCache"),
    };

    private static readonly string[] ChromiumUserDataCaches =
    {
        "ShaderCache", "GrShaderCache", "GraphiteDawnCache", Path.Combine("Crashpad", "reports"),
    };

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
}
