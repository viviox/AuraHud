using System.Numerics;

namespace AuraHud;

public sealed class SamuraiConfig
{
    public bool Enabled;
    public bool IncludeDen = true;
    public float LbSeconds = 120, OpeningSeconds = 120, BufferSeconds = 25, ChitenSeconds = 24;
    public bool WarnDuringCooldown;
    public bool FallbackKuzushi = true, ShowKuzushiText = true;
    public bool LowFlash;
    public float EdgeWidth = 64, EdgeAlpha = .64f, Frequency = 2.5f;
    // Centers relative to the viewport center, independent of resolution.
    public Vector2 WarningOffset = new(0, -140), TagOffset = new(0, -78);
    public float WarningSize = 36, TagSize = 18, Opacity = 1;
    public SoundConfig LethalSound = new(), KuzushiSound = new();

    public bool Loaded(bool pvp, bool excludingDen) => Enabled && pvp && (IncludeDen || excludingDen);
}

internal enum SamuraiLevel { Hidden, Lethal, Kuzushi, Red, Yellow, Green }
internal enum LbEstimate { Unknown, Soon, Cooling, Opening }

// The selected player may be absent from PlayerObjects. Neither IsTargetable
// (a momentary interaction flag) nor Hostile alone identifies a PvP opponent.
internal readonly record struct SamuraiGate(bool Accepted, string Reason)
{
    internal static SamuraiGate Check(uint id, uint self, bool player, uint job, bool alive,
        bool enemy, bool attackTarget, bool hostile, bool markSource, bool grouped, bool friendly, bool allowUnknown)
    {
        if (id is 0 or 0xE0000000) return new(false, "sam.badId");
        if (id == self) return new(false, "sam.self");
        if (!player) return new(false, "sam.notPlayer");
        if (job != SamuraiTracker.Job) return new(false, "sam.notSam");
        if (!alive) return new(false, "sam.dead");
        // A duel can change the effective relationship between party members.
        if (enemy) return new(true, "sam.enemy");
        if (attackTarget) return new(true, "sam.attackTarget");
        if (markSource) return new(true, "sam.source");
        if (grouped) return new(false, "sam.grouped");
        if (hostile) return new(true, "sam.hostile");
        if (friendly) return new(false, "sam.friendly");
        return allowUnknown ? new(true, "sam.uncertain") : new(false, "sam.noEvidence");
    }
}

internal readonly record struct SamuraiView(SamuraiLevel Level, uint Target, LbEstimate Lb,
    float LbLeft, bool Active, float ChitenLeft)
{
    public bool Safe => Lb is LbEstimate.Cooling or LbEstimate.Opening;
    public static SamuraiView Preview(SamuraiLevel level, bool active) => new(level,
        level == SamuraiLevel.Kuzushi ? 0u : 1u,
        level switch { SamuraiLevel.Yellow => LbEstimate.Soon, SamuraiLevel.Green => LbEstimate.Cooling, _ => LbEstimate.Unknown },
        level switch { SamuraiLevel.Yellow => 12, SamuraiLevel.Green => 84, _ => 0 },
        active || level == SamuraiLevel.Lethal, level == SamuraiLevel.Yellow ? 8 : 0);
}

/// <summary>Session-only, keyed by EntityId. Unknown is never interpreted as a safe cooldown.</summary>
internal sealed class SamuraiTracker
{
    public const uint Job = 34, ChitenAction = 29533, Zantetsuken = 29537, Chiten = 1240, Kuzushi = 3202;
    private sealed class Enemy
    {
        public long Seen;
        public bool Continuous, Alive;
        public bool? Active;
        public float? LastChitenAt, LastLbAt;
        public uint LastSequence;
        public long SequenceFrame;
    }

    private readonly Dictionary<uint, Enemy> enemies = new();
    private uint territory;
    private bool den;
    private float? started;
    private long frame;
    private float sampleTime;
    public int Count => enemies.Count;

    public void Clear()
    {
        enemies.Clear();
        started = null;
        territory = 0;
        frame = 0;
    }

    public void BeginFrame(uint area, bool inDen, float now, float? dutyStart = null)
    {
        if (territory != area || den != inDen || dutyStart.HasValue) Clear();
        territory = area;
        den = inDen;
        sampleTime = now;
        if (!den && dutyStart.HasValue) started = dutyStart;
        frame++;
    }

