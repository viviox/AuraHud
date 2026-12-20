using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.DutyState;
using Dalamud.Game.Text;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Battle = FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara;

namespace AuraHud;

public sealed unsafe partial class TriggerEngine
{
    private readonly IChatGui chat;
    internal readonly RaidClock Raid = new();
    internal readonly RaidHistory RaidLog = new();
    internal readonly List<RaidPulse> Pulses = new();
    internal RaidTimeline? EditingRaid;
    internal RaidTimeline? Simulation { get; private set; }

    internal uint RaidJob;
    internal PartyRole RaidRole;
#if AURAHUD_ADMIN
    internal float RaidSpeed = 1;
    internal bool RaidPaused, IgnoreSimJob;
    internal RaidReplay? Replay { get; private set; }
    internal bool CanSimulate => LocalAccess.Active && cfg.Enabled && !condition[ConditionFlag.InCombat];
    internal void StopTools()
    {
        if (Simulation != null) { ResetRaid(); Raid.Reset(); }
        IgnoreSimJob = false;
        RaidSpeed = 1;
        diagnosticsUntil = -1;
        diagnostics = null;
        if (EditingRaid != null && LocalAccess.Practice(EditingRaid)) EditingRaid = null;
    }
#endif
    internal bool RaidPreview => Simulation != null;

    internal string PlayerJob => liveJob;
    private string liveJob = "";

    internal void RefreshPlan(RaidTimeline chart)
    {
        if (RaidPreview) { ResetRaid(); return; }
        if (Raid.Chart != chart) return;
        Pulses.Clear();
        lastCue.Clear();
        Raid.ChangePlan();
    }
    private uint liveJobId;
    private PartyRole liveRole;
    internal uint CurrentRaidArea => client.TerritoryType;
    private uint raidArea;
    private float lastRaidTick, nextRaidPoll;
    private bool raidError, baseline;
    private volatile bool raidDutyReset;
    private readonly Dictionary<Guid, float> lastCue = new();
    private readonly Dictionary<ulong, BossSample> bosses = new();
    private readonly List<ulong> staleBosses = new();
    private readonly HashSet<uint> enemyIds = new();
    private readonly HashSet<uint> sequences = new();
    private readonly Queue<uint> sequenceOrder = new();
    private readonly Queue<string> raidLines = new();
    private readonly List<IBattleChara> raidActors = new(32);
    private HashSet<uint> localEffects = new(), currentEffects = new();
    private readonly HashSet<uint> watchedObjects = new();
    private readonly HashSet<ulong> seenObjects = new();
    private int poll;
    private sealed class BossSample
    {
        public int Poll;
        public uint Cast, Sequence;
        public float CastTime, Remaining, Sampled;
        public HashSet<uint> Effects = new(), Current = new();
    }

    private void RaidChat(IChatMessage message)
    {
        if (!Raid.Running || Simulation != null ||
            message.LogKind is not (XivChatType.NPCDialogue or XivChatType.NPCDialogueAnnouncements)) return;
        var line = message.Message.TextValue.Trim();
        if (line.Length == 0) return;
        lock (raidLines)
        {
            if (raidLines.Count == 20) raidLines.Dequeue();
            raidLines.Enqueue(line.Length <= 512 ? line : line[..512]);
        }
    }

    private void RaidReset(IDutyStateEventArgs args)
    {
        raidDutyReset = true;
    }

    internal void ResetRaid(bool manual = true)
    {
        Simulation = null;
#if AURAHUD_ADMIN
        Replay = null;
        RaidPaused = false;
#endif
        Raid.JobName = liveJob;
        Raid.IgnoreJob = false;
        RaidJob = liveJobId;
        RaidRole = liveRole;
        bool combat = condition[ConditionFlag.InCombat];
        Raid.Reset(Raid.Chart, combat && !manual);
        Pulses.Clear();
        lastCue.Clear();
        ClearRaidSamples();
        lastRaidTick = Now;
    }

