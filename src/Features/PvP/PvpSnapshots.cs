using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using Intended = FFXIVClientStructs.FFXIV.Client.Enums.TerritoryIntendedUse;
using NativeActor = FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara;
using NativeCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using Territory = Lumina.Excel.Sheets.TerritoryType;

namespace AuraHud;

public sealed partial class GameData
{
    internal PvpMode DutyMode(uint territory)
    {
        if (!dataManager.GetExcelSheet<Territory>().TryGetRow(territory, out var area)) return PvpMode.None;
        var mode = (Intended)area.TerritoryIntendedUse.RowId switch
        {
            Intended.CrystallineConflict or Intended.CrystallineConflictCustomMatch => PvpMode.CrystallineConflict,
            Intended.Frontline => PvpMode.Frontline,
            Intended.RivalWings => PvpMode.RivalWings,
            _ => PvpMode.None,
        };
        if (mode != PvpMode.None) return mode;
        if (area.ContentFinderCondition.ValueNullable is { } duty)
        {
            if (duty.CrystallineConflictCasualRoulette || duty.CrystallineConflictRankedRoulette)
                return PvpMode.CrystallineConflict;
            if (duty.DailyFrontlineChallenge) return PvpMode.Frontline;
        }
        return PvpMode.None;
    }
}

public sealed unsafe partial class TriggerEngine
{
    private readonly PvpTracker pvpTracker = new(PvpSkillData.BuiltIn);
    private readonly PvpRelations pvpRelations = new();
    private readonly Dictionary<uint, uint> pvpSources = new();
    private readonly HashSet<uint> pvpAlive = new();
    private readonly Dictionary<uint, string> pvpNames = new();
    private HashSet<uint> pvpRecipients = new(), lastPvpRecipients = new();
    private (uint Area, bool Pvp, bool Den) pvpContext;
    private uint pvpSelf;
    private bool pvpError, pvpNeedsPlayers;
    internal PvpMode CurrentPvpMode { get; private set; }
    internal float SamuraiDistance { get; private set; }
    internal PvpDefenseBar? PvpDefense => pvpTracker.Defense;
    internal IReadOnlyList<PvpView> PvpHighlights => pvpTracker.Highlights;
    internal IReadOnlyList<(PvpView View, PvpSeverity Severity)> PvpAlerts => pvpTracker.Alerts;
    internal bool PlayPvpCue(SoundConfig cue, bool preempt) => sound.TryAlert(cue, Now, preempt);
#if AURAHUD_ADMIN
    internal PvpWorld? DenPreviewWorld { get; private set; }
#endif
    internal PvpView? PvpTarget => pvpTracker.Target;
    internal IReadOnlyList<PvpView> PvpNearby => pvpTracker.Nearby;

    private void ResetPvp()
    {
        pvpSelf = 0;
        pvpTracker.Clear();
        pvpNames.Clear();
        pvpSources.Clear();
        pvpAlive.Clear();
        pvpRecipients.Clear();
        pvpRelations.Clear();
        lastPvpRecipients.Clear();
    }

    private void PvpFailure(Exception ex)
    {
        ResetPvp();
        if (!pvpError) log.Warning(ex, "PvP observation unavailable");
        pvpError = true;
    }

    private bool PreparePvp(IPlayerCharacter? self, bool loading, uint area, bool pvp, bool den)
    {
        try
        {
            SamuraiDistance = float.PositiveInfinity;
#if AURAHUD_ADMIN
            DenPreviewWorld = null;
            if (LocalAccess.Active && !loading && pvp && den && self != null && self.Address != 0)
                DenPreviewWorld = PvpWorld.From(self.Position, self.HitboxRadius, self.Position, self.HitboxRadius, ((NativeActor*)self.Address)->Height);
#endif
            if (pvpContext != (area, pvp, den))
            {
                ResetPvp();
                CurrentPvpMode = !pvp ? PvpMode.None : den ? PvpMode.WolvesDen : data.DutyMode(area);
                pvpContext = (area, pvp, den);
            }
            if (!cfg.Enabled || !cfg.Pvp.Enabled || loading || self == null || CurrentPvpMode == PvpMode.None ||
                PvpSkillData.BuiltIn.Rules.Length == 0)
            {
                if (pvpSelf != 0) ResetPvp();
                return false;
            }
            if (pvpSelf != self.EntityId) ResetPvp();
            pvpSelf = self.EntityId;
            pvpNeedsPlayers = false;
            bool any = false;
            foreach (var r in PvpSkillData.BuiltIn.Rules)
            {
                if (!cfg.Pvp.Allows(r, CurrentPvpMode, cfg.Samurai.Enabled)) continue;
                any = true;
                if ((r.Scope == PvpScope.Nearby && (cfg.Pvp.NearbyLimit > 0 || r.AlertSeverity.HasValue ||
                    r.ThreatRange != null && cfg.Pvp.RingLimit > 0)) ||
                    !r.DefenseSlot && (r.ObserveType & PvpObserve.IncomingEffect) != 0)
                {
                    pvpNeedsPlayers = true;
                    break;
                }
            }
            if (!any) ResetPvp();
            return any;
        }
        catch (Exception ex) { PvpFailure(ex); return false; }
    }

