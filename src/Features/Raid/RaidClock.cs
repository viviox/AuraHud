namespace AuraHud;

// The chart clock is independent of target selection and brief out-of-combat transitions.
// Offset is applied only to presentation and cue thresholds, never to anchor windows.
internal sealed class RaidClock
{
    public RaidTimeline? Chart { get; private set; }
    private RaidRoute? route;
    private bool previewOriginal;
    private List<RaidSkip>? selected;
    internal RaidTimeline? View => route?.View ?? Chart;
    internal int RestoredCount => route?.RestoredCount ?? 0;
    public bool Running { get; private set; }
    public float Time { get; private set; }
    public float Display => Time + (Chart?.Offset ?? 0);
    public RaidNode? LastAnchor { get; private set; }
    public readonly List<RaidCue> Crossed = new();
    private readonly HashSet<Guid> fired = new();
    internal readonly CardClock Cards = new();
    internal string JobName = "";
    internal bool IgnoreJob { get; set; }
    private bool inCombat, catchUp;
    internal int JumpSerial { get; private set; }
    private float previous;

    public void Reset(RaidTimeline? chart = null, bool combat = false)
    {
        Chart = chart;
        route = null; selected = null; previewOriginal = false;
        Running = false;
        Time = 0;
        LastAnchor = null;
        catchUp = false;
        inCombat = combat;
        Crossed.Clear();
        Cards.Clear();
        fired.Clear();
    }

    internal void ChangePlan()
    {
        Cards.Clear();
        Crossed.Clear();
        RefreshRoute(true);
    }

    public void Combat(bool active)
    {
        if (active && !inCombat && !Running && Chart != null) Seek(0, true);
        inCombat = active;
    }

    private void RefreshRoute(bool reset = false)
    {
        if (Chart == null) return;
        var plan = previewOriginal ? null : RaidRoute.Select(Chart, JobName, IgnoreJob);
        if (!reset && selected == plan) return;
        selected = plan;
        route = null;
        if (plan is { Count: > 0 })
        {
            // An edited base chart may no longer have both endpoints. Leave the source intact.
            try { route = new RaidRoute(Chart, plan); }
            catch (InvalidDataException) { route = null; }
        }
        if (!reset) { JumpSerial++; Cards.Clear(); }
    }

    public void Seek(float seconds, bool start = false, RaidNode? preview = null)
    {
        previewOriginal = false;
        RefreshRoute(true);
        if (preview != null && View != null)
        {
            // A direct preview of a standby card should still play at its original time.
            if (View.Find(preview.Key) is { } projected) seconds += projected.Time - preview.Time;
            else { previewOriginal = true; RefreshRoute(true); }
        }
        Time = Math.Max(0, seconds);
        Running = Chart != null;
        previous = Display - (start ? .001f : 0);
        Cards.Clear();
        fired.Clear();
        Crossed.Clear();
        LastAnchor = null;
        catchUp = false;
    }

    public bool Sync(RaidEvent kind, uint id, string text = "", float remaining = 0, float elapsed = 0)
    {
        if (!Running || View == null) return false;
        if (route != null && route.TryRestore(kind, id, remaining, elapsed, Time,
            out var recovered, out float targetTime, out var deferred))
        {
            // Re-arm only the prematurely forecast part, not past casts or live event ticks.
            foreach (var cue in route.View.Cues)
                if (deferred!.Contains(cue.NodeKey) || cue.NodeKey == "" && cue.Time > targetTime)
                    fired.Remove(cue.Id);
            Cards.WithdrawForecast(deferred!);
            Time = targetTime;
            LastAnchor = recovered;
            previous = Display - .001f;
            catchUp = true;
            Crossed.Clear();
            JumpSerial++;
            return true;
        }
        RaidNode? best = null;
        foreach (var n in View.Nodes)
        {
            if (Time < n.Time - n.Before || Time > n.Time + n.After || !n.Matches(kind, id, text)) continue;
            if (best == null || Math.Abs(Time - n.Time) < Math.Abs(Time - best.Time)) best = n;
        }
        // Explicit windows and jumps always take precedence over inferred transitions.
        if (best != null) { MoveTo(best, 0); return true; }
        if (id == 0 || kind is not (RaidEvent.StartsUsing or RaidEvent.Ability)) return false;

        var candidate = Unique(kind, id, out bool repeated);
        if (repeated) return false;
        float lead = 0;
        if (candidate == null && kind == RaidEvent.StartsUsing && remaining is > 0 and <= 60)
        {
            // A resolution-only anchor can be timed before the hit from a live cast bar.
            candidate = Unique(RaidEvent.Ability, id, out _);
            lead = remaining;
        }
        if (candidate == null || candidate.Jump.HasValue || candidate.Force) return false;
        float target = candidate.Time - lead;
        if (target <= Time)
        {
            if (lead == 0 && CanReturnFromBranch(candidate))
            {
                MoveTo(candidate, 0);
                return true;
            }
            if (route == null || !route.IsPendingLanding(candidate, Time - target)) return false;
            MoveTo(candidate, -lead);
            return true;
        }
        if (Time < target - candidate.Before && LastAnchor == null) return false;
        string? phase = null;
        int transitions = 0;
        float previousNode = 0, padding = 0;
        foreach (var n in View.Nodes)
        {
            if (n.Time <= Time) phase = n.Phase;
            else if (n.Time <= candidate.Time)
            {
                if (n.Force && n.Jump.HasValue) return false;
                if (phase != null && phase != n.Phase)
                {
                    if (++transitions > 1) return false;
                    // Cactbot leaves artificial gaps between phases (e.g. DSR P2 -> P3).
                    // Only discount a gap for the opening mechanics of the very next phase.
                    if (candidate.Time - n.Time <= 45 && n.Time - previousNode >= 120)
                        padding = n.Time - Math.Max(Time, previousNode);
                }
                phase = n.Phase;
            }
            else break;
            previousNode = n.Time;
        }
        if (target - Time - padding > 120) return false;
        MoveTo(candidate, -lead);
        return true;
    }