    private void ClearRaidSamples()
    {
        seenObjects.Clear();
        watchedObjects.Clear();
        if (Raid.Chart is { } timeline)
            foreach (var n in timeline.Nodes)
                if (n.Kind == RaidEvent.EventObject) watchedObjects.UnionWith(n.Ids);
        RaidLog.ResetDedup();
        bosses.Clear(); sequences.Clear(); sequenceOrder.Clear(); localEffects.Clear();
        lock (raidLines) raidLines.Clear();
        baseline = true;
        nextRaidPoll = 0;
    }

#if AURAHUD_ADMIN
    internal void SimulateRaid(RaidTimeline chart, float time, bool paused, string job, RaidReplay? replay = null)
    {
        if (!CanSimulate) return;
        ResetRaid();
        Simulation = chart;
        Replay = replay;
        raidArea = client.TerritoryType;
        Raid.Reset(chart);
        Raid.JobName = job;
        if (JobData.FindAbbr(job) is { } info)
        {
            RaidJob = info.Id;
            RaidRole = info.Role switch
            {
                JobRole.Tank => PartyRole.Tank,
                JobRole.Healer => PartyRole.Healer,
                _ => PartyRole.Dps
            };
        }
        Raid.IgnoreJob = replay == null && IgnoreSimJob;
        if (replay != null) replay.Seek(Raid, time, RaidJob, RaidRole);
        else Raid.Seek(time, time == 0);
        RaidPaused = paused;
    }

#endif
    private void UpdateRaid(IPlayerCharacter? self, bool loading)
    {
        if (cfg.Timelines.Count == 0 && Raid.Chart == null && !RaidPreview) return;
        float now = Now, dt = Math.Max(0, now - lastRaidTick);
        lastRaidTick = now;
        if (raidDutyReset)
        {
            raidDutyReset = false;
            if (Simulation == null) ResetRaid(false);
        }
        for (int i = Pulses.Count - 1; i >= 0; --i)
            if (Pulses[i].Until <= now) Pulses.RemoveAt(i);
#if AURAHUD_ADMIN
        if (Simulation != null && !CanSimulate) ResetRaid();
#endif
        if (raidArea != client.TerritoryType || !cfg.Enabled)
        {
            if (Raid.Chart != null || RaidPreview) { ResetRaid(false); Raid.Reset(); }
            raidArea = client.TerritoryType;
            if (!cfg.Enabled) return;
        }
        if (loading || self == null) return;
        var job = self.ClassJob;
        if (liveJobId != job.RowId)
        {
            liveJobId = job.RowId;
            liveJob = JobData.Find(liveJobId)?.Abbr ?? "";
            liveRole = job.ValueNullable is { } j ? PartyMemberInfo.FromRow(j.Role) : PartyRole.Any;
            if (Simulation == null)
            {
                Raid.JobName = liveJob;
                RaidJob = liveJobId;
                RaidRole = liveRole;
                Pulses.Clear();
            }
        }
        int beforeJump = Raid.JumpSerial;
#if AURAHUD_ADMIN
        Raid.IgnoreJob = Simulation != null && Replay == null && IgnoreSimJob;
#endif
        if (Simulation == null)
        {
            RaidTimeline? chart = null;
            foreach (var candidate in cfg.Timelines)
                if (LocalAccess.Live(candidate) && candidate.Territory == raidArea) { chart = candidate; break; }
            if (chart != Raid.Chart)
            {
                ClearRaidSamples();
                Raid.Reset(chart);
                Pulses.Clear(); lastCue.Clear();
            }
            if (chart == null) return;
            bool wasRunning = Raid.Running;
            Raid.Combat(condition[ConditionFlag.InCombat]);
            if (!Raid.Running) return;
            if (!wasRunning) { ClearRaidSamples(); dt = 0; }
            Raid.Step(dt);
            lock (raidLines)
                while (raidLines.TryDequeue(out var line)) RecordRaid(RaidEvent.Dialogue, 0, line);
            if (now >= nextRaidPoll)
            {
                nextRaidPoll = now + .08f;
                SampleRaid(self, now);
            }
            Raid.Collect(RaidJob, RaidRole);
        }
#if AURAHUD_ADMIN
        else
        {
            if (Replay is { Complete: true })
            {
                Raid.Cards.Active.Clear();
                Pulses.Clear();
                return;
            }
            if (RaidPaused)
            {
                Raid.Cards.Sample(Raid.View ?? Simulation, Raid.Display, Raid.JobName, Raid.IgnoreJob, false, Replay?.Position);
                return;
            }
            if (Replay != null) Replay.Advance(Raid, dt * RaidSpeed, RaidJob, RaidRole);
            else Raid.Advance(dt * RaidSpeed, RaidJob, RaidRole);
        }
        float? audioTime = Simulation == null ? now : Replay?.Position;
#else
        float? audioTime = now;
#endif
        if (beforeJump != Raid.JumpSerial) Pulses.Clear();
        DeliverRaidCues(now);
        if (Raid.View is { } active)
        {
            Raid.Cards.Sample(active, Raid.Display, Raid.JobName, Raid.IgnoreJob, !cfg.Unlocked || Simulation != null,
                audioTime);
            foreach (var key in Raid.Cards.Ticks)
                if (cfg.Cards.Slots.TryGetValue(key, out var slot)) sound.TryAlert(slot, now);
        }
    }

