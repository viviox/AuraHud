using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;

namespace AuraHud;

public sealed partial class ConfigWindow
{
    private readonly FileDialogManager raidFiles = new();
    private string raidFilter = "", raidMessage = "";
    private string dutyFilter = "", dutyCategory = "";
    private bool confirmRaidDelete;
#if AURAHUD_ADMIN
    private int segment;
#endif
    private uint newRaidArea = 968;
    private static string R(string key) => Loc.T("raid." + key);
    private static string RL(string key) => R(key) + "##raid." + key;
    private static string ClockLabel(float time) => $"{(int)time / 60:00}:{time % 60:00.0}";
    private static bool RaidButton(string key) => ImGui.Button(RL(key));

    private static string PlanLabel(string name) => name == CalloutDoc.DefaultName ? R("defaultPlan") : name;
    private static string JobLabel(string job) => job == "ALL" ? R("allJobs") : JobData.FindAbbr(job)?.Name ?? job;

    private void SelectJob(RaidTimeline chart, string job)
    {
        if (engine.RaidPreview) engine.ResetRaid();
        chart.SelectedJob = planJob = job;
        dirty = true;
#if AURAHUD_ADMIN
        segment = 0;
#endif
    }

    private void SelectRaid(RaidTimeline chart, string? axis = null)
    {
        if (!LocalAccess.Visible(chart)) return;
        if (engine.RaidPreview) engine.ResetRaid();
        engine.EditingRaid = chart;
        if (!LocalAccess.Practice(chart)) cfg.SelectedTimelineId = chart.Id;
        pendingCode = null;
        if (axis != null && axis != chart.ActivePlanName)
        {
            chart.SelectPlan(axis, chart.SelectedJob.Length == 0 ? "ALL" : chart.SelectedJob);
            engine.RefreshPlan(chart);
        }
        chart.RestoreSelection();
        var selected = chart.SelectedJob;
        if (selected.Length == 0 || axis != null && chart.FindPlan(chart.ActivePlanName, selected) == null)
            selected = chart.FindPlan(chart.ActivePlanName, engine.PlayerJob)?.job ??
                chart.Plans.Find(chart.IsActive)?.job ?? "ALL";
        SelectJob(chart, selected);
        raidMessage = "";
    }

    private void AddRaid(RaidTimeline chart)
    {
        if (!LocalAccess.Visible(chart)) return;
        if (LocalAccess.Practice(chart)) chart.Enabled = false;
        // A personal JSON for the same base can add a job or a variant. Never
        // silently overwrite an existing job or replace local layout data.
        if (!LocalAccess.Practice(chart) && chart.Plans.Count > 0 &&
            chart.Cues.Count == 0 &&
            cfg.Timelines.Find(t => !LocalAccess.Practice(t) && t.SameBase(chart)) is { } existing &&
            chart.Plans.All(d => existing.FindPlan(d.NameKey(),d.job) == null &&
                d.items.All(i => i.k == null || existing.Find(i.k) != null)))
        {
            foreach (var doc in chart.Plans) doc.Apply(existing, false);
            if (chart.FindPlan(chart.ActivePlanName, chart.SelectedJob) != null)
                existing.SelectPlan(chart.ActivePlanName, chart.SelectedJob);
            engine.RefreshPlan(existing);
            SelectRaid(existing);
            return;
        }
        if (cfg.Timelines.Any(t => t.Enabled && t.Territory == chart.Territory)) chart.Enabled = false;
        cfg.Timelines.Add(chart);
        SelectRaid(chart);
        dirty = true;
    }

