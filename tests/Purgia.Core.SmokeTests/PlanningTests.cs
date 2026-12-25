using Purgia.Core.Analysis;
using Purgia.Core.Cleaning;
using static TestKit;

static class PlanningTests
{
    public static void FreeUpSpace()
    {
        Console.WriteLine("Free up space:");
        {
            const long G = 1L << 30;
            PlanStep S(string id, PlanRisk risk, long gb, bool back = false) => new(id, risk, PlanAction.Clean, id, "", gb * G) { ComesBack = back };
            var all = new[] { S("old", PlanRisk.Decide, 50), S("bin", PlanRisk.Review, 8), S("back", PlanRisk.Safe, 9, true), S("dl", PlanRisk.Review, 3), S("cache", PlanRisk.Safe, 4) };
            string Needed(long gb) => string.Join(",", SpacePlan.Build(all, gb * G) is var r ? r.Steps.Where(s => r.Needed.Contains(s.Id)).Select(s => s.Id) : []);
            Check(string.Join(",", SpacePlan.Build(all, G).Steps.Select(s => s.Id)) == "cache,back,bin,dl,old", "plan: safest first, returning caches after the lasting ones");
            Check(Needed(3) == "cache" && Needed(10) == "cache,back" && Needed(20) == "cache,back,bin" && Needed(24) == "cache,back,bin,dl" && Needed(30).EndsWith("old"),
                  "plan: no riskier step while a safer one is enough");
            var same = new[] { S("a", PlanRisk.Review, 5), S("b", PlanRisk.Review, 4), S("c", PlanRisk.Review, 2) };
            Check(SpacePlan.Build(same, 6 * G).Needed.SetEquals(new[] { "a", "b" }) && SpacePlan.Build(same, 100 * G) is { Missing: var miss } && miss == 89 * G, "plan: what is missing to the goal");
            Check(SpacePlan.SuggestGb(500 * G, 20 * G) == 55 && SpacePlan.SuggestGb(500 * G, 400 * G) == 5 && SpacePlan.SuggestGb(8000 * G, 0) == 200, "plan: suggested goal");

            var years = DateTime.UtcNow.AddDays(-400);
            Mk(P("fs", "movie.MKV"), 5000, years); Mk(P("fs", "new.mkv"), 5000); Mk(P("fs", "small.mkv"), 10, years); Mk(P("fs", "data.db"), 5000, years);
            Mk(P("fs", "steamapps", "common", "game", "intro.mp4"), 5000, years); Mk(P("fs", "keep", "a.iso"), 5000, years); Mk(P("fs", "dl", "setup.exe"), 5000, years);
            var forgotten = SpacePlan.ForgottenFiles(P("fs"), DateTime.UtcNow, new[] { P("fs", "keep") }, new HashSet<string> { P("fs", "dl", "setup.exe") }, new(), default, 1000);
            Check(forgotten.Select(x => x.Name).SequenceEqual(new[] { "movie.MKV" }), "plan: old videos and archives, no games, exclusions or files counted before");

            Mk(P("plan", "cache", "x"), 60 << 20, old);
            var planCat = new CleanCategory { Id = "p1", Group = CleanGroup.Custom, Name = "Cache", Targets = { new CleanTarget { Directory = P("plan", "cache") } } };
            var warned = new CleanCategory { Id = "p2", Group = CleanGroup.Privacy, Name = "History", Warning = "!", Targets = { new CleanTarget { Directory = P("plan", "cache") } } };
            List<PlanStep> Plan(Dictionary<string, bool> sel, AdvisorMemory mem) =>
                SpacePlan.Find(Root, 1, new CleanOptions(), sel, new[] { planCat, warned }, mem, () => [], false, new(), default);
            var comesBack = new AdvisorMemory();
            comesBack.Categories["p1"] = new CategoryMemory { CameBack = true, CameBackDays = 2, OutcomeUtc = DateTime.UtcNow };
            Check(Plan(new(), new()).Single() is { Id: "cache", Bytes: 60 << 20, Categories.Count: 1 } && Plan(new() { ["p1"] = false }, new()).Count == 0
                  && Plan(new(), comesBack).Single() is { ComesBack: true }, "plan: only safe ticked categories, returning ones apart");
        }
    }

