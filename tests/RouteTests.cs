using AuraHud;

internal static class RouteTests
{
    internal static void Run(Action<bool, string> check)
    {
        var chart = RaidIO.Import(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "timelines", "fru.json")));
        var enrage = chart.Nodes.Single(n => n.Name == "光焰圆光（狂暴）" && n.Phase == "P1");
        var start = chart.Nodes.Single(n => n.Phase == "P1" && n.Kind == RaidEvent.StartsUsing && n.Ids.Contains(enrage.Ids[0]));
        var landing = chart.Nodes.First(n => n.Phase == "P2" && !n.Hidden);
        var later = chart.Nodes.First(n => n.Phase == "P2" && n.Kind == RaidEvent.StartsUsing);
        var prev = chart.Nodes.Last(n => !n.Hidden && n.Time < enrage.Time);
        CalloutItem Card(RaidNode n) => new()
        {
            id = n.Key == landing.Key ? "arrival" : "standby", k = n.Key, ev = null, src = "usr",
            slot = "H1", lead = 3, cd = 3, txt = n.Name, orig = 1, act = [], p = "",
            tier = 1, col = "#58a6ff", fl = 0, snd = "321"
        };
        var doc = new CalloutDoc
        {
            v=1, tid=chart.Identity, ter=chart.Territory, job="WHM",
            items=[Card(enrage), Card(landing)],
            skips=[new() { from=enrage.Key, resume=landing.Key, gap=6.5 }]
        };
        var code = CalloutCode.Encode(doc);
        if (Environment.GetEnvironmentVariable("AH_ROUTE_CODES") is { } path)
        {
            foreach (string line in File.ReadLines(path))
            {
                var input = CalloutCode.Decode(line, chart);
                check(input.skips?.Single().from == enrage.Key && input.skips[0].resume == landing.Key &&
                    input.skips[0].gap == 6.5 && input.items.Any(i => i.k == enrage.Key), "Chrome to C# route");
            }
            File.WriteAllText(path + ".native", code);
        }
        var imported = CalloutCode.Decode(code, chart);
        imported.Apply(chart,false);
        check(CalloutCode.Encode(imported) == code, "skip code round trip");
        check(RaidIO.Import(RaidIO.Export(chart)).Plans.Single().skips?.Single().gap == 6.5, "single timeline carries route");
        var backup = AuraIO.Export(new Configuration { Timelines=[chart] });
        check(AuraIO.TryImport(backup, out var copy, out _) &&
            copy!.Timelines.Single().Plans.Single().skips?.Single().from == enrage.Key, "backup carries route");
        var clock = new RaidClock { JobName="WHM" };
        void Sample() => clock.Cards.Sample(clock.View!, clock.Display, clock.JobName, false, true);
        void Tick(float seconds) { clock.Advance(seconds, 24, PartyRole.Healer); Sample(); }
        float arrive = prev.Time + 6.5f;
        chart.Cues.Clear();
        chart.Cues.Add(new() { NodeKey = enrage.Key, Lead = 3 });
        chart.Cues.Add(new() { NodeKey = landing.Key, Lead = 3 });
        clock.Reset(chart); clock.Combat(true);
        check(clock.View!.Find(enrage.Key) == null && clock.View.Find(start.Key) == null &&
            Math.Abs(clock.View.Find(landing.Key)!.Time-arrive)<.001f, "project hidden cast and landing");
        Tick(arrive-2.95f);
        check(clock.Crossed.Single().NodeKey == landing.Key && clock.Cards.Active.Single().Node.Key == landing.Key,
            "compressed cue and card");
        check(!clock.Sync(RaidEvent.StartsUsing, uint.MaxValue) && clock.RestoredCount==0, "ignore unrelated casts");
        Tick(start.Time-clock.Time);
        check(clock.Sync(RaidEvent.StartsUsing, start.Ids.Single(), remaining: enrage.Time-start.Time) &&
            clock.RestoredCount == 1, "live P1 cast restores branch");
        Tick(0); check(clock.Cards.Active.Count == 0 && clock.Crossed.Count == 0, "cancel premature forecast");
        Tick(enrage.Time-2.9f-clock.Time);
        check(clock.Cards.Active.Single().Node.Key == enrage.Key && clock.Cards.Ticks.Single()=="3" &&
            clock.Crossed.Single().NodeKey == enrage.Key, "standby reminder returns on real timeline");
        Tick(.01f); check(clock.Cards.Ticks.Count == 0 && clock.Crossed.Count == 0, "no duplicate tick");
        Tick(landing.Time-2.9f-clock.Time);
        check(clock.Crossed.Single().NodeKey == landing.Key && clock.Cards.Ticks.Single()=="3", "corrected landing rearmed");
        check(chart.Nodes.Count == 227 && chart.Find(landing.Key)!.Time == landing.Time && imported.skips!.Count == 1, "base remains untouched");
        clock.Seek(landing.Time-3,preview:landing);
        check(Math.Abs(clock.Time-(arrive-3))<.001f,"preview seeks shortened schedule");
        clock.Seek(enrage.Time-3,preview:enrage);
        Tick(.05f); check(clock.Cards.Active.Single().Node.Key==enrage.Key,"standby preview");
        clock.Reset(chart); clock.Combat(true);
        check(clock.RestoredCount==0 && clock.View!.Find(enrage.Key)==null,"wipe resets prediction");
        Tick(arrive);
        check(clock.Sync(RaidEvent.StartsUsing,later.Ids.Single()), "actual next phase confirmed");
        clock.Sync(RaidEvent.StartsUsing,start.Ids.Single(),remaining:enrage.Time-start.Time);
        check(clock.RestoredCount==0,"confirmed branch ignores stale cast");
        clock.Seek(arrive+20);
        float delayed = clock.View!.Find(later.Key)!.Time;
        check(clock.Sync(RaidEvent.StartsUsing,later.Ids.Single()) && clock.Time == delayed &&
            clock.RestoredCount == 0, "late retained phase opener resyncs without restoring the skip");
        clock.JobName="SCH"; clock.Seek(0);
        check(clock.View==chart, "no route for another job");
        doc.job="ALL"; doc.Apply(chart,false); clock.Seek(0);
        check(clock.View!.Find(enrage.Key)==null,"ALL fallback");
        var legacy = CalloutCode.Decode(code,chart);
        legacy.skips = null;
        legacy.Apply(chart,true);
        check(imported.skips?.Count==1,"merge legacy code preserves settings");
        legacy.skips = [];
        legacy.Apply(chart,true);
        clock.JobName="WHM"; clock.Seek(0);
        check(clock.View==chart,"explicit empty skips override ALL");
        var invalid = CalloutCode.Decode(code,chart);
        void Reject(string message)
        {
            try { CalloutCode.Decode(CalloutCode.Encode(invalid),chart); check(false,message); }
            catch(InvalidDataException) { check(true,message); }
        }
        invalid.skips![0].gap = -1; Reject("negative gap");
        invalid.skips[0].gap = 10_000; Reject("oversize gap");
        invalid.skips[0].gap = 1;
        invalid.skips.Add(invalid.skips[0]); Reject("overlapping skip ranges");
        invalid.skips.RemoveAt(1);
        invalid.skips[0].from = "missing"; Reject("unknown start");
        invalid.skips[0].from = enrage.Key; invalid.skips[0].resume = prev.Key; Reject("backwards range");
        invalid.skips[0].resume = null; invalid.skips[0].gap=0; invalid.Apply(chart,false);
        clock.Seek(start.Time); check(clock.View!.Find(later.Key)==null && clock.Sync(RaidEvent.StartsUsing,start.Ids[0]),
            "skip to end can recover");

        // Distinct real action IDs are not required for the synthetic branches below.
        var small = new RaidTimeline { Nodes=[
            new() {Key="a",Time=10,Kind=RaidEvent.Ability,Ids=[1]},
            new() {Key="b",Time=20,Kind=RaidEvent.Ability,Ids=[2]},
            new() {Key="c",Time=30,Kind=RaidEvent.Ability,Ids=[3]},
            new() {Key="d",Time=40,Kind=RaidEvent.Ability,Ids=[4]}] };
        new CalloutDoc {v=1, tid=small.Identity,ter=small.Territory,job="WHM",items=[],
            skips=[new(){from="a",resume="b",gap=10},new(){from="c",resume="d",gap=10}]}.Apply(small,false);
        clock.Reset(small); clock.Seek(6);
        check(clock.Sync(RaidEvent.StartsUsing,1,remaining:4) && clock.Time==6 &&
            clock.View!.Find("c")==null && clock.View.Find("d")!.Time==30,"restore one range using ability-only cast");
        Tick(24); check(clock.Sync(RaidEvent.Ability,3) && clock.View!.Find("d")!.Time==40,"second range recalibrated");
        small.Nodes[1].Ids=[1]; clock.Seek(6);
        clock.Sync(RaidEvent.StartsUsing,1,remaining:4);
        check(clock.RestoredCount==0,"ambiguous retained ability cannot rewind");
    }
}
