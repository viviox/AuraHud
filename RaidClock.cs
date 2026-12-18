namespace AuraHud;

// The chart clock is independent of target selection and brief out-of-combat transitions.
// Offset is applied only to presentation and cue thresholds, never to anchor windows.
internal sealed class RaidClock
{
    public RaidTimeline? Chart { get; private set; }
    public bool Running { get; private set; }
    public float Time { get; private set; }
    public float Display => Time + (Chart?.Offset ?? 0);
    public RaidNode? LastAnchor { get; private set; }
    public readonly List<RaidCue> Crossed = new();
    private readonly HashSet<Guid> fired = new();
    private bool inCombat;
    private float previous;

    public void Reset(RaidTimeline? chart = null, bool combat = false)
    {
        Chart = chart;
        Running = false;
        Time = 0;
        LastAnchor = null;
        inCombat = combat;
        Crossed.Clear();
        fired.Clear();
    }

    public void Combat(bool active)
    {
        if (active && !inCombat && !Running && Chart != null) Seek(0, true);
        inCombat = active;
    }

    public void Seek(float seconds, bool start = false)
    {
        Time = Math.Max(0, seconds);
        Running = Chart != null;
        previous = Display - (start ? .001f : 0);
        fired.Clear();
        Crossed.Clear();
        LastAnchor = null;
    }

    public bool Sync(RaidEvent kind, uint id, string text = "")
    {
        if (!Running || Chart == null) return false;
        RaidNode? best = null;
        foreach (var n in Chart.Nodes)
        {
            if (Time < n.Time - n.Before || Time > n.Time + n.After || !n.Matches(kind, id, text)) continue;
            if (best == null || Math.Abs(Time - n.Time) < Math.Abs(Time - best.Time)) best = n;
        }
        if (best == null) return false;
        MoveTo(best, 0);
        return true;
    }

    private void MoveTo(RaidNode n, float overshoot)
    {
        float to = n.Jump ?? n.Time;
        if (to < Time && n.Jump.HasValue) fired.Clear(); // explicit loop, unlike minor clock corrections
        if (n.Jump.HasValue || Math.Abs(to - Time) > 3)
        {
            previous = to + Chart!.Offset - .001f;
            Crossed.Clear();
        }
        Time = to + overshoot;
        LastAnchor = n;
    }

    public void Advance(float delta, uint job, PartyRole role)
    {
        Crossed.Clear();
        if (Chart == null || !Running) return;
        float next = Time + Math.Max(delta, 0);
        foreach (var n in Chart.Nodes)
        {
            if (!n.Force || !n.Jump.HasValue || n.Time <= Time || n.Time > next) continue;
            MoveTo(n, next - n.Time);
            next = Time;
            break;
        }
        Time = next;
        foreach (var cue in Chart.Cues)
        {
            if (fired.Contains(cue.Id) || Chart.Due(cue) is not float due || due <= previous || due > Display) continue;
            fired.Add(cue.Id);
            if (cue.Allows(job, role)) Crossed.Add(cue);
        }
        previous = Display;
    }
}

internal readonly record struct RaidObservation(RaidEvent Kind, uint Id, string Text, float Time, uint Territory);
internal readonly record struct RaidPulse(RaidCue Cue, float Until);

internal sealed class RaidHistory
{
    public readonly List<RaidObservation> Records = new();
    public bool Record(RaidEvent kind, uint id, string text, float clock, float now, uint territory = 0)
    {
        // Merge multi-hit recipients, not distinct later uses of the same skill.
        if (recent.TryGetValue((kind, id, text), out float then) && now - then < .35f) return false;
        if (recent.Count >= 256) recent.Clear();
        recent[(kind, id, text)] = now;
        if (Records.Count >= 200) Records.RemoveAt(0);
        Records.Add(new(kind, id, text, clock, territory));
        return true;
    }
    private readonly Dictionary<(RaidEvent, uint, string), float> recent = new();
    public void Clear() { Records.Clear(); recent.Clear(); }
}
