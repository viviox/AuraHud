using System.Numerics;
using AuraHud;
using Newtonsoft.Json;

internal static class PvpTests
{
    internal static void Run(Action<bool, string> check, Func<string, AuraIO.Bundle> parse, Func<string, string> encode)
    {
        // Test mechanics only. Reuse the repository's Samurai constants and configurable timer;
        // the scopes, charge count and combinations below are fixtures, not game data.
        const uint job = SamuraiTracker.Job, action = SamuraiTracker.ChitenAction, status = SamuraiTracker.Chiten;
        const uint enemy = 100;
        float cd = new SamuraiConfig().ChitenSeconds;
        var buff = new PvpSkillRule("fixture.buff", job, [], [status], PvpObserve.Status, PvpCategory.Defense,
            cd, 1, 5, PvpScope.Nearby, true, false, "offline");
        var cast = buff with { RuleId = "fixture.cast", ObserveType = PvpObserve.Cast, ActionIds = [action],
            StatusIds = [], Scope = PvpScope.TargetOnly, DefaultInCc = false, DefaultInFl = true };
        var hits = cast with { RuleId = "fixture.effects", Charges = 2,
            ObserveType = PvpObserve.ActionResponse | PvpObserve.IncomingEffect };
        var single = hits with { RuleId = "fixture.single", Charges = 1 };
        var skills = new PvpSkillData([buff, cast, hits, single]);
        var c = new PvpConfig();
        const PvpMode cc = PvpMode.CrystallineConflict, fl = PvpMode.Frontline;
        check(!c.Enabled && c.ModeOverride == PvpPreviewMode.Auto, "PvP opt in");
        check(skills.ForJob(job).Length == 4 && skills.ForJob(0).IsEmpty &&
            skills.Match(job, PvpObserve.Status, status).Length == 1 &&
            skills.Match(job, PvpObserve.ActionResponse, action)[0] == hits &&
            skills.Match(job, PvpObserve.Cast, status).IsEmpty, "job and typed ID index");
        check(c.Allows(buff, cc, false) && !c.Allows(buff, fl, false) &&
            c.Allows(cast, fl, false) && !c.Allows(cast, cc, false), "CC and FL defaults");
        check(c.Allows(cast, PvpMode.RivalWings, false) && c.Allows(buff, PvpMode.WolvesDen, false) &&
            !c.Allows(buff, PvpMode.None, false), "preset families, unknown territory stays off");
        c.Overrides[buff.RuleId] = true;
        check(c.Allows(buff, fl, false) && !c.Allows(buff, fl, true) && !c.Allows(hits, fl, true),
            "override cannot cause duplicate Samurai warnings");
        c.FlPreset = false;
        check(!c.Allows(buff, fl, false) && c.Allows(buff, cc, false), "disabled preset wins");
        c.Overrides[buff.RuleId] = false;
        check(!c.Allows(buff, cc, false), "individual opt out");
        c.Overrides.Clear();
        c.CcPreset = false;
        check(!c.Allows(buff, cc, false), "CC off");
        c.CcPreset = c.FlPreset = true;
        check(c.Preview(fl) == fl && c.Preview(PvpMode.None) == cc, "auto preview");
        c.ModeOverride = PvpPreviewMode.FL;
        check(c.Preview(cc) == fl && c.Allows(buff, cc, false), "FL preview does not override live");
        c.ModeOverride = PvpPreviewMode.CC;
        check(c.Preview(fl) == cc && !c.Allows(buff, fl, false), "CC preview does not override live");
        c.NearbyDistance = 10;
        check(!c.InScope(cast, false, 1) && c.InScope(cast, true, 200) &&
            c.InScope(buff, false, 100) && !c.InScope(buff, false, 101), "target first and distance");
        c.NearbyLimit = 0;
        check(!c.InScope(buff, false, 1) && c.InScope(buff, true, 200), "hide nearby only");

        var relations = new PvpRelations();
        var identity = new PvpIdentity(job, enemy, 0);
        relations.Store(enemy, identity, 0, true);
        check(relations.TryGet(enemy, identity, .1f, out bool hostile) && hostile, "classification cached");
        check(!relations.TryGet(enemy, identity with { Job = 19 }, .2f, out _), "job invalidates relation");
        relations.Store(enemy, identity, 0, true);
        check(!relations.TryGet(enemy, identity with { Flags = 1 }, .2f, out _), "changed flags");
        relations.Store(enemy, identity, 0, false);
        check(!relations.TryGet(enemy, identity with { ObjectId = enemy + 1 }, .2f, out _), "new object");
        relations.Store(enemy, identity, 0, false);
        check(!relations.TryGet(enemy, identity, 1, out _), "relation expiry");
        relations.Store(enemy, identity, 0, true);
        relations.Retain([]);
        check(!relations.TryGet(enemy, identity, .2f, out _), "invalid entity removed");

        var t = new PvpTracker(skills);
        void Begin(float now, PvpSkillRule r)
        {
            t.BeginFrame(now, enemy);
            t.Track(enemy, enemy, "test", r);
        }
        PvpView End()
        {
            t.EndFrame(3);
            return t.Target!.Value;
        }
        void Buff() => t.Observe(enemy, job, PvpObserve.Status, status, 1.2f);
        void Hit(uint sequence) => t.Observe(enemy, job, PvpObserve.ActionResponse, action, sequence: sequence);
        void Incoming(uint sequence, bool continuous = true) =>
            t.Observe(enemy, job, PvpObserve.IncomingEffect, action, sequence: sequence, continuousRecipient: continuous);
        Begin(0, buff); Buff();
        check(End() is { State: PvpState.Active, Seconds: 2, Recharging: 0 }, "mid-buff baseline");
        Begin(1, buff);
        check(End().State == PvpState.Unknown, "lost status without start");
        Begin(2, buff); Buff(); Buff();
        check(End() is { State: PvpState.Active, Recharging: 1 }, "single rising edge");
        Begin(3, buff); Buff(); End();
        Begin(4, buff);
        check(End() is { State: PvpState.Estimated } v && v.Seconds == cd - 2, "status loss, no retrigger");
        Begin(cd + 2, buff);
        check(End().State == PvpState.Unknown, "expiry is unknown");
        Begin(0, cast);
        t.Observe(enemy, job, PvpObserve.Cast, action, 1.5f);
        t.Observe(enemy, job, PvpObserve.Cast, action, 1.5f);
        check(End() is { State: PvpState.Casting, Seconds: 2, Recharging: 0 }, "cast does not spend");
        Begin(1, cast);
        check(End().State == PvpState.Unknown, "interrupted cast");
        Begin(0, hits); Hit(10);
        check(End().State == PvpState.Unknown, "stale response baseline");
        Begin(1, hits); Hit(10); Incoming(10); Incoming(11, false);
        check(End().Recharging == 0, "old sequence and newly seen recipient");
        Begin(2, hits); Incoming(12, false); Hit(12); Incoming(12); Hit(12);
        check(End() is { Recharging: 1, State: PvpState.Estimated }, "one spend per global sequence");
        Begin(3, hits); Incoming(12); Hit(11); Hit(0);
        check(End().Recharging == 1, "old and zero sequences ignored");
        Begin(4, hits); Incoming(13);
        check(End() is { Recharging: 2 } two && two.Seconds == cd - 2, "two charges, first timer unchanged");
        Begin(2 + cd, hits);
        check(End() is { Recharging: 1 } one && one.Seconds == cd, "serial recovery");
        Begin(2 + 2 * cd, hits);
        check(End().State == PvpState.Unknown, "fully estimated never claims ready");
        Begin(3 * cd, hits); Hit(14); End();
        t.BeginFrame(3 * cd + 1, enemy); t.EndFrame(1);
        check(t.Target == null && t.Nearby.Count == 0, "dead or absent actor retired");
        Begin(3 * cd + 2, hits); Hit(14);
        check(End().State == PvpState.Unknown, "respawn silent baseline");
        Begin(3 * cd + 3, hits); Hit(15); End();
        t.BeginFrame(3 * cd + 4, enemy);
        foreach (var r in skills.ForJob(19)) t.Track(enemy, enemy, "changed", r);
        t.EndFrame(1);
        Begin(3 * cd + 5, hits);
        check(End().Recharging == 0, "job change discards previous timers");
        t.Clear();
        check(t.Target == null && t.Nearby.Count == 0, "territory reset");

        Begin(0, hits); End();
        Begin(1, hits); Hit(20); Incoming(20); Incoming(21); Hit(21);
        check(End().Recharging == 2, "two distinct sequences in one frame");
        Begin(2, hits); Hit(21); Incoming(20);
        check(End().Seconds == cd - 1, "late lower sequence cannot restart the timer");
        Begin(3, single); End();
        Begin(4, single); Hit(30); End();
        Begin(6, single); Hit(31);
        check(End().Seconds == cd, "early reuse replaces prior estimate");
        t.BeginFrame(7, enemy);
        t.Track(enemy, enemy + 1, "replacement", single);
        Hit(32);
        check(End().State == PvpState.Unknown, "object replacement resets history and response baseline");
        var high = buff with { RuleId = "fixture.high", Priority = buff.Priority + 1 };
        var list = new PvpTracker(new([buff, high]));
        list.BeginFrame(0, enemy);
        for (uint id = enemy; id < enemy + 5; id++)
        {
            list.Track(id, id, "test", buff);
            if (id == enemy + 4) list.Track(id, id, "test", high);
            list.Observe(id, job, PvpObserve.Status, status);
        }
        list.EndFrame(2);
        check(list.Target?.Entity == enemy && list.Nearby.Count == 2 &&
            list.Nearby[0].Rule == high && list.Nearby[1].Entity == enemy + 1, "priority, unique rows, target excluded and truncated");

        var cfg = new Configuration { Pvp = c };
        c.Enabled = true;
        c.NearbyLimit = 4;
        c.Overrides[cast.RuleId] = false;
        c.Layout(fl).FontSize = 24;
        c.Layout(cc).Offset = new(21, 33);
        var saved = new Configuration();
        parse(AuraIO.Export(cfg)).AppendTo(saved);
        check(saved.Pvp.Enabled && saved.Pvp.ModeOverride == PvpPreviewMode.CC &&
            saved.Pvp.NearbyLimit == 4 && !saved.Pvp.Overrides[cast.RuleId] &&
            saved.Pvp.Fl.FontSize == 24 && saved.Pvp.Cc.Offset.X == 21, "full PvP settings round trip");
        var existing = new Configuration { Auras = [new()] };
        parse(AuraIO.Export(cfg)).AppendTo(existing);
        check(!existing.Pvp.Enabled && parse(AuraIO.Export(cfg, [new Aura()])).Settings == null, "append and partial isolation");
        parse(encode("""{"Settings":{}}""")).AppendTo(saved);
        check(saved.Pvp.Enabled && !JsonConvert.DeserializeObject<Configuration>("{}")!.Pvp.Enabled, "old config and backup");
        var unsafeSettings = parse(encode("""{"Settings":{"Pvp":{"ModeOverride":99,"NearbyDistance":-1,"NearbyLimit":999,"Cc":null,"Fl":{"FontSize":99},"Overrides":{"bad/key":true}}}}"""));
        var safe = unsafeSettings.Settings!.Pvp!;
        check(safe.NearbyLimit == 10 && safe.NearbyDistance == 1 && safe.Cc != null && safe.Fl.FontSize == 36 &&
            safe.ModeOverride == PvpPreviewMode.Auto && safe.Overrides.Count == 0, "bounded import");

        var imported = parse(encode("""{"Settings":{"Pvp":{"RingLimit":999,"CenterLines":-1,"RangeCue":99,"EdgeHold":-1,"AlertSound":{"FilePath":"foreign.wav"}}}}""")).Settings!.Pvp!;
        check(imported is { RingLimit: 12, CenterLines: 1, RangeCue: PvpRangeCue.Off, EdgeHold: 0 } &&
            imported.AlertSound.FilePath == "", "range settings bounded and WAV path cleared");
        Catalog(check);
        check(imported.EnterRangeAlert && imported.DefenseOpacity == 1 && imported.HighlightStyle == PvpHighlightStyle.Glow,
            "legacy range settings default to text and glow");
        var bad = parse(encode("""{"Settings":{"Pvp":{"Defense":null,"DefenseOpacity":99,"HighlightStyle":99,"EnterRangeAlert":false}}}""")).Settings!.Pvp!;
        check(!bad.EnterRangeAlert && bad.Defense != null && bad.DefenseOpacity == 1 && bad.HighlightStyle == PvpHighlightStyle.Glow,
            "safe layout fallback and explicit text opt-out");
        DefenseAndHighlights(check);
        Alerts(check);
        Ranges(check, single);
    }

