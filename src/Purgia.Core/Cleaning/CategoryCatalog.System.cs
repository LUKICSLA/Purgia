namespace Purgia.Core.Cleaning;

public static partial class CategoryCatalog
{
    private sealed partial class Builder
    {
        public void Windows()
        {
            _all.Add(new CleanCategory
            {
                Id = "win.usertemp", Group = CleanGroup.Windows, Name = "User temporary files",
                Description = "The %TEMP% folder. Only files older than the configured age are deleted.",
                Targets = { T(k.Temp) }, UseAgeFilter = true,
            });
            _all.Add(new CleanCategory
            {
                Id = "win.systemp", Group = CleanGroup.Windows, Name = "Windows temporary files",
                Description = @"C:\Windows\Temp.", Targets = { T(W("Temp")) }, UseAgeFilter = true, RequiresAdmin = true,
            });
            _all.Add(new CleanCategory
            {
                Id = "win.inetcache", Group = CleanGroup.Windows, Name = "Temporary Internet files (INetCache)",
                Description = "WinINet/WebView cache used by the system and older applications.",
                Targets = { T(L("Microsoft", "Windows", "INetCache")) },
            });
            _all.Add(new CleanCategory
            {
                Id = "win.storeapps", Group = CleanGroup.Windows, Name = "Microsoft Store apps – temporary files",
                Description = "Temporary files and web caches of installed Store apps (TempState, AC\\Temp, AC\\INetCache of every app). Settings and app data are not touched.",
                Targets = StoreAppCaches(L("Packages")), UseAgeFilter = true,
            });
            _all.Add(new CleanCategory
            {
                Id = "win.wucache", Group = CleanGroup.Windows, Name = "Downloaded Windows Update files",
                Description = @"SoftwareDistribution\Download – already installed updates. For a full cleanup also use Tools → Deep Windows Update cleanup.",
                Targets = { T(W("SoftwareDistribution", "Download")) }, RequiresAdmin = true, UseAgeFilter = true,
            });
            _all.Add(new CleanCategory
            {
                Id = "win.docache", Group = CleanGroup.Windows, Name = "Delivery Optimization cache",
                Description = "Delivery Optimization – copies of updates shared with other PCs.",
                Targets = { T(W("ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache")) },
                RequiresAdmin = true,
            });
            _all.Add(new CleanCategory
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
            _all.Add(new CleanCategory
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
            _all.Add(new CleanCategory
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
            _all.Add(new CleanCategory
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
            _all.Add(new CleanCategory
            {
                Id = "win.d3dcache", Group = CleanGroup.Windows, Name = "DirectX shader cache",
                Description = "D3DSCache – games and applications recompile their shaders.",
                Targets = { T(L("D3DSCache")) },
            });
            _all.Add(new CleanCategory
            {
                Id = "win.defender", Group = CleanGroup.Windows, Name = "Defender scan history",
                Description = "Old scan records (not the quarantine).",
                Targets = { T(PD("Microsoft", "Windows Defender", "Scans", "History", "Service"), "*", true) },
                RequiresAdmin = true, DefaultEnabled = false, UseAgeFilter = true,
            });
            _all.Add(new CleanCategory
            {
                Id = "win.recyclebin", Group = CleanGroup.Windows, Name = "Recycle Bin",
                Description = "Empties the Recycle Bin on all drives.",
                Kind = CategoryKind.RecycleBin,
            });
        }

        public void Graphics()
        {
            _all.Add(new CleanCategory
            {
                Id = "gfx.nvidia", Group = CleanGroup.Graphics, Name = "NVIDIA – shader cache",
                Targets =
                {
                    T(L("NVIDIA", "DXCache")), T(L("NVIDIA", "GLCache")), T(L("NVIDIA", "OptixCache")),
                    T(LL("NVIDIA", "PerDriverVersion", "DXCache")),
                    T(PD("NVIDIA Corporation", "NV_Cache")),
                },
            });
            _all.Add(new CleanCategory
            {
                Id = "gfx.amd", Group = CleanGroup.Graphics, Name = "AMD – shader cache",
                Targets = { T(L("AMD", "DxCache")), T(L("AMD", "DxcCache")), T(L("AMD", "GLCache")), T(L("AMD", "VkCache")), T(L("AMD", "OglCache")) },
            });
            _all.Add(new CleanCategory
            {
                Id = "gfx.intel", Group = CleanGroup.Graphics, Name = "Intel – shader cache",
                Targets = { T(LL("Intel", "ShaderCache")), T(L("Intel", "ShaderCache")) },
            });
            _all.Add(new CleanCategory
            {
                Id = "gfx.installers", Group = CleanGroup.Graphics, Name = "Extracted driver installers",
                Description = @"C:\NVIDIA and C:\AMD – files left on the disk after a driver installation.",
                Targets = { T(Path.Combine(k.SystemDrive, "NVIDIA")), T(Path.Combine(k.SystemDrive, "AMD")) },
                RequiresAdmin = true, DefaultEnabled = false,
            });
        }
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
}
