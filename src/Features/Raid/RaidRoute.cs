namespace AuraHud;

// Wire format mirrors planner Skip. A null resume suppresses the rest of this pull.
public sealed class RaidSkip
{
    public required string from;
    public required string? resume;
    public required double gap;
}

// All inferred state belongs to one pull. Neither the source nodes nor imported rules are edited.
internal sealed class RaidRoute
{
    private sealed class Cut(int first, int from, int end, double saved)
    {
        public readonly int First = first, From = from, End = end;
        public readonly double Saved = saved;
        public double Shift;
        public bool Restored, Confirmed;
    }

    private readonly RaidTimeline source;
    private readonly List<Cut> cuts;
    private readonly Dictionary<string, int> positions;
    internal RaidTimeline View { get; private set; }
    internal int RestoredCount => cuts.Count(c => c.Restored);

    internal static List<RaidSkip>? Select(RaidTimeline chart, string job, bool ignoreJob)
    {
        if (!chart.ShowPlans) return null;
        List<RaidSkip>? common = null, preview = null;
        foreach (var plan in chart.Plans)
        {
            if (!chart.IsActive(plan) || plan.skips == null) continue;
            if (plan.job == job) return plan.skips;
            if (plan.job == "ALL") common = plan.skips;
            preview ??= plan.skips;
        }
        return common ?? (ignoreJob ? preview : null);
    }

    private static bool Visible(RaidNode n) => !n.Hidden && n.Name is not ("--sync--" or "同步" or "重置");
    private static double Round(double value) => Math.Round(value, 3, MidpointRounding.AwayFromZero);