    private static void Catalog(Action<bool, string> check)
    {
        var skills = PvpSkillData.BuiltIn;
        var rules = skills.Rules;
        var settings = new PvpConfig { Enabled = true };
        var lb = rules.Where(r => r.Category == PvpCategory.LB).ToArray();
        var jobs = lb.Select(r => r.JobId).ToHashSet();
        check(rules.Length == 75 && rules.Select(r => r.RuleId).Distinct().Count() == rules.Length,
            "unique CN catalog");
        check(lb.Length == 22 && jobs.SetEquals(JobData.Roster.Where(j => j.Abbr != "BLU").Select(j => j.Id)) &&
            skills.ForJob(0).IsEmpty && skills.ForJob(JobData.FindAbbr("BLU")!.Id).IsEmpty,
            "21 PvP jobs, including both Summoner choices, no catch-all");
        check(rules.All(r => settings.Allows(r, PvpMode.CrystallineConflict, false)),
            "CC full catalog");
        var fl = rules.Where(r => settings.Allows(r, PvpMode.Frontline, false)).ToArray();
        var expectedFl = ("adv.guard adv.purify adv.elixir adv.heal pld.lb war.lb war.stun drk.lb drk.pull gnb.lb " +
            "gnb.counter whm.lb whm.morph ast.lb sge.lb mnk.counter drg.lb nin.lb sam.lb sam.chiten rpr.lb " +
            "vpr.lb vpr.counter brd.lb dnc.lb dnc.dash smn.bahamut rdm.lb rdm.silence pct.lb").Split(' ');
        check(fl.Length == 30 && expectedFl.ToHashSet().SetEquals(fl.Select(r => r.RuleId)) &&
            fl.Count(r => r.Scope == PvpScope.Nearby) == 20 &&
            fl.Where(r => r.Category == PvpCategory.LB).All(r => r.Scope == PvpScope.Nearby), "FL curated set");
        check(rules.Where(r => r.SamuraiHandled).Select(r => r.RuleId).ToHashSet().SetEquals(["sam.lb", "sam.chiten"]) &&
            rules.Count(r => settings.Allows(r, PvpMode.CrystallineConflict, true)) == 73 &&
            fl.Count(r => settings.Allows(r, PvpMode.Frontline, true)) == 28, "only Samurai overlaps suppressed");
        settings.Overrides["sam.chiten"] = true;
        check(!settings.Allows(rules.Single(r => r.RuleId == "sam.chiten"), PvpMode.Frontline, true),
            "manual override cannot double Samurai text or audio");
        var common = rules.Where(r => r.JobId == 0).ToArray();
        check(common.Length == 5 && common.All(r => r.Scope == PvpScope.TargetOnly && r.RuleId.StartsWith("adv.")),
            "common actions target only");
        foreach (var r in rules)
        {
            check((r.JobId == 0 || jobs.Contains(r.JobId)) && r.Source is { } src &&
                r.ActionIds is [> 0] && src.ActionId == r.ActionIds[0] &&
                r.Charges == Math.Max(1, src.MaxCharges) && r.StatusIds.All(id => id > 0) &&
                r.ObserveType.HasFlag(PvpObserve.Status) == (r.StatusIds.Length > 0) &&
                r.ObserveType.HasFlag(PvpObserve.Cast) == (src.Cast100ms > 0) &&
                (!r.ObserveType.HasFlag(PvpObserve.IncomingEffect) || r.ObserveType.HasFlag(PvpObserve.ActionResponse)) &&
                (r.Category == PvpCategory.LB ? r.CooldownSeconds > src.Recast100ms / 10f :
                    r.ObserveType == PvpObserve.Status ? r.CooldownSeconds == null : r.CooldownSeconds == src.Recast100ms / 10f),
                "typed CN rule " + r.RuleId);
        }
        foreach (var job in jobs)
        {
            var dispatch = new HashSet<(PvpObserve, uint)>();
            var indexed = skills.ForJob(job).ToArray();
            check(indexed.All(r => r.JobId == job) && common.All(c => indexed.Any(r => r.RuleId == c.RuleId)),
                "resolved common job " + job);
            foreach (var r in indexed)
            foreach (var type in Enum.GetValues<PvpObserve>())
            {
                if ((r.ObserveType & type) == 0) continue;
                foreach (uint id in type == PvpObserve.Status ? r.StatusIds : r.ActionIds)
                    check(dispatch.Add((type, id)) && skills.Match(job, type, id) is [var match] && match == r,
                        "unique typed dispatch " + r.RuleId);
            }
        }

        var dance = rules.Single(r => r.RuleId == "dnc.lb");
        var dash = rules.Single(r => r.RuleId == "dnc.dash");
        var spec = dance.ThreatRange!;
        check(dance.JobId == JobData.FindAbbr("DNC")!.Id && dance.ActionIds is [29432] &&
            dance.Source is { Range: 0, EffectRange: 15, Recast100ms: 100 } && dance.CooldownSeconds == 90 &&
            dance.StatusIds.Length == 0 && dance.AlertSeverity == null && settings.RangeCue == PvpRangeCue.Off &&
            spec is { BaseRadiusYalms: 15, DashDistanceYalms: 10, IncludeDash: true, ShowWhenLbUnknown: true,
                RequireLbAvailable: true } && settings.EnterRangeAlert, "DNC tooltip charge and text-only default");
        check(dash.Source is { ActionId: 29430, Range: 0, EffectRange: 0, MaxCharges: 4, Recast100ms: 100 } &&
            dash.StatusIds is [2048] && dash.Charges == 4 && dash.CooldownSeconds == 10, "dash distance comes from text");
        var edge = PvpWorld.From(Vector3.Zero, 0, Vector3.UnitZ * 25, 0);
        check(edge.InRange(spec, PvpLbState.Unknown, settings, out float radius) && radius == 25 &&
            !(edge with { Distance = MathF.BitIncrement(radius) }).InRange(spec, PvpLbState.ConfirmedReady, settings, out _),
            "one possible dash, not four");
        var tracker = new PvpTracker(skills);
        const uint actor = 100;
        void Frame(float now, uint seq = 0)
        {
            tracker.BeginFrame(now, actor);
            tracker.Track(actor, actor, "DNC", dance, edge);
            if (seq != 0)
            {
                tracker.Observe(actor, dance.JobId, PvpObserve.ActionResponse, dance.ActionIds[0], sequence: seq);
                tracker.Observe(actor, dance.JobId, PvpObserve.IncomingEffect, dance.ActionIds[0], sequence: seq);
            }
            tracker.EndFrame(0, settings);
        }
        Frame(0, 1);
        check(tracker.Highlights.Single().Lb == PvpLbState.Unknown && tracker.Alerts.Count == 1, "DNC unknown entry text");
        settings.ShowWhenLbUnknown = false;
        Frame(1);
        check(tracker.Highlights.Count == 0 && tracker.Alerts.Count == 0, "DNC hide unknown");
        settings.ShowWhenLbUnknown = true;
        Frame(2, 2);
        check(tracker.Highlights.Count == 0 && tracker.Alerts.Count == 0 && tracker.Target is { Lb: PvpLbState.ConfirmedUnavailable, Seconds: 90 },
            "LB both paths consume once");
        Frame(12, 2);
        check(tracker.Highlights.Count == 0 && tracker.Target?.Seconds == 80, "recast expiry does not reset gauge");
        Frame(92);
        check(tracker.Highlights.Single().Lb == PvpLbState.Unknown, "tooltip expiry never confirms readiness");
        settings.LbEstimatePercent = 50;
        Frame(93, 3);
        check(tracker.Highlights.Count == 0 && tracker.Target?.Seconds == 45, "earlier estimated expiry");
        Frame(138);
        check(tracker.Highlights.Single().Lb == PvpLbState.Unknown, "short window expiry");
        settings.LbEstimatePercent = 0;
        Frame(139, 4);
        check(tracker.Highlights.Single().Lb == PvpLbState.Unknown &&
            tracker.Target is { Recent: true, State: PvpState.Unknown, Recharging: 0 },
            "disabled gauge timer retains actual use without claiming a cooldown");
        for (uint n = 0; n <= dash.Charges; n++)
        {
            tracker.BeginFrame(140 + n, actor);
            tracker.Track(actor, actor, "DNC", dash);
            tracker.Observe(actor, dash.JobId, PvpObserve.Status, dash.StatusIds[0], 1);
            tracker.Observe(actor, dash.JobId, PvpObserve.ActionResponse, dash.ActionIds[0], sequence: 10 + n);
            tracker.EndFrame(0, settings);
            check(tracker.Target?.Recharging == n, "DNC charge per response, no double count from status");
        }

        // A Frontline crowd with simultaneous real status observations and a higher-priority Samurai cue.
        var arbiter = new PvpAlertArbiter();
        settings.AlertSound.Source = SoundSource.Game;
        settings.CenterLines = 2;
        tracker.BeginFrame(200, 0);
        var crowd = fl.Where(r => r.Scope == PvpScope.Nearby && r.AlertSeverity.HasValue && r.StatusIds.Length > 0).ToArray();
        for (uint i = 0; i < 72; i++)
        {
            var r = crowd[i % crowd.Length];
            tracker.Track(actor + i, actor + i, "enemy", r);
            tracker.Observe(actor + i, r.JobId, PvpObserve.Status, r.StatusIds[0]);
        }
        tracker.EndFrame(settings.NearbyLimit, settings);
        arbiter.Begin(200);
        foreach (var (v, severity) in tracker.Alerts)
            arbiter.Submit(new(v.Rule.RuleId, v.Entity, severity, false, 0, v.Rule.Notes, true, settings.AlertSound));
        arbiter.Resolve(settings);
        check(tracker.Alerts.Count == 72 && tracker.Nearby.Count == settings.NearbyLimit &&
            arbiter.Lines.Count == 2 && arbiter.Lines.All(l => l.Count == 24) &&
            arbiter.Sound?.Severity == PvpSeverity.Critical, "72 observations grouped into bounded rows");
        arbiter.Played(settings);
        arbiter.Begin(200.1f);
        arbiter.SubmitSamurai(SamuraiView.Preview(SamuraiLevel.Lethal, true), new() { Enabled = true }, 0, "SAM", settings.AlertSound);
        arbiter.Resolve(settings);
        check(arbiter.Sound?.RuleId == "sam.lethal" && arbiter.Preempt, "Samurai takes priority over crowded FL cues");
        arbiter.Played(settings);
        arbiter.Begin(200.2f);
        arbiter.Submit(new(dance.RuleId, actor, PvpSeverity.Warning, true, 0, dance.Notes, true, settings.AlertSound));
        arbiter.Resolve(settings);
        check(arbiter.Sound == null, "range cue cannot override lethal cooldown");
    }