    private bool PvpEnemy(IBattleChara actor, uint job, float now)
    {
        var flags = actor.StatusFlags;
        var key = new PvpIdentity(job, actor.GameObjectId, (uint)flags);
        if (pvpRelations.TryGet(actor.EntityId, key, now, out bool enemy)) return enemy;
        var relation = ActionManager.ClassifyTarget((NativeCharacter*)actor.Address);
        enemy = relation == ActionManager.TargetCategory.Enemy ||
            (relation is not (ActionManager.TargetCategory.Friendly or ActionManager.TargetCategory.Party or
                ActionManager.TargetCategory.Alliance or ActionManager.TargetCategory.Self) &&
             (flags & (StatusFlags.Hostile | StatusFlags.PartyMember | StatusFlags.AllianceMember)) == StatusFlags.Hostile);
        if (enemy) pvpNames[actor.EntityId] = actor.Name.TextValue;
        else pvpNames.Remove(actor.EntityId);
        pvpRelations.Store(actor.EntityId, key, now, enemy);
        return enemy;
    }

    // Consume the same target-first, deduplicated player list as Samurai. No pointers leave this tick.
    private void SamplePvp(IPlayerCharacter self, uint selected)
    {
        try
        {
            float now = Now;
            var config = cfg.Pvp;
            pvpTracker.BeginFrame(now, selected);
            pvpAlive.Clear();
            pvpSources.Clear();
            pvpRecipients.Clear();
            bool incoming = false;
            var origin = self.Position;
            foreach (var actor in recipients)
            {
                uint id = actor.EntityId;
                pvpRecipients.Add(id);
                if (id == self.EntityId || actor.IsDead || actor.CurrentHp == 0) continue;
                uint job = actor.ClassJob.RowId;
                var rules = PvpSkillData.BuiltIn.ForJob(job);
                if (rules.IsEmpty) continue;
                bool target = selected == id;
                var position = actor.Position;
                float distance = Vector3.DistanceSquared(origin, position);
                var world = PvpWorld.From(origin, self.HitboxRadius, position, actor.HitboxRadius, ((NativeActor*)actor.Address)->Height);
                PvpObserve observe = 0;
                foreach (var r in rules)
                {
                    if (!config.InScope(r, target, distance) ||
                        !config.Allows(r, CurrentPvpMode, cfg.Samurai.Enabled)) continue;
                    if (observe == 0)
                    {
                        pvpAlive.Add(id);
                        if (!PvpEnemy(actor, job, now)) break;
                    }
                    observe |= r.ObserveType;
                    pvpTracker.Track(id, actor.GameObjectId, pvpNames[id], r, world,
                        listed: target || distance <= config.NearbyDistance * config.NearbyDistance);
                }
                if ((observe & PvpObserve.Status) != 0)
                {
                    var statuses = actor.StatusList;
                    for (int i = 0; i < statuses.Length; i++)
                        if (statuses[i] is { StatusId: > 0 } st)
                            pvpTracker.Observe(id, job, PvpObserve.Status, st.StatusId, st.RemainingTime);
                }
                if ((observe & PvpObserve.Cast) != 0 && actor.IsCasting)
                    pvpTracker.Observe(id, job, PvpObserve.Cast, actor.CastActionId,
                        actor.TotalCastTime - actor.CurrentCastTime);
                if ((observe & PvpObserve.ActionResponse) != 0)
                {
                    ref readonly var cast = ref ((NativeActor*)actor.Address)->CastInfo;
                    ObservePvpAction(id, job, PvpObserve.ActionResponse, cast.ResponseActionType,
                        cast.ResponseActionId, cast.ResponseSpellId, cast.ResponseGlobalSequence, true);
                }
                if ((observe & PvpObserve.IncomingEffect) != 0)
                {
                    incoming = true;
                    pvpSources[id] = job;
                }
            }

            // The selected enemy is a recipient too, including for self-only Guard and Purify.
            // Resolve sources only after every actor has been classified, regardless of iteration order.
            if (incoming)
                foreach (var actor in recipients)
                {
                    uint recipient = actor.EntityId;
                    foreach (ref readonly var hit in ((NativeActor*)actor.Address)->ActionEffectHandler.IncomingEffects)
                    {
                        if (hit.GlobalSequence == 0 || hit.Target.ObjectId != recipient ||
                            !pvpSources.TryGetValue(hit.Source.ObjectId, out uint job)) continue;
                        ObservePvpAction(hit.Source.ObjectId, job, PvpObserve.IncomingEffect, (ActionType)hit.ActionType,
                            hit.ActionId, hit.SpellId, hit.GlobalSequence, lastPvpRecipients.Contains(recipient), recipient);
                    }
                }
            (lastPvpRecipients, pvpRecipients) = (pvpRecipients, lastPvpRecipients);
            pvpRelations.Retain(pvpAlive);
            foreach (var id in pvpNames.Keys)
                if (!pvpAlive.Contains(id)) pvpNames.Remove(id);
            pvpTracker.EndFrame(config.NearbyLimit, config);
            pvpError = false;
        }
        catch (Exception ex) { PvpFailure(ex); }
    }

    private void ObservePvpAction(uint source, uint job, PvpObserve type, ActionType actionType,
        uint action, uint spell, uint sequence, bool continuous, uint recipient = 0)
    {
        if (sequence == 0) return;
        if (spell != 0) pvpTracker.Observe(source, job, type, spell, 0, sequence, continuous, recipient);
        if (action != spell && actionType is ActionType.Action or ActionType.PvPAction)
            pvpTracker.Observe(source, job, type, action, 0, sequence, continuous, recipient);
    }
}
