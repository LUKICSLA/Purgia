using Purgia.Core.IO;
using static TestKit;

static class UninstallTests
{
    public static async Task NamesAndLeftovers()
    {
        {
            Check(Purgia.Core.SystemTools.Leftovers.CleanName("7-Zip 23.01 (x64)") == "7-Zip"
                  && Purgia.Core.SystemTools.Leftovers.CleanName("Mozilla Firefox (x64 en-US)") == "Mozilla Firefox"
                  && Purgia.Core.SystemTools.Leftovers.CleanName("Notepad++ (64-bit x64)") == "Notepad++"
                  && Purgia.Core.SystemTools.Leftovers.CleanName("Zoom Workplace 6.2.11") == "Zoom Workplace",
                "uninstall: program name without version and architecture");
            var nk = Purgia.Core.SystemTools.Leftovers.NameKeys("Mozilla Firefox (x64 en-US)", "Mozilla");
            Check(nk.Contains("mozillafirefox") && nk.Contains("firefox") && !nk.Contains("mozilla")
                  && Purgia.Core.SystemTools.Leftovers.NameKeys("Python 3.12.1 (64-bit)", "Python Software Foundation").All(k => k != "python")
                  && Purgia.Core.SystemTools.Leftovers.PublisherKey("Igor Pavlov") == "igorpavlov"
                  && Purgia.Core.SystemTools.Leftovers.PublisherKey("Acme Software Ltd.") == "acmesoftware"
                  && Purgia.Core.SystemTools.Leftovers.PublisherKey("Microsoft Corporation") == "",
                "uninstall: name keys skip generic names, publisher suffixes removed");

            var ur = Path.Combine(Root, "uninst");
            var pf = Path.Combine(ur, "ProgramFiles"); var ad = Path.Combine(ur, "AppData");
            foreach (var d in new[] { Path.Combine(pf, "Tool Pro"), Path.Combine(pf, "Shared Suite", "bin"), Path.Combine(pf, "Acme", "Gizmo"), Path.Combine(pf, "Acme", "Other"),
                                      Path.Combine(ad, "Gizmo"), Path.Combine(ad, "Tool Pro", "cache"), Path.Combine(ad, "Unrelated"), Path.Combine(pf, "Tool Pro Plugins") })
                Directory.CreateDirectory(d);
            File.WriteAllBytes(Path.Combine(ad, "Tool Pro", "cache", "a.bin"), new byte[1234]);
            var roots = new[] { new Purgia.Core.SystemTools.Leftovers.Root(pf, true), new Purgia.Core.SystemTools.Leftovers.Root(ad, false) };
            var tool = new Purgia.Core.SystemTools.LeftoverTarget { Name = "Tool Pro 2.4 (x64)", Publisher = "ToolCo", InstallLocation = Path.Combine(pf, "Tool Pro") };
            var tf = Purgia.Core.SystemTools.Leftovers.FindFolders(tool, roots, new[] { Path.Combine(pf, "Shared Suite") });
            Check(tf.Count == 2
                  && tf.Any(l => l.Path == Path.Combine(pf, "Tool Pro") && l.Confidence == Purgia.Core.SystemTools.LeftoverConfidence.High)
                  && tf.Any(l => l.Path == Path.Combine(ad, "Tool Pro") && l.Confidence == Purgia.Core.SystemTools.LeftoverConfidence.Medium && l.Size == 1234),
                "uninstall: install folder sure, same-named AppData folder likely, similar names ignored");
            var giz = new Purgia.Core.SystemTools.LeftoverTarget { Name = "Gizmo", Publisher = "Acme Inc." };
            var gf = Purgia.Core.SystemTools.Leftovers.FindFolders(giz, roots, Array.Empty<string>());
            Check(gf.Any(l => l.Path == Path.Combine(pf, "Acme", "Gizmo")) && gf.Any(l => l.Path == Path.Combine(ad, "Gizmo")) && !gf.Any(l => l.Path == Path.Combine(pf, "Acme")),
                "uninstall: program folder found inside its publisher's folder, publisher folder kept");
            var shared = new Purgia.Core.SystemTools.LeftoverTarget { Name = "Suite Tool", InstallLocation = pf, Exes = { Path.Combine(pf, "Shared Suite", "bin", "x.exe") } };
            var sf = Purgia.Core.SystemTools.Leftovers.FindFolders(shared, roots, new[] { Path.Combine(pf, "Shared Suite", "bin", "y.exe") });
            Check(sf.Count == 0, "uninstall: never a root folder or a folder holding another program");

            foreach (var d in new[] { "Mine", Path.Combine("Above", "saves"), "Gone" })
            {
                Directory.CreateDirectory(Path.Combine(ur, "excl", d));
                File.WriteAllText(Path.Combine(ur, "excl", d, "f.txt"), "x");
            }
            File.WriteAllText(Path.Combine(ur, "excl", "Mine", "app.lnk"), "x");
            Purgia.Core.SystemTools.Leftover Lo(Purgia.Core.SystemTools.LeftoverKind k, params string[] p) =>
                new() { Kind = k, Path = Path.Combine([ur, "excl", .. p]), Confidence = Purgia.Core.SystemTools.LeftoverConfidence.High };
            var keepThese = new PathFilter(new[] { Path.Combine(ur, "excl", "Mine"), Path.Combine(ur, "excl", "Above", "saves") });
            var rem = await Purgia.Core.SystemTools.Leftovers.RemoveAsync(new[]
            {
                Lo(Purgia.Core.SystemTools.LeftoverKind.Folder, "Mine"), Lo(Purgia.Core.SystemTools.LeftoverKind.File, "Mine", "app.lnk"),
                Lo(Purgia.Core.SystemTools.LeftoverKind.Folder, "Above"), Lo(Purgia.Core.SystemTools.LeftoverKind.Folder, "Gone"),
            }, keepThese, null, CancellationToken.None, WipeMethods.Get("nist"));
            Check(rem is { Removed: 1, Failed: 3 } && File.Exists(Path.Combine(ur, "excl", "Mine", "app.lnk")) && File.Exists(Path.Combine(ur, "excl", "Mine", "f.txt"))
                  && File.Exists(Path.Combine(ur, "excl", "Above", "saves", "f.txt")) && !Directory.Exists(Path.Combine(ur, "excl", "Gone")),
                $"uninstall: excluded folders and the folders above them are kept ({rem.Removed} removed, {rem.Failed} kept)");

            foreach (var d in new[] { "First", "Second" }) Mk(Path.Combine(ur, "excl", d, "f.txt"));
            var both = new[] { Lo(Purgia.Core.SystemTools.LeftoverKind.Folder, "First"), Lo(Purgia.Core.SystemTools.LeftoverKind.Folder, "Second") };
            var part = new Purgia.Core.SystemTools.Leftovers.Removal();
            using (var stop = new CancellationTokenSource())
                try { await Purgia.Core.SystemTools.Leftovers.RemoveAsync(both, new PathFilter([]), l => { if (l.EndsWith("Second")) stop.Cancel(); }, stop.Token, WipeMethods.Get("nist"), part); }
                catch (OperationCanceledException) { }
            Check(part.Removed == 1 && part.Gone.SetEquals(both[..1]) && Directory.Exists(both[1].Path), "uninstall: a cancelled removal knows what is already gone");

            // .lnk with LinkInfo (local base path + suffix)
            var target = @"C:\Apps\Tool\tool.exe";
            var li = new List<byte>();
            void U32(List<byte> b, uint v) => b.AddRange(BitConverter.GetBytes(v));
            var basePath = System.Text.Encoding.Latin1.GetBytes(target + "\0");
            U32(li, (uint)(0x1C + basePath.Length + 1)); U32(li, 0x1C); U32(li, 1); U32(li, 0x1C); U32(li, 0x1C); U32(li, 0); U32(li, (uint)(0x1C + basePath.Length));
            li.AddRange(basePath); li.Add(0);
            var lnk = new byte[0x4C]; BitConverter.GetBytes(0x4Cu).CopyTo(lnk, 0); BitConverter.GetBytes(0x2u).CopyTo(lnk, 0x14);
            Check(Purgia.Core.SystemTools.Leftovers.ShortcutTarget(lnk.Concat(li).ToArray()) == target
                  && Purgia.Core.SystemTools.Leftovers.ShortcutTarget(new byte[10]) is null,
                "uninstall: shortcut target read from the .lnk file");
            byte[] Link(string path, int codePage)
            {
                System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
                var name = System.Text.Encoding.GetEncoding(codePage).GetBytes(path + "\0");
                var info = new List<byte>();
                U32(info, (uint)(0x1C + name.Length + 1)); U32(info, 0x1C); U32(info, 1); U32(info, 0x1C); U32(info, 0x1C); U32(info, 0); U32(info, (uint)(0x1C + name.Length));
                info.AddRange(name); info.Add(0);
                return lnk.Concat(info).ToArray();
            }
            var accented = @"C:\Users\Ľubo\Môj program\štart.exe";
            var central = Link(accented, 1250);
            Check(Purgia.Core.SystemTools.Leftovers.ShortcutTarget(central, System.Text.Encoding.GetEncoding(1250)) == accented
                  && Purgia.Core.SystemTools.Leftovers.ShortcutTarget(Link(@"C:\Users\?ubo\x.exe", 1250)) is null,
                "uninstall: shortcut to a path with accents, and one whose path was not kept whole");
            var gone = Path.Combine(ur, "gone");
            Directory.CreateDirectory(gone);
            bool here = !Purgia.Core.SystemTools.Leftovers.IsGone(gone);
            Directory.Delete(gone);
            Check(here && Purgia.Core.SystemTools.Leftovers.IsGone(gone) && Purgia.Core.SystemTools.Leftovers.IsGone(Path.Combine(gone, "deeper", "x.exe"))
                  && (!OperatingSystem.IsWindows() || !Purgia.Core.SystemTools.Leftovers.IsGone(@"\\nowhere\share\x.exe")),
                "uninstall: only what is surely deleted counts as gone");

            var fooview = new Purgia.Core.SystemTools.LeftoverTarget { Name = "Fooview" };
            Purgia.Core.SystemTools.LeftoverConfidence Service(string name, string image) =>
                Purgia.Core.SystemTools.Leftovers.TracedService(fooview, new() { Kind = Purgia.Core.SystemTools.LeftoverKind.Service, Path = name }, image).Confidence;
            Check(Service("FooviewSvc", "\"C:\\Tools\\foo.exe\" -s") == Purgia.Core.SystemTools.LeftoverConfidence.High
                  && Service("Vivaldi", @"C:\Tools\v.exe") == Purgia.Core.SystemTools.LeftoverConfidence.Medium
                  && Service("FooviewDrv", @"\SystemRoot\System32\drivers\foo.sys") == Purgia.Core.SystemTools.LeftoverConfidence.Medium
                  && Service("FooviewDrv", @"system32\drivers\foo.sys") == Purgia.Core.SystemTools.LeftoverConfidence.Medium,
                "uninstall: tracked services are offered, those with a file in Windows not ticked");
            var notepad = Purgia.Core.SystemTools.Leftovers.NameKeys("Notepad++ (64-bit x64)", "Notepad++ Team");
            Check(!Purgia.Core.SystemTools.Leftovers.IsNamedLike("Notepad", notepad, true, "Notepad++ Team") && Purgia.Core.SystemTools.Leftovers.IsNamedLike("Notepad++", notepad, false, "Notepad++ Team")
                  && Purgia.Core.SystemTools.Leftovers.IsNamedLike("Teams", ["teams"], true, "Microsoft Corporation"),
                "uninstall: settings of Windows are not leftovers of a program with a similar name");

            var before = new Purgia.Core.SystemTools.InstallTracer.Snapshot();
            var after = new Purgia.Core.SystemTools.InstallTracer.Snapshot();
            foreach (var f in new[] { @"C:\PF\Old", @"C:\PF\Vendor" }) { before.Folders.Add(f); after.Folders.Add(f); }
            foreach (var f in new[] { @"C:\PF\New", @"C:\PF\New\sub", @"C:\PF\Vendor\App" }) after.Folders.Add(f);
            after.Files.Add(@"C:\Desk\App.lnk"); after.Files.Add(@"C:\PF\New\x.lnk");
            before.Keys.Add(@"HKCU\Software\Vendor"); after.Keys.Add(@"HKCU\Software\Vendor"); after.Keys.Add(@"HKCU\Software\Vendor\App"); after.Keys.Add(@"HKCU\Software\Vendor\App\Sub");
            after.Values.Add(@"HKCU\Run|AppTray"); after.Services.Add("AppSvc"); after.Tasks.Add(@"\AppUpdate");
            after.UninstallKeys.Add(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\App");
            var tr = Purgia.Core.SystemTools.InstallTracer.Diff(before, after, "App", "setup.exe");
            var painter = new Purgia.Core.SystemTools.LeftoverTarget { Name = "Painter 5", Publisher = "Brushworks s.r.o." };
            bool Sure(string path, string? value = null) => Purgia.Core.SystemTools.Leftovers.TraceConfidence(painter, path, value) == Purgia.Core.SystemTools.LeftoverConfidence.High;
            Check(Sure(@"C:\PF\Brushworks\Core") && Sure(@"C:\Desk\Painter.lnk") && Sure(@"HKCU\Software\Run", "PainterTray") && !Sure(@"C:\PF\Vivaldi") && !Sure(@"\VivaldiUpdate"),
                "uninstall: what another program added during a tracked install is not ticked");
            Check(tr.Count(Purgia.Core.SystemTools.LeftoverKind.Folder) == 2 && tr.Items.Any(x => x.Path == @"C:\PF\Vendor\App")
                  && tr.Count(Purgia.Core.SystemTools.LeftoverKind.File) == 1 && tr.Count(Purgia.Core.SystemTools.LeftoverKind.RegistryKey) == 1
                  && tr.Items.Any(x => x.Kind == Purgia.Core.SystemTools.LeftoverKind.RegistryValue && x.ValueName == "AppTray")
                  && tr.Count(Purgia.Core.SystemTools.LeftoverKind.Service) == 1 && tr.Count(Purgia.Core.SystemTools.LeftoverKind.Task) == 1 && tr.UninstallKeys.Count == 1,
                "uninstall: install tracking keeps only what is new (top-most folders and keys)");

            var msi = new Purgia.Core.SystemTools.InstalledApp { Name = "M", IsMsi = true, UninstallString = "MsiExec.exe /X{11111111-2222-3333-4444-555555555555}",
                KeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{11111111-2222-3333-4444-555555555555}" };
            var nsis = new Purgia.Core.SystemTools.InstalledApp { Name = "N", UninstallString = "\"" + Path.Combine(ur, "missing", "uninst.exe") + "\"" };
            Check(Purgia.Core.SystemTools.AppUninstaller.QuietCommand(msi) == "msiexec.exe /x {11111111-2222-3333-4444-555555555555} /qb /norestart"
                  && Purgia.Core.SystemTools.AppUninstaller.QuietCommand(nsis) is null && nsis.UninstallerMissing && !msi.UninstallerMissing
                  && Purgia.Core.SystemTools.AppUninstaller.IsSetupProcessName("Au_") && Purgia.Core.SystemTools.AppUninstaller.IsSetupProcessName("_iu14D2N")
                  && Purgia.Core.SystemTools.AppUninstaller.IsSetupProcessName("unins000") && !Purgia.Core.SystemTools.AppUninstaller.IsSetupProcessName("explorer")
                  && !Purgia.Core.SystemTools.AppUninstaller.IsSetupProcessName("msiexec"),
                "uninstall: silent command, missing uninstaller, waiting for setup helpers");
        }
    }

    public static void Extras()
    {
        {
            var apps = new List<Purgia.Core.SystemTools.InstalledApp>
            {
                new() { Name = "Visual Studio Code", Publisher = "Microsoft Corporation", InstallLocation = @"C:\Users\u\AppData\Local\Programs\Microsoft VS Code\" },
                new() { Name = "7-Zip 23.01 (x64)", Publisher = "Igor Pavlov", InstallLocation = @"C:\Program Files\7-Zip\", DisplayIcon = @"C:\Program Files\7-Zip\7zFM.exe" },
            };
            var known = Purgia.Core.SystemTools.Leftovers.KnownNames(apps);
            Check(Purgia.Core.SystemTools.Leftovers.IsKnownName("Code", known) && Purgia.Core.SystemTools.Leftovers.IsKnownName("7-Zip", known)
                  && Purgia.Core.SystemTools.Leftovers.IsKnownName("Microsoft VS Code", known) && Purgia.Core.SystemTools.Leftovers.IsKnownName("Igor Pavlov", known)
                  && Purgia.Core.SystemTools.Leftovers.IsKnownName("WindowsPowerShell", known) && Purgia.Core.SystemTools.Leftovers.IsKnownName("NVIDIA Corporation", known)
                  && !Purgia.Core.SystemTools.Leftovers.IsKnownName("OldGame Studio", known) && !Purgia.Core.SystemTools.Leftovers.IsKnownName("Fooview", known),
                "old leftovers: names of installed programs, publishers and Windows are known");

            var orr = Path.Combine(Root, "oldleft");
            var opf = Path.Combine(orr, "PF"); var oad = Path.Combine(orr, "AD");
            foreach (var d in new[] { Path.Combine(opf, "Fooview"), Path.Combine(opf, "Barplayer", "bin"), Path.Combine(opf, "Emptyapp"), Path.Combine(opf, "7-Zip"),
                                      Path.Combine(oad, "Fooview"), Path.Combine(oad, "Activeapp"), Path.Combine(oad, "Code") })
                Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(opf, "Fooview", "settings.ini"), "x");
            File.WriteAllText(Path.Combine(opf, "Barplayer", "bin", "bar.exe"), "MZ");
            var oldFile = Path.Combine(oad, "Fooview", "data.db"); File.WriteAllText(oldFile, "oldF");
            File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-400));
            File.WriteAllText(Path.Combine(oad, "Activeapp", "now.db"), "new");
            File.WriteAllText(Path.Combine(oad, "Code", "oldF.json"), "x"); File.SetLastWriteTimeUtc(Path.Combine(oad, "Code", "oldF.json"), DateTime.UtcNow.AddDays(-400));
            var oroots = new[] { new Purgia.Core.SystemTools.Leftovers.Root(opf, true), new Purgia.Core.SystemTools.Leftovers.Root(oad, false) };
            var oldF = Purgia.Core.SystemTools.Leftovers.FindOldFolders(oroots, known, Array.Empty<string>(), TimeSpan.FromDays(180), DateTime.UtcNow);
            string OP(string p) => Purgia.Core.IO.PathSafety.Normalize(p);
            Check(oldF.Count == 3
                  && oldF.Any(l => l.Path == OP(Path.Combine(opf, "Emptyapp")) && l.Confidence == Purgia.Core.SystemTools.LeftoverConfidence.High)
                  && oldF.Any(l => l.Path == OP(Path.Combine(opf, "Fooview")) && l.Confidence == Purgia.Core.SystemTools.LeftoverConfidence.Medium)
                  && oldF.Any(l => l.Path == OP(Path.Combine(oad, "Fooview")))
                  && !oldF.Any(l => l.Path.Contains("Barplayer") || l.Path.Contains("Activeapp") || l.Path.EndsWith("Code") || l.Path.EndsWith("7-Zip")),
                "old leftovers: exe-less and empty program folders, long unused data; portable, active and installed ones kept");

            var fpf = Path.Combine(Root, "ownerPF");
            var ownApps = new List<Purgia.Core.SystemTools.InstalledApp>
            {
                new() { Name = "Zipper", InstallLocation = Path.Combine(fpf, "Zipper") },
                new() { Name = "Viewer", DisplayIcon = Path.Combine(fpf, "Viewer", "bin", "view.exe") + ",0" },
                new() { Name = "Broken", InstallLocation = fpf },
            };
            var owner = Purgia.Core.SystemTools.AppUninstaller.FindOwner(ownApps, Path.Combine(fpf, "Zipper", "zg.exe"), new[] { fpf });
            var owner2 = Purgia.Core.SystemTools.AppUninstaller.FindOwner(ownApps, Path.Combine(fpf, "Viewer", "bin", "helper.exe"), new[] { fpf });
            var none = Purgia.Core.SystemTools.AppUninstaller.FindOwner(ownApps, Path.Combine(fpf, "Other", "x.exe"), new[] { fpf });
            Check(owner?.Name == "Zipper" && owner2?.Name == "Viewer" && none is null, "context menu: program found from its exe (never from a root folder)");

            // Chromium profile with one store extension (localized name) and one sideloaded all-sites extension, plus a component
            var cud = Path.Combine(Root, "chromium", "User Data", "Default");
            string Ext(string id, string ver, string manifest)
            {
                var d = Path.Combine(cud, "Extensions", id, ver);
                Directory.CreateDirectory(d);
                File.WriteAllText(Path.Combine(d, "manifest.json"), manifest);
                return d;
            }
            var a = new string('a', 32); var b = new string('b', 32); var c = new string('c', 32);
            var ad1 = Ext(a, "1.2_0", """{"name":"__MSG_appName__","version":"1.2","default_locale":"en","update_url":"https://clients2.google.com/service/update2/crx","permissions":["storage"]}""");
            Directory.CreateDirectory(Path.Combine(ad1, "_locales", "en"));
            File.WriteAllText(Path.Combine(ad1, "_locales", "en", "messages.json"), """{"appName":{"message":"Nice Helper"}}""");
            Ext(b, "0.9_0", """{"name":"Coupon Finder","version":"0.9","host_permissions":["<all_urls>"]}""");
            Ext(c, "1.0", """{"name":"Hidden Component","version":"1.0"}""");
            var unpacked = Path.Combine(Root, "chromium", "my extension");
            Directory.CreateDirectory(unpacked);
            File.WriteAllText(Path.Combine(unpacked, "manifest.json"), """{"name":"From a folder","version":"2","update_url":"https://clients2.google.com/service/update2/crx"}""");
            File.WriteAllText(Path.Combine(cud, "Preferences"), """{"profile":{"name":"Work"},"extensions":{"settings":{"BBB":{"state":0,"location":4},"CCC":{"location":5},"DDD":{"location":4,"path":DIR},"EEE":{"location":4,"path":"gone"}}}}"""
                .Replace("BBB", b).Replace("CCC", c).Replace("DDD", new string('d', 32)).Replace("EEE", new string('e', 32)).Replace("DIR", System.Text.Json.JsonSerializer.Serialize(unpacked)));
            var exts = Purgia.Core.SystemTools.BrowserExtensions.ReadChromiumProfile(new("Chrome", Path.GetDirectoryName(cud)!, "", "chrome"), cud);
            Check(exts.Count == 3 && exts.Any(e => e.Name == "From a folder" && e.OutsideStore && e.Folder == unpacked) && exts.Any(e => e.Name == "Nice Helper" && e.Enabled && !e.OutsideStore && !e.AllSites && e.Profile == "Work")
                  && exts.Any(e => e.Name == "Coupon Finder" && !e.Enabled && e.OutsideStore && e.AllSites && e.PageUrl == $"chrome://extensions/?id={b}"),
                "browser extensions: Chromium names, state, store origin and all-sites access, loaded from a folder; components hidden");

            var ffp = Path.Combine(Root, "ff", "abcd.default-release");
            Directory.CreateDirectory(ffp);
            var xpi = Path.Combine(ffp, "extensions", "x@y.xpi"); Directory.CreateDirectory(Path.GetDirectoryName(xpi)!); File.WriteAllBytes(xpi, new byte[77]);
            File.WriteAllText(Path.Combine(ffp, "extensions.json"), """
                {"addons":[{"id":"x@y","type":"extension","location":"app-profile","version":"3.1","active":true,"signedState":2,"path":XPI,
                  "defaultLocale":{"name":"Tab Saver"},"userPermissions":{"origins":["<all_urls>"]}},
                 {"id":"sys@mozilla","type":"extension","location":"app-system-defaults","version":"1"}]}
                """.Replace("XPI", System.Text.Json.JsonSerializer.Serialize(xpi)));
            var ffx = Purgia.Core.SystemTools.BrowserExtensions.ReadFirefoxProfile(ffp, "");
            Check(ffx.Count == 1 && ffx[0].Name == "Tab Saver" && ffx[0].AllSites && !ffx[0].OutsideStore && ffx[0].Size == 77 && ffx[0].Profile == "default-release",
                "browser extensions: Firefox user add-ons, system add-ons hidden");
        }
    }
}
