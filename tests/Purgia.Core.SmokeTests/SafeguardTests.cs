using Purgia.Core.Cleaning;
using Purgia.Core.Defrag;
using Purgia.Core.DiskTest;
using Purgia.Core.IO;
using Purgia.Core.Recovery;
using Purgia.Core.RegistryCleaning;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using static TestKit;

/// <summary>What must never happen: system files deleted through a detour, administrator rights given away, a crash on a damaged disk.
/// Works only with files it creates in its own folder</summary>
static class SafeguardTests
{
    public static void Run()
    {
        Console.WriteLine("Safeguards:");
        var sg = P("safeguard");
        void Mk(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "content");
        }

        Directory.CreateDirectory(sg);
        if (OperatingSystem.IsWindows())
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), tail = win[2..], letter = win[..1];
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var spellings = new[]
            {
                @"\\?\" + win, @"\\.\" + win, @"\??\" + win, "//?/" + win.Replace('\\', '/'), $@"\\localhost\{letter}${tail}", $@"\\127.0.0.1\{letter.ToLowerInvariant()}${tail}",
                $@"\\?\UNC\localhost\{letter}${tail}", @"\\?\GLOBALROOT\Device\HarddiskVolume999" + tail, @"\\?\Volume{00000000-0000-0000-0000-000000000000}" + tail,
                win + "::$INDEX_ALLOCATION", win + ".", win + " ", win + @"\", win + @"\.\System32\..",
            };
            var through = spellings.Where(s => PathSafety.CanUserDelete(s, true, out _) || PathSafety.CanUserDelete(s + @"\System32\kernel32.dll", false, out _) || !PathSafety.IsProtectedDirectory(s)).ToList();
            Check(through.Count == 0, $"Windows is refused in {spellings.Length} other spellings" + string.Concat(through.Select(s => " | " + s)));
            Check(new[] { @"\\?\" + profile, @"\\?\C:", @"\\?\C:\", @"\\.\C:", @"\\.\PhysicalDrive0" }.All(s => !PathSafety.CanUserDelete(s, true, out _)), "profile, whole drives and disks are refused in other spellings");
            Check(!PathSafety.CanUserDelete(@"C:a.txt", false, out _) && !PathSafety.CanUserDelete("a.txt", false, out _) && !PathSafety.CanUserDelete(profile, false, out _), "a path that depends on the current folder is refused, and so is a folder passed as a file");
            Mk(Path.Combine(sg, "mine", "a.txt"));
            Check(PathSafety.CanUserDelete(@"\\?\" + Path.Combine(sg, "mine", "a.txt"), false, out _) && PathSafety.CanUserDelete(Path.Combine(sg, "mine"), true, out _), "own files are still allowed, also with the long-path prefix");

            // links: nothing behind them is deleted here, the guard is only asked
            var toFonts = Path.Combine(sg, "to-fonts");
            if (CreateDirectoryLink(toFonts, Path.Combine(win, "Fonts")) is { } kind)
            {
                Check(!PathSafety.CanUserDelete(Path.Combine(toFonts, "arial.ttf"), false, out _) && !PathSafety.CanUserDelete(Path.Combine(toFonts, "sub", "gone.ttf"), false, out _),
                    $"a system file reached through a {kind} is refused");
                Check(PathSafety.CanUserDelete(toFonts, true, out _), $"the {kind} itself may be deleted");
                Check(CustomRules.Validate(new CustomCleanRule { Folder = toFonts, Masks = "*.tmp" }) is not null && CustomRules.Validate(new CustomCleanRule { Folder = Path.Combine(toFonts, "x"), Masks = "*.tmp" }) is not null,
                    $"a cleanup rule for a {kind} into Windows is refused");
                Deleter.DeleteDirectoryTree(toFonts, new DeleteResult());
                Check(!Directory.Exists(toFonts) && Directory.Exists(Path.Combine(win, "Fonts")), $"only the {kind} was deleted");
            }
            else Console.WriteLine("  SKIP no link could be created");

            Mk(Path.Combine(sg, "photos", "best", "x.jpg"));
            var alias = Path.Combine(sg, "alias");
            if (CreateDirectoryLink(alias, Path.Combine(sg, "photos")) is { } kind2)
            {
                var keep = new PathFilter(new[] { Path.Combine(sg, "photos", "best") });
                Check(keep.WhyKept(Path.Combine(alias, "best", "x.jpg"), false) is not null && keep.WhyKept(@"\\?\" + Path.Combine(sg, "photos", "best", "x.jpg"), false) is not null
                      && keep.WhyKept(Path.Combine(sg, "photos"), true) is not null, $"an excluded folder is kept also through a {kind2} and in another spelling");
                Check(new PathFilter(new[] { alias }).WhyKept(Path.Combine(sg, "photos", "best", "x.jpg"), false) is not null && keep.WhyKept(Path.Combine(sg, "mine", "a.txt"), false) is null,
                    "an exclusion that is a link protects its target, other files stay allowed");
                Deleter.DeleteDirectoryTree(alias, new DeleteResult());
            }

            // the folder is exchanged for a link after the analysis
            Mk(Path.Combine(sg, "junk", "sub", "victim.tmp"));
            Mk(Path.Combine(sg, "junk", "plain.tmp"));
            Mk(Path.Combine(sg, "precious", "victim.tmp"));
            var junk = new CleanCategory { Id = "t.swap", Group = CleanGroup.Custom, Name = "swap", Description = "", Targets = { new CleanTarget { Directory = Path.Combine(sg, "junk"), Pattern = "*.tmp", Recursive = true } } };
            var swapScan = CleanEngine.Scan(junk, new CleanOptions());
            Directory.Delete(Path.Combine(sg, "junk", "sub"), true);
            if (CreateDirectoryLink(Path.Combine(sg, "junk", "sub"), Path.Combine(sg, "precious")) is not null)
            {
                CleanEngine.Clean(swapScan, new CleanOptions());
                Check(swapScan.FileCount == 2 && File.Exists(Path.Combine(sg, "precious", "victim.tmp")) && !File.Exists(Path.Combine(sg, "junk", "plain.tmp")),
                    "a folder exchanged for a link after the analysis: nothing behind the link is deleted, the rest is");
                Directory.Delete(Path.Combine(sg, "junk", "sub"));
            }

            Check(SystemExe.Find("reg.exe").Equals(Path.Combine(Environment.SystemDirectory, "reg.exe"), StringComparison.OrdinalIgnoreCase)
                  && Path.IsPathFullyQualified(SystemExe.Find("powershell.exe")) && Path.IsPathFullyQualified(SystemExe.Find("explorer.exe"))
                  && SystemExe.Find("not-a-tool.exe") == "not-a-tool.exe", "tools of Windows are started by their full path");
            var bare = new[] { "schtasks.exe", "sc.exe", "compact.exe", "msiexec.exe", "dism.exe", "defrag.exe", "taskmgr.exe", "regedit.exe" }.Where(t => !Path.IsPathFullyQualified(SystemExe.Find(t))).ToList();
            Check(bare.Count == 0, "every tool was found" + string.Concat(bare.Select(b => " | " + b)));
        }

        // the elevated weekly task
        var task = ScheduledDefrag.WindowsTaskXml(@"PC\A & B", new[] { "D:", "E:" });
        var exec = System.Xml.Linq.XDocument.Parse(task).Descendants().Where(e => e.Name.LocalName is "Command" or "Arguments").Select(e => e.Value).ToList();
        Check(exec.Count == 2 && exec[0] == Path.Combine(Environment.SystemDirectory, "defrag.exe") && exec[1] == "D: E: /O" && !task.Contains("Purgia.exe"),
            "outside Program Files the weekly defragmentation runs the tool of Windows");
        const string own = @"C:\Program Files\Purgia\current\Purgia.exe";
        const string oldTask = "<Task><Actions><Exec><Command>C:\\Users\\a\\AppData\\Local\\Purgia\\current\\Purgia.exe</Command><Arguments>--defrag</Arguments></Exec></Actions></Task>";
        var ownTask = ScheduledDefrag.PurgiaTaskXml(own);
        var principal = System.Xml.Linq.XDocument.Parse(ownTask).Descendants().Single(e => e.Name.LocalName == "Principal");
        Check(ownTask.Contains($"<Command>{own}</Command>") && ownTask.Contains("<Arguments>--defrag</Arguments>")
              && principal.Elements().First(e => e.Name.LocalName == "UserId").Value == "S-1-5-18" && !ownTask.Contains("InteractiveToken"), "Purgia in Program Files defragments itself, as SYSTEM");
        Check(ScheduledDefrag.IsOutdated(oldTask, null) && ScheduledDefrag.IsOutdated(oldTask, own), "the task of an older version, which ran Purgia from the user's folder, is replaced");
        Check(!ScheduledDefrag.IsOutdated(task, null) && ScheduledDefrag.IsOutdated(task, own), "the task of Windows is replaced only after the move to Program Files");
        Check(!ScheduledDefrag.IsOutdated(ownTask, own) && ScheduledDefrag.IsOutdated(ownTask, @"C:\Program Files\Other\current\Purgia.exe"), "the own task stays, one of another folder is replaced");
        Check(ScheduledDefrag.IsOutdated(ownTask.Replace("S-1-5-18", "PC\\me"), own), "a task that runs Purgia as the user is replaced");

        if (OperatingSystem.IsWindows())
        {
            // who may change the program that runs with high rights
            System.Security.AccessControl.DirectorySecurity Rights(string sddl) { var d = new System.Security.AccessControl.DirectorySecurity(); d.SetSecurityDescriptorSddlForm(sddl); return d; }
            const string admins = "O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)";
            Check(ProtectedPath.IsSafe(Rights(admins + "(A;OICI;0x1200a9;;;BU)(A;OICIIO;GA;;;CO)"), false), "rights as in Program Files: protected");
            foreach (var (name, extra) in new[] { ("users may write", "(A;OICI;0x1301bf;;;BU)"), ("everybody may add a file", "(A;;0x2;;;WD)"), ("a user may change the rights", "(A;;WD;;;S-1-5-21-1-2-3-1001)"), ("generic write", "(A;;GW;;;AU)"), ("generic all", "(A;;GA;;;IU)") })
                Check(!ProtectedPath.IsSafe(Rights(admins + extra), false), "not protected: " + name);
            Check(!ProtectedPath.IsSafe(Rights("O:S-1-5-21-1-2-3-1001D:P(A;OICI;FA;;;BA)"), false), "not protected: a user owns it");
            Check(ProtectedPath.IsSafe(Rights(admins + "(A;;0x4;;;AU)(A;OICIIO;SDGXGWGR;;;AU)"), true) && !ProtectedPath.IsSafe(Rights(admins + "(A;;0x40;;;AU)"), true)
                  && !ProtectedPath.IsSafe(Rights(admins + "(A;;SD;;;AU)"), true), "a folder above: adding folders as in C:\\ is fine, replacing is not");
            Check(ProtectedPath.IsProtectedProgram(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Mail", "wab.exe"))
                  || !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Mail", "wab.exe")), "a program of Windows in Program Files is protected");
            Check(ProtectedPath.IsProtectedFolder(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)) && !ProtectedPath.IsProtectedFolder(sg)
                  && !ProtectedPath.IsProtectedFolder(@"\\server\share") && !ProtectedPath.IsProtectedFolder("relative"), "Program Files is protected, a folder of the user is not");

            // the copy of Setup.exe in the user's folder
            var copy = Path.Combine(sg, "user-copy");
            foreach (var d in new[] { "current", "packages", "logs", "registry-backups" }) Directory.CreateDirectory(Path.Combine(copy, d));
            foreach (var f in new[] { @"current\sq.version", @"current\Purgia.exe", "Purgia.exe", "Update.exe", "activity.json", @"packages\Purgia-1.0.13-full.nupkg", @"logs\purgia.log", @"registry-backups\a.reg" })
                File.WriteAllText(Path.Combine(copy, f), "x");
            Check(Installation.KindOf(Path.Combine(copy, "current")) == InstallKind.User && Installation.IsUserCopy(copy), "a copy in the user's folder is recognised");
            using (new FileStream(Path.Combine(copy, "current", "Purgia.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Check(!Installation.RemoveProgram(copy) && File.Exists(Path.Combine(copy, "current", "sq.version")) && File.Exists(Path.Combine(copy, "Purgia.exe")), "a running old copy stays complete");
            Check(Installation.RemoveProgram(copy) && !Directory.Exists(Path.Combine(copy, "current")) && !File.Exists(Path.Combine(copy, "Purgia.exe")) && !Installation.IsUserCopy(copy)
                  && Directory.GetFiles(copy, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(copy, f)).Order().SequenceEqual(new[] { "activity.json", @"logs\purgia.log", @"registry-backups\a.reg", "Update.exe" }.Order()),
                "the move removes the old program and keeps logs, backups and history");
            File.WriteAllText(Path.Combine(copy, ".portable"), "");
            Check(Installation.KindOf(Path.Combine(copy, "current")) == InstallKind.Portable && Installation.KindOf(sg) == InstallKind.None, "portable and not installed copies are recognised");
        }

        // recovered names come from the scanned disk
        var outDir = Path.Combine(sg, "recovered");
        var evil = new[] { @"\..\..\Startup", @"\a\..\..\b", @"\.. \.. \x", @"\C:\Windows", @"\...\x", @"\//..//", @"\con\NUL.txt", @"\a \b.", "\\x\0y\\z" };
        Check(evil.All(f => PathSafety.IsSameOrUnder(RecoveryTarget.FolderFor(outDir, f), outDir)) && RecoveryTarget.FolderFor(outDir, @"\Users\me") == Path.Combine(outDir, "Users", "me"),
            "a folder name from the disk cannot lead out of the chosen folder");
        Check(RecoveryTarget.SafeName("..") == "_" && RecoveryTarget.SafeName("CON.txt") == "_CON.txt" && RecoveryTarget.SafeName(@"..\..\a:b") == ".._.._a_b"
              && RecoveryTarget.SafeName("a.txt. ") == "a.txt" && RecoveryTarget.SafeName("console.log") == "console.log" && RecoveryTarget.SafeName("Fotka č. 1.jpg") == "Fotka č. 1.jpg", "names of recovered files");

        // recovery from an image: incomplete, cancelled
        var raw = new byte[64 * 512];
        new Random(7).NextBytes(raw.AsSpan(512));
        var rawImg = Path.Combine(sg, "raw.img");
        File.WriteAllBytes(rawImg, raw);
        using (var vol = RecoveryVolume.Open(rawImg))
        {
            DeletedFile Piece(long size, params (long, long)[] runs)
            {
                var f = new DeletedFile { Name = "f.bin", Folder = @"\", Size = size };
                f.Runs.AddRange(runs);
                return f;
            }
            string whole = Path.Combine(sg, "whole.bin"), cut = Path.Combine(sg, "cut.bin"), none = Path.Combine(sg, "none.bin"), stopped = Path.Combine(sg, "stopped.bin");
            Check(vol.Recover(Piece(1000, (4, 2)), whole, default) == default && File.ReadAllBytes(whole).AsSpan().SequenceEqual(raw.AsSpan(4 * 512, 1000)), "a recovered file has the right content");
            Check(vol.Recover(Piece(3000, (4, 2)), cut, default) == new MissingContent(3000 - 1024, 0) && new FileInfo(cut).Length == 1024, "an incomplete file is reported as incomplete");
            // a disk with bad places
            var badAt = new HashSet<int> { 5, 300 };
            byte[] Fragile(long at, int n) => badAt.Any(b => at < (b + 1) * 4096L && at + n > b * 4096L)
                ? throw new IOException("CRC", unchecked((int)0x80070017)) : Enumerable.Range(0, n).Select(i => (byte)((at + i) % 251 + 1)).ToArray();
            var patient = new PatientReader(Fragile);
            var read = patient.Read(0, 1 << 20, default).Concat(patient.Read(1 << 20, 1 << 20, default)).ToArray();
            Check(read.Length == 2 << 20 && patient.Unreadable == 8192 && Enumerable.Range(0, read.Length).All(i => read[i] == (badAt.Contains(i / 4096) ? 0 : (byte)(i % 251 + 1))),
                "two bad places cost only themselves, not the whole file");
            int reads = 0;
            var dead = new PatientReader((_, _) => { reads++; throw new IOException("CRC", unchecked((int)0x80070017)); });
            Check(dead.Read(0, 8 << 20, default).Length == 8 << 20 && dead.Unreadable == 8 << 20 && reads < 400, $"a dead area is not read in the smallest steps ({reads} reads)");
            bool gone = false;
            try { new PatientReader((_, _) => throw new IOException("gone", unchecked((int)0x8007048F))).Read(0, 1 << 20, default); } catch (IOException) { gone = true; }
            Check(gone, "a disconnected drive ends the reading");
            bool refused = false, cancelled = false;
            try { vol.Recover(Piece(3000), none, default); } catch (IOException) { refused = true; }
            try { vol.Recover(Piece(1000, (4, 2)), stopped, new CancellationToken(true)); } catch (OperationCanceledException) { cancelled = true; }
            Check(refused && cancelled && !File.Exists(none) && !File.Exists(stopped), "a failed or cancelled recovery leaves no file behind");
        }

        // damaged file systems: only the errors the app expects, and never an endless loop
        var rnd = new Random(20261224);
        var bad = new List<string>();
        int opened = 0;
        var fuzz = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 400 && bad.Count < 5; i++)
        {
            var img = new byte[256 * 1024];
            if (i % 4 != 3) rnd.NextBytes(img);
            void Text(int at, string s) => System.Text.Encoding.ASCII.GetBytes(s).CopyTo(img, at);
            void N(int at, long v, int bytes) { for (int b = 0; b < bytes; b++) img[at + b] = (byte)(v >> (8 * b)); }
            switch (i % 4)
            {
                case 0: Text(3, "NTFS    "); if (i % 8 == 0) { N(0x0B, 512, 2); img[0x0D] = 8; } break;
                case 1: Text(3, "EXFAT   "); if (i % 8 == 1) { img[0x6C] = 9; img[0x6D] = 3; N(0x5C, 60, 4); N(0x50, 24, 4); N(0x58, 32, 4); N(0x48, 512, 8); N(0x60, rnd.Next(2, 62), 4); } break;
                case 2: img[0] = 0xEB; img[2] = 0x90; img[0x15] = 0xF8; Text(3, "MSDOS5.0"); N(0x0B, 512, 2); img[0x0D] = 1; N(0x0E, 1, 2); img[0x10] = 2; N(0x11, 512, 2); N(0x13, 512, 2); N(0x16, 2, 2); img[510] = 0x55; img[511] = 0xAA; break;
                case 3:
                    // a correct boot sector, the records are damaged
                    Text(3, "NTFS    "); N(0x0B, 512, 2); img[0x0D] = 8; N(0x28, 512, 8); N(0x30, 4, 8); img[0x40] = 0xF6; // record = 1 KB
                    for (int r = 0; r < 60; r++)
                    {
                        int o = 4 * 4096 + r * 1024;
                        rnd.NextBytes(img.AsSpan(o, 1024));
                        Text(o, "FILE"); N(o + 4, 0x30, 2); N(o + 6, 3, 2); N(o + 0x14, 0x38, 2); N(o + 0x16, rnd.Next(2), 2);
                        N(o + 510, img[o + 0x30] | img[o + 0x31] << 8, 2); N(o + 1022, img[o + 0x30] | img[o + 0x31] << 8, 2);
                        int a = o + 0x38;
                        if (r == 0) // $MFT itself can be read
                        {
                            N(a, 0x80, 4); N(a + 4, 0x48, 4); img[a + 8] = 1; img[a + 9] = 0; N(a + 0x20, 0x40, 2); N(a + 0x30, 60 * 1024, 8);
                            img[a + 0x40] = 0x11; img[a + 0x41] = 15; img[a + 0x42] = 4; img[a + 0x43] = 0; N(a + 0x48, 0xFFFFFFFF, 4);
                            continue;
                        }
                        for (int k = 0; k < 4 && a < o + 900; k++)
                        {
                            int len = rnd.Next(1, 16) * 8;
                            N(a, new[] { 0x10, 0x20, 0x30, 0x80, 0x80 }[rnd.Next(5)], 4); N(a + 4, len, 4); img[a + 8] = (byte)rnd.Next(2); img[a + 9] = 0;
                            if (rnd.Next(2) == 0) { N(a + 0x14, 0x18, 2); N(a + 0x20, 0x40, 2); }
                            a += len;
                        }
                        N(a, 0xFFFFFFFF, 4);
                    }
                    break;
            }
            var file = Path.Combine(sg, "bad.img");
            File.WriteAllBytes(file, img);
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using var vol = RecoveryVolume.Open(file);
                if (vol.SupportsQuickScan) opened++;
                foreach (var f in vol.Scan(new RecoveryProgress(), limit.Token).Take(20)) vol.ReadContent(f, 4096);
            }
            catch (InvalidDataException) { }
            catch (Exception ex) { bad.Add($"#{i} {ex.GetType().Name}: {ex.Message} {ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Purgia"))?.Trim()}"); }
        }
        Check(bad.Count == 0 && opened >= 200 && fuzz.Elapsed.TotalSeconds < 60, $"400 damaged disk images are read without a crash ({opened} with a quick scan, {fuzz.Elapsed.TotalSeconds:0.0} s)" + string.Concat(bad.Select(b => "\n         " + b)));

        // surface test stopped while the exact sectors were being looked for
        using (var stop = new CancellationTokenSource())
        {
            int reads = 0;
            var part = SurfaceScanner.PinpointBlock((p, l) => { if (++reads == 12) stop.Cancel(); return (!(p < 8192 + 512 && p + l > 8192), 23); }, 0, 1 << 20, 512, stop.Token);
            var full = SurfaceScanner.PinpointBlock((p, l) => (!(p < 8192 + 512 && p + l > 8192), 23), 0, 1 << 20, 512, default);
            Check(part.Sum(b => b.Length) <= 512 && full.Count == 1 && full[0] is { Offset: 8192, Length: 512 }, "a cancelled surface test does not report untested sectors as bad");
        }

        // a settings file edited by hand
        var handMade = Path.Combine(sg, "settings.json");
        File.WriteAllText(handMade, "{\"Theme\":\"dark\",\"Exclusions\":null,\"CategorySelection\":null,\"CustomRules\":[null],\"UpdateChannel\":null,\"MenuOpenGroups\":null}");
        Check(SettingsStore.Load(handMade) is { Theme: "dark", UpdateChannel: "stable", MenuOpenGroups: null, Exclusions.Count: 0, CategorySelection.Count: 0, CustomRules.Count: 0 }, "null in the settings becomes the default, the rest is kept");

        if (OperatingSystem.IsWindows())
        {
            var names = Enumerable.Range(0, 3).Select(_ => { var n = RegistryCleaner.NewBackupFile("purgia_test", sg); File.WriteAllText(n, ""); return n; }).ToList();
            Check(names.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 3, "backups of the registry made in the same second do not replace each other");
        }
    }
}
