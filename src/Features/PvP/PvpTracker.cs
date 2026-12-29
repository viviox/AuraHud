using System.Numerics;

namespace AuraHud;

internal enum PvpLbState { Unknown, ConfirmedUnavailable, ConfirmedReady }

internal readonly record struct PvpWorld(Vector3 Position, float HitboxRadius, float Distance,
    float HeightDelta, float SelfHitbox, Vector3 Head = default)
{
    internal static PvpWorld From(Vector3 self, float selfRadius, Vector3 enemy, float enemyRadius, float height = 0)
    {
        var d = enemy - self;
        // Visual fallback only. Body height never enters the skill distance check.
        var head = enemy + Vector3.UnitY * (float.IsFinite(height) && height > 0 ? height : 1.8f);
        return new(enemy, enemyRadius, MathF.Sqrt(d.X * d.X + d.Z * d.Z), Math.Abs(d.Y), selfRadius, head);
    }

    internal bool InRange(ThreatRangeSpec spec, PvpLbState lb, PvpConfig settings, out float radius)
    {
        radius = 0;
        if (lb == PvpLbState.ConfirmedUnavailable ||
            spec.RequireLbAvailable && lb == PvpLbState.Unknown && (!spec.ShowWhenLbUnknown || !settings.ShowWhenLbUnknown)) return false;
        if (!float.IsFinite(HeightDelta) || !float.IsFinite(Distance) || Distance < 0 ||
            spec.MaxVerticalDeltaYalms is float max && (!float.IsFinite(max) || HeightDelta > max)) return false;
        if (spec.BaseRadiusYalms is not float reach || !float.IsFinite(reach) || reach <= 0) return false;
        if (spec.IncludeDash && settings.IncludeDash)
        {
            if (spec.DashDistanceYalms is not float dash || !float.IsFinite(dash) || dash < 0) return false;
            reach += dash;
        }
        if (spec.IncludeHitboxRadius)
        {
            if (HitboxRadius < 0 || SelfHitbox < 0) return false;
            reach += HitboxRadius + SelfHitbox;
        }
        if (!float.IsFinite(reach) || Distance > reach) return false;
        radius = reach;
        return true;
    }
}

internal static class PvpProjection
{
    internal static bool Visible(bool projected, Vector2 point, Vector2 origin, Vector2 size) =>
        projected && float.IsFinite(point.X) && float.IsFinite(point.Y) &&
        point.X >= origin.X && point.Y >= origin.Y && point.X <= origin.X + size.X && point.Y <= origin.Y + size.Y;

    internal static bool ValidBody(Vector2 head, Vector2 feet, Vector2 size)
    {
        float height = feet.Y - head.Y;
        return height >= 3 && height < size.Y * .95f && Math.Abs(feet.X - head.X) <= height * .5f;
    }
}

internal readonly record struct PvpDefenseSlot(PvpState State, int Seconds)
{
    internal string Format(string active, string unknown) => State switch
    {
        PvpState.Active when Seconds > 0 => $"{active} {Seconds}s",
        PvpState.Estimated when Seconds > 0 => $"≈CD {Seconds}s",
        _ => unknown,
    };
}

internal readonly record struct PvpDefenseBar(uint Entity, uint Job, string Name,
    PvpDefenseSlot Guard = default, PvpDefenseSlot Purify = default);

internal enum PvpState { Unknown, Estimated, Casting, Active }
internal readonly record struct PvpView(uint Entity, string Name, PvpSkillRule Rule, PvpState State,
    int Seconds, int Recharging, PvpWorld World = default, PvpLbState Lb = PvpLbState.Unknown,
    bool IsTarget = false, bool Recent = false);