    private static void DefenseAndHighlights(Action<bool, string> check)
    {
        var skills = PvpSkillData.BuiltIn;
        foreach (var job in JobData.Roster)
        {
            var zh = PvpJobNames.Short(job.Id, true);
            check(zh.Length == 2 && zh.All(x => x is >= '一' and <= '鿿') &&
                PvpJobNames.Short(job.Id, false) == job.Abbr, "bilingual PvP job " + job.Abbr);
            foreach (var rule in skills.ForJob(job.Id))
            {
                var text = PvpJobNames.Alert(rule, rule.Notes, true);
                check(text.StartsWith(zh + " ") && !JobData.Roster.Any(j => text.Contains(j.Abbr)),
                    "Chinese alert and highlight " + rule.RuleId);
            }
        }

        var dance = skills.Rules.Single(x => x.RuleId == "dnc.lb");
        uint jobId = dance.JobId;
        var rules = skills.ForJob(jobId).ToArray();
        var guard = rules.Single(r => r.RuleId == "adv.guard");
        var purify = rules.Single(r => r.RuleId == "adv.purify");
        check(guard is { ActionIds: [29054], StatusIds.Length: 0, CooldownSeconds: 30 } &&
            purify is { ActionIds: [29056], StatusIds: [3248], CooldownSeconds: 4 } &&
            new[] { guard, purify }.All(r => r.DefenseSlot && r.ObserveType.HasFlag(PvpObserve.IncomingEffect)),
            "verified self action coverage without inferred Guard status");
        const uint actor = 100;
        var t = new PvpTracker(skills);
        var c = new PvpConfig { Enabled = true, NearbyLimit = 0, CenterLines = 1 };
        c.FlPreset = false;
        check(c.Allows(guard, PvpMode.Frontline, false) && c.Allows(purify, PvpMode.Frontline, true) &&
            !c.Allows(dance, PvpMode.Frontline, false) && !c.Allows(guard, PvpMode.None, false),
            "defense bar independent of alert presets within PvP only");
        c.FlPreset = true;
        void Begin(float now)
        {
            t.BeginFrame(now, actor);
            t.Track(actor, actor, "enemy", guard);
            t.Track(actor, actor, "enemy", purify);
        }
        Begin(0);
        t.Observe(actor, jobId, PvpObserve.ActionResponse, guard.ActionIds[0], sequence: 1);
        t.EndFrame(0, c);
        check(t.Defense is { Guard.State: PvpState.Unknown, Purify.State: PvpState.Unknown } &&
            t.Defense.Value.Guard.Format("生效中", "未知") == "未知", "first sight is not readiness");
        Begin(1);
        t.Observe(actor, jobId, PvpObserve.IncomingEffect, guard.ActionIds[0], sequence: 2, recipient: actor + 1);
        t.EndFrame(0, c);
        check(t.Defense?.Guard.State == PvpState.Unknown, "ignore foreign recipients for self skills");
        Begin(2);
        t.Observe(actor, jobId, PvpObserve.IncomingEffect, guard.ActionIds[0], sequence: 2, recipient: actor);
        t.Observe(actor, jobId, PvpObserve.Status, purify.StatusIds[0], 1);
        var world = PvpWorld.From(Vector3.Zero, 0, Vector3.UnitZ, 0);
        for (uint i = 0; i < 9; i++)
            t.Track(actor - i, actor - i, "enemy", dance, world, i == 0 ? PvpLbState.ConfirmedReady : PvpLbState.Unknown);
        t.EndFrame(0, c);
        var arb = new PvpAlertArbiter();
        arb.Begin(2);
        foreach (var (v, severity) in t.Alerts)
            arb.Submit(new(v.Rule.RuleId, v.Entity, severity, v.IsTarget, v.World.Distance,
                PvpJobNames.Alert(v.Rule, v.Rule.Notes, true), false, null));
        arb.Submit(new("extra", actor, PvpSeverity.Info, false, 0, "其他", false, null));
        arb.Resolve(c);
        check(t.Highlights.Count == 6 && t.Highlights[0].IsTarget && t.Highlights[0].World.Head.Y > world.Position.Y &&
            t.Alerts.Count == 9 && arb.Lines.Single().Label == "舞者 LB范围内 ×9" && arb.Sound == null &&
            t.Nearby.Count == 0, "group all entries independently of visible character cap");
        check(t.Defense is { Guard.State: PvpState.Estimated, Purify.State: PvpState.Active } bar &&
            bar.Guard.Format("生效中", "未知") == "≈CD 30s" && bar.Purify.Format("生效中", "未知") == "生效中 1s",
            "fixed slots with full center and hidden nearby rows");
        Begin(3);
        t.Observe(actor, jobId, PvpObserve.ActionResponse, guard.ActionIds[0], sequence: 2);
        t.EndFrame(0, c);
        check(t.Defense is { Guard.Seconds: 29, Purify.State: PvpState.Estimated, Purify.Seconds: 3 } && t.Target == null,
            "self effect deduplication and status-only fallback");
        Begin(6);
        t.Observe(actor, jobId, PvpObserve.ActionResponse, purify.ActionIds[0], sequence: 3);
        t.EndFrame(0, c);
        check(t.Defense is { Purify.State: PvpState.Estimated, Purify.Seconds: 4 }, "Purify response without buff");
        Begin(10);
        t.EndFrame(0, c);
        check(t.Defense?.Purify.State == PvpState.Unknown, "expired cooldown never implies ready");
        t.BeginFrame(11, actor);
        foreach (var r in skills.ForJob(SamuraiTracker.Job))
            if (r.DefenseSlot) t.Track(actor, actor, "enemy", r);
        t.EndFrame(0, c);
        check(t.Defense is { Job: SamuraiTracker.Job, Guard.State: PvpState.Unknown }, "job change clears defense history");
        t.BeginFrame(12, actor);
        t.EndFrame(0, c);
        check(t.Defense == null, "dead or invalid selection removes bar");
        Begin(12.1f);
        t.Observe(actor, jobId, PvpObserve.Status, purify.StatusIds[0], 1);
        t.EndFrame(0, c);
        check(t.Defense?.Purify.State == PvpState.Active, "verified status already active on first sight");
        Begin(12.2f);
        t.EndFrame(0, c);
        check(t.Defense?.Purify.State == PvpState.Unknown, "no invented CD from a pre-existing status");
        c.EnterRangeAlert = false;
        t.BeginFrame(13, actor);
        t.Track(actor, actor, "enemy", dance, world, PvpLbState.ConfirmedReady);
        t.EndFrame(0, c);
        check(t.Highlights.Count == 1 && t.Alerts.Count == 0, "optional silent highlight without entry text");
    }

