using AuraHud;

internal static class ReplayTests
{
    public static void Run(Action<bool, string> check)
    {
        foreach (string name in new[] { "dsr.json", "fru.json" })
        {
            var chart = RaidIO.Import(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "timelines", name)));
            int index = Enumerable.Range(1, chart.Nodes.Count - 3).First(i =>
            {
                var a = chart.Nodes[i]; var b = chart.Nodes[i+1]; var c = chart.Nodes[i+2];
                return a.Time > 10 && a.Hidden && !a.Force && a.Kind == RaidEvent.StartsUsing && a.Ids.Length > 0 &&
                    b.Matches(RaidEvent.Ability, a.Ids[0], "") && !b.Hidden && !c.Hidden && c.Kind == RaidEvent.Ability;
            });
            var cut = new RaidSkip { from = chart.Nodes[index+1].Key, resume = chart.Nodes[index+2].Key, gap = 0 };
            chart.Plans.Add(new() { v=1, tid=chart.Identity, ter=chart.Territory, job="WHM", items=[], skips=[cut] });
            foreach (bool missed in new[] { false, true })
            {
                var trial = new RaidReplay(chart, "WHM", cut, missed);
                var clock = new RaidClock();
                trial.Seek(clock, trial.End, 24, PartyRole.Healer);
                check(trial.Recovered == missed && (clock.View!.Find(cut.from) != null) == missed, "full chart " + name);
            }
        }
        Exercise(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FRU-Rehearsal.json")), check);
        if (Environment.GetEnvironmentVariable("AH_REPLAY_FILE") is { } path)
            Exercise(File.ReadAllText(path), check);
    }

    private static void Exercise(string file, Action<bool, string> check)
    {
        var chart = RaidIO.Import(file);
        var original = RaidIO.Export(chart);
        var plan = chart.Plans.Single();
        var cut = plan.skips!.Single();
        var clock = new RaidClock();
        const PartyRole role = PartyRole.Healer;
        check(!chart.Enabled && plan.job == "ALL" && chart.Nodes.Count == 4, "opt-in drill");
        foreach (bool missed in new[] { true, false })
        {
            var trial = new RaidReplay(chart, plan.job, cut, missed);
            trial.Seek(clock, trial.Start, 24, role);
            check(clock.View!.Find(cut.from) == null && clock.RestoredCount == 0, "start on compressed route");
            var ticks = new List<string>();
            var icons = new List<uint>();
            var digits = new List<int>();
            for (int i = 0; i < 1000 && !trial.Complete; i++)
            {
                trial.Advance(clock, .05f, 24, role);
                clock.Cards.Sample(clock.View!, clock.Display, clock.JobName, clock.IgnoreJob, true, trial.Position);
                ticks.AddRange(clock.Cards.Ticks);
                foreach (var card in clock.Cards.Active)
                {
                    var icon = card.Item.act.Single();
                    if (icons.LastOrDefault() != icon) icons.Add(icon);
                    if (card.Digit > 0 && digits.LastOrDefault() != card.Digit) digits.Add(card.Digit);
                }
            }
            var expected = missed ? "321321321" : "321321";
            check(trial.Complete && trial.Recovered == missed, "trial branch");
            check(string.Concat(ticks) == expected && string.Concat(digits) == expected,
                "countdown audio and digits " + string.Concat(ticks) + "/" + string.Concat(digits));
            check(icons.SequenceEqual(plan.items.Where(item => missed || item.k != cut.from)
                .Select(item => item.act.Single())), "exact skill icons in order");
            check(Math.Abs(clock.View!.Find(cut.resume!)!.Time - (missed ? 28.4f : 17.2f)) < .001f, "landing");
            check(trial.RecoveryId == (missed ? chart.Nodes[1].Ids[0] : 0), "recovery ID persists");
            trial.Seek(clock, 10, 24, role);
            check(!trial.Recovered && !trial.Observed && clock.Cards.Ticks.Count == 0, "scrub before branch");
            trial.Seek(clock, 12, 24, role);
            check(trial.Recovered == missed && clock.Crossed.Count == 0, "rebuild correct branch silently");
            check(RaidIO.Export(chart) == original, "does not change saved plans");
        }
        chart.Nodes[1].Ids = chart.Nodes[2].Ids = [];
        bool rejected = false;
        try { _ = new RaidReplay(chart, plan.job, cut, true); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected, "no invented cast in unanchored section");
    }
}
