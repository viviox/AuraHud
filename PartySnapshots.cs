using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.DutyState;
using Dalamud.Plugin.Services;

namespace AuraHud;

public sealed unsafe partial class TriggerEngine
{
    private readonly IPartyList party;
    private readonly IDutyState duty;
    private readonly PartyFrame partyFrame = new();
    private readonly Dictionary<Guid, PartyPanelState> panels = new();
    private readonly (uint Id, string Nick)[] nicknames = new (uint, string)[8];
    private readonly Dictionary<uint, (PartyRole Role, string Job)> partyJobs = new();
    private readonly string[][] roleLabels =
    [
        [], ["T1","T2","T3","T4","T5","T6","T7","T8"],
        ["H1","H2","H3","H4","H5","H6","H7","H8"],
        ["D1","D2","D3","D4","D5","D6","D7","D8"],
    ];
    internal readonly PartyHistory History = new();
    internal uint CurrentTerritory { get; private set; }
    internal PartyPanelState? Panel(Guid id) => panels.GetValueOrDefault(id);
    internal void ForgetPanel(Guid id) => panels.Remove(id);
    private volatile bool partyReset;
    private bool partyReadError;
    private float nextPartyPoll, partyQuietUntil;

    private void OnPartyReset(IDutyStateEventArgs _) => partyReset = true;

    private void ResetParty()
    {
        History.EndSample();
        partyFrame.Clear();
        panels.Clear();
        Array.Clear(nicknames);
        nextPartyPoll = 0;
        partyQuietUntil = Now + 1;
        CurrentTerritory = 0;
    }

    private void UpdateParty(in Ctx ctx, bool editing, float now)
    {
        if (partyReset)
        {
            partyReset = false;
            ResetParty();
        }
        CurrentTerritory = client.TerritoryType;
        if (editing || !cfg.Enabled || cfg.PartyAlerts.Count == 0)
        {
            if (panels.Count != 0) ResetParty();
            return;
        }
        if (now < nextPartyPoll) return;
        nextPartyPoll = now + .10f;
        partyFrame.Clear();
        try
        {
            bool combat = condition[ConditionFlag.InCombat];
            bool names = false, monitor = false;
            foreach (var panel in cfg.PartyAlerts)
            {
                if (!panel.Loaded(ctx.InPvP, combat, ctx.InDuty))
                {
                    if (panels.TryGetValue(panel.Id, out var inactive) && inactive.Loaded) inactive.Reset();
                    continue;
                }
                monitor = true;
                names |= panel.ShowName;
            }
            if (!monitor) { History.EndSample(); return; }
            Span<int> ranks = stackalloc int[4];
            ranks.Clear();
            int length = Math.Min(party.Length, 8);
            for (int i = 0; i < length; i++)
            {
                try { ReadPartySlot(i, ranks, ctx.Player.EntityId, names); }
                catch (Exception ex) { LogPartyError(ex); }
            }
            History.Record(partyFrame);
            foreach (var panel in cfg.PartyAlerts)
            {
                if (!panel.Loaded(ctx.InPvP, combat, ctx.InDuty)) continue;
                if (!panels.TryGetValue(panel.Id, out var state)) panels[panel.Id] = state = new();
                state.Evaluate(panel, partyFrame, now, now < partyQuietUntil);
            }
        }
        catch (Exception ex)
        {
            ResetParty();
            nextPartyPoll = now + .5f;
            LogPartyError(ex);
        }
    }

    private void LogPartyError(Exception ex)
    {
        if (partyReadError) return;
        partyReadError = true;
        log.Warning(ex, "Could not sample a party member. Skipping unavailable data.");
    }

    private void ReadPartySlot(int slot, Span<int> ranks, uint self, bool names)
    {
        var m = party[slot];
        if (m == null) return;
        var job = m.ClassJob;
        if (!partyJobs.TryGetValue(job.RowId, out var j))
        {
            if (job.ValueNullable is not { } row) return;
            partyJobs[job.RowId] = j = (PartyMemberInfo.FromRow(row.Role),
                JobData.Find(job.RowId)?.Abbr ?? row.Abbreviation.ExtractText());
        }
        if (j.Role == PartyRole.Any) return;
        // Count known roles before HP and range checks, so a death does not renumber other players.
        string label = roleLabels[(int)j.Role][ranks[(int)j.Role]++];
        uint entity = m.EntityId;
        var actor = m.GameObject as IBattleChara;
        if (!PartyMemberInfo.Available(entity, actor?.EntityId, actor?.CurrentHp ?? 0, m.CurrentHP,
                CurrentTerritory, m.Territory.RowId) || actor == null || actor.IsDead) return;
        if (!partyFrame.Members.Add(entity)) return;
        if (names && nicknames[slot].Id != entity)
        {
            string name = actor.Name.TextValue;
            int end = Math.Min(6, name.Length);
            if (end > 0 && char.IsHighSurrogate(name[end - 1])) end--;
            nicknames[slot] = (entity, name[..end]);
        }
        var member = new PartyMemberInfo(entity, j.Role, label, j.Job, names ? nicknames[slot].Nick : "", entity == self);
        var statuses = actor.StatusList;
        for (int i = 0; i < statuses.Length; i++)
        {
            var status = statuses[i];
            if (status == null || status.StatusId == 0) continue;
            var info = data.StatusDetails(status.StatusId);
            if (info.Category != 2) continue;
            float seconds = status.RemainingTime;
            if (!float.IsFinite(seconds)) continue;
            int stacks = info.MaxStacks > 1 ? Math.Clamp(status.Param & 255, 1, (int)info.MaxStacks) : 1;
            // Hover identity distinguishes two characters with the same status from the same source.
            var sample = new StatusSample(info, status.SourceId, stacks, info.Untimed ? 0 : Math.Max(0, seconds), entity);
            partyFrame.Add(new(member, sample, CurrentTerritory));
        }
    }

    // Called only after rendering a non-clipped live row. Draw can be skipped while the game UI is hidden.
    internal void PartyCue(PartyAlertConfig panel, PartyPanelState state, PartyRow row)
    {
        float now = Now;
        if (panel.Sound.Source == SoundSource.None || !state.TryCue(row, now, panel.Sound.MinInterval)) return;
        sound.TryAlert(panel.Sound, now);
    }
}
