using Dalamud.Bindings.ImGui;

namespace AuraHud;

public sealed partial class ConfigWindow
{
#if AURAHUD_ADMIN
    private Task<(int Count, int Missing)>? exportTask;
    private bool includeIcons;
#endif
    private string planJob = "ALL";
    private CalloutDoc? pendingCode;
    private int skipped;
    private string pendingAxis = CalloutDoc.DefaultName;
    private RaidTimeline? pendingBase;


#if AURAHUD_ADMIN
    private void DrawDictionaryExport()
    {
        if (!LocalAccess.Active || !ImGui.CollapsingHeader(RL("dictionary"))) return;
        ImGui.TextWrapped(data.ExportRoot);
        ImGui.Checkbox(RL("png"), ref includeIcons);
        if (!data.IndexReady) { data.BeginIndexing(); ImGui.TextUnformatted(R("building")); }
        else if (exportTask is { IsCompleted: false }) ImGui.TextUnformatted(R("building"));
        else
        {
            ImGui.PushID("exportActions");
            if (RaidButton("dictionary")) exportTask = data.ExportPlanner(includeIcons);
            ImGui.PopID();
            if (exportTask is { IsCompletedSuccessfully: true })
                ImGui.TextWrapped(Loc.TF("raid.exportDone", exportTask.Result.Count, exportTask.Result.Missing));
            if (exportTask?.Exception != null) ImGui.TextWrapped(exportTask.Exception.GetBaseException().Message);
        }
    }

#endif
    private void DrawCalloutImport(RaidTimeline chart)
    {
        if (!LocalAccess.Visible(chart)) return;
        if (ImGui.BeginCombo(RL("simJob"), JobLabel(planJob)))
        {
            foreach (var job in chart.Plans.Where(chart.IsActive).Select(d => d.job).Append("ALL").Distinct())
                if (ImGui.Selectable(JobLabel(job) + "##job" + job, job == planJob)) SelectJob(chart, job);
            ImGui.EndCombo();
        }
        if (engine.PlayerJob.Length > 0)
        {
            ImGui.TextDisabled(Loc.TF("raid.playerJob", JobLabel(engine.PlayerJob)));
            ImGui.SameLine();
            if (RaidButton("useJob")) SelectJob(chart, engine.PlayerJob);
        }
        ImGui.TextDisabled(R("liveHint"));
        var plan = chart.FindPlan(chart.ActivePlanName, planJob);
        if (plan == null) ImGui.TextDisabled(R("noPlan"));
        if (RaidButton("pasteCode"))
        {
            pendingCode = null;
            try
            {
                var doc = CalloutCode.ReadPayload(ImGui.GetClipboardText() ?? "");
                var destination = doc.Matches(chart) ? chart : cfg.Timelines.Find(t => LocalAccess.Visible(t) && doc.Matches(t))
                    ?? throw new InvalidDataException(R("needBase"));
                doc.Validate(destination, false);
                if (doc.job != "ALL" && JobData.FindAbbr(doc.job) == null) throw new InvalidDataException("job");
                if (!data.IndexReady && doc.items.Any(i => i.act.Length != 0)) throw new InvalidDataException(R("building"));
                skipped = doc.Filter(destination, data.PlannerAction);
                pendingBase = destination;
                pendingAxis = doc.NameKey();
                pendingCode = doc;
                ImGui.OpenPopup(RL("summary"));
            }
            catch (Exception ex) { raidMessage = R("failed") + " " + ex.Message; }
        }
        SameLineIfFits(R("copyCode"));
        if (RaidButton("copyCode"))
        {
            if (plan == null) raidMessage = R("noPlan");
            else
            {
                try { ImGui.SetClipboardText(CalloutCode.Encode(plan)); raidMessage = R("copied"); }
                catch (Exception ex) { raidMessage = ex.Message; }
            }
        }
        bool show = true;
        if (pendingCode is { } docIn && pendingBase is { } target && LocalAccess.Visible(target) && ImGui.BeginPopupModal(RL("summary"), ref show, ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.InputText(RL("nameInput"), ref pendingAxis, 256);
            if (target.Plans.Count > 0 && ImGui.BeginCombo(RL("archiveTo"), PlanLabel(pendingAxis)))
            {
                foreach (var axis in target.Plans.Select(d => d.NameKey()).Prepend(CalloutDoc.DefaultName).Distinct())
                    if (ImGui.Selectable(PlanLabel(axis) + "##destination", pendingAxis == axis)) pendingAxis = axis;
                ImGui.EndCombo();
            }
            var name = pendingAxis.Trim();
            var existing = target.FindPlan(name, docIn.job);
            ImGui.TextUnformatted($"{DutyLabel(target.Territory)} → {PlanLabel(name)} → {JobLabel(docIn.job)}");
            ImGui.TextUnformatted(Loc.TF("raid.matches", docIn.job, docIn.items.Count, skipped,
                docIn.items.Count(i => i.ev != null), existing?.items.Count ?? 0));
            if (docIn.skips != null) ImGui.TextUnformatted(Loc.TF("raid.skipImport", docIn.skips.Count));
            if (!CalloutDoc.ValidName(name)) ImGui.TextDisabled(R("badPlanName"));
            bool usable = CalloutDoc.ValidName(name) && (docIn.items.Count > 0 || skipped == 0);
            bool overwrite = usable && RaidButton(existing == null ? "savePlan" : "overwrite");
            ImGui.SameLine();
            bool merge = usable && existing != null && (docIn.items.Count > 0 || docIn.skips != null)
                && RaidButton(docIn.items.Count == 0 ? "routeOnly" : "merge");
            ImGui.SameLine();
            if (RaidButton("cancel") || overwrite || merge)
            {
                if (overwrite || merge)
                {
                    try
                    {
                        docIn.planName = name == CalloutDoc.DefaultName ? null : name;
                        docIn.Apply(target, merge);
                        engine.RefreshPlan(target);
                        SelectRaid(target);
                        raidMessage = R("loaded"); dirty = true;
                    }
                    catch (Exception ex) { raidMessage = R("failed") + " " + ex.Message; }
                }
                ImGui.CloseCurrentPopup(); pendingCode = null;
            }
            ImGui.EndPopup();
        }
        if (plan != null) ImGui.TextUnformatted(Loc.TF("raid.planSummary", plan.job, plan.items.Count,
            RaidRoute.Select(chart, plan.job, false)?.Count ?? 0));
    }

    private void DrawLocalCardSettings()
    {
        if (!ImGui.CollapsingHeader(RL("localCard"))) return;
        Drag2(RL("position"), ref cfg.Cards.Position);
        Slider(RL("scale"), ref cfg.Cards.Scale, .5f, 2);
        Slider(RL("opacity"), ref cfg.Cards.Opacity, .1f, 1);
        foreach (var (key, config) in cfg.Cards.Slots)
        {
            ImGui.PushID(key);
            if (ImGui.TreeNode(R("slotSound") + " " + key + "##mapping")) { DrawSoundTab(config, raid: true); ImGui.TreePop(); }
            ImGui.PopID();
        }
    }
}
