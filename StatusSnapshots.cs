using Dalamud.Game.ClientState.Statuses;

namespace AuraHud;

public sealed unsafe partial class TriggerEngine
{
    private readonly Dictionary<Guid, List<StatusSample>> barRows = new();
    private readonly List<StatusSample> playerStatuses = new();
    private readonly List<StatusSample> debuffScratch = new();
    private readonly Dictionary<(uint Id, uint Source), int> occurrences = new();
    private Dictionary<(uint Id, uint Source, int Instance), long> seen = new(), nextSeen = new();
    private readonly Dictionary<uint, string> sourceNames = new();
    private long sequence;
    private uint localId;

    internal IReadOnlyList<StatusSample> Rows(Guid bar) =>
        barRows.TryGetValue(bar, out var rows) ? rows : Array.Empty<StatusSample>();

    internal string SourceName(uint id) => id == localId ? Loc.T("status.self") : sourceNames.GetValueOrDefault(id, "");

    private void ResetBars()
    {
        seen.Clear();
        nextSeen.Clear();
        playerStatuses.Clear();
        barRows.Clear();
        sourceNames.Clear();
        localId = 0;
    }

    internal void Forget(RemovalPlan plan)
    {
        foreach (var id in plan.Auras.Concat(plan.OtherMembers))
        {
            peaks.Remove(id);
            states.Remove(id);
            iconWarnings.Remove(id);
        }
        foreach (var id in plan.Bars) barRows.Remove(id);
        evaluated.Clear();
    }

    private StatusSample ReadStatus(IStatus status, long order)
    {
        var info = data.StatusDetails(status.StatusId);
        var source = status.SourceId;
        if (source != localId && source is not (0 or 0xE0000000) && !sourceNames.ContainsKey(source))
        {
            if (sourceNames.Count >= 256) sourceNames.Clear();
            try { sourceNames[source] = status.SourceObject?.Name.TextValue ?? ""; }
            catch { sourceNames[source] = ""; }
        }
        var seconds = status.RemainingTime;
        var stacks = info.MaxStacks > 1 ? Math.Clamp(status.Param & 255, 1, (int)info.MaxStacks) : 1;
        return new(info, source, stacks, info.Untimed || !float.IsFinite(seconds) ? 0 : Math.Max(0, seconds), order);
    }

    private void UpdateBars(in Ctx ctx, bool editing)
    {
        localId = ctx.Player?.EntityId ?? 0;
        if (cfg.StatusBars.Count == 0)
        {
            if (seen.Count != 0) { seen.Clear(); nextSeen.Clear(); playerStatuses.Clear(); }
            return;
        }
        var sampled = false;
        foreach (var bar in cfg.StatusBars)
        {
            if (!barRows.TryGetValue(bar.Id, out var rows)) barRows.Add(bar.Id, rows = new());
            rows.Clear();
            if (editing)
            {
                // Only for layout. No synthetic status can fire a trigger or sound.
                if (bar.IsSplit())
                {
                    PreviewBlock(rows, [1191, 1209, 84, 1250], bar.BuffLimit, 1);
                    PreviewBlock(rows, [1881, 1871, 144], bar.DebuffLimit, 2);
                    continue;
                }
                int n = Math.Clamp(bar.Limit, 1, 60);
                for (int i = 0; i < n; i++)
                {
                    uint id = bar.Filter switch
                    {
                        StatusFilter.Debuff => i % 2 == 0 ? 1881u : 1871u,
                        StatusFilter.Buff => i % 2 == 0 ? 1191u : 1209u,
                        _ => (i % 3) switch { 0 => 1191u, 1 => 1881u, _ => 1209u },
                    };
                    rows.Add(new(data.StatusDetails(id), localId, i % 3 + 1, 3 + i, i));
                }
                continue;
            }
            if (!bar.Enabled || !cfg.Enabled || ctx.Player == null || !AreaMatches(bar.Area, PvpRequirement.Any, ctx.InPvP)) continue;
            if (!sampled)
            {
                sampled = true;
                occurrences.Clear();
                playerStatuses.Clear();
                nextSeen.Clear();
                foreach (var status in ctx.Player.StatusList)
                {
                    if (status.StatusId == 0) continue;
                    var pair = (status.StatusId, status.SourceId);
                    int index = occurrences.GetValueOrDefault(pair);
                    occurrences[pair] = index + 1;
                    var key = (pair.StatusId, pair.SourceId, index);
                    if (!seen.TryGetValue(key, out var order)) order = ++sequence;
                    nextSeen[key] = order;
                    playerStatuses.Add(ReadStatus(status, order));
                }
                (seen, nextSeen) = (nextSeen, seen);
            }
            bar.Collect(playerStatuses, localId, rows, debuffScratch);
        }
        if (!sampled) seen.Clear();
    }

    private void PreviewBlock(List<StatusSample> rows, ReadOnlySpan<uint> ids, int limit, byte category)
    {
        for (int i = 0; i < Math.Clamp(limit, 1, ids.Length); i++)
        {
            var info = data.StatusDetails(ids[i]);
            if (info.Category != category) info = info with { Category = category };
            rows.Add(new(info, localId, i == 1 ? 2 : 1, 3 + i * 7, rows.Count));
        }
    }
}
