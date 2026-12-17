using AuraHud;
using Newtonsoft.Json;

internal static class PartyTests
{
    private static PartyHit Hit(uint actor, uint id, string name = "Mechanic", float seconds = 8,
        int stacks = 1, bool dispel = false, PartyRole role = PartyRole.Tank, bool self = false, uint area = 887) =>
        new(new(actor, role, "T1", "DRK", "TestNick", self),
            new(new(id, name, 0, 2, dispel, 8, ""), 3, stacks, seconds, actor), area);

    public static void Run(Action<bool, string> check, Action<object?, object?, string> compare,
        Func<string, AuraIO.Bundle> parse, Func<string, string> encode)
    {
        check(PartyMemberInfo.FromRow(1) == PartyRole.Tank && PartyMemberInfo.FromRow(4) == PartyRole.Healer &&
              PartyMemberInfo.FromRow(2) == PartyRole.Dps && PartyMemberInfo.FromRow(3) == PartyRole.Dps &&
              PartyMemberInfo.FromRow(0) == PartyRole.Any, "ClassJob.Role mapping");
        check(PartyMemberInfo.Available(4, 4, 1, 1, 887, 887) &&
              PartyMemberInfo.Available(4, 4, 1, 1, 887, 0), "live party object");
        check(!PartyMemberInfo.Available(4, null, 1, 1, 887, 887) &&
              !PartyMemberInfo.Available(4, 5, 1, 1, 887, 887) &&
              !PartyMemberInfo.Available(4, 4, 1, 1, 887, 888) &&
              !PartyMemberInfo.Available(4, 4, 0, 1, 887, 887) &&
              !PartyMemberInfo.Available(4, 4, 1, 0, 887, 887), "null, replaced, cross-zone and dead members");

        PartyAlertConfig p = new();
        check(p.Loaded(false, false, false) && !p.Loaded(true, true, true) && p.Limit == 5 &&
              p.SuppressAt == 4 && p.Sound.Source == SoundSource.None, "safe defaults");
        var vuln = Hit(1, 202, "受伤加重");
        var poison = Hit(1, 910, "Doom", dispel: true);
        var unknown = Hit(1, 210, "死亡宣告");
        foreach (uint id in new uint[] { 811, 1769, 5473 })
            check(p.Judge(Hit(1, id), 1).Tier == PartyTier.T1, "verified emergency " + id);
        check(p.Judge(unknown, 1).Tier == PartyTier.Ignore && p.Judge(Hit(1, 999, "配对"), 1).Tier == PartyTier.Ignore,
            "unverified doom and mechanics stay hidden");
        check(p.Judge(poison, 1).Tier == PartyTier.T1 && p.Judge(vuln, 1).Tier == PartyTier.T2, "auto tiers");
        check(p.Judge(Hit(1, 1, "MAGIC vulnerability Up"), 1).Tier == PartyTier.T2 &&
              p.Judge(Hit(1, 1, "物理受伤加重（指定）"), 1).Tier == PartyTier.Ignore, "keywords and exclusions");
        check(p.Judge(Hit(1, 811, seconds: 0), 1).Reason == PartyReason.Permanent, "permanent filter");
        p.VulnerabilityStacks = 2;
        check(p.Judge(vuln, 1).Reason == PartyReason.Stacks &&
              p.Judge(Hit(1, 202, "易伤", stacks: 2), 1).Tier == PartyTier.T2, "vulnerability threshold");
        check(p.Judge(Hit(1, 2, "出血"), 1).Tier == PartyTier.Ignore, "optional damage off");
        p.Damage = true;
        p.DamageWords = "ABC， 出血 ; Healing Magic Down";
        p.DamageStacks = 3;
        check(p.Judge(Hit(1, 2, "出血", stacks: 3), 1).Tier == PartyTier.T2 &&
              p.Judge(Hit(1, 2, "abc", stacks: 2), 1).Reason == PartyReason.Stacks, "custom damage matching");
        p.SetRule(910, 0, PartyTier.T2);
        p.SetRule(910, 887, PartyTier.Ignore);
        p.SetRule(202, 887, PartyTier.Ignore);
        check(p.Judge(poison, 1).Reason == PartyReason.Blocked &&
              p.Judge(Hit(1, 202, "受伤加重", stacks: 2), 1).Reason == PartyReason.Blocked, "zone blocks override all");
        check(p.Judge(poison with { Territory = 888 }, 1).Tier == PartyTier.T2, "other zone global tier");
        p.SetRule(210, 887, PartyTier.T1, PartyRole.Healer);
        check(p.Judge(unknown, 1).Reason == PartyReason.Role &&
              p.Judge(Hit(1, 210, role: PartyRole.Healer), 1).Tier == PartyTier.T1, "role whitelist");
        p.SetRule(210, 0, PartyTier.Ignore);
        check(p.Judge(Hit(1, 210, role: PartyRole.Healer), 1).Reason == PartyReason.Blocked, "global block wins");
        p.SetRule(210, 0, PartyTier.T2);
        check(p.Rules.Count == 5 && p.Judge(Hit(1, 210, role: PartyRole.Healer), 1).Tier == PartyTier.T1,
            "replace same key and prefer zone tier");
        var tank = PartyAlertConfig.TankPreset();
        tank.IncludeSelf = false;
        check(tank.Judge(vuln, 1).Tier == PartyTier.T2 && tank.Judge(poison, 1).Tier == PartyTier.Ignore &&
              tank.Judge(Hit(1, 202, "易伤", role: PartyRole.Dps), 1).Reason == PartyReason.Role &&
              tank.Judge(Hit(1, 202, "易伤", self: true), 1).Reason == PartyReason.Self, "tank preset");

        PartyFrame frame = new();
        PartyPanelState state = new();
        PartyHistory history = new();
        frame.Members.UnionWith([1u, 2u, 3u, 4u]);
        frame.Add(vuln);
        frame.Add(Hit(1, 202, "易伤", stacks: 2));
        for (uint actor = 2; actor <= 4; actor++) frame.Add(Hit(actor, 202, "易伤", role: PartyRole.Dps));
        check(frame.Counts[202] == 4 && frame.Hits.Count == 4 && frame.Hits[0].Sample.Stacks == 2, "unique affected actors");
        history.Record(frame);
        state.Evaluate(tank, frame, 1, false);
        check(state.Rows.Count == 0, "whole-party suppression before tank filtering");
        tank.SuppressAt = 0;
        state.Evaluate(tank, frame, 2, false);
        check(state.Rows.Count == 1 && state.Rows[0].EdgeAt < 0, "disable suppression without a new edge");

        PartyAlertConfig live = new() { Limit = 2 };
        frame.Clear();
        frame.Members.Add(1);
        frame.Add(poison);
        state.Reset();
        state.Evaluate(live, frame, 3, false);
        check(state.Rows.Single().EdgeAt < 0 && state.Rows.Single().Hit.Member.Nick == "",
            "first sample silent, nickname hidden per panel");
        frame.Add(Hit(1, 811, seconds: 5));
        frame.Add(Hit(1, 202, "易伤", seconds: 1));
        state.Evaluate(live, frame, 4, false);
        check(state.Rows.Count == 2 && state.Rows[0].Hit.Key.Id == 811 && state.Rows[1].Hit.Key.Id == 910,
            "tier before remaining time and cap");
        check(state.TryCue(state.Rows[0], 4, 0) && !state.TryCue(state.Rows[0], 4.01f, 0), "one sound per edge");
        state.Evaluate(live, frame, 5, false);
        check(state.Rows[0].EdgeAt == 4 && !state.TryCue(state.Rows[0], 5, 0), "sustained alert");
        frame.Add(Hit(1, 811, seconds: 4, stacks: 2));
        state.Evaluate(live, frame, 6, false);
        check(state.Rows[0].EdgeAt == 6 && state.TryCue(state.Rows[0], 6, 0), "stack increase");
        frame.Add(Hit(1, 811, seconds: 3, stacks: 3));
        state.Evaluate(live, frame, 7, true);
        check(state.Rows[0].EdgeAt < 0, "wipe grace period");
        frame.Clear();
        frame.Members.Add(1);
        frame.Add(vuln);
        history.Record(frame);
        live.WarnT2 = true;
        state.Evaluate(live, frame, 8, false);
        check(state.Rows.Single().EdgeAt < 0, "revealed after truncation is silent");
        frame.Clear();
        state.Evaluate(live, frame, 9, false);
        check(state.Rows.Count == 0, "removed members leave no rows");
        frame.Members.Add(1);
        frame.Add(vuln);
        state.Evaluate(live, frame, 10, false);
        check(state.Rows.Single().EdgeAt < 0, "returning member baseline");
        frame.Add(Hit(1, 202, "易伤", stacks: 2));
        state.Evaluate(live, frame, 11, false);
        check(state.Rows.Single().EdgeAt == 11 && !state.TryCue(state.Rows[0], 12, 0), "T2 enabled, no delayed sound");
        check(history.Items.Count == 1 && history.Items[0].Peak == 4 && history.Items[0].Count == 1, "history peak");
        frame.Clear();
        frame.Add(vuln with { Territory = 888 });
        history.Record(frame);
        check(history.Items.Count == 2, "same status in different territories");
        for (uint id = 500; id < 701; id++)
        {
            frame.Clear();
            frame.Add(Hit(1, id));
            history.Record(frame);
        }
        check(history.Items.Count == 200 && history.Items[0].Hit.Key.Id == 700 &&
              history.Items[^1].Hit.Key.Id == 501, "bounded recent history");
        history.Clear();
        check(history.Items.Count == 0, "clear history");
        Stress(check);

        p.Area = PvpRequirement.PvPOnly;
        p.Combat = CombatRequirement.InCombat;
        p.Duty = DutyRequirement.InDuty;
        check(p.Loaded(true, true, true) && !p.Loaded(true, false, true) && !p.Loaded(true, true, false), "load gates");
        p.Style = PartyStyle.Icons;
        p.Position = new(22, 45);
        p.Name = "急救";
        p.GrowUp = p.ShowName = p.WarnT2 = true;
        p.Hover = new() { Modifier = HoverKey.Alt, Delay = .67f };
        p.Sound = new() { Source = SoundSource.Game, GameSoundId = 9, VisibleOnly = true };
        tank.Sound = new() { Source = SoundSource.File, FilePath = "private.wav", VisibleOnly = true };
        var source = new Configuration { PartyAlerts = [p, tank], SelectedParty = p.Id };
        var copy = new Configuration();
        var text = AuraIO.Export(source);
        parse(text).AppendTo(copy);
        check(copy.PartyAlerts.Count == 2 && copy.SelectedParty == null && copy.PartyAlerts[0].Id != p.Id &&
              copy.PartyAlerts[1].Id != tank.Id && copy.PartyAlerts[0].Id != copy.PartyAlerts[1].Id, "rebuilt panel GUIDs");
        check(copy.PartyAlerts[1].Sound.FilePath == "" && copy.PartyAlerts[1].Sound.Source == SoundSource.None,
            "WAV cleared");
        tank.Sound.FilePath = "";
        tank.Sound.Source = SoundSource.None;
        p.Id = copy.PartyAlerts[0].Id;
        tank.Id = copy.PartyAlerts[1].Id;
        compare(source.PartyAlerts, copy.PartyAlerts, "party backup");
        var local = JsonConvert.SerializeObject(source);
        check(!local.Contains("History") && !local.Contains("TestNick") && !local.Contains("SelectedParty"),
            "no runtime party data persisted");
        check(parse(AuraIO.Export(source, [new Aura()])).PartyAlerts.Count == 0, "partial share excludes party panels");
        check(parse(encode("""{"Groups":[],"Auras":[]}""")).PartyAlerts.Count == 0, "legacy backup");
        copy.Enabled = false;
        parse(text).AppendTo(copy);
        check(!copy.Enabled && copy.PartyAlerts.Count == 4 && copy.PartyAlerts.Select(x => x.Id).Distinct().Count() == 4,
            "append to panel-only layout");
        p.DamageWords = new string('x', AuraIO.MaxDecompressedBytes);
        bool rejected = false;
        try { AuraIO.Export(source); } catch (InvalidDataException) { rejected = true; }
        check(rejected && !AuraIO.TryImport(encode(JsonConvert.SerializeObject(source)), out _, out _), "party 4 MiB cap");
    }

