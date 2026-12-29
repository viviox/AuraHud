namespace AuraHud;

internal enum PvpSeverity { Fallback, Info, Warning, Critical, Lethal }

internal readonly record struct PvpAlert(string RuleId, uint EntityId, PvpSeverity Severity,
    bool Target, float Distance, string? Text, bool Flash, SoundConfig? Sound, float Triggered = 0)
{
    internal static int Compare(PvpAlert a, PvpAlert b)
    {
        int c = b.Severity.CompareTo(a.Severity);
        if (c == 0) c = b.Target.CompareTo(a.Target);
        if (c == 0) c = a.Distance.CompareTo(b.Distance);
        if (c == 0) c = b.Triggered.CompareTo(a.Triggered);
        if (c == 0) c = string.CompareOrdinal(a.RuleId, b.RuleId);
        return c != 0 ? c : a.EntityId.CompareTo(b.EntityId);
    }
}

internal readonly record struct PvpAlertLine(PvpAlert Alert, int Count)
{
    internal string Label => Count == 1 ? Alert.Text! : $"{Alert.Text} ×{Count}";
}

// Resolve once per draw. Keep entry times separate from the current distances and label text.
// A rejected sound is never queued for later playback.
internal sealed class PvpAlertArbiter
{
    private readonly Dictionary<(string Rule, uint Entity), PvpAlert> current = new();
    private readonly Dictionary<(string Rule, uint Entity), PvpAlert> previous = new();
    private readonly Dictionary<string, float> sounded = new();
    // A lower severity must also respect a longer, still-active high-priority rule window.
    private readonly float[] protectedUntil = new float[(int)PvpSeverity.Lethal + 1];
    private readonly Dictionary<string, PvpAlertLine> grouped = new();
    private readonly List<PvpAlertLine> lines = new();
    private float now, edgeSince, lastSoundAt = float.NegativeInfinity;
    private PvpSeverity lastSeverity;
    public IReadOnlyList<PvpAlertLine> Lines => lines;
    public PvpAlert? Edge { get; private set; }
    public PvpAlert? Sound { get; private set; }
    public bool Preempt { get; private set; }

    internal static bool Coordinates(PvpConfig config, bool editing, bool preview) =>
        config.Enabled && !editing && !preview;

    public void Reset()
    {
        current.Clear();
        previous.Clear();
        lines.Clear();
        grouped.Clear();
        sounded.Clear();
        Array.Clear(protectedUntil);
        Preempt = false;
        lastSoundAt = float.NegativeInfinity;
        Edge = Sound = null;
    }

    public void Begin(float time)
    {
        now = time;
        current.Clear();
        grouped.Clear();
        lines.Clear();
        Sound = null;
        Preempt = false;
    }

    public void Submit(PvpAlert request)
    {
        var key = (request.RuleId, request.EntityId);
        bool continuing = previous.TryGetValue(key, out var old) && request.Severity == old.Severity;
        request = request with
        {
            Distance = float.IsFinite(request.Distance) ? Math.Max(0, request.Distance) : float.PositiveInfinity,
            Triggered = continuing ? old.Triggered : now,
        };
        if (!current.TryGetValue(key, out var existing) || PvpAlert.Compare(request, existing) < 0)
            current[key] = request;
    }

    public void SubmitSamurai(SamuraiView view, SamuraiConfig config, float distance, string text, SoundConfig? cue)
    {
        if (!config.Enabled || view.Level is not (SamuraiLevel.Lethal or SamuraiLevel.Kuzushi)) return;
        bool lethal = view.Level == SamuraiLevel.Lethal;
        Submit(new(lethal ? "sam.lethal" : "sam.kuzushi", view.Target,
            lethal ? PvpSeverity.Lethal : PvpSeverity.Critical, view.Target != 0, distance,
            lethal || config.ShowKuzushiText ? text : null, true, cue));
    }

    public void Resolve(PvpConfig config)
    {
        PvpAlert? bestEdge = null;
        foreach (var (key, a) in current)
        {
            if (!string.IsNullOrEmpty(a.Text))
            {
                grouped.TryGetValue(a.RuleId, out var group);
                grouped[a.RuleId] = new(group.Count == 0 || PvpAlert.Compare(a, group.Alert) < 0
                    ? a : group.Alert, group.Count + 1);
            }
            if (a.Flash && (bestEdge is not { } edge || PvpAlert.Compare(a, edge) < 0)) bestEdge = a;
            if (a.Sound is not { Source: not SoundSource.None } sound ||
                previous.TryGetValue(key, out var prior) && prior.Severity == a.Severity) continue;
            if (sounded.TryGetValue(a.RuleId, out float last) &&
                now - last < Math.Max(config.RuleSoundGap, sound.MinInterval)) continue;
            if (now < protectedUntil[(int)a.Severity] ||
                now - lastSoundAt < config.GlobalSoundGap && a.Severity <= lastSeverity) continue;
            if (Sound is not { } winner || PvpAlert.Compare(a, winner) < 0) Sound = a;
        }

        // Hold only a still-live owner. A higher severity can always take over immediately.
        if (Edge is { } held && bestEdge is { } challenger && now - edgeSince < config.EdgeHold &&
            current.TryGetValue((held.RuleId, held.EntityId), out var active) && active.Flash &&
            active.Severity >= challenger.Severity)
            bestEdge = active;
        if (bestEdge is { } next && (Edge is not { } old || next.RuleId != old.RuleId || next.EntityId != old.EntityId))
            edgeSince = now;
        Edge = bestEdge;
        Preempt = Sound is { } chosen && now - lastSoundAt < config.GlobalSoundGap && chosen.Severity > lastSeverity;

        foreach (var line in grouped.Values)
        {
            int at = 0;
            while (at < lines.Count && PvpAlert.Compare(lines[at].Alert, line.Alert) < 0) at++;
            if (at >= config.CenterLines) continue;
            lines.Insert(at, line);
            if (lines.Count > config.CenterLines) lines.RemoveAt(config.CenterLines);
        }
        previous.Clear();
        foreach (var pair in current) previous.Add(pair.Key, pair.Value);
    }

    // Only successful playback reserves the global and per-rule cooldowns.
    public void Played(PvpConfig config)
    {
        if (Sound is not { } winner) return;
        float until = now + Math.Max(config.RuleSoundGap, winner.Sound!.MinInterval);
        for (int i = 0; i < (int)winner.Severity; i++)
            protectedUntil[i] = Math.Max(protectedUntil[i], until);
        lastSeverity = winner.Severity;
        sounded[winner.RuleId] = lastSoundAt = now;
    }
}
