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
    internal RaidTimeline? EditingRaid, Simulation;
    internal float RaidSpeed = 1;
    internal bool RaidPaused;
    internal uint RaidJob;
    internal PartyRole RaidRole;
    internal RaidTimeline? PreviewChart;
    internal bool RaidPreview => Simulation != null || PreviewChart != null;
    private uint raidArea;
    private float lastRaidTick, nextRaidPoll, previewEnd;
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
    private readonly HashSet<uint> localEffects = new();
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
        Simulation = PreviewChart = null;
        bool combat = condition[ConditionFlag.InCombat];
        Raid.Reset(Raid.Chart, combat && !manual);
        Pulses.Clear();
        lastCue.Clear();
        ClearRaidSamples();
        lastRaidTick = Now;
        RaidPaused = false;
    }

    private void ClearRaidSamples()
    {
        bosses.Clear(); sequences.Clear(); sequenceOrder.Clear(); localEffects.Clear();
        lock (raidLines) raidLines.Clear();
        baseline = true;
        nextRaidPoll = 0;
    }

    internal void SimulateRaid(RaidTimeline chart, float time, bool paused)
    {
        ResetRaid();
        Simulation = chart;
        raidArea = client.TerritoryType;
        Raid.Reset(chart);
        Raid.Seek(time, time == 0);
        RaidPaused = paused;
    }

    internal void PreviewRaid(RaidTimeline chart, RaidCue cue)
    {
        PreviewChart = chart;
        previewEnd = Now + 3;
        Pulses.RemoveAll(p => p.Cue == cue);
        Pulses.Add(new(cue, previewEnd));
        sound.TryAlert(cue.Sound, Now);
    }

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
        if (now >= previewEnd) PreviewChart = null;
        if (raidArea != client.TerritoryType || !cfg.Enabled)
        {
            if (Raid.Chart != null || RaidPreview) { ResetRaid(false); Raid.Reset(); }
            raidArea = client.TerritoryType;
            if (!cfg.Enabled) return;
        }
        if (loading || self == null) return;
        var job = self.ClassJob;
        if (RaidJob != job.RowId)
        {
            RaidJob = job.RowId;
            RaidRole = job.ValueNullable is { } j ? PartyMemberInfo.FromRow(j.Role) : PartyRole.Any;
            Pulses.Clear();
        }
        if (Simulation == null)
        {
            RaidTimeline? chart = null;
            foreach (var candidate in cfg.Timelines)
                if (candidate.Enabled && candidate.Territory == raidArea) { chart = candidate; break; }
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
            Raid.Advance(dt, RaidJob, RaidRole);
            DeliverRaidCues(now);
            // Re-evaluate the small interval crossed by positive anchor corrections.
            lock (raidLines)
                while (raidLines.TryDequeue(out var line)) RecordRaid(RaidEvent.Dialogue, 0, line);
            if (now >= nextRaidPoll)
            {
                nextRaidPoll = now + .08f;
                SampleRaid(self, now);
            }
            Raid.Advance(0, RaidJob, RaidRole);
        }
        else
        {
            if (RaidPaused) return;
            Raid.Advance(dt * RaidSpeed, RaidJob, RaidRole);
        }
        DeliverRaidCues(now);
    }

    private void DeliverRaidCues(float now)
    {
        if (cfg.Unlocked && Simulation == null) return;
        foreach (var cue in Raid.Crossed)
        {
            Pulses.Add(new(cue, now + 3));
            if (cue.Sound.Source != SoundSource.None &&
                (!lastCue.TryGetValue(cue.Id, out float then) || now - then >= cue.Sound.MinInterval))
            {
                if (sound.TryAlert(cue.Sound, now)) lastCue[cue.Id] = now;
            }
        }
    }

    private void RecordRaid(RaidEvent kind, uint id, string text = "")
    {
        if (!RaidLog.Record(kind, id, text, Raid.Time, Now, raidArea)) return;
        Raid.Sync(kind, id, text);
    }

    private void RaidAbility(uint sequence, uint action)
    {
        if (sequence == 0 || action == 0 || !sequences.Add(sequence)) return;
        sequenceOrder.Enqueue(sequence);
        if (sequenceOrder.Count > 512) sequences.Remove(sequenceOrder.Dequeue());
        if (!baseline) RecordRaid(RaidEvent.Ability, action);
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
                    if (cast != 0) RecordRaid(RaidEvent.StartsUsing, cast);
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
            foreach (var node in Raid.Chart!.Nodes)
            {
                if (node.Kind != RaidEvent.GainsEffect) continue;
                foreach (uint id in node.Ids)
                {
                    bool present = false;
                    for (int i = 0; i < own.Length; ++i)
                        if (own[i]?.StatusId == id) { present = true; break; }
                    if (!present) localEffects.Remove(id);
                    else if (localEffects.Add(id) && !baseline) RecordRaid(RaidEvent.GainsEffect, id);
                }
            }
            staleBosses.Clear();
            foreach (var entry in bosses)
                if (entry.Value.Poll != poll) staleBosses.Add(entry.Key);
            foreach (var key in staleBosses) bosses.Remove(key);
            baseline = false;
        }
        finally { raidActors.Clear(); }
    }
}
