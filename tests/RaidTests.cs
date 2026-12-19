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