    private void ReadRaid(string path, RaidTimeline? replace)
    {
        try
        {
            if (new FileInfo(path).Length > AuraIO.MaxDecompressedBytes) throw new InvalidDataException("4 MiB");
            string input = File.ReadAllText(path, new UTF8Encoding(false, true));
            var chart = path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? RaidIO.Import(input)
                : RaidParser.Parse(input, replace?.Territory ?? newRaidArea, Path.GetFileNameWithoutExtension(path));
            if (!LocalAccess.Visible(chart) || replace != null && (!LocalAccess.Visible(replace) ||
                LocalAccess.Practice(replace) != LocalAccess.Practice(chart))) throw new InvalidDataException();
            if (replace == null) AddRaid(chart);
            else
            {
                replace.ReplaceBase(chart);
                SelectRaid(replace);
                if (engine.Raid.Chart == replace) engine.ResetRaid();
                dirty = true;
            }
            raidMessage = R("loaded");
        }
        catch (Exception ex) { raidMessage = R("failed") + " " + ex.Message; }
    }

    private void OpenRaid(RaidTimeline? replace) =>
        raidFiles.OpenFileDialog(RL(replace == null ? "import" : "replace"), ".txt,.json",
            (ok, path) => { if (ok) ReadRaid(path, replace); });

    private void WriteRaid(RaidTimeline chart)
    {
        raidFiles.SaveFileDialog(RL("export"), ".json", $"timeline-{chart.Territory}", ".json", (ok, path) =>
        {
            if (!ok) return;
            try
            {
                if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) path += ".json";
                File.WriteAllText(path, RaidIO.Export(chart));
                raidMessage = R("saved");
            }
            catch (Exception ex) { raidMessage = R("failed") + " " + ex.Message; }
        });
    }

    private readonly Dictionary<uint, string> dutyLabels = new();
    private string DutyLabel(uint area)
    {
        if (!dutyLabels.TryGetValue(area, out var label))
            dutyLabels[area] = label = $"{area}  {data.RaidDutyName(area)}";
        return label;
    }

    private void DrawRaidTab()
    {
        ImGui.TextUnformatted(R("timeline"));
        ImGui.TextWrapped(R("webHint"));
        if (RaidButton("import")) OpenRaid(null);
        if (engine.EditingRaid is { } old && !LocalAccess.Visible(old)) engine.EditingRaid = null;
        var visible = cfg.Timelines.Where(LocalAccess.Visible).ToList();
        if (engine.EditingRaid == null && visible.Count > 0)
            SelectRaid(visible.Find(t => t.Id == cfg.SelectedTimelineId) ?? visible[0]);
        if (engine.EditingRaid is { } current)
        {
            if (ImGui.BeginCombo(RL("dutySelect"), DutyLabel(current.Territory)))
            {
                ImGui.InputTextWithHint("##raid.dutyFilter", R("dutySearch"), ref dutyFilter, 100);
                foreach (var category in new[] { "", "ultimate", "savage" })
                {
                    if (category != "") ImGui.SameLine();
                    if (ImGui.RadioButton(RL(category == "" ? "anyDuty" : category), dutyCategory == category))
                        dutyCategory = category;
                }
                var here = engine.CurrentRaidArea;
                foreach (var area in visible.GroupBy(t => t.Territory).OrderByDescending(g => g.Key == here))
                {
                    if (dutyCategory.Length > 0 && RaidDutyIndex.Category(area.Key) != dutyCategory) continue;
                    var text = DutyLabel(area.Key);
                    if (!text.Contains(dutyFilter.Trim(), StringComparison.OrdinalIgnoreCase) &&
                        !area.Any(t => t.Name.Contains(dutyFilter.Trim(), StringComparison.OrdinalIgnoreCase))) continue;
                    if (area.Key == here) text = R("here") + " · " + text;
                    if (ImGui.Selectable(text + "##duty" + area.Key, current.Territory == area.Key))
                        SelectRaid(area.FirstOrDefault(t => t.Enabled) ?? area.First());
                }
                ImGui.EndCombo();
            }
            current = engine.EditingRaid!;
            var bases = visible.Where(t => t.Territory == current.Territory).ToArray();
            string Label(RaidTimeline t, string axis) => bases.Length == 1 ? PlanLabel(axis) :
                $"{PlanLabel(axis)} · {t.Name} ({Array.IndexOf(bases, t)+1})";
            if (ImGui.BeginCombo(RL("current"), Label(current,current.ActivePlanName)))
            {
                int i = 0;
                foreach (var item in bases)
                foreach (var name in item.Plans.Select(d => d.NameKey()).Prepend(CalloutDoc.DefaultName).Distinct())
                    if (ImGui.Selectable(Label(item,name) + "##axis" + i++, current == item && current.ActivePlanName == name))
                        SelectRaid(item, name);
                ImGui.EndCombo();
            }
        }
        if (engine.EditingRaid is { } chart)
        {
            ImGui.PushID(chart.Id.ToString());
            if (!LocalAccess.Practice(chart) && Check(RL("enabled"), ref chart.Enabled) && chart.Enabled)
                foreach (var other in cfg.Timelines)
                    if (other != chart && other.Territory == chart.Territory) other.Enabled = false;
            if (!LocalAccess.Practice(chart)) ImGui.SameLine();
            ImGui.TextUnformatted(DutyLabel(chart.Territory));
            DrawCalloutImport(chart);
            if (Check(RL("reference"), ref chart.ReferenceCues)) engine.RefreshPlan(chart);
            ImGui.Separator();
#if AURAHUD_ADMIN
            if (LocalAccess.Active)
            {
                Check(RL("debug"), ref chart.Debug);
                DrawTransport(chart);
                ImGui.Separator();
            }
#endif
            if (ImGui.CollapsingHeader(RL("log"))) DrawRaidLog(chart);
            if (ImGui.CollapsingHeader(RL("manage")))
            {
                if (RaidButton("export")) WriteRaid(chart);
                SameLineIfFits(R("replace"));
                if (RaidButton("replace")) OpenRaid(chart);
                SameLineIfFits(R("delete"));
                if (RaidButton("delete")) confirmRaidDelete = true;
                if (confirmRaidDelete)
                {
                    ImGui.TextWrapped(R("deleteHint"));
                    if (RaidButton("confirm"))
                    {
                        engine.ResetRaid(); cfg.Timelines.Remove(chart);
                        engine.EditingRaid = null; dirty = true;
                    }
                    ImGui.SameLine();
                    if (RaidButton("cancel")) confirmRaidDelete = false;
                }
            }
            ImGui.PopID();
        }
        if (ImGui.CollapsingHeader(RL("txtDuty")))
        {
            ImGui.TextWrapped(R("fileHint"));
            if (ImGui.BeginCombo(RL("area"), DutyLabel(newRaidArea)))
            {
                foreach (uint id in new uint[]{968,1238})
                    if (ImGui.Selectable(DutyLabel(id) + "##" + id, newRaidArea == id)) newRaidArea = id;
                ImGui.EndCombo();
            }
        }
        if (raidMessage.Length > 0) ImGui.TextWrapped(raidMessage);
    }