    private void DeliverRaidCues(float now)
    {
        if (cfg.Unlocked && Simulation == null) return;
        if (Raid.Chart?.ReferenceCues != true) return;
        foreach (var cue in Raid.Crossed)
        {
            if (Raid.Chart?.Covers(cue.NodeKey, Raid.JobName, Raid.IgnoreJob) == true) continue;
            Pulses.Add(new(cue, now + 3));
            if (cue.Sound.Source != SoundSource.None &&
                (!lastCue.TryGetValue(cue.Id, out float then) || now - then >= cue.Sound.MinInterval))
            {
                if (sound.TryAlert(cue.Sound, now)) lastCue[cue.Id] = now;
            }
        }
    }

    private void RecordRaid(RaidEvent kind, uint id, string text = "", float remaining = 0, float elapsed = 0)
    {
        if (!RaidLog.Record(kind, id, text, Raid.Time, Now, raidArea)) return;
        Raid.Sync(kind, id, text, remaining, elapsed);
        if (Raid.Chart is { } chart) Raid.Cards.Observe(chart, kind, id, remaining, Now);
    }

    private void RaidAbility(uint sequence, uint action)
    {
        if (sequence == 0 || action == 0 || !sequences.Add(sequence)) return;
        sequenceOrder.Enqueue(sequence);
        if (sequenceOrder.Count > 512) sequences.Remove(sequenceOrder.Dequeue());
        if (!baseline) RecordRaid(RaidEvent.Ability, action);
    }

    private static bool IsRaidEffect(RaidTimeline chart, uint id)
    {
        foreach (var node in chart.Nodes)
            if (node.Matches(RaidEvent.GainsEffect, id, "")) return true;
        foreach (var plan in chart.Plans)
        {
            if (!chart.IsActive(plan)) continue;
            foreach (var item in plan.items)
                if (item.ev is { type: "status" } ev && Array.IndexOf(ev.ids, id) >= 0) return true;
        }
        return false;
    }