// Only value identifiers are retained. Refresh even an unchanged relationship for duels.
internal readonly record struct PvpIdentity(uint Job, ulong ObjectId, uint Flags);
internal sealed class PvpRelations
{
    private readonly Dictionary<uint, (PvpIdentity Key, bool Enemy, float Expires)> cache = new();
    public bool TryGet(uint id, PvpIdentity key, float now, out bool enemy)
    {
        if (cache.TryGetValue(id, out var item) && item.Key == key && now < item.Expires)
        {
            enemy = item.Enemy;
            return true;
        }
        cache.Remove(id);
        enemy = false;
        return false;
    }

    public void Store(uint id, PvpIdentity key, float now, bool enemy) => cache[id] = (key, enemy, now + 1);
    public void Retain(HashSet<uint> alive)
    {
        foreach (var id in cache.Keys)
            if (!alive.Contains(id)) cache.Remove(id);
    }
    public void Clear() => cache.Clear();
}

// Frame-local evidence, session-only history. Touch only living, in-scope enemies.
// An absent, dead, newly friendly or job-changed actor loses its history at EndFrame.
internal sealed class PvpTracker(PvpSkillData skills)
{
    private sealed class Entry(PvpSkillRule rule, ulong objectId, string name)
    {
        public readonly PvpSkillRule Rule = rule;
        public readonly ulong ObjectId = objectId;
        public readonly string Name = name;
        public long Frame, SequenceFrame;
        public uint Sequence;
        public bool Continuous, WasActive, Active, Casting, Spent;
        public float StatusLeft, CastLeft, NextCharge;
        public int Recharging;
        public PvpWorld? World;
        public PvpLbState Gauge;
        public float? LastUse, EnteredRange;
        public bool Listed;

        public void Spend(float now)
        {
            if (Spent || Rule.CooldownSeconds is not float cd) return;
            Spent = true;
            // A confirmed use can precede a previous estimate (early recovery/reset).
            if (Recharging == 0 || Rule.Charges == 1) NextCharge = now + cd;
            Recharging = Math.Min(Rule.Charges, Recharging + 1);
        }
    }

    private readonly Dictionary<(uint Entity, string RuleId), Entry> entries = new();
    private readonly List<PvpView> nearby = new();
    public IReadOnlyList<PvpView> Nearby => nearby;
    private readonly List<PvpView> highlights = new();
    private readonly List<(PvpView View, PvpSeverity Severity)> alerts = new();
    private readonly HashSet<uint> observedLbCooldown = new();
    public IReadOnlyList<PvpView> Highlights => highlights;
    public IReadOnlyList<(PvpView View, PvpSeverity Severity)> Alerts => alerts;
    private const float AlertSeconds = 1.5f; // on-screen pulse duration, unrelated to action timing
    public PvpDefenseBar? Defense { get; private set; }
    public PvpView? Target { get; private set; }
    private long frame;
    private float now;
    private uint selected;

    public void Clear()
    {
        Defense = null;
        Target = null;
        nearby.Clear();
        alerts.Clear();
        highlights.Clear();
        observedLbCooldown.Clear();
        entries.Clear();
    }

    public void BeginFrame(float time, uint target)
    {
        frame++;
        now = time;
        selected = target;
        Defense = null;
        Target = null;
        nearby.Clear();
        alerts.Clear();
        highlights.Clear();
        observedLbCooldown.Clear();
    }

    public void Track(uint entity, ulong objectId, string name, PvpSkillRule rule,
        PvpWorld? world = null, PvpLbState gauge = PvpLbState.Unknown, bool listed = true)
    {
        var key = (entity, rule.RuleId);
        if (!entries.TryGetValue(key, out var e) || e.ObjectId != objectId || e.Rule.JobId != rule.JobId)
            entries[key] = e = new(rule, objectId, name);
        if (e.Frame == frame) return;
        e.World = world;
        e.Gauge = gauge;
        e.Listed = listed;
        e.Continuous = e.Frame != 0 && e.Frame == frame - 1;
        e.Frame = frame;
        e.WasActive = e.Active;
        e.Active = e.Casting = e.Spent = false;
        e.StatusLeft = e.CastLeft = 0;
        while (e.Recharging > 0 && now >= e.NextCharge)
        {
            e.Recharging--;
            e.NextCharge += rule.CooldownSeconds.GetValueOrDefault();
        }
    }