    private static void Stress(Action<bool, string> check)
    {
        var config = new PartyAlertConfig { ShowName = true };
        var state = new PartyPanelState();
        var history = new PartyHistory();
        var frame = new PartyFrame();
        var hits = new List<PartyHit>();
        for (uint member = 1; member <= 8; member++)
        {
            for (uint id = 1; id <= 29; id++)
                hits.Add(Hit(member, id, "Unclassified mechanic", dispel: true));
            hits.Add(Hit(member, 100 + member, "Vulnerability Up", seconds: 9 - member, dispel: member < 3));
        }

        void Poll(int tick)
        {
            frame.Clear();
            foreach (var h in hits)
            {
                frame.Members.Add(h.Member.Entity);
                frame.Add(h);
            }
            history.Record(frame);
            state.Evaluate(config, frame, tick, false);
        }

        for (int i = 0; i < 30; i++) Poll(i);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 30; i < 130; i++) Poll(i);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"8x30 synthetic party, two tiers, 100 cached polls: {allocated} managed bytes (pure rules and history only).");
        check(frame.Hits.Count == 240 && state.Rows.Count == 5 && frame.Counts[1] == 8, "eight-member crowd and cap");
        check(state.Rows.Select(r => r.Hit.Key.Id).SequenceEqual(new uint[] {102,101,108,107,106}),
            "T1 then T2 by time after ignoring mass dispels");
        check(history.Items.Count == 37 && history.Items.All(e => e.Hit.Member.Nick.Length == 0) &&
              history.Items.Any(e => e.Peak == 8), "history includes suppressed statuses without names");
        check(state.Rows.All(r => r.Hit.Member.Nick == "TestNick"), "opt-in nickname");
        hits.RemoveAll(h => h.Member.Entity == 2);
        Poll(130);
        check(state.Rows[0].Hit.Key.Id == 101 && state.Rows[^1].Hit.Key.Id == 105 && state.Rows[^1].EdgeAt < 0,
            "refill after death without replaying edges");
        frame.Clear();
        for (uint id = 1; id <= 240; id++) frame.Add(Hit(id % 8 + 1, id));
        history.Clear();
        history.Record(frame);
        var first = history.Items[0];
        history.Record(frame);
        check(history.Items.Count == 200 && first == history.Items[0] && history.Items.All(history.IsCurrent),
            "over-cap history stable under continuous load");
    }
}