    public void Observe(uint entity, bool alive, bool? active)
    {
        if (!enemies.TryGetValue(entity, out var enemy))
            enemies[entity] = enemy = new();
        enemy.Continuous = enemy.Seen != 0 && enemy.Seen == frame - 1 && enemy.Alive;
        enemy.Seen = frame;
        enemy.Alive = alive;
        // The first sighting can be mid-buff. Don't start a full cooldown on a stale status.
        // A missing status sample must neither hide LB nor invent an off -> on edge.
        if (alive && active == true && enemy.Continuous && enemy.Active == false) enemy.LastChitenAt = sampleTime;
        enemy.Active = alive ? active : false;
    }

    // The same effect may be visible on the caster and several recipients for many ticks.
    // Seed existing entries silently when the actor or recipient first enters observation.
    public void Effect(uint entity, uint action, uint sequence, bool freshRecipient = true)
    {
        if (action != Zantetsuken || sequence == 0 || !enemies.TryGetValue(entity, out var enemy) ||
            enemy.Seen != frame) return;
        // A new recipient can be visited before a continuously visible one for the same cast.
        if (enemy.LastSequence == sequence)
        {
            if (enemy.SequenceFrame != frame) return;
        }
        else
        {
            if (enemy.LastSequence != 0 && unchecked((int)(sequence - enemy.LastSequence)) < 0) return;
            enemy.LastSequence = sequence;
            enemy.SequenceFrame = frame;
        }
        if (enemy.Continuous && freshRecipient) enemy.LastLbAt = sampleTime;
    }

    private SamuraiView Target(SamuraiConfig c, uint id, bool requireAlive)
    {
        if (!enemies.TryGetValue(id, out var e) || e.Seen != frame || requireAlive && !e.Alive) return default;
        float chiten = e.LastChitenAt is float start ? Math.Max(0, start + c.ChitenSeconds - sampleTime) : 0;
        float lb = e.LastLbAt is float cast ? Math.Max(0, cast + c.LbSeconds - sampleTime) : 0;
        var estimate = lb <= 0 ? LbEstimate.Unknown :
            lb <= c.BufferSeconds ? LbEstimate.Soon : LbEstimate.Cooling;
        if (!e.LastLbAt.HasValue && started is float zero && sampleTime < zero + c.OpeningSeconds)
        {
            estimate = LbEstimate.Opening;
            lb = zero + c.OpeningSeconds - sampleTime;
        }
        var level = estimate switch
        {
            LbEstimate.Unknown => SamuraiLevel.Red,
            LbEstimate.Soon => SamuraiLevel.Yellow,
            _ => SamuraiLevel.Green,
        };
        return new(level, id, estimate, lb, e.Active == true, chiten);
    }

    public SamuraiView Evaluate(SamuraiConfig c, uint selected, ReadOnlySpan<uint> sources)
    {
        var view = Target(c, selected, true);
        if (view.Active && (!view.Safe || c.WarnDuringCooldown))
            return view with { Level = SamuraiLevel.Lethal };

        foreach (var source in sources)
        {
            if (view.Target != 0 && source == view.Target)
            {
                if (!view.Safe) return view with { Level = SamuraiLevel.Kuzushi };
                continue;
            }
            if (!c.FallbackKuzushi) continue;
            // A safe selected target cannot vouch for a different or unknown applier.
            var other = Target(c, source, false);
            if (other.Safe) continue;
            if (other.Target == 0 && started is float zero && sampleTime < zero + c.OpeningSeconds) continue;
            return view with { Level = SamuraiLevel.Kuzushi };
        }
        return view;
    }
}

internal sealed class SamuraiCues
{
    private SamuraiLevel previous;
    private uint target;
    private float lethalAt = -1000, markedAt = -1000;

    public void Reset() => previous = SamuraiLevel.Hidden;

    public SoundConfig? Enter(SamuraiView view, SamuraiConfig config, float now)
    {
        bool entered = previous != view.Level || view.Level == SamuraiLevel.Lethal && target != view.Target;
        previous = view.Level;
        target = view.Target;
        if (!entered) return null;
        bool lethal = view.Level == SamuraiLevel.Lethal;
        if (!lethal && view.Level != SamuraiLevel.Kuzushi) return null;
        var sound = lethal ? config.LethalSound : config.KuzushiSound;
        ref float last = ref (lethal ? ref lethalAt : ref markedAt);
        if (sound.Source == SoundSource.None || now - last < sound.MinInterval) return null;
        last = now;
        return sound;
    }
}