    private static Dictionary<string, int> Index(RaidTimeline chart)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < chart.Nodes.Count; i++) map.Add(chart.Nodes[i].Key, i);
        return map;
    }

    internal static void Validate(RaidTimeline chart, List<RaidSkip> skips)
    {
        if (skips.Count != 0) Compile(chart.Nodes, Index(chart), skips);
    }

    // Same half-open intervals, hidden sync rows and millisecond rounding as projectTimeline.
    private static List<Cut> Compile(List<RaidNode> nodes, Dictionary<string, int> index, List<RaidSkip> skips)
    {
        if (skips.Count > nodes.Count) throw new InvalidDataException("skips");
        var result = new List<Cut>(skips.Count);
        foreach (var s in skips)
        {
            int end = nodes.Count;
            if (s == null || string.IsNullOrEmpty(s.from) || !index.TryGetValue(s.from, out int from) ||
                !Visible(nodes[from]) || (s.resume != null && (!index.TryGetValue(s.resume, out end) ||
                end < from || !Visible(nodes[end])))) throw new InvalidDataException("skips: node");
            int prev = from - 1;
            while (prev >= 0 && !Visible(nodes[prev])) prev--;
            double span = Round(Round(nodes[Math.Min(end, nodes.Count - 1)].Time) - (prev < 0 ? 0 : Round(nodes[prev].Time)));
            if (!double.IsFinite(s.gap) || s.gap < 0 || s.gap > span || (s.resume == null && s.gap != 0))
                throw new InvalidDataException("skips: gap");
            result.Add(new(prev + 1, from, end, Round(span - s.gap)));
        }
        result.Sort((a,b) => a.First.CompareTo(b.First));
        for (int i = 1; i < result.Count; i++)
            if (result[i].First <= result[i-1].End) throw new InvalidDataException("skips: overlap");
        return result;
    }

    internal RaidRoute(RaidTimeline chart, List<RaidSkip> skips)
    {
        source = chart;
        positions = Index(chart);
        cuts = Compile(chart.Nodes, positions, skips);
        View = Build();
    }

    internal (int first, int end, float shift) Segment(RaidSkip selected)
    {
        var key = positions[selected.from];
        var cut = cuts.Single(c => c.From == key);
        return (cut.First, cut.End, (float)cut.Shift);
    }

    private float? Translate(float time, bool jump)
    {
        double saved = 0;
        foreach (var cut in cuts)
        {
            if (cut.Restored) continue;
            if (time < source.Nodes[cut.From].Time) break;
            if (cut.End == source.Nodes.Count) return null;
            float landing = source.Nodes[cut.End].Time;
            if (time < landing) return jump ? (float)Round(landing - saved - cut.Saved) : null;
            saved += cut.Saved;
        }
        return (float)Round(time - saved);
    }

    private RaidTimeline Build()
    {
        var nodes = new List<RaidNode>(source.Nodes.Count);
        int cursor = 0;
        double shift = 0;
        void Keep(int until)
        {
            while (cursor < until)
            {
                var n = source.Nodes[cursor++];
                nodes.Add(n.Project((float)Round(n.Time - shift), n.Jump is float t ? Translate(t, true) : null));
            }
        }
        foreach (var cut in cuts)
        {
            if (cut.Restored) continue;
            Keep(cut.First);
            cut.Shift = shift;
            cursor = cut.End;
            shift += cut.Saved;
        }
        Keep(source.Nodes.Count);
        var cues = new List<RaidCue>();
        foreach (var cue in source.Cues)
        {
            if (cue.NodeKey.Length != 0) cues.Add(cue);
            else if (Translate(cue.Time, false) is float time) cues.Add(cue.Project(time));
        }
        return source.Project(nodes, cues);
    }

    // Only an observed retained anchor closes the fallback window. Clock progress alone
    // is not evidence that the group really pushed the boss.
    internal void Confirm(RaidNode node)
    {
        if (!positions.TryGetValue(node.Key, out int index)) return;
        foreach (var cut in cuts)
            if (cut.End <= index) cut.Confirmed = true;
    }

    // A projected landing can be too early if the intermission lasts longer than
    // planned. Only a unique opening action can pull the clock back to that landing.
    internal bool IsPendingLanding(RaidNode node, float delay)
    {
        if (delay is <= 0 or > 45 || !positions.TryGetValue(node.Key, out int index)) return false;
        foreach (var cut in cuts)
        {
            if (cut.Restored || cut.Confirmed || cut.End > index) continue;
            if (source.Nodes[index].Time - source.Nodes[cut.End].Time <= 45) return true;
        }
        return false;
    }

    private static float? Expected(RaidNode node, RaidEvent kind, uint id, float remaining, float elapsed)
    {
        if (node.Matches(kind, id, "")) return node.Time + (kind == RaidEvent.StartsUsing ? elapsed : 0);
        if (kind == RaidEvent.StartsUsing && remaining is > 0 and <= 60 &&
            node.Matches(RaidEvent.Ability, id, "")) return node.Time - remaining;
        return null;
    }

    internal bool TryRestore(RaidEvent kind, uint id, float remaining, float elapsed, float time,
        out RaidNode? anchor, out float target, out HashSet<string>? deferred)
    {
        anchor = null;
        target = 0;
        deferred = null;
        if (id == 0 || kind is not (RaidEvent.StartsUsing or RaidEvent.Ability)) return false;
        Cut? restore = null;
        float closest = float.MaxValue;
        bool ambiguous = false;
        foreach (var cut in cuts)
        {
            if (cut.Confirmed || cut.Restored || cut.From == cut.End) continue;
            for (int i = cut.First; i < cut.End; i++)
            {
                var n = source.Nodes[i];
                if (n.Force || n.Jump.HasValue || Expected(n, kind, id, remaining, elapsed) is not float at) continue;
                // The planner also trims invisible helpers immediately before the
                // landing. A cast belonging to that retained hit is not a skipped hit.
                if (n.Hidden && n.Kind == RaidEvent.StartsUsing && cut.End < source.Nodes.Count &&
                    source.Nodes[cut.End].Matches(RaidEvent.Ability, id, "") &&
                    remaining > 0 && Math.Abs(source.Nodes[cut.End].Time - at - remaining) < 1) continue;
                at -= (float)cut.Shift;
                float distance = Math.Abs(at - time);
                if (distance > Math.Clamp(time < at ? n.Before : n.After, 3, 8)) continue;
                if (restore != null && restore != cut && Math.Abs(distance - closest) < .25f) ambiguous = true;
                if (distance >= closest) continue;
                if (closest - distance >= .25f) ambiguous = false;
                closest = distance;
                anchor = n;
                restore = cut;
                target = Math.Max(0, at);
            }
        }
        if (restore == null || ambiguous) return false;
        // A repeated ID may describe the retained branch just as well. Do not rewind on a tie.
        foreach (var n in View.Nodes)
            if (Expected(n, kind, id, remaining, elapsed) is float at && Math.Abs(at - time) <= closest + .25f)
                return false;

        restore.Restored = true;
        deferred = new(StringComparer.Ordinal);
        for (int i = restore.End; i < source.Nodes.Count; i++) deferred.Add(source.Nodes[i].Key);
        View = Build();
        anchor = View.Find(anchor!.Key);
        if (anchor != null) Confirm(anchor);
        return true;
    }
}