    public void Observe(uint entity, uint job, PvpObserve type, uint id, float remaining = 0,
        uint sequence = 0, bool continuousRecipient = true, uint recipient = 0)
    {
        if (id == 0) return;
        foreach (var r in skills.Match(job, type, id))
        {
            if (r.DefenseSlot && type == PvpObserve.IncomingEffect && recipient != entity) continue;
            if (!entries.TryGetValue((entity, r.RuleId), out var e) || e.Frame != frame) continue;
            if (type == PvpObserve.Status)
            {
                e.Active = true;
                e.StatusLeft = Math.Max(e.StatusLeft, remaining);
                // A rising verified Purify status can recover a missed self response.
                // Never restart a running estimate for the same buff or infer use on first sight.
                if (e.Continuous && !e.WasActive &&
                    ((r.ObserveType & (PvpObserve.ActionResponse | PvpObserve.IncomingEffect)) == 0 ||
                     r.DefenseSlot && e.Recharging == 0))
                    e.Spend(now);
            }
            else if (type == PvpObserve.Cast)
            {
                e.Casting = true;
                e.CastLeft = Math.Max(e.CastLeft, remaining); // a cast can still be interrupted
            }
            else
            {
                if (sequence == 0) continue;
                if (sequence == e.Sequence)
                {
                    if (e.SequenceFrame != frame) continue;
                }
                else
                {
                    if (e.Sequence != 0 && unchecked((int)(sequence - e.Sequence)) < 0) continue;
                    e.Sequence = sequence;
                    e.SequenceFrame = frame;
                    e.Spent = false; // distinct sequences can be sampled together after a slow frame
                }
                // Baseline old responses silently, including effects on newly visible recipients.
                if (e.Continuous && continuousRecipient && !e.Spent)
                {
                    e.LastUse = now;
                    e.Spend(now);
                }
            }
        }
    }

    private static int Compare(PvpView a, PvpView b)
    {
        if ((a.State == PvpState.Unknown && !a.Recent) != (b.State == PvpState.Unknown && !b.Recent))
            return a.State == PvpState.Unknown && !a.Recent ? 1 : -1;
        // Long gauge estimates must not pin the only row over a new cast, status or release.
        static bool Current(PvpView v) => v.Recent || v.State is PvpState.Casting or PvpState.Active;
        if (Current(a) != Current(b)) return Current(a) ? -1 : 1;
        int order = b.Rule.Priority.CompareTo(a.Rule.Priority);
        if (order == 0) order = b.State.CompareTo(a.State);
        if (order == 0) order = a.Entity.CompareTo(b.Entity);
        return order != 0 ? order : string.CompareOrdinal(a.Rule.RuleId, b.Rule.RuleId);
    }

    // A real per-enemy sample can supersede an estimate. Never derive readiness from elapsed time.
    internal static PvpLbState Availability(PvpLbState gauge, bool observedCooldown) =>
        gauge != PvpLbState.Unknown ? gauge :
        observedCooldown ? PvpLbState.ConfirmedUnavailable : PvpLbState.Unknown;

    private static int CompareHighlight(PvpView a, PvpView b)
    {
        int c = b.Rule.Priority.CompareTo(a.Rule.Priority);
        if (c == 0) c = b.IsTarget.CompareTo(a.IsTarget);
        if (c == 0) c = a.World.Distance.CompareTo(b.World.Distance);
        if (c == 0) c = a.Entity.CompareTo(b.Entity);
        return c != 0 ? c : string.CompareOrdinal(a.Rule.RuleId, b.Rule.RuleId);
    }

