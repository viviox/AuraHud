using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.DutyState;
using FFXIVClientStructs.FFXIV.Client.Game;
using NativeBattleChara = FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara;
using NativeCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Category = FFXIVClientStructs.FFXIV.Client.Game.ActionManager.TargetCategory;

namespace AuraHud;

// No game objects or pointers cross the framework/draw boundary.
internal sealed class SamuraiDiagnostics
{
    public uint Area, Id, Job, Hp;
    public bool Dead;
    public bool? AttackTarget;
    public bool Pvp, ExcludingDen, DuelArea, Targetable, InTable, ResolvedFromTable, ReadError;
    public string Module = "", Kind = "-", Wrapper = "-";
    public SamuraiGate Gate = new(false, "sam.noTarget");
    public StatusFlags Flags;
    public Category? Relation;
    public readonly List<uint> Statuses = new(), Sources = new();
}

public sealed unsafe partial class TriggerEngine
{
    private readonly SamuraiTracker samurai = new();
    private readonly List<IBattleChara> recipients = new(80);
    private HashSet<uint> previouslyVisible = new(), visibleNow = new();
    private readonly List<uint> kuzushiSources = new();
    private (uint Territory, float Time)? opening;
    private bool trackingSamurai, samuraiError;
    private float diagnosticsUntil = -1;
    private SamuraiDiagnostics? diagnostics;
    internal SamuraiView Samurai { get; private set; }
    internal int SamuraiCount => samurai.Count;

#if AURAHUD_ADMIN
    internal SamuraiDiagnostics? RequestSamuraiDiagnostics()
    {
        if (!LocalAccess.Active) return null;
        if (Now > diagnosticsUntil) diagnostics = null;
        diagnosticsUntil = Now + .5f;
        return diagnostics;
    }

#endif
    internal void ClearSamurai()
    {
        samurai.Clear();
        Samurai = default;
        trackingSamurai = false;
        previouslyVisible.Clear();
        visibleNow.Clear();
        opening = null;
    }

    internal void SamuraiCue(SoundConfig soundConfig) => sound.TryAlert(soundConfig, Now);

    private void SamuraiDutyStart(IDutyStateEventArgs args)
    {
        // API 15 fires this for the real Duty Start, never for a late arrival/reconnect.
        if (cfg.Enabled && cfg.Samurai.Enabled && client.IsPvPExcludingDen)
            opening = (args.TerritoryType.RowId, Now);
    }

    private void SamuraiReadError(Exception ex, SamuraiDiagnostics? debug)
    {
        if (debug != null) debug.ReadError = true;
        if (!samuraiError) log.Warning(ex, "AuraHud PvP sample incomplete. Retrying on the next framework tick.");
        samuraiError = true;
    }