    public static void Recommendations()
    {
        Console.WriteLine("Recommendations:");
        {
            const long gb = 1L << 30;
            var adv0 = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
            var ok = new AdviceInputs { SystemTotalBytes = 500 * gb, SystemFreeBytes = 250 * gb, WorstDiskLevel = 0, StartupEnabled = 4, Elevated = true };

            Check(Advisor.Evaluate(ok, new(), adv0) is { Items.Count: 0, Hidden: 0, Note: "" }, "healthy PC -> nothing to do");
            Check(Advisor.Evaluate(new AdviceInputs(), new(), adv0).Items.Count == 0, "nothing measured -> no made-up advice");

            // learning how fast a cache comes back
            var mem = new AdvisorMemory();
            mem.RecordClean("teams", 6 * gb, 6 * gb, adv0);
            Check(!mem.Observe("teams", 2 * gb, adv0.AddDays(2)) && mem.CameBackIn("teams", adv0.AddDays(2)) is null, "a third back after two days -> too early to say");
            Check(mem.Observe("teams", 5 * gb, adv0.AddDays(5)) && mem.CameBackIn("teams", adv0.AddDays(5)) is 5, "back within a week -> learned");
            Check(mem.CameBackIn("teams", adv0.AddDays(5 + 91)) is null, "an old observation expires");
            mem.RecordClean("teams", 5 * gb, 5 * gb, adv0.AddDays(6));
            Check(mem.Observe("teams", gb, adv0.AddDays(16)) && mem.CameBackIn("teams", adv0.AddDays(16)) is null, "stays small after the next cleanup -> unlearned");
            mem.RecordClean("npm", 4 * gb, 4 * gb, adv0);
            Check(mem.Observe("npm", 4 * gb, adv0.AddDays(40)) && mem.CameBackIn("npm", adv0.AddDays(40)) is null, "full again after 40 unobserved days -> not called fast");
            mem.RecordClean("chrome", 3 * gb, gb, adv0);
            Check(!mem.Observe("chrome", 2 * gb, adv0.AddDays(1)), "files in use that stayed do not count as coming back");
            mem.RecordClean("tiny", 10 << 20, 10 << 20, adv0);
            Check(!mem.Categories.ContainsKey("tiny"), "tiny cleanups teach nothing");

            // what is counted in the recommendation
            var learned = new AdvisorMemory();
            learned.RecordClean("teams", 6 * gb, 6 * gb, adv0);
            learned.Observe("teams", 6 * gb, adv0.AddDays(3));
            var low = ok with
            {
                SystemFreeBytes = 40 * gb, DaysUntilFull = 9, BytesPerDay = -2.1 * gb, RecycleBinBytes = 2 * gb, Elevated = false,
                Junk = new AdviceJunk[] { new("teams", "Teams – cache", 6 * gb), new("temp", "Temp", 3 * gb), new("wu", "Windows Update", 4 * gb, NeedsAdmin: true) },
            };
            var lowRep = Advisor.Evaluate(low, learned, adv0.AddDays(4));
            Check(lowRep.Items[0] is { Id: "space", Severity: AdviceSeverity.Warning, Action: AdviceAction.Cleaner } sp && sp.Bytes == 5 * gb
                  && sp.Title.Contains("9 days") && sp.Reason.Contains("administrator") && lowRep.Note.Contains("Teams"),
                  "promises only what stays free and can be deleted; explains the rest");
            Check(Advisor.Evaluate(ok with { Junk = new AdviceJunk[] { new("teams", "Teams – cache", 6 * gb) } }, learned, adv0.AddDays(4)) is { Items.Count: 0, Note.Length: > 0 },
                  "only a cache that comes back -> cleaning is not recommended");
            Check(Advisor.Evaluate(ok with { SystemFreeBytes = 20 * gb }, new(), adv0).Items[0] is { Action: AdviceAction.Analyzer, Target: "C:\\" }, "full drive without junk -> analyzer");

            // one card: the score and the stepsV must never contradict each otherV
            int combosV = 0, wrongV = 0;
            foreach (var freeV in new long[] { 10, 40, 80, 250 })
            foreach (var fullV in new double?[] { null, 3, 20, 90 })
            foreach (var junkGb in new long[] { 0, 2, 8 })
            foreach (var fastV in new[] { false, true })
            foreach (var stV in new int?[] { null, 8, 9, 20 })
            foreach (var diskV in new int?[] { null, 0, 1, 2 })
            foreach (var appsV in new int?[] { null, 2, 3, 11 })
            foreach (var otherV in new[] { Array.Empty<string>(), new[] { "D:" } })
            {
                var inpV = new AdviceInputs
                {
                    SystemTotalBytes = 500 * gb, SystemFreeBytes = freeV * gb, DaysUntilFull = fullV, BytesPerDay = fullV is null ? null : -gb, StartupEnabled = stV,
                    WorstDiskLevel = diskV, OutdatedApps = appsV, OtherLowDrives = otherV, Junk = new AdviceJunk[] { new(fastV ? "teams" : "temp", "X", junkGb * gb) },
                };
                var stepsV = Advisor.Evaluate(inpV, learned, adv0.AddDays(4)).Items;
                var healthV = HealthScore.Evaluate(inpV, learned, adv0.AddDays(4));
                combosV++;
                if ((healthV.Score < 100) != (stepsV.Count > 0) || healthV.Items.Any(x => x.Level is HealthLevel.Warning or HealthLevel.Bad) != (stepsV.Count > 0)) wrongV++;
            }
            Check(wrongV == 0, $"score below 100 exactly when a step is recommended ({combosV} states, {wrongV} contradictions)");

            // feedback
            var fb = new AdvisorMemory();
            var many = ok with { StartupEnabled = 12, OutdatedApps = 5 };
            Check(Advisor.Evaluate(many, fb, adv0).Items.Select(a => a.Id).SequenceEqual(new[] { "startup", "updates" }), "order by priority");
            fb.Dismiss("startup", AdviceSeverity.Info, adv0);
            Check(Advisor.Evaluate(many, fb, adv0.AddDays(6)) is { Hidden: 1, Items: [{ Id: "updates" }] }, "Not now hides for a week");
            Check(Advisor.Evaluate(many, fb, adv0.AddDays(8)).Items.Select(a => a.Id).SequenceEqual(new[] { "updates", "startup" }), "then it returns lower");
            Check(Advisor.Evaluate(many with { StartupEnabled = 20 }, fb, adv0.AddDays(1)).Items[0].Id == "startup", "a problem that got worse is shown again early");
            fb.Dismiss("startup", AdviceSeverity.Info, adv0.AddDays(8));
            Check(fb.IsHidden("startup", AdviceSeverity.Info, adv0.AddDays(30)) && !fb.IsHidden("startup", AdviceSeverity.Info, adv0.AddDays(39)), "the second time for a month");
            fb.Accept("startup");
            Check(!fb.IsHidden("startup", AdviceSeverity.Info, adv0.AddDays(9)) && Advisor.Evaluate(many, fb, adv0.AddDays(9)).Items[0].Id == "startup", "accepting brings it back up");
            for (int rep = 0; rep < 5; rep++) fb.Dismiss("disk", AdviceSeverity.Critical, adv0);
            Check(Advisor.Evaluate(many with { WorstDiskLevel = 2, SystemFreeBytes = gb }, fb, adv0).Items[0] is { Id: "disk", CanDismiss: false }, "a failing disk cannot be silenced and comes first");

            // real cleanup -> file on disk
            var oldPath = AdvisorStore.FilePath;
            AdvisorStore.FilePath = P("advisor", "advisor.json");
            CleanEngine.Cleaned += AdvisorStore.OnCleaned;
            try
            {
                Mk(P("advcache", "big.bin"), 101 << 20);
                var cat = new CleanCategory { Id = "adv", Group = CleanGroup.Apps, Name = "Adv", Targets = { new CleanTarget { Directory = P("advcache") } } };
                CleanEngine.Clean(CleanEngine.Scan(cat, new()), new());
                Check(AdvisorStore.Load().Categories.TryGetValue("adv", out var cm) && cm.FreedBytes == 101L << 20 && cm.CleanedUtc is not null, "a cleanup is remembered in advisor.json");
                Mk(P("advcache", "big.bin"), 101 << 20);
                AdvisorStore.Observe(new[] { ("adv", CleanEngine.Scan(cat, new()).TotalBytes) });
                Check(AdvisorStore.Load().CameBackIn("adv", DateTime.UtcNow) is not null, "the next analysis notices it is back");
                Parallel.For(0, 20, rep => AdvisorStore.Update(m => m.Accept("x")));
                Check(AdvisorStore.Load().Feedback["x"].Accepted == 20, "parallel updates are not lost");
                File.WriteAllText(AdvisorStore.FilePath, "{broken");
                Check(AdvisorStore.Load().Categories.Count == 0, "a corrupted file starts again");
                AdvisorStore.Forget();
                AdvisorStore.Learn = false;
                CleanEngine.Clean(CleanEngine.Scan(cat, new()), new());
                Check(!File.Exists(AdvisorStore.FilePath), "learning off -> nothing is written");
            }
            finally { AdvisorStore.Learn = true; CleanEngine.Cleaned -= AdvisorStore.OnCleaned; AdvisorStore.FilePath = oldPath; }
        }
    }
}