    private static void Alerts(Action<bool, string> check)
    {
        var c = new PvpConfig { CenterLines = 2 };
        var s = new SamuraiConfig { Enabled = true, LethalSound = new() { Source = SoundSource.Game } };
        var sam = SamuraiView.Preview(SamuraiLevel.Lethal, true);
        var cues = new SamuraiCues();
        check(!PvpAlertArbiter.Coordinates(c, false, false) && cues.Enter(sam, s, 0) == s.LethalSound &&
            cues.Enter(sam, s, .1f) == null, "disabled coordinator keeps original Samurai transitions");
        c.Enabled = true;
        check(PvpAlertArbiter.Coordinates(c, false, false) && !PvpAlertArbiter.Coordinates(c, true, false) &&
            !PvpAlertArbiter.Coordinates(c, false, true), "live coordination only");
        var a = new PvpAlertArbiter();
        var low = new PvpAlert("near", 2, PvpSeverity.Warning, false, 1, "Nearby", true, s.LethalSound);
        var group = low with { EntityId = 3, Distance = 2, Target = true };
        var info = low with { RuleId = "other", Severity = PvpSeverity.Info };
        var critical = low with { RuleId = "urgent", Severity = PvpSeverity.Critical, Distance = 9 };
        void Frame(float now, params PvpAlert[] alerts)
        {
            a.Begin(now);
            foreach (var alert in alerts) a.Submit(alert);
            a.Resolve(c);
        }
        Frame(0, low, group, group, info, critical);
        check(a.Lines.Count == 2 && a.Lines[0].Alert.RuleId == "urgent" &&
            a.Lines[1] is { Count: 2, Alert.EntityId: 3 }, "severity, target, grouped distinct enemies and truncation");
        check(a.Edge?.RuleId == "urgent" && a.Sound?.RuleId == "urgent", "one edge and sound winner");
        a.Played(c);
        Frame(.1f, critical, low with { RuleId = "new" });
        check(a.Sound == null, "global gap blocks lower priority and sustained requests stay silent");
        a.Begin(.2f);
        a.Submit(critical);
        a.SubmitSamurai(sam, s, 10, "SAM", s.LethalSound);
        a.SubmitSamurai(sam, s, 10, "SAM", s.LethalSound);
        a.Resolve(c);
        check(a.Lines.Count == 2 && a.Lines[0] is { Count: 1, Alert.RuleId: "sam.lethal" } &&
            a.Sound?.RuleId == "sam.lethal" && a.Preempt && a.Edge?.RuleId == "sam.lethal",
            "Samurai takes one slot, edge and sound preempt together");
        a.Played(c);
        Frame(.25f, low);
        check(a.Sound == null && a.Edge?.RuleId == "near", "vanished edge released, lethal sound protected");
        Frame(1.1f, low with { RuleId = "lower" });
        check(a.Sound == null, "longer lethal rule window prevents a lower sound after the global gap");
        Frame(2.2f);
        Frame(2.3f, critical);
        check(a.Sound.HasValue, "rule may play after re-entry and cooldown");
        a.Played(c);
        Frame(2.4f);
        Frame(3.4f, critical);
        check(a.Sound == null, "same rule cooldown survives re-entry after global gap");
        Frame(3.5f, critical with { RuleId = "peer" });
        check(a.Sound.HasValue, "same severity peer can play once the global gap has expired");
        a.Reset();
        var alt = low with { RuleId = "alt", Distance = 2 };
        Frame(0, alt, low);
        check(a.Edge?.RuleId == "near", "nearest wins");
        alt = alt with { Distance = 0 };
        Frame(.15f, low, alt);
        check(a.Edge?.RuleId == "near" && a.Lines[0].Alert.RuleId == "alt", "edge hold independent from center sort");
        Frame(.31f, low, alt);
        check(a.Edge?.RuleId == "alt" && a.Sound == null, "edge can change after hold without sound");
        Frame(.4f, low, low with { RuleId = "z" });
        check(a.Lines[0].Alert.RuleId == "z", "latest entry breaks equal distance tie");
        Frame(1, low with { RuleId = "b" }, low with { RuleId = "a", EntityId = 5 }, low with { RuleId = "a" });
        check(a.Lines[0].Alert is { RuleId: "a", EntityId: 2 }, "stable rule and entity order");
        a.Begin(2);
        s.ShowKuzushiText = false;
        a.SubmitSamurai(SamuraiView.Preview(SamuraiLevel.Kuzushi, false), s, 0, "mark", null);
        a.Resolve(c);
        check(a.Lines.Count == 0 && a.Edge.HasValue, "hidden Samurai text retains flash");
    }