    private void UpdateSamurai(IPlayerCharacter? self, bool loading)
    {
        var c = cfg.Samurai;
        bool pvp = client.IsPvP, den = !client.IsPvPExcludingDen;
        bool enabled = cfg.Enabled && c.Loaded(pvp, !den);
        uint area = client.TerritoryType;
        bool collectPvp = PreparePvp(self, loading, area, pvp, den);
        var debug = LocalAccess.Active && Now <= diagnosticsUntil ? new SamuraiDiagnostics
        {
            Area = area, Pvp = pvp, ExcludingDen = !den,
            DuelArea = condition[ConditionFlag.InDuelingArea],
            Module = !cfg.Enabled ? "sam.off" : !c.Enabled ? "sam.disabled" : !pvp ? "sam.outside" :
                den && !c.IncludeDen ? "sam.excluded" : loading || self == null ? "sam.loading" : "sam.running",
        } : null;
        diagnostics = debug;
        if (!enabled)
        {
            if (trackingSamurai || opening.HasValue) ClearSamurai();
            if (debug == null && !collectPvp) return;
        }
        else
        {
            Samurai = default;
            var start = opening is { } signal && signal.Territory == area && !den ? signal.Time : (float?)null;
            opening = null;
            trackingSamurai = true;
            samurai.BeginFrame(area, den, Now, start);
        }
        visibleNow.Clear();
        if (loading || self == null)
        {
            previouslyVisible.Clear();
            if (debug != null) debug.Gate = new(false, "sam.loading");
            return;
        }

        uint selected = 0;
        kuzushiSources.Clear();
        try
        {
            bool sampleSamurai = enabled || debug != null;
            if (sampleSamurai)
            {
                var statuses = self.StatusList;
                for (int i = 0; i < statuses.Length; i++)
                    if (statuses[i] is { StatusId: SamuraiTracker.Kuzushi } mark)
                        kuzushiSources.Add(mark.SourceId);
                debug?.Sources.AddRange(kuzushiSources);
            }

            var target = targets.Target;
            bool haveEnemy = false;
            if (target != null && target.Address != 0)
            {
                selected = target.EntityId;
                if (debug != null)
                {
                    debug.Id = selected;
                    debug.Kind = target.ObjectKind.ToString();
                    debug.Wrapper = target.GetType().Name;
                    debug.Gate = new(false, "sam.noBattle");
                }
                // Read current selection first, even if it isn't enumerable or targetable.
                if (target is IBattleChara direct)
                {
                    haveEnemy = sampleSamurai && SampleSamurai(direct, self.EntityId, true, pvp, den, enabled, debug);
                    if (IsPlayer(direct) && selected is not (0 or 0xE0000000))
                    {
                        visibleNow.Add(selected);
                        recipients.Add(direct);
                    }
                }
            }

            if (sampleSamurai || pvpNeedsPlayers || selected != 0 && recipients.Count == 0)
            {
                foreach (var obj in objects.PlayerObjects)
                {
                    if (obj is not IBattleChara player || player.Address == 0 || !IsPlayer(player)) continue;
                    uint id = player.EntityId;
                    if (id is 0 or 0xE0000000) continue;
                    bool current = id == selected;
                    if (current && debug != null) debug.InTable = true;
                    if (!visibleNow.Add(id)) continue; // Never overwrite the direct sample on the same tick.
                    recipients.Add(player);
                    if (current && debug != null) debug.ResolvedFromTable = true;
                    if (!sampleSamurai) continue;
                    if (!current && (!enabled || id == self.EntityId || player.ClassJob.RowId != SamuraiTracker.Job)) continue;
                    haveEnemy |= SampleSamurai(player, self.EntityId, current, pvp, den, enabled, current ? debug : null);
                }
            }

            if (cfg.Pvp.Enabled && enabled && haveEnemy && target is { Address: not 0 })
                SamuraiDistance = PvpWorld.From(self.Position, self.HitboxRadius, target.Position, target.HitboxRadius).Distance;
            if (collectPvp) SamplePvp(self, selected);
            if (enabled && haveEnemy) ReadSamuraiEffects();
            if (enabled) (previouslyVisible, visibleNow) = (visibleNow, previouslyVisible);
        }
        catch (Exception ex)
        {
            previouslyVisible.Clear();
            if (collectPvp) ResetPvp();
            SamuraiReadError(ex, debug);
        }
        finally { recipients.Clear(); }

        // Keep a valid direct observation even if a later background/effect read failed.
        if (enabled)
            Samurai = samurai.Evaluate(c, selected, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(kuzushiSources));
    }

    private static bool IsPlayer(IBattleChara actor) => actor is IPlayerCharacter || actor.ObjectKind == ObjectKind.Pc;