    private void SampleRaid(IPlayerCharacter self, float now)
    {
        poll++;
        enemyIds.Clear();
        try
        {
            // Include non-targetable helpers. Never scan party chat or depend on a selected boss.
            foreach (var obj in objects)
            {
                if (watchedObjects.Count != 0 && obj is IEventObj field && field.Address != 0 &&
                    watchedObjects.Contains(field.BaseId) && seenObjects.Add(field.GameObjectId) && !baseline)
                    RecordRaid(RaidEvent.EventObject, field.BaseId);
                if (obj is not IBattleChara actor || actor.Address == 0) continue;
                if (actor.ObjectKind == ObjectKind.Pc) { raidActors.Add(actor); continue; }
                if (actor.ObjectKind != ObjectKind.BattleNpc ||
                    actor is IBattleNpc { BattleNpcKind: BattleNpcSubKind.Pet or BattleNpcSubKind.Buddy or BattleNpcSubKind.NpcPartyMember }) continue;
                raidActors.Add(actor);
                if (actor.EntityId is not (0 or 0xE0000000)) enemyIds.Add(actor.EntityId);
                ulong key = actor.GameObjectId;
                if (!bosses.TryGetValue(key, out var state)) bosses.Add(key, state = new());
                state.Poll = poll;
                uint cast = actor.IsCasting ? actor.CastActionId : 0;
                float elapsed = actor.CurrentCastTime;
                if (cast != state.Cast || elapsed + .15f < state.CastTime)
                {
                    if (state.Cast != 0 && state.Remaining > now - state.Sampled + .35f)
                        RecordRaid(RaidEvent.Cancel, state.Cast);
                    if (cast != 0) RecordRaid(RaidEvent.StartsUsing, cast, remaining: actor.TotalCastTime - elapsed, elapsed: elapsed);
                }
                state.Cast = cast;
                state.CastTime = elapsed;
                state.Remaining = actor.TotalCastTime - elapsed;
                state.Sampled = now;
                ref readonly var response = ref ((Battle*)actor.Address)->CastInfo;
                if (response.ResponseGlobalSequence != state.Sequence && response.ResponseActionType == ActionType.Action)
                {
                    state.Sequence = response.ResponseGlobalSequence;
                    RaidAbility(state.Sequence, response.ResponseSpellId != 0 ? response.ResponseSpellId : response.ResponseActionId);
                }
                state.Current.Clear();
                var statuses = actor.StatusList;
                for (int i = 0; i < statuses.Length; i++)
                {
                    if (statuses[i] is not { StatusId: > 0 } s) continue;
                    state.Current.Add(s.StatusId);
                    if (!state.Effects.Contains(s.StatusId) && !baseline) RecordRaid(RaidEvent.GainsEffect, s.StatusId);
                }
                (state.Current, state.Effects) = (state.Effects, state.Current);
            }
            foreach (var actor in raidActors)
            {
                foreach (ref readonly var hit in ((Battle*)actor.Address)->ActionEffectHandler.IncomingEffects)
                {
                    if (hit.GlobalSequence == 0 || !enemyIds.Contains(hit.Source.ObjectId) ||
                        (ActionType)hit.ActionType != ActionType.Action || hit.Target.ObjectId != actor.EntityId) continue;
                    RaidAbility(hit.GlobalSequence, hit.SpellId != 0 ? hit.SpellId : hit.ActionId);
                }
            }
            // Some anchors describe an effect gained by the local player (e.g. FRU rewind).
            var own = self.StatusList;
            currentEffects.Clear();
            for (int i = 0; i < own.Length; ++i)
            {
                if (own[i] is not { StatusId: > 0 } effect) continue;
                uint id = effect.StatusId;
                if (!currentEffects.Add(id) || localEffects.Contains(id) || baseline) continue;
                if (IsRaidEffect(Raid.Chart!, id)) RecordRaid(RaidEvent.GainsEffect, id);
            }
            (localEffects, currentEffects) = (currentEffects, localEffects);
            staleBosses.Clear();
            foreach (var entry in bosses)
                if (entry.Value.Poll != poll) staleBosses.Add(entry.Key);
            foreach (var key in staleBosses) bosses.Remove(key);
            baseline = false;
        }
        finally { raidActors.Clear(); }
    }
}