    private static void Ranges(Action<bool, string> check, PvpSkillRule effect)
    {
        // Unit-vector geometry only. Nothing here supplies game ranges or Dancer parameters.
        float unit = Vector3.UnitX.Length();
        var spec = new ThreatRangeSpec { BaseRadiusYalms = unit, DashDistanceYalms = unit };
        var c = new PvpConfig { Enabled = true };
        var edge = PvpWorld.From(Vector3.Zero, unit / 2, Vector3.UnitZ * (unit + unit), unit / 2);
        var outside = edge with { Distance = MathF.BitIncrement(edge.Distance) };
        const PvpLbState unknown = PvpLbState.Unknown, ready = PvpLbState.ConfirmedReady,
            unavailable = PvpLbState.ConfirmedUnavailable;
        check(edge.InRange(spec, unknown, c, out float radius) && radius == edge.Distance &&
            !outside.InRange(spec, ready, c, out _), "horizontal base plus dash inclusive boundary");
        check(!edge.InRange(spec with { IncludeDash = false }, ready, c, out _) &&
            !edge.InRange(spec with { DashDistanceYalms = null }, ready, c, out _), "dash disabled or unverified");
        c.IncludeDash = false;
        check(!edge.InRange(spec, ready, c, out _) &&
            edge.InRange(spec with { IncludeHitboxRadius = true }, ready, c, out _), "both hitboxes reduce effective distance");
        c.IncludeDash = true;
        var vertical = edge with { HeightDelta = unit };
        check(!vertical.InRange(spec with { MaxVerticalDeltaYalms = 0 }, ready, c, out _) &&
            vertical.InRange(spec with { MaxVerticalDeltaYalms = unit }, ready, c, out _), "height limit independent from XZ");
        check(!edge.InRange(spec, unavailable, c, out _) &&
            !edge.InRange(spec with { ShowWhenLbUnknown = false }, unknown, c, out _), "unavailable suppressed and unknown per rule");
        c.ShowWhenLbUnknown = false;
        check(!edge.InRange(spec, unknown, c, out _) && edge.InRange(spec, ready, c, out _), "global unknown switch never hides ready");
        check(edge.InRange(spec with { RequireLbAvailable = false }, unknown, c, out _) &&
            !edge.InRange(spec with { RequireLbAvailable = false }, unavailable, c, out _),
            "non-LB rules can ignore unknown but never an explicit unavailable sample");
        c.ShowWhenLbUnknown = true;
        var lb = effect with { Category = PvpCategory.LB, ThreatRange = spec, Scope = PvpScope.Nearby };
        var t = new PvpTracker(new([lb]));
        const uint actor = 100;
        void Frame(float now, uint sequence = 0, PvpLbState gauge = unknown)
        {
            t.BeginFrame(now, actor);
            t.Track(actor, actor, "fixture", lb, edge, gauge);
            if (sequence != 0) t.Observe(actor, lb.JobId, PvpObserve.ActionResponse, lb.ActionIds[0], sequence: sequence);
            t.EndFrame(0, c);
        }
        Frame(0, 1);
        check(t.Highlights.Count == 1 && t.Alerts.Count == 1 && t.Highlights[0].Lb == unknown, "baseline and default entry text");
        Frame(1, 2);
        check(t.Highlights.Count == 0 && t.Alerts.Count == 0 && t.Target?.Lb == unavailable, "observed LB suppresses text and highlight");
        Frame(2, 2);
        check(t.Highlights.Count == 0, "deduplicated response does not release suppression");
        c.RangeCue = PvpRangeCue.High;
        Frame(1 + lb.CooldownSeconds!.Value);
        check(t.Highlights.Count == 1 && t.Highlights[0].Lb == unknown && t.Alerts.Single().Severity == PvpSeverity.Critical,
            "estimate expiry returns to unknown and re-entry emits configured cue");
        Frame(4 + lb.CooldownSeconds.Value);
        check(t.Highlights.Count == 1 && t.Alerts.Count == 0, "continuous range does not repeat the cue");
        Frame(5 + lb.CooldownSeconds.Value, gauge: unavailable);
        check(t.Highlights.Count == 0 && t.Alerts.Count == 0, "future real gauge can suppress");
        c.RingLimit = 1;
        var urgent = lb with { Priority = lb.Priority + 1, RuleId = "urgent" };
        t.BeginFrame(6 + lb.CooldownSeconds.Value, actor);
        t.Track(actor, actor, "near", lb, edge with { Distance = 0 });
        t.Track(actor + 1, actor + 1, "far", urgent, edge);
        t.Track(actor + 2, actor + 2, "middle", urgent, edge with { Distance = unit });
        t.EndFrame(0, c);
        check(t.Highlights.Single().Entity == actor + 2, "highlight limit by priority then distance independent of nearby rows");

        var size = new Vector2(100, 100);
        var origin = new Vector2(10, 10);
        check(PvpProjection.ValidBody(new(30, 20), new(30, 70), size) &&
            !PvpProjection.ValidBody(new(30, 70), new(30, 20), size) &&
            !PvpProjection.ValidBody(origin, origin + size, size) &&
            !PvpProjection.ValidBody(origin, new(float.NaN, 70), size), "reject inverted and implausible bodies");
        check(PvpProjection.Visible(true, origin, origin, size) &&
            !PvpProjection.Visible(false, origin, origin, size) &&
            !PvpProjection.Visible(true, Vector2.Zero, origin, size) &&
            !PvpProjection.Visible(true, new(float.NaN, 0), origin, size), "behind camera, outside viewport and bad projections rejected");
    }
}