#if AURAHUD_ADMIN
    private void DrawTransport(RaidTimeline chart)
    {
        if (!LocalAccess.Active) return;
        ImGui.TextUnformatted(R("practice"));
        bool sim = engine.Simulation == chart;
        if (!engine.CanSimulate)
        {
            ImGui.TextWrapped(R("practiceBlocked"));
            if (engine.Raid.Chart == chart && engine.Raid.Running)
                ImGui.TextUnformatted(R("live") + "  " + ClockLabel(engine.Raid.Time));
            return;
        }
        var job = chart.Plans.Count == 0 ? engine.Raid.JobName : planJob;
        var skips = RaidRoute.Select(chart, job, false);
        string Label(RaidSkip part) => (chart.Find(part.from)?.Name ?? "?") + " → " +
            (part.resume == null ? R("tail") : chart.Find(part.resume)?.Name ?? "?");
        if (skips is { Count: > 0 })
        {
            segment = Math.Clamp(segment, 0, skips.Count - 1);
            if (skips.Count == 1) ImGui.TextUnformatted(Label(skips[0]));
            else if (ImGui.BeginCombo(RL("section"), Label(skips[segment])))
            {
                for (int i = 0; i < skips.Count; i++)
                    if (ImGui.Selectable($"{i+1}. {Label(skips[i])}##part{i}", segment == i))
                    {
                        segment = i;
                        if (sim) engine.ResetRaid();
                    }
                ImGui.EndCombo();
            }
            void Play(bool missed)
            {
                try
                {
                    var trial = new RaidReplay(chart, job, skips[segment], missed);
                    engine.SimulateRaid(chart, trial.Start, false, job, trial);
                    raidMessage = "";
                }
                catch (InvalidDataException) { raidMessage = R("noSignal"); }
            }
            if (RaidButton("push")) Play(false);
            SameLineIfFits(R("miss"));
            if (RaidButton("miss")) Play(true);
            SameLineIfFits(R("simulate"));
        }
        else ImGui.TextWrapped(R("needRoute"));
        if (RaidButton("simulate")) engine.SimulateRaid(chart, 0, false, job);
        if (engine.Simulation != chart) return;
        var replay = engine.Replay;
        if (replay != null)
        {
            var state = replay.Recovered ? "recovered" : replay.Missed ?
                (replay.Observed ? "notRecovered" : "waiting") : "planned";
            ImGui.TextWrapped((replay.Complete ? R("done") + " · " : "") + R(state) +
                (replay.Observed ? " · ID " + (replay.Recovered ? replay.RecoveryId : replay.LastId) : ""));
        }
        if (replay?.Complete != true)
        {
            if (RaidButton(engine.RaidPaused ? "resume" : "pause")) engine.RaidPaused = !engine.RaidPaused;
            ImGui.SameLine();
        }
        if (RaidButton("stop")) { engine.ResetRaid(); return; }
        ImGui.SameLine(); ImGui.SetNextItemWidth(125);
        ImGui.SliderFloat(RL("speed"), ref engine.RaidSpeed, .25f, 5, "%.2fx");
        if (replay == null) ImGui.Checkbox(RL("anyJob"), ref engine.IgnoreSimJob);
        var view = engine.Raid.View ?? chart;
        float start = replay?.Start ?? 0;
        float time = (replay?.Position ?? engine.Raid.Time) - start;
        float end = replay?.End ?? Math.Max(90, Math.Max(view.Nodes.Count == 0 ? 0 : view.Nodes[^1].Time,
            view.Cues.Count == 0 ? 0 : view.Cues.Max(c => c.Time)) + 15);
        if (ImGui.SliderFloat(RL("seek"), ref time, 0, end - start, "%.1f s"))
            engine.SimulateRaid(chart, time + start, engine.RaidPaused, job, replay);
    }