    // A director signal can be unavailable after a conditional jump (Dancing Mad P3).
    // Only the unique opening cast or its own resolution may return within that
    // transition's original window. Never snap back based on elapsed time alone.
    private bool CanReturnFromBranch(RaidNode candidate)
    {
        if (LastAnchor?.Jump is not float branch || branch > Time || candidate.Time >= branch ||
            candidate.Time <= LastAnchor.Time || candidate.Phase == LastAnchor.Phase) return false;
        RaidNode? opening = null;
        foreach (var n in View!.Nodes)
        {
            if (n.Time > candidate.Time) break;
            if (n.Time <= LastAnchor.Time || n.Phase != candidate.Phase) continue;
            if (opening == null)
            {
                if (n.Kind != RaidEvent.Unresolved || !n.Original.Contains("ActorControl {") ||
                    Time > n.Time + n.After) return false;
                opening = n;
                continue;
            }
            if (n.Kind == RaidEvent.StartsUsing)
                return n == candidate || (candidate.Kind == RaidEvent.Ability &&
                    n.Ids.SequenceEqual(candidate.Ids));
            if (n.Kind == RaidEvent.Ability) return false;
        }
        return false;
    }

    private RaidNode? Unique(RaidEvent kind, uint id, out bool repeated)
    {
        RaidNode? found = null;
        repeated = false;
        foreach (var node in View!.Nodes)
        {
            if (!node.Matches(kind, id, "")) continue;
            if (found != null) { repeated = true; return null; }
            found = node;
        }
        return found;
    }

    private void MoveTo(RaidNode n, float overshoot)
    {
        float to = (n.Jump ?? n.Time) + overshoot;
        if (to < Time && n.Jump.HasValue) { fired.Clear(); Cards.Clear(); } // explicit loop, unlike minor clock corrections
        if (n.Jump.HasValue || Math.Abs(to - Time) > 3)
        {
            JumpSerial++;
            catchUp = to > Time;
            previous = to + Chart!.Offset - .001f;
            Crossed.Clear();
        }
        Time = to;
        LastAnchor = n;
        if (!n.Force) route?.Confirm(n);
    }

    public void Advance(float delta, uint job, PartyRole role)
    {
        Step(delta);
        Collect(job, role);
    }

    // In live play sample the encounter between Step and Collect, so a cue that was
    // overtaken during this frame never reaches audio or consumes its trigger.
    internal void Step(float delta)
    {
        Crossed.Clear();
        if (Chart == null || !Running) return;
        RefreshRoute();
        float next = Time + Math.Max(delta, 0);
        foreach (var n in View!.Nodes)
        {
            if (!n.Force || !n.Jump.HasValue || n.Time <= Time || n.Time > next) continue;
            // Several mutually exclusive quotes can share the same timestamp.
            // Let Sync choose from the observed text, never by list order.
            if (n.Kind == RaidEvent.Dialogue && View.Nodes.Any(x => x != n && x.Force &&
                x.Time == n.Time && x.Jump != n.Jump)) continue;
            MoveTo(n, next - n.Time);
            next = Time;
            break;
        }
        Time = next;
    }

    internal void Collect(uint job, PartyRole role)
    {
        if (View == null || !Running) return;
        foreach (var cue in View.Cues)
        {
            if (fired.Contains(cue.Id) || View.Due(cue) is not float due || due > Display) continue;
            if (due <= previous && !catchUp) continue;
            if (catchUp && due + cue.Lead < Display - .001f) continue;
            fired.Add(cue.Id);
            if (IgnoreJob ? cue.Enabled : cue.Allows(job, role)) Crossed.Add(cue);
        }
        previous = Display;
        catchUp = false;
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
    public void ResetDedup() => recent.Clear();
    public void Clear() { Records.Clear(); ResetDedup(); }
}