    private bool SampleSamurai(IBattleChara player, uint self, bool selected, bool pvp, bool den,
        bool enabled, SamuraiDiagnostics? debug)
    {
        uint id = player.EntityId, job = player.ClassJob.RowId;
        uint hp = player.CurrentHp;
        bool pc = IsPlayer(player), dead = player.IsDead, alive = !dead && hp != 0;
        var flags = player.StatusFlags;
        bool hostile = (flags & StatusFlags.Hostile) != 0;
        Category? relation = null;
        bool? attackTarget = null;
        if (pvp && pc && job == SamuraiTracker.Job && alive && id != self && id is not (0 or 0xE0000000))
        {
            // A read-only game query for action targeting category. Never select or use an action.
            try { relation = ActionManager.ClassifyTarget((NativeCharacter*)player.Address); }
            catch (Exception ex) { SamuraiReadError(ex, debug); }
            if (selected)
            {
                // 29537 is hostile-only in Action. This checks target eligibility, not
                // possession of the action, LB charge or readiness. False is not a veto.
                try { attackTarget = ActionManager.CanUseActionOnTarget(SamuraiTracker.Zantetsuken, (NativeObject*)player.Address); }
                catch (Exception ex) { SamuraiReadError(ex, debug); }
            }
        }
        var gate = SamuraiGate.Check(id, self, pc, job, alive,
            enemy: relation == Category.Enemy, attackTarget: attackTarget == true,
            hostile: hostile, markSource: kuzushiSources.Contains(id),
            grouped: (flags & (StatusFlags.PartyMember | StatusFlags.AllianceMember)) != 0 ||
                relation is Category.Party or Category.Alliance,
            friendly: relation is Category.Self or Category.Friendly,
            allowUnknown: selected && pvp && (!den || condition[ConditionFlag.InDuelingArea]));
        if (debug != null)
        {
            debug.Job = job;
            debug.Hp = hp;
            debug.Dead = dead;
            debug.AttackTarget = attackTarget;
            debug.Flags = flags;
            debug.Relation = relation;
            debug.Targetable = player.IsTargetable;
            debug.Gate = gate;
        }
        bool? active = false;
        if (gate.Accepted || debug != null)
        {
            try
            {
                var list = player.StatusList;
                for (int i = 0; i < list.Length; i++)
                {
                    uint status = list[i]?.StatusId ?? 0;
                    if (status == 0) continue;
                    debug?.Statuses.Add(status);
                    if (status == SamuraiTracker.Chiten) active = true;
                }
            }
            catch (Exception ex)
            {
                if (active != true) active = null;
                SamuraiReadError(ex, debug);
            }
        }
        if (!enabled) return false;
        if (!gate.Accepted)
        {
            if (!alive && pc && job == SamuraiTracker.Job && id != self && id is not (0 or 0xE0000000) && hostile)
                samurai.Observe(id, false, false);
            return false;
        }
        samurai.Observe(id, true, active);
        return true;
    }

    private void ReadSamuraiEffects()
    {
        // Instants need a completed response, not CastActionId. Defeated recipients
        // can still carry the effect of the hit that just killed them.
        foreach (var player in recipients)
        {
            var actor = (NativeBattleChara*)player.Address;
            if (actor == null) continue;
            uint recipient = player.EntityId;
            if (player.ClassJob.RowId == SamuraiTracker.Job)
            {
                ref readonly var cast = ref actor->CastInfo;
                if (IsZantetsuken(cast.ResponseActionType, cast.ResponseActionId, cast.ResponseSpellId))
                    samurai.Effect(recipient, SamuraiTracker.Zantetsuken, cast.ResponseGlobalSequence);
            }
            bool continuous = previouslyVisible.Contains(recipient);
            foreach (ref readonly var effect in actor->ActionEffectHandler.IncomingEffects)
            {
                if (effect.GlobalSequence == 0 || effect.Target.ObjectId != recipient ||
                    !IsZantetsuken((ActionType)effect.ActionType, effect.ActionId, effect.SpellId)) continue;
                samurai.Effect(effect.Source.ObjectId, SamuraiTracker.Zantetsuken, effect.GlobalSequence, continuous);
            }
        }
    }

    private static bool IsZantetsuken(ActionType type, uint action, uint spell) =>
        spell == SamuraiTracker.Zantetsuken ||
        (type is ActionType.Action or ActionType.PvPAction && action == SamuraiTracker.Zantetsuken);
}
