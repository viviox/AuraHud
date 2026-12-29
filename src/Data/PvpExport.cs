#if AURAHUD_ADMIN
using Lumina.Excel.Sheets;
using Newtonsoft.Json;
using LAction = Lumina.Excel.Sheets.Action;

namespace AuraHud;

public sealed partial class GameData
{
    internal string PvpExportPath => Path.Combine(Path.GetDirectoryName(ExportRoot)!, "pvp_export", "pvp-skills.json");

    internal async Task<(int Actions, int Statuses)> ExportPvpSkills(string keyword, string language)
    {
        if (!LocalAccess.Active) return default;
        var token = exportStop.Token;
        keyword = keyword.Trim();
        return await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var actions = dataManager.GetExcelSheet<LAction>();
            var descriptions = dataManager.GetExcelSheet<ActionTransient>();
            var statuses = dataManager.GetExcelSheet<Status>();
            var linked = new HashSet<uint>();
            var actionRows = new List<object>();
            var statusRows = new List<object>();

            // Derive LB categories from actual ClassJob references, not from recasts or translated text.
            var lbCategories = new HashSet<uint>();
            void ReadCategory(uint id)
            {
                if (id != 0 && actions.TryGetRow(id, out var a) && a.ActionCategory.RowId != 0)
                    lbCategories.Add(a.ActionCategory.RowId);
            }
            foreach (var job in dataManager.GetExcelSheet<ClassJob>())
            {
                ReadCategory(job.LimitBreak1.RowId);
                ReadCategory(job.LimitBreak2.RowId);
                ReadCategory(job.LimitBreak3.RowId);
            }
            foreach (var a in actions)
            {
                if (!a.IsPvP) continue;
                token.ThrowIfCancellationRequested();
                uint status = a.StatusGainSelf.RowId;
                if (status != 0) linked.Add(status);
                actionRows.Add(new
                {
                    a.RowId, ActionId = a.RowId, Name = a.Name.ExtractText(), a.Icon, a.IsPvP, a.IsPlayerAction,
                    ClassJob = a.ClassJob.RowId, JobAbbr = a.ClassJob.ValueNullable?.Abbreviation.ExtractText(),
                    ClassJobCategory = a.ClassJobCategory.RowId,
                    ClassJobCategoryName = a.ClassJobCategory.ValueNullable?.Name.ExtractText(),
                    a.Cast100ms, a.Recast100ms, a.MaxCharges, a.CooldownGroup, a.AdditionalCooldownGroup,
                    ActionCategory = a.ActionCategory.RowId,
                    ActionCategoryName = a.ActionCategory.ValueNullable?.Name.ExtractText(), a.IsRoleAction,
                    IsLimitBreak = lbCategories.Count == 0 ? (bool?)null : lbCategories.Contains(a.ActionCategory.RowId),
                    a.Range, a.EffectRange, a.CastType, a.XAxisModifier, a.TargetArea,
                    StatusGainSelf = status,
                    Description = descriptions.TryGetRow(a.RowId, out var d) ? StatusText.Plain(d.Description) : null,
                });
            }
            if (actionRows.Count == 0) throw new InvalidDataException("Action.IsPvP");
            // Status has no IsPvP flag. Keep direct references plus keyword candidates, never infer bindings.
            foreach (var s in statuses)
            {
                token.ThrowIfCancellationRequested();
                if (s.RowId == 0) continue;
                string name = s.Name.ExtractText(), description = StatusText.Plain(s.Description);
                bool direct = linked.Contains(s.RowId);
                if (!direct && keyword.Length != 0 && !name.Contains(keyword, StringComparison.OrdinalIgnoreCase) &&
                    !description.Contains(keyword, StringComparison.OrdinalIgnoreCase)) continue;
                statusRows.Add(new
                {
                    s.RowId, Name = name, s.Icon, Description = description, s.StatusCategory, s.MaxStacks,
                    ClassJobCategory = s.ClassJobCategory.RowId, LinkedByStatusGainSelf = direct,
                });
            }
            var json = JsonConvert.SerializeObject(new
            {
                ClientLanguage = language, StatusKeyword = keyword, LimitBreakCategories = lbCategories.Order().ToArray(),
                Actions = actionRows, StatusCandidates = statusRows,
            }, Formatting.Indented);
            token.ThrowIfCancellationRequested();
            if (!LocalAccess.Active) throw new OperationCanceledException(token);
            string file = PvpExportPath;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, json);
                token.ThrowIfCancellationRequested();
                if (!LocalAccess.Active) throw new OperationCanceledException(token);
                File.Move(temp, file, true);
            }
            finally { File.Delete(temp); }
            return (actionRows.Count, statusRows.Count);
        }, token);
    }
}
#endif
