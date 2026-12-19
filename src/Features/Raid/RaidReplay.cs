namespace AuraHud;

// A local, virtual-time source of observations. Never send events to the client or the live recorder.
internal sealed class RaidReplay
{
    private readonly record struct Signal(float At, RaidEvent Kind, uint Id, float Remaining);
    private readonly List<Signal> signals = [];
    private readonly RaidTimeline chart;
    private int cursor;
    public readonly string Job;
    public readonly bool Missed;
    public float Start { get; private set; }
    public float End { get; private set; }
    public float Position { get; private set; }
    public uint RecoveryId { get; private set; }
    public uint LastId { get; private set; }
    public bool Complete => Position >= End;
    public bool Recovered { get; private set; }
    public bool Observed { get; private set; }

    public RaidReplay(RaidTimeline chart, string job, RaidSkip selected, bool missed)
    {
        if (!LocalAccess.Active) throw new InvalidDataException();
        this.chart = chart;
        Job = job;
        Missed = missed;
        var plan = RaidRoute.Select(chart, job, false) ?? throw new InvalidDataException();
        var route = new RaidRoute(chart, plan);
        var (first, end, shift) = route.Segment(selected);
        var nodes = chart.Nodes;
        float from = chart.Find(selected.from)!.Time - shift;
        var landing = selected.resume == null ? null : route.View.Find(selected.resume);
        if (missed && selected.resume == selected.from) throw new InvalidDataException();
        float retainedAt = landing?.Time ?? from;
        var branch = new List<Signal>();
        for (int i = first; i < end; i++)
        {
            var n = nodes[i];
            if (n.Ids.Length == 0 || n.Jump.HasValue || n.Force ||
                n.Kind is not (RaidEvent.StartsUsing or RaidEvent.Ability)) continue;
            uint id = n.Ids[0];
            float remaining = 0;
            if (n.Kind == RaidEvent.StartsUsing)
            {
                for (int j = i + 1; j < end; j++)
                    if (nodes[j].Matches(RaidEvent.Ability, id, ""))
                    {
                        remaining = nodes[j].Time - n.Time;
                        break;
                    }
            }
            branch.Add(new(n.Time - shift, n.Kind, id, remaining));
            // One cast and its resolution (or one instant) are enough to test re-lock.
            if (n.Kind == RaidEvent.Ability || remaining == 0) break;
            branch.Add(new(n.Time - shift + remaining, RaidEvent.Ability, id, 0));
            break;
        }
        if (missed && branch.Count == 0) throw new InvalidDataException();
        if (missed) signals.AddRange(branch);
        float firstEvent = branch.Count > 0 ? branch[0].At : from;
        Start = Math.Max(0, Math.Min(retainedAt, Math.Min(firstEvent, from)) - 12);
        float arrival = missed && landing != null ? nodes[end].Time - shift : retainedAt;
        End = Math.Max(arrival, missed ? Math.Max(from, branch[^1].At) : retainedAt) + 3;
        if (landing != null)
        {
            foreach (var n in route.View.Nodes.SkipWhile(n => n.Key != landing.Key))
            {
                if (n.Time < retainedAt || n.Time > retainedAt + 15 ||
                    n.Ids.Length == 0 || n.Jump.HasValue || n.Force ||
                    n.Kind is not (RaidEvent.StartsUsing or RaidEvent.Ability)) continue;
                float at = arrival + (n.Time - retainedAt);
                signals.Add(new(at, n.Kind, n.Ids[0], 0));
                End = Math.Max(End, at + 3);
                break;
            }
        }
        signals.Sort((a,b) => a.At.CompareTo(b.At));
    }

    // Scrubbing rebuilds the same branch without playing historical sound ticks.
    public void Seek(RaidClock clock, float position, uint job, PartyRole role)
    {
        if (!LocalAccess.Active) return;
        cursor = 0;
        RecoveryId = LastId = 0;
        Recovered = Observed = false;
        Position = Start;
        clock.Reset(chart);
        clock.JobName = Job;
        clock.IgnoreJob = false;
        clock.Seek(Start, Start == 0);
        if (position > Start)
        {
            Advance(clock, position - Start, job, role);
            clock.Crossed.Clear();
        }
    }

    public void Advance(RaidClock clock, float dt, uint job, PartyRole role)
    {
        if (!LocalAccess.Active) return;
        float next = Math.Clamp(Position + dt, Position, End);
        while (cursor < signals.Count && signals[cursor].At <= next)
        {
            var signal = signals[cursor++];
            clock.Step(Math.Max(0, signal.At - Position));
            Position = Math.Max(Position, signal.At);
            LastId = signal.Id;
            Observed = true;
            clock.Sync(signal.Kind, signal.Id, remaining: signal.Remaining);
            clock.Cards.Observe(chart, signal.Kind, signal.Id, signal.Remaining, Position);
            if (!Recovered && clock.RestoredCount > 0)
            {
                RecoveryId = signal.Id;
                Recovered = true;
            }
        }
        clock.Step(next - Position);
        Position = next;
        clock.Collect(job, role);
    }
}
