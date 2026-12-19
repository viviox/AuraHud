using AuraHud;

internal static class CalloutTests
{
    internal static void Run(Action<bool,string> check)
    {
        RouteTests.Run(check);
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"timelines","fru.json"));
        var chart = RaidIO.Import(json);
        var node = chart.Nodes.Single(n => n.Name == "罪壤断");
        var doc = new CalloutDoc
        {
            v = 1, tid = chart.Identity, ter = chart.Territory, job = "WHM",
            items = [new()
            {
                id = "c1", k = node.Key, ev = null, src = "usr", slot = "H1", lead = 3, cd = 3,
                txt = "确认连线，按序站位", orig = 1, act = [], p = "注意火雷", tier = 2,
                col = "#58a6ff", fl = 0, snd = "321"
            }]
        };
        var sample = CalloutCode.Encode(doc);
        Console.WriteLine(sample);
        var fixture = Environment.GetEnvironmentVariable("AH_PLANNER_CODES");
        if (fixture != null)
            foreach (var line in File.ReadLines(fixture))
                check(CalloutCode.Encode(CalloutCode.Decode(line, chart)) == sample, "web to native callout");
        var scoped = RaidIO.Import(json);
        var legacy = CalloutCode.Decode(sample, scoped);
        legacy.Apply(scoped,false);
        check(legacy.planName == null && scoped.ActivePlanName == "默认时间轴", "legacy default");
        foreach (var (axis,job) in new[]{("开荒","WHM"),("开荒","SCH"),("压阶段","WHM"),("开荒","WHM")})
        {
            var entry = CalloutCode.Decode(sample,scoped);
            entry.planName = axis;
            entry.job = job;
            entry.items[0].txt = axis + job;
            CalloutCode.Decode(CalloutCode.Encode(entry),scoped).Apply(scoped,false);
        }
        check(scoped.Plans.Count == 4 && scoped.FindPlan("开荒","SCH")!.items.Single().txt == "开荒SCH", "independent jobs");
        scoped.SelectPlan("压阶段","WHM");
        check(!scoped.Covers(node.Key,"SCH",false) && scoped.Covers(node.Key,"WHM",false), "selected timeline only");
        var config = new Configuration { Timelines = [scoped], SelectedTimelineId = scoped.Id };
        var restored = Newtonsoft.Json.JsonConvert.DeserializeObject<Configuration>(Newtonsoft.Json.JsonConvert.SerializeObject(config))!;
        var reopened = restored.Timelines.Single();
        reopened.RestoreSelection();
        check(restored.SelectedTimelineId == reopened.Id && reopened.ActivePlanName == "压阶段" && reopened.SelectedJob == "WHM", "restore selection");
        check(RaidIO.Import(RaidIO.Export(scoped)).Plans.Count == 4, "named native roundtrip");
        var fromBackup = new Configuration();
        check(AuraIO.TryImport(AuraIO.Export(config),out var backup,out _),"named backup");
        backup!.AppendTo(fromBackup);
        check(fromBackup.SelectedTimelineId != scoped.Id && fromBackup.SelectedTimelineId == fromBackup.Timelines.Single().Id &&
            fromBackup.Timelines.Single().ActivePlanName == "压阶段", "backup rekeys selection");
        check(scoped.SameBase(reopened), "identical timeline nodes");
        var scopedCards = new CardClock();
        scopedCards.Sample(reopened,node.Time-2,"WHM",false,true);
        check(scopedCards.Active.Single().Item.txt == "压阶段WHM" && scopedCards.Active[0].Digit == 2, "selected job countdown");
        scopedCards.Sample(reopened,node.Time-2,"SCH",false,true);
        check(scopedCards.Active.Count == 0 && !reopened.ReferenceCues, "empty job stays quiet");
        reopened.SelectPlan("开荒","SCH");
        scopedCards.Sample(reopened,node.Time-2,"SCH",false,true);
        check(scopedCards.Active.Single().Item.txt == "开荒SCH", "switch plan, same duty");
        if (Environment.GetEnvironmentVariable("AH_NAMED_SAMPLE") is { } file)
        {
            var exported = RaidIO.Import(File.ReadAllText(file + ".json"));
            var web = CalloutCode.Decode(File.ReadAllText(file + ".txt"),exported);
            check(exported.Cues.Count == 0 && exported.SelectedJob == "WHM" && exported.ActivePlanName == "开荒轴",
                "Chrome download has a single named job, no original cues");
            check(CalloutCode.Encode(exported.Plans.Single()) == CalloutCode.Encode(web),
                "Chrome JSON and AH1 match after native import");
        }
        var copy = CalloutCode.Decode(sample, chart);
        check(CalloutCode.Encode(copy) == sample && copy.items[0].txt == doc.items[0].txt, "AH1 raw deflate round trip");
        check(!AuraIO.TryImport(sample, out _, out _), "AH1 is not a full backup");
        check(copy.Filter(chart,_=>false)==0, "valid key without action");
        copy.Apply(chart,false);
        var again = RaidIO.Import(RaidIO.Export(chart));
        check(again.Identity == chart.Identity && again.Id != chart.Id && again.Plans.Single().Matches(again), "portable ID");
        check(chart.Covers(node.Key,"WHM",false) && !chart.Covers(node.Key,"SCH",false), "same node only");
        var saved = AuraIO.Export(new Configuration { Timelines = [chart] });
        check(AuraIO.TryImport(saved, out var all, out _) &&
            all!.Timelines[0].Plans.Single().Matches(all.Timelines[0]), "callouts in full backup");
        var edit = CalloutCode.Decode(sample, chart);
        edit.items[0].txt = "覆盖";
        edit.Apply(chart, true);
        check(chart.Plans.Single().items.Single().txt == "覆盖", "merge by item ID");
        chart.KeepCues = true;
        check(!chart.Covers(node.Key, "WHM", false), "keep original cues");
        chart.KeepCues = false;
        var clock = new RaidClock();
        clock.Reset(chart); clock.Seek(node.Time-3);
        var cards = clock.Cards;
        void At(float left,string job="WHM",bool any=false) => cards.Sample(chart,node.Time-left,job,any,true);
        At(3,"SCH"); check(cards.Active.Count == 0,"other job");
        At(3); check(cards.Ticks.Single()=="3" && cards.Active.Single().Digit==3,"countdown 3");
        At(2.4f); check(cards.Ticks.Count==0,"dedupe per frame");
        At(1.9f); check(cards.Ticks.Single()=="2","countdown 2");
        At(2.3f); check(cards.Ticks.Count==0,"dedupe on correction");
        At(.9f); check(cards.Ticks.Single()=="1","countdown 1");
        At(-1); check(cards.Active.Count==0,"card expires");
        clock.Seek(0); At(3,"SCH",true); check(cards.Ticks.Single()=="3","seek and ignore job");
        var timed = chart.Plans.Single().items.Single();
        var original = (timed.src, timed.p, timed.lead);
        timed.src = "mit"; timed.p = "提前 5s 释放 · 测试"; timed.lead = 10;
        At(11); check(cards.Active.Count == 0, "before early callout");
        At(8); check(cards.Active.Single().Digit == 3 && cards.Ticks.Single() == "3", "count to press, independent ticks");
        At(4); check(cards.Active.Count == 0, "expire after press");
        timed.src = "usr"; check(timed.PressOffset() == 0, "manual notes are plain text");
        (timed.src, timed.p, timed.lead) = original;
        clock.Seek(0);
        doc.job="ALL"; doc.Apply(chart,false);
        At(2); check(cards.Active.Count==2 && cards.Ticks.Count==1,"job + all, dedupe");
        var invalid = CalloutCode.Decode(sample, chart);
        invalid.items[0].act = [uint.MaxValue];
        check(invalid.Filter(chart,_=>false)==1,"reject unknown action");
        invalid = CalloutCode.Decode(sample, chart);
        invalid.items[0].k="missing";
        check(invalid.Filter(chart,_=>true)==1,"reject unknown node");
        doc.items[0].k=null;
        doc.items[0].ev=new(){type="action",ids=node.Ids};
        check(CalloutCode.Decode(CalloutCode.Encode(doc),chart).items[0].ev!.ids.SequenceEqual(node.Ids),"event retained");
        doc.job = "WHM";
        chart.Plans.Clear();
        doc.Apply(chart, false);
        clock.Seek(0);
        void Live(float now, string job = "WHM") => cards.Sample(chart, clock.Time, job, false, true, now);
        uint observed = node.Ids.First();
        cards.Observe(chart, RaidEvent.StartsUsing, observed, 5, 10);
        Live(11); check(cards.Active.Count == 0, "event waits until lead");
        Live(12, "SCH"); check(cards.Active.Count == 0, "event job filter");
        Live(12); check(cards.Ticks.Single() == "3", "observed cast countdown");
        Live(12.1f); check(cards.Ticks.Count == 0, "event tick dedup");
        clock.Seek(500);
        Live(12.2f); check(cards.Active.Count == 0, "event reset");
        cards.Observe(chart, RaidEvent.StartsUsing, observed, 2, 20);
        Live(20); check(cards.Ticks.Single() == "2", "early live cast");
        cards.Observe(chart, RaidEvent.Ability, observed, 0, 22);
        Live(22); check(cards.Ticks.Count == 0, "no double sound at resolution");
        Live(25); check(cards.Active.Count == 0, "event expires");
        cards.Observe(chart, RaidEvent.Ability, observed, 0, 26);
        Live(26); check(cards.Ticks.Single() == "tick", "instant without cast");
        cards.Observe(chart, RaidEvent.StartsUsing, observed, 2, 30);
        cards.Observe(chart, RaidEvent.Cancel, observed, 0, 31);
        Live(31); check(cards.Active.Count == 0, "cancel cast clears event");
        doc.items[0].ev!.type = "status";
        cards.Observe(chart, RaidEvent.GainsEffect, observed, 0, 40);
        Live(40); check(cards.Active.Count == 1 && cards.Ticks.Count == 1, "status event independent of raid time");
        foreach (var code in new[]{ "AH1:bad=", AuraIO.Export(new Configuration()), sample })
        {
            try { CalloutCode.Decode(code, new RaidTimeline { Territory = chart.Territory }); check(false,"unexpected import"); }
            catch (Exception e) when (e is FormatException or InvalidDataException or System.Text.Json.JsonException)
            { check(true,"wrong envelope or UUID"); }
        }
    }
}
