using AuraHud;

internal static class RaidTests
{
    public static void Convert(string dsr, string fru, string output)
    {
        Directory.CreateDirectory(output);
        foreach (var (file, key, name, area) in new[]
        {
            (dsr, "dsr", "幻想龙诗绝境战", 968u), (fru, "fru", "光暗未来绝境战", 1238u),
        })
        {
            var chart = RaidParser.Parse(File.ReadAllText(file), area, name);
            chart.Source = "Adapted from OverlayPlugin/cactbot @36b206c78a6615bbedfaa9e0b74be24e0d2a9175 · " +
                Path.GetFileName(file) + " · Apache-2.0 · see NOTICE.md and LICENSE";
            // Reproducible distributed presets. Import always generates a fresh ID.
            chart.Id = new Guid(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)).AsSpan(0, 16));
            if (area == 1238)
            {
                // Bridge the unobservable phase-two MapEffect with the next two upstream
                // anchors for Quadruple Slap. Keep their original times and the MapEffect row.
                foreach (var n in chart.Nodes.Where(n => n.Phase == "P2" && n.Ids.Contains(0x9CFFu)))
                    n.Before = n.Time;
            }
            string json = RaidIO.Export(chart);
            var copy = RaidIO.Import(json);
            Console.WriteLine($"{key}: {copy.Nodes.Count} nodes, {copy.Nodes.Count(n => n.Ids.Length > 0)} ID anchors, " +
                $"{copy.Nodes.Count(n => n.NeedsAnchor)} pending, {copy.Nodes.Count(n => n.Hidden)} hidden, " +
                $"{System.Text.Encoding.UTF8.GetByteCount(json)} bytes. " +
                string.Join(" ", copy.Nodes.GroupBy(n => n.Kind).Select(g => $"{g.Key}={g.Count()}")));
            foreach (var n in copy.Nodes.Where(n => n.NeedsAnchor)) Console.WriteLine(n.Original);
            File.WriteAllText(Path.Combine(output, key + ".json"), json + "\n");
        }
    }

    public static void Run(Action<bool, string> check, Func<string, AuraIO.Bundle> parse)
    {
        check(RaidDutyIndex.Category(968) == "ultimate" && RaidDutyIndex.Category(1238) == "ultimate", "ultimate categories");
        check(RaidDutyIndex.Category(449) == "savage" && RaidDutyIndex.Category(1327) == "savage", "savage categories");
        check(RaidDutyIndex.Category(0) == "custom", "unknown territory remains visible in All");
        const string sample = """
            # Phase Two
            hideall "--sync--"
            0 "start"
            00:10.5 "hit #1" sync StartsUsing { id: "62D4", source: "Name" } window 2,4 duration 3 # jump 40
            12 "--sync--" Ability { id: ["ABCD","12[35]"] } window 6 jump "late"
            17 "named" sync /English only/
            18 "test" sync /14:.*:.*:6ABC:/
            20 "gain" GainsEffect { effectId: "F01" } forcejump 32
            30 label "late"
            33 "timer"
            """;
        RaidTimeline New(string input = sample) => RaidParser.Parse(input, 968, "test");
        var chart = New();
        var n = chart.Nodes[1];
        check(n.Time == 10.5f && n.Name == "hit #1" && n.Duration == 3 && n.Phase == "P2" &&
            n.Ids.Single() == 0x62D4 && n.Before == 2 && n.After == 4 && n.Jump == null, "timeline parser");
        check(chart.Nodes[2] is { Jump: 30, Hidden: true, Before: 3, After: 3 } && chart.Nodes[2].Ids.SequenceEqual(new uint[]{0xABCD,0x123,0x125}), "id array and label");
        check(chart.Nodes[3].NeedsAnchor && chart.Nodes[3].Original.Contains("English only") &&
            chart.Nodes[4].Ids.Single() == 0x6ABC && chart.Nodes[5].Ids.Single() == 0xF01, "fallback, legacy and gains");
        var a = new RaidCue { NodeKey = n.Key, Text = "tank", Lead = 3, Role = PartyRole.Tank, IconId = 3, Icon = RaidIcon.Action,
            Flash = true, Sound = new() { Source = SoundSource.File, FilePath = "private.wav" } };
        chart.Cues.Add(a);
        chart.Cues.Add(new() { NodeKey = n.Key, Lead = 5, Job = 19 });
        chart.Cues.Add(new() { Time = 10, Lead = 3, Role = PartyRole.Healer });
        var clock = new RaidClock();
        void Tick(float d) => clock.Advance(d, 19, PartyRole.Tank);
        clock.Reset(chart); clock.Combat(true); Tick(5.5f);
        check(clock.Crossed.Count == 1 && clock.Crossed[0].Job == 19, "first cue");
        check(!clock.Sync(RaidEvent.StartsUsing, 0x62D4), "outside window");
        clock.Combat(false); Tick(1.5f);
        check(clock.Crossed.Count == 0, "role filtered");
        clock.Combat(true); Tick(.5f);
        check(clock.Time == 7.5f && clock.Crossed.Single() == a, "transition does not reset");
        Tick(0); check(clock.Crossed.Count == 0 && !a.Allows(24, PartyRole.Healer), "no duplicate on pause");
        Tick(1);
        check(clock.Sync(RaidEvent.StartsUsing, 0x62D4) && clock.Time == 10.5f, "left window inclusive");
        check(clock.Sync(RaidEvent.Ability, 0x125) && clock.Time == 30, "jump to label");
        clock.Seek(19); Tick(1.5f);
        check(clock.Time == 32.5f && clock.Crossed.Count == 0, "forcejump with overshoot, no stale sound");
        clock.Reset(chart); check(!clock.Running && clock.Time == 0, "wipe");
        chart.ReplaceBase(New(sample.Replace("00:10.5", "00:11.5")));
        check(chart.Due(a) == 8.5f && chart.Cues.Count == 3, "binding survives timing update");
        var updated = New(); updated.Nodes.RemoveAt(1); chart.ReplaceBase(updated);
        check(chart.Due(a) == null && chart.Cues.Contains(a), "orphan retained for review");
        var single = RaidIO.Export(chart);
        var copy = RaidIO.Import(single);
        check(copy.Id != chart.Id && copy.Cues[0].Id != a.Id && !single.Contains("private.wav") &&
            copy.Cues[0].Sound.Source == SoundSource.None && copy.Cues[0].IconId == 3, "JSON safety");
        var backup = parse(AuraIO.Export(new Configuration { Timelines = [chart] }));
        var target = new Configuration(); backup.AppendTo(target);
        check(target.Timelines.Single().Id != chart.Id && target.Timelines[0].Cues[0].NodeKey == a.NodeKey &&
            target.Timelines[0].Cues[0].Sound.FilePath == "", "full round trip");
        var history = new RaidHistory();
        for (uint i = 0; i < 205; i++) history.Record(RaidEvent.Ability, i, "", i, i);
        check(history.Records.Count == 200 && !history.Record(RaidEvent.Ability, 204, "", 204, 204.1f), "history bounded and deduped");
        a.Text = new string('a', AuraIO.MaxDecompressedBytes);
        try { RaidIO.Export(chart); throw new Exception("chart size limit"); } catch (InvalidDataException) { check(true,"chart cap"); }
        try { AuraIO.Export(new() { Timelines = [chart] }); throw new Exception("backup size limit"); } catch (InvalidDataException) { check(true,"backup cap"); }

        var loop = New("5 \"A\" Ability { id: \"AB\" } window 5,5\n20 \"end\" forcejump 0");
        loop.Cues.Add(new() { NodeKey = loop.Nodes[0].Key, Lead = 1, Text = "A" });
        clock.Reset(loop); clock.Combat(true); Tick(6);
        check(clock.Crossed.Count == 1 && clock.Sync(RaidEvent.Ability, 0xAB), "first pass, adjust back");
        Tick(1); check(clock.Crossed.Count == 0, "correction cannot replay an alert");
        Tick(14); Tick(4); check(clock.Crossed.Count == 1, "deliberate forcejump loop rearms");
        var manual = new RaidTimeline { Name = "call", Offset = 2, Cues = [new() { Time = 10, Lead = 3 }] };
        clock.Reset(manual); clock.Combat(true); Tick(5);
        check(clock.Crossed.Count == 1 && clock.Display == 7 && clock.Time == 5, "free cue and positive offset");
        clock.Seek(10); Tick(0); check(clock.Crossed.Count == 0, "seeking is silent");
        var fixedLine = New();
        var custom = fixedLine.Nodes[3];
        custom.Kind = RaidEvent.Dialogue; custom.Phrase = "国服台词"; custom.Patched = true;
        fixedLine.ReplaceBase(New());
        clock.Reset(fixedLine); clock.Seek(16);
        check(clock.Sync(RaidEvent.Dialogue, 0, "一段国服台词。") && clock.Time == 17, "local dialogue edit persists");
        check(!fixedLine.Nodes[3].NeedsAnchor, "manual sync resolved");
        foreach (var invalid in new[] { "{}", "{\"Name\":\"AuraHud\"}", "{\"Territory\":968,\"Nodes\":[null]}" })
        {
            bool rejected = false;
            try { RaidIO.Import(invalid); }
            catch (Exception) { rejected = true; }
            check(rejected, "invalid or unrelated JSON");
        }
        var fast = new RaidTimeline
        {
            Nodes = [
                new() { Key = "pull", Kind = RaidEvent.Ability, Ids = [1], Time = 1 },
                new() { Key = "skipped", Time = 10 },
                new() { Key = "hit", Phase = "P2", Time = 40, Kind = RaidEvent.Ability, Ids = [2] },
                new() { Key = "twice", Phase = "P2", Time = 60, Kind = RaidEvent.StartsUsing, Ids = [3] },
                new() { Key = "again", Phase = "P2", Time = 70, Kind = RaidEvent.StartsUsing, Ids = [3] },
                new() { Key = "unique", Phase = "P2", Time = 80, Kind = RaidEvent.StartsUsing, Ids = [4] },
                new() { Key = "distant", Phase = "P3", Time = 195, Kind = RaidEvent.StartsUsing, Ids = [5] },
            ],
            Cues = [new() { NodeKey = "skipped", Lead = 3 }, new() { NodeKey = "hit", Lead = 5 }]
        };
        clock.Reset(fast); clock.Combat(true);
        check(!clock.Sync(RaidEvent.StartsUsing, 2, remaining: 4), "no speculative sync before first anchor");
        check(clock.Sync(RaidEvent.Ability, 1), "observed pull");
        clock.Step(6);
        int serial = clock.JumpSerial;
        check(clock.Sync(RaidEvent.StartsUsing, 2, remaining: 4) && clock.Time == 36 &&
            clock.JumpSerial != serial, "early transition from real cast to resolution");
        clock.Collect(19, PartyRole.Tank);
        check(clock.Crossed.Single().NodeKey == "hit", "only still relevant lead cue after skipped cast");
        Tick(1); check(clock.Crossed.Count == 0, "catch-up once");
        check(!clock.Sync(RaidEvent.StartsUsing, 3) && !clock.Sync(RaidEvent.StartsUsing, 5), "no ambiguous or distant guess");
        check(clock.Sync(RaidEvent.StartsUsing, 4) && clock.Time == 80, "unique early cast resync");
        check(!clock.Sync(RaidEvent.Ability, 2), "ignored stale hit");
        foreach (var (file, territory, count) in new[] { ("ucob",733u,333), ("uwu",777u,263),
            ("tea",887u,222), ("top",1122u,282), ("dmu",1363u,396) })
        {
            var added = Preset(file);
            var imported = RaidIO.Import(RaidIO.Export(added));
            check(imported.Territory == territory && imported.Cues.Count == 0 &&
                imported.Nodes.Count == count && imported.Nodes.All(x => x.Phase.Length > 0), file + " real chart");
        }
        var savage = Enumerable.Range(1, 11).Select(i => Preset($"r{i}s"))
            .Append(Preset("r12s-door")).Append(Preset("r12s-final")).ToArray();
        check(savage.Select(x => x.Identity).Distinct().Count() == 13, "distinct savage identities");
        foreach (var raid in savage)
        {
            var roundTripRaid = RaidIO.Import(RaidIO.Export(raid));
            check(roundTripRaid.SameBase(raid) && roundTripRaid.Cues.Count == 0, "savage roundtrip " + raid.Name);
            clock.Reset(roundTripRaid);
            clock.Combat(true);
            check(clock.Time == 0 && clock.Running, "independent pull " + raid.Name);
            if (raid.Territory != 1327) continue;
            bool door = raid.Name.EndsWith(" · 门神");
            check(!clock.Sync(RaidEvent.StartsUsing, door ? 0xB528u : 0xB4D7u), "reject other opening cast");
            check(clock.Sync(RaidEvent.StartsUsing, door ? 0xB4D7u : 0xB528u) &&
                clock.Time == (door ? 10.6f : 10.2f), "1327 local cast anchor");
            if (door)
            {
                clock.Seek(342);
                check(clock.Sync(RaidEvent.Ability, 0xB4CB) && clock.Time == 442.6f, "door branch");
            }
            clock.Reset(roundTripRaid);
            check(clock.Time == 0 && !clock.Running && clock.LastAnchor == null, "no stale branch");
        }
        var panda = Enumerable.Range(1,12).SelectMany(i => i % 4 == 0
            ? new[] { $"p{i}s-door", $"p{i}s-final" } : new[] { $"p{i}s" }).Select(f => Preset(f)).ToList();
        check(panda.Select(x => x.Identity).Distinct().Count() == 15, "Pandaemonium identities");
        foreach (var raid in panda)
        {
            var roundTrip = RaidIO.Import(RaidIO.Export(raid));
            check(roundTrip.SameBase(raid) && roundTrip.Cues.Count == 0, "empty preset " + raid.Name);
            clock.Reset(roundTrip);
            clock.Combat(true);
            check(clock.Running && clock.Time == 0, "local start " + raid.Name);
            if (raid.Territory is 1009 or 1088 or 1154)
            {
                var door = raid.Name.EndsWith(" · 门神");
                var opener = (raid.Territory, door) switch
                {
                    (1009,true) => (0x6A09u,10f), (1009,false) => (0x6A2Du,11f),
                    (1088,true) => (0x7944u,7.1f), (1088,false) => (0x79DFu,11f),
                    (1154,true) => (0x8304u,11.1f), _ => (0x8682u,6.6f),
                };
                clock.Seek(opener.Item2 - 1);
                check(clock.Sync(opener.Item1 == 0x8304 ? RaidEvent.Ability : RaidEvent.StartsUsing, opener.Item1)
                    && clock.Time == opener.Item2, "local opener " + raid.Name);
            }
        }
        foreach (var (file, time, action, jumpTarget) in new[] {
            ("p1s",417.8f,0x661Cu,617.8f), ("p1s",417.8f,0x6625u,1010.8f),
            ("p1s",685.5f,0x662Au,1077.3f), ("p8s-door",63.9f,0x794Cu,163.9f),
            ("p8s-door",63.9f,0x794Bu,1163.9f) })
        {
            clock.Reset(Preset(file));
            clock.Combat(true);
            clock.Seek(time);
            check(clock.Sync(RaidEvent.Ability, action) && clock.Time == jumpTarget, file + " branch");
        }
        var coil = Preset("ucob");
        clock.Reset(coil);
        foreach (var obj in coil.Nodes.Where(x => x.Kind == RaidEvent.EventObject))
        {
            clock.Seek(obj.Time == 100 ? 20 : obj.Time == 200 ? 120 : 230);
            check(clock.Sync(obj.Kind, obj.Ids.Single()) && clock.Time == obj.Time, "field object exits loop");
        }
        var dialogue = coil.Nodes.Where(x => x.Phase == "P2" && x.Kind == RaidEvent.Dialogue).ToList();
        check(dialogue.Count == 35 && dialogue.All(x => !x.Phrase.Any(char.IsAsciiLetter) &&
            x.Phrase.Split('|').All(s => x.Matches(RaidEvent.Dialogue, 0, s.Replace("\r\n", " ")))),
            "UCOB P2 localized alternatives, including dive branches");
        var pair = coil.Nodes.First(x => x.Kind == RaidEvent.Dialogue && x.Phrase.Contains('|'));
        foreach (string phrase in pair.Phrase.Split('|'))
            check(pair.Matches(RaidEvent.Dialogue, 0, phrase.Replace("\r\n"," ")), "CN dialogue alternatives");
        var choice = coil.Nodes.Last(x => x.Time == 633.4f && x.Force);
        clock.Seek(633); clock.Step(.5f);
        check(clock.Time == 633.5f && clock.Sync(choice.Kind,0,choice.Phrase) &&
            clock.Time == choice.Jump, "same-time dialogue requires observed branch");
        clock.Seek(967.8f);
        check(!clock.Sync(RaidEvent.Ability, 0x26BA) && clock.Sync(RaidEvent.Ability, 0x26D1),
            "Nael failure removed, Bahamut opener retained");
        clock.Seek(2228);
        check(clock.Sync(RaidEvent.Ability, 0x26BA), "adds-phase Megaflare retained");
        clock.Reset(Preset("uwu"));
        clock.Seek(803);
        check(clock.Sync(RaidEvent.StartsUsing, 0x2B72) && !clock.Sync(RaidEvent.Ability, 0x2B72),
            "bit cast only");
        clock.Seek(824);
        check(clock.Sync(RaidEvent.StartsUsing, 0x2B74) && !clock.Sync(RaidEvent.Ability, 0x2B74),
            "Lahabrea cast only");
        clock.Seek(850);
        check(clock.Sync(RaidEvent.Ability, 0x2B8B) && clock.Time == 960.3f, "Ultima transition");
        clock.Reset(Preset("tea"));
        clock.Seek(730);
        check(!clock.Sync(RaidEvent.Ability, 0x4875) && clock.Sync(RaidEvent.Ability, 0x4879) &&
            clock.Time == 771.9f, "TEA tank LB sync retained");
        clock.Step(15);
        check(clock.Sync(RaidEvent.Ability, 0x487A) && clock.Time == 787.3f, "TEA transition damage");
        var dancing = Preset("dmu");
        check(dancing.Nodes.Select(n => n.Phase).Distinct().SequenceEqual(new[] { "P1","P2","P3","P4","P5" }) &&
            dancing.Nodes.All(n => n.Time <= 1617.8f && !(n.Jump > 1617.8f)), "DMU main phases only");
        foreach (var (time, branch) in new[] { (197.5f,0xBABBu), (480.1f,0xBAE1u), (941.8f,0xC61Fu),
            (941.8f,0xC61Eu), (941.8f,0xC258u), (941.8f,0xC259u), (1213.2f,0xBABBu) })
        {
            clock.Reset(dancing); clock.Seek(time);
            check(!clock.Sync(RaidEvent.StartsUsing, branch) && clock.Time == time, "ignore removed enrage");
        }
        foreach (var kind in new[] { RaidEvent.StartsUsing, RaidEvent.Ability })
        {
            clock.Reset(dancing); clock.Seek(928);
            check(clock.Sync(RaidEvent.Ability, 0xBB05), "P3 last resolution");
            clock.Step(12);
            check(!clock.Sync(RaidEvent.Ability, 0xBA94), "do not guess P4 from repeated event");
            check(clock.Sync(kind, 0xC2DC) && clock.Time == (kind == RaidEvent.StartsUsing ? 1095 : 1100),
                "P4 opening cast or resolution from P3");
        }
        clock.Seek(1215);
        check(clock.Sync(RaidEvent.Ability, 0xC3FD) && clock.Time == 1355.6f, "DMU P4 success");
        clock.Seek(1613);
        check(clock.Sync(RaidEvent.Ability, 0xBB3A) && clock.Time == 1613.4f, "DMU final enrage retained");
        var dsr = Preset("dsr");
        var fru = Preset("fru");
        check(dsr.Territory == 968 && dsr.Nodes.Count == 367 && dsr.Nodes.Count(n => n.Ids.Length != 0) == 224 &&
            dsr.Nodes.All(n => !n.NeedsAnchor), "real DSR import");
        check(fru.Territory == 1238 && fru.Nodes.Count == 227 && fru.Nodes.Count(n => n.Ids.Length != 0) == 177 &&
            fru.Nodes.Count(n => n.NeedsAnchor && n.Original != "") == 3, "real FRU import");
        clock.Reset(dsr); clock.Combat(true); Tick(4);
        check(clock.Sync(RaidEvent.StartsUsing, 0x62D4) && clock.Time == 6, "DSR pull");
        Tick(4.3f); check(clock.Sync(RaidEvent.Ability, 0x62D4) && clock.Time == 10, "DSR resolution");
        clock.Combat(false); Tick(40); clock.Combat(true);
        check(clock.Sync(RaidEvent.StartsUsing, 0x63C8) && clock.Time == 550, "DSR checkpoint");
        Tick(160);
        var p3Start = dsr.Nodes.Single(x => x.Phase == "P3" && x.Name == "灭绝之诗");
        check(clock.Sync(RaidEvent.Ability, p3Start.Ids.Single()) && clock.Time == p3Start.Time,
            "DSR early P3 with both transition signals missed");
        clock.Seek(2060); check(clock.Sync(RaidEvent.StartsUsing, 0x63C8) && clock.Time == 550, "DSR time loop");
        clock.Seek(3700); check(clock.Sync(RaidEvent.Ability, 0x71E4) && clock.Time == 4000, "DSR P7");
        clock.Reset(fru); clock.Combat(true); Tick(13);
        check(clock.Sync(RaidEvent.Ability, 0x9CD4) && clock.Time == 13.9f, "FRU opening alternative");
        Tick(130); check(clock.Sync(RaidEvent.StartsUsing, 0x9CFF) && clock.Time == 210.3f, "FRU P2 fallback");
        check(clock.Sync(RaidEvent.Ability, 0x9D22) && clock.Time == 500, "FRU P3");
        clock.Seek(572); check(clock.Sync(RaidEvent.GainsEffect, 0x1043) && clock.Time == 573.2f, "FRU rewind");
        check(clock.Sync(RaidEvent.StartsUsing, 0x9D72) && clock.Time == 1034.8f, "FRU P5");
        dsr.Cues.Add(new() { NodeKey = dsr.Nodes[3].Key, Lead = 3, Job = 19, IconId = 3, Text = "test" });
        var both = parse(AuraIO.Export(new() { Timelines = [dsr, fru] }, null, out int bytes));
        check(both.Timelines.Count == 2 && both.Timelines[0].Due(both.Timelines[0].Cues[0]) == 7 &&
            both.Timelines[1].Nodes.Count == 227, "both preset round trip with stable binding");
        var existing = new Configuration { Timelines = [dsr] };
        both.AppendTo(existing);
        check(!existing.Timelines[1].Enabled && existing.Timelines[2].Enabled, "append avoids duplicate live charts");
        Console.WriteLine($"DSR and FRU full backup with one cue: {bytes} bytes");
    }

    private static RaidTimeline Preset(string name) => RaidIO.Import(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "timelines", name + ".json")));
}