    private void CollectThreat(Entry e, PvpView view, PvpConfig c)
    {
        if (view.Rule.ThreatRange == null && view.Rule.AlertSeverity is { } severity &&
            (e.Active || e.Casting || e.LastUse is float used && now - used < AlertSeconds))
            alerts.Add((view, severity));
        if (view.Rule.ThreatRange is { } spec)
        {
            if (c.RingLimit <= 0 || e.World is not { } world || !world.InRange(spec, view.Lb, c, out _))
            {
                e.EnteredRange = null;
                return;
            }
            e.EnteredRange ??= now;
            InsertBest(highlights, view, c.RingLimit, CompareHighlight);
            var cue = spec.EntryCue ?? c.RangeCue;
            if (c.EnterRangeAlert && now - e.EnteredRange.Value < AlertSeconds)
                alerts.Add((view, cue == PvpRangeCue.High ? PvpSeverity.Critical : PvpSeverity.Warning));
        }
    }

    private static void InsertBest(List<PvpView> rows, PvpView view, int limit, Comparison<PvpView> compare)
    {
        int at = 0;
        while (at < rows.Count && compare(rows[at], view) < 0) at++;
        if (at >= limit) return;
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].Entity != view.Entity) continue;
            if (i < at) return;
            rows.RemoveAt(i);
            break;
        }
        rows.Insert(at, view);
        if (rows.Count > limit) rows.RemoveAt(limit);
    }

    public void EndFrame(int limit, PvpConfig? settings = null)
    {
        // Gauge gain can be accelerated. The configured window only shortens the tooltip estimate.
        foreach (var (key, entry) in entries)
        {
            if (entry.Frame != frame || entry.Rule.Category != PvpCategory.LB ||
                entry.LastUse is not float used || entry.Rule.CooldownSeconds is not float cd) continue;
            entry.NextCharge = used + cd * (settings?.LbEstimatePercent ?? 100) / 100f;
            entry.Recharging = now < entry.NextCharge && entry.Gauge != PvpLbState.ConfirmedReady ? 1 : 0;
            if (entry.Recharging != 0) observedLbCooldown.Add(key.Entity);
        }
        limit = Math.Clamp(limit, 0, PvpConfig.MaxRows);
        foreach (var (key, e) in entries)
        {
            if (e.Frame != frame) { entries.Remove(key); continue; }
            var state = e.Active ? PvpState.Active : e.Casting ? PvpState.Casting :
                e.Recharging > 0 ? PvpState.Estimated : PvpState.Unknown;
            float seconds = e.Active ? e.StatusLeft : e.Casting ? e.CastLeft :
                e.Recharging > 0 ? e.NextCharge - now : 0;
            bool needsLb = e.Rule.Category == PvpCategory.LB || e.Rule.ThreatRange?.RequireLbAvailable == true;
            var lb = Availability(e.Gauge, needsLb && observedLbCooldown.Contains(key.Entity));
            var view = new PvpView(key.Entity, e.Name, e.Rule, state,
                float.IsFinite(seconds) ? (int)MathF.Ceiling(seconds) : 0, e.Recharging,
                e.World.GetValueOrDefault(), lb, IsTarget: key.Entity == selected,
                Recent: e.LastUse is float at && now - at < AlertSeconds);
            if (e.Rule.DefenseSlot)
            {
                if (view.IsTarget)
                {
                    var bar = Defense ?? new PvpDefenseBar(key.Entity, e.Rule.JobId, e.Name);
                    var slot = new PvpDefenseSlot(state, view.Seconds);
                    Defense = e.Rule.RuleId == "adv.guard" ? bar with { Guard = slot } : bar with { Purify = slot };
                }
                continue;
            }
            if (settings != null) CollectThreat(e, view, settings);
            if (!e.Listed) continue;
            if (key.Entity == selected)
            {
                if (Target is not { } target || Compare(view, target) < 0) Target = view;
                continue;
            }
            if (limit <= 0 || e.Rule.Scope != PvpScope.Nearby) continue;
            // Keep the full estimate for the selected enemy, not a long list of stale LB timers.
            if (!view.Recent && state is PvpState.Estimated or PvpState.Unknown) continue;
            InsertBest(nearby, view, limit, Compare);
        }
    }
}
