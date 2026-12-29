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
        Alerts(check);
        Ranges(check, single);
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
        var template = PvpSkillData.DancerTemplate;
        check(template is { LbActionId: null, DashActionId: null, CooldownSeconds: null } &&
            !edge.InRange(template.Range, ready, c, out _), "Dancer template stays inert without verified data");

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
        check(t.Rings.Count == 1 && t.Alerts.Count == 0 && t.Rings[0].Lb == unknown, "baseline and default silent ring");
        Frame(1, 2);
        check(t.Rings.Count == 0 && t.Target?.Lb == unavailable, "observed LB immediately suppresses ring");
        Frame(2, 2);
        check(t.Rings.Count == 0, "deduplicated response does not release suppression");
        c.RangeCue = PvpRangeCue.High;
        Frame(1 + lb.CooldownSeconds!.Value);
        check(t.Rings.Count == 1 && t.Rings[0].Lb == unknown && t.Alerts.Single().Severity == PvpSeverity.Critical,
            "estimate expiry returns to unknown and re-entry emits configured cue");
        Frame(4 + lb.CooldownSeconds.Value);
        check(t.Rings.Count == 1 && t.Alerts.Count == 0, "continuous range does not repeat the cue");
        Frame(5 + lb.CooldownSeconds.Value, gauge: unavailable);
        check(t.Rings.Count == 0, "future real gauge can suppress");
        c.RingLimit = 1;
        var urgent = lb with { Priority = lb.Priority + 1, RuleId = "urgent" };
        t.BeginFrame(6 + lb.CooldownSeconds.Value, actor);
        t.Track(actor, actor, "near", lb, edge with { Distance = 0 });
        t.Track(actor + 1, actor + 1, "far", urgent, edge);
        t.Track(actor + 2, actor + 2, "middle", urgent, edge with { Distance = unit });
        t.EndFrame(0, c);
        check(t.Rings.Single().Entity == actor + 2, "ring limit by priority then distance independent of nearby rows");

        var size = new Vector2(100, 100);
        var origin = new Vector2(10, 10);
        Vector2?[] points = [new(20, 20), new(30, 20), null, new(40, 20), new(50, 20), null];
        int segments = 0;
        for (int i = 0; i < points.Length; i++)
            if (PvpRingSegments.Connect(points[i], points[(i + 1) % points.Length], size)) segments++;
        check(segments == 2 && !PvpRingSegments.Connect(origin, origin + size, size), "broken arcs including seam cannot bridge screen");
        check(PvpRingSegments.Visible(true, origin, origin, size) &&
            !PvpRingSegments.Visible(false, origin, origin, size) &&
            !PvpRingSegments.Visible(true, Vector2.Zero, origin, size) &&
            !PvpRingSegments.Visible(true, new(float.NaN, 0), origin, size), "behind camera, outside viewport and bad projections rejected");
    }
}
