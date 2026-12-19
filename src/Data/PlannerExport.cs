using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;
using LAction = Lumina.Excel.Sheets.Action;

namespace AuraHud;

public sealed partial class GameData
{
#if AURAHUD_ADMIN
    public required string ExportRoot { get; init; }
    public required ITextureReadbackProvider Readback { get; init; }
    private CancellationTokenSource exportStop = new();
    internal void CancelPlannerExport()
    {
        var old = exportStop;
        exportStop = new();
        old.Cancel();
    }
#endif
    internal bool PlannerAction(uint id) => IndexReady && actionById.TryGetValue(id, out var row) && !row.PvP;


#if AURAHUD_ADMIN
    internal async Task<(int Count, int Missing)> ExportPlanner(bool icons)
    {
        if (!LocalAccess.Active) return (0, 0);
        if (!IndexReady || incompleteIndex) throw new InvalidOperationException("Action index");
        var token = exportStop.Token;
        var rows = dataManager.GetExcelSheet<LAction>();
        var actions = ActionIndex!.Where(e => !e.PvP && !e.General && actionMeta[e.Id].Group != GcdCooldownGroup)
            .Select(e => {
                var row = rows.GetRow(e.Id);
                return new {
                    id = e.Id, name = e.Name, icon = e.Icon, recastSec = row.Recast100ms / 10.0,
                    maxCharges = Math.Max(1, (int)row.MaxCharges), cooldownGroup = row.CooldownGroup,
                    jobs = JobData.Roster.Where(j => PickerMatch(e, j.Id, true)).Select(j => j.Abbr).ToArray(),
                    categoryId = e.Category
                };
            })
            // Keep short-recast heals, utilities and special transformations for unrestricted lookup.
            .Where(a => a.jobs.Length != 0)
            .OrderBy(a => a.id).ToArray();
        if (actions.Length == 0) throw new InvalidDataException("Action");
        Directory.CreateDirectory(ExportRoot);
        var file = Path.Combine(ExportRoot, "actions_zh.json");
        await File.WriteAllTextAsync(file + ".tmp", JsonConvert.SerializeObject(actions, Formatting.Indented), token);
        token.ThrowIfCancellationRequested();
        File.Move(file + ".tmp", file, true);
        int missing = 0;
        if (icons)
        {
            var dir = Directory.CreateDirectory(Path.Combine(ExportRoot, "icons"));
            var png = new Guid("1b7cfaf4-713f-473c-bbcd-6137425faeaf"); // WIC container PNG
            foreach (uint id in actions.Select(a => a.icon).Distinct())
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using var wrap = await textures.GetFromGameIcon(new GameIconLookup(id)).RentAsync(token);
                    await Readback.SaveToFileAsync(wrap, png, Path.Combine(dir.FullName, $"{id}.png"), null, true, token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                { missing++; log.Warning(ex, "Planner PNG {0}", id); }
            }
        }
        log.Information("Planner: {0} actions, {1} PNG failures, {2}", actions.Length, missing, ExportRoot);
        return (actions.Length, missing);
    }
#endif
}