#endif
    private string RaidName(RaidEvent kind, uint id) =>
        kind == RaidEvent.EventObject ? Loc.Enum(kind) :
        (kind == RaidEvent.GainsEffect ? data.Status(id) : data.Action(id)).Name;

    private void DrawRaidLog(RaidTimeline chart)
    {
        ImGui.TextWrapped(R("logHint"));
        ImGui.SetNextItemWidth(250);
        ImGui.InputTextWithHint("##raidFilter", R("search"), ref raidFilter, 100);
        ImGui.SameLine();
        if (RaidButton("clear")) engine.RaidLog.Clear();
        var records = engine.RaidLog.Records;
        for (int i = records.Count - 1; i >= 0; i--)
        {
            var row = records[i];
            if (row.Territory != chart.Territory) continue;
            var detail = row.Id == 0 ? row.Text : $"{row.Id} (0x{row.Id:X})  {RaidName(row.Kind, row.Id)}";
            var label = $"{ClockLabel(row.Time)}  {Loc.Enum(row.Kind)}  {detail}";
            if (!label.Contains(raidFilter, StringComparison.OrdinalIgnoreCase)) continue;
            ImGui.PushID(i);
            if (RaidButton("copy")) ImGui.SetClipboardText(row.Id == 0 ? row.Text : row.Id.ToString());
            ImGui.SameLine(); ImGui.TextUnformatted(label);
            ImGui.PopID();
        }
    }
}
