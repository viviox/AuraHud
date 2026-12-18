using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;

namespace AuraHud;

public sealed partial class ConfigWindow
{
    private readonly FileDialogManager raidFiles = new();
    private RaidNode? raidNode;
    private RaidCue? raidCue;
    private string raidSearch = "", raidFilter = "", raidMessage = "";
    private bool raidPendingOnly, confirmRaidDelete, openRaidCues;
    private uint newRaidArea = 968;
    private static string R(string key) => Loc.T("raid." + key);
    private static string RL(string key) => R(key) + "##raid." + key;
    private static string ClockLabel(float time) => $"{(int)time / 60:00}:{time % 60:00.0}";
    private static bool RaidButton(string key) => ImGui.Button(RL(key));

    private void SelectRaid(RaidTimeline chart)
    {
        if (engine.Simulation != null || engine.PreviewChart != null) engine.ResetRaid();
        engine.EditingRaid = chart;
        raidNode = chart.Nodes.FirstOrDefault();
        raidCue = chart.Cues.FirstOrDefault();
        raidSearch = raidMessage = "";
        confirmRaidDelete = raidPendingOnly = false;
    }

    private void AddRaid(RaidTimeline chart)
    {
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
        if (!ImGui.BeginTabBar("##raidModules")) return;
        if (ImGui.BeginTabItem(RL("timeline")))
        {
            ImGui.SetNextItemWidth(260);
            if (ImGui.BeginCombo(RL("area"), DutyLabel(newRaidArea)))
            {
                if (ImGui.Selectable(DutyLabel(968) + "##dsr", newRaidArea == 968)) newRaidArea = 968;
                if (ImGui.Selectable(DutyLabel(1238) + "##fru", newRaidArea == 1238)) newRaidArea = 1238;
                ImGui.EndCombo();
            }
            SameLineIfFits(R("new"));
            if (RaidButton("new")) AddRaid(new() { Name = DutyLabel(newRaidArea), Territory = newRaidArea });
            SameLineIfFits(R("import"));
            if (RaidButton("import")) OpenRaid(null);
            ImGui.TextWrapped(R("fileHint"));
            if (raidMessage.Length > 0) ImGui.TextUnformatted(raidMessage);
            if (engine.EditingRaid == null && cfg.Timelines.Count > 0) SelectRaid(cfg.Timelines[0]);
            if (engine.EditingRaid is { } chart)
            {
                if (ImGui.BeginCombo(RL("current"), chart.Name))
                {
                    foreach (var item in cfg.Timelines)
                        if (ImGui.Selectable($"{item.Name}  [{item.Territory}]##{item.Id}", chart == item)) SelectRaid(item);
                    ImGui.EndCombo();
                }
                if (engine.EditingRaid == chart) DrawRaidChart(chart);
            }
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    private void DrawRaidChart(RaidTimeline chart)
    {
        ImGui.PushID(chart.Id.ToString());
        if (Check(RL("enabled"), ref chart.Enabled) && chart.Enabled)
            foreach (var other in cfg.Timelines)
                if (other != chart && other.Territory == chart.Territory) other.Enabled = false;
        ImGui.SameLine();
        ImGui.TextUnformatted(DutyLabel(chart.Territory));
        SameLineIfFits(R("export"));
        if (RaidButton("export")) WriteRaid(chart);
        SameLineIfFits(R("replace"));
        if (RaidButton("replace")) OpenRaid(chart);
        ImGui.TextWrapped(Loc.TF("raid.stats", chart.Nodes.Count, chart.Nodes.Count(n => n.Ids.Length != 0),
            chart.Nodes.Count(n => n.NeedsAnchor), chart.Cues.Count(c => chart.Due(c) == null)));
        DrawTransport(chart);
        if (ImGui.BeginTabBar("##timelineControls"))
        {
            if (ImGui.BeginTabItem(RL("nodes"))) { DrawRaidNodes(chart); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem(RL("cues"), openRaidCues ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
            { DrawRaidCues(chart); ImGui.EndTabItem(); }
            openRaidCues = false;
            if (ImGui.BeginTabItem(RL("log"))) { DrawRaidLog(chart); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem(RL("style")))
            {
                Text(RL("name"), ref chart.Name);
                Drag2(RL("position"), ref chart.Position);
                if (IntInput(RL("rows"), ref chart.Rows)) chart.Rows = Math.Clamp(chart.Rows, 1, 15);
                Slider(RL("scale"), ref chart.Scale, .5f, 3);
                Slider(RL("opacity"), ref chart.Opacity, .1f, 1);
                Slider(RL("highlight"), ref chart.Highlight, 0, 60);
                Check(RL("debug"), ref chart.Debug);
                ImGui.TextWrapped(R("backup"));
                ImGui.TextUnformatted(chart.Source);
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
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
        ImGui.PopID();
    }

    private void DrawTransport(RaidTimeline chart)
    {
        bool sim = engine.Simulation == chart;
        bool live = engine.Raid.Chart == chart && engine.Raid.Running && !sim;
        float time = sim || live ? engine.Raid.Time : 0;
        if (!sim)
        {
            if (RaidButton("simulate")) engine.SimulateRaid(chart, 0, false);
            ImGui.SameLine(); ImGui.TextUnformatted(live ? R("live") : R("idle"));
        }
        else
        {
            if (RaidButton(engine.RaidPaused ? "resume" : "pause")) engine.RaidPaused = !engine.RaidPaused;
            ImGui.SameLine();
            if (RaidButton("stop")) engine.ResetRaid();
            ImGui.SameLine(); ImGui.SetNextItemWidth(130);
            ImGui.SliderFloat(RL("speed"), ref engine.RaidSpeed, .25f, 10, "%.2fx");
        }
        SameLineIfFits(R("reset"));
        if (RaidButton("reset")) engine.ResetRaid();
        ImGui.SameLine(); ImGui.TextUnformatted(ClockLabel(time));
        if (sim)
        {
            float end = Math.Max(90, Math.Max(chart.Nodes.Count == 0 ? 0 : chart.Nodes[^1].Time,
                chart.Cues.Count == 0 ? 0 : chart.Cues.Max(c => c.Time)) + 15);
            if (ImGui.SliderFloat(RL("seek"), ref time, 0, end, "%.1f s"))
                engine.SimulateRaid(chart, time, engine.RaidPaused);
        }
        if (ImGui.DragFloat(RL("offset"), ref chart.Offset, .1f, -120, 120, "%+.1f s"))
        {
            chart.Offset = Math.Clamp(chart.Offset, -120, 120); dirty = true;
        }
        if (chart.Debug && engine.Raid.Chart == chart)
            ImGui.TextUnformatted(R("last") + "  " + (engine.Raid.LastAnchor is { } a
                ? $"{a.Time:0.0} {a.Name} {Loc.Enum(a.Kind)} {string.Join("/", a.Ids)}" : "—"));
    }

    private void DrawRaidNodes(RaidTimeline chart)
    {
        ImGui.SetNextItemWidth(210);
        ImGui.InputTextWithHint("##raidSearch", R("search"), ref raidSearch, 96);
        ImGui.SameLine(); ImGui.Checkbox(RL("pending"), ref raidPendingOnly);
        SameLineIfFits(R("addNode"));
        if (RaidButton("addNode"))
        {
            raidNode = new() { Key = Guid.NewGuid().ToString("N"), Name = R("node"), Time = engine.Raid.Chart == chart ? engine.Raid.Time : 0 };
            chart.Nodes.Add(raidNode);
            chart.Nodes.Sort((a,b) => a.Time.CompareTo(b.Time));
            dirty = true;
        }
        if (ImGui.BeginChild("##raidNodes", new Vector2(0, 154), true))
        {
            foreach (var n in chart.Nodes)
            {
                if (raidPendingOnly && !n.NeedsAnchor) continue;
                var label = $"{ClockLabel(n.Time)}  {n.Phase}  {n.Name}  {Loc.Enum(n.Kind)} {string.Join("/", n.Ids)}";
                if (!label.Contains(raidSearch, StringComparison.OrdinalIgnoreCase)) continue;
                if (ImGui.Selectable(label + "##" + n.Key, raidNode == n)) raidNode = n;
            }
        }
        ImGui.EndChild();
        if (raidNode is not { } node) return;
        if (RaidButton("bind")) { AddCue(chart, node); openRaidCues = true; }
        SameLineIfFits(R("near"));
        if (RaidButton("near")) engine.SimulateRaid(chart, Math.Max(0, node.Time - 12), false);
        SameLineIfFits(R("dropNode"));
        if (RaidButton("dropNode")) { chart.Nodes.Remove(node); raidNode = null; dirty = true; return; }
        if (node.NeedsAnchor) ImGui.TextWrapped(R("pending"));
        if (node.Original.Length > 0) ImGui.TextUnformatted(node.Original);
        Text(RL("name"), ref node.Name);
        Text(RL("phase"), ref node.Phase);
        if (RaidSeconds("seconds", ref node.Time)) chart.Nodes.Sort((a,b) => a.Time.CompareTo(b.Time));
        RaidSeconds("duration", ref node.Duration);
        Check(RL("hide"), ref node.Hidden);
        if (EnumCombo(RL("kind"), ref node.Kind, v => v is not (RaidEvent.Unresolved or RaidEvent.Reset or RaidEvent.Combat)))
        {
            node.Ids = []; node.Patched = true;
        }
        if (node.Kind == RaidEvent.Dialogue)
        {
            if (Text(RL("dialogue"), ref node.Phrase)) node.Patched = true;
        }
        else if (node.Kind is RaidEvent.Ability or RaidEvent.StartsUsing or RaidEvent.GainsEffect or RaidEvent.Cancel)
        {
            int id = (int)node.Ids.FirstOrDefault();
            if (IntInput(RL("syncId"), ref id)) { node.Ids = id <= 0 ? [] : [(uint)id]; node.Patched = true; }
            foreach (var value in node.Ids)
                ImGui.TextUnformatted($"{value} (0x{value:X})  {RaidName(node.Kind, value)}");
        }
        RaidSeconds("before", ref node.Before);
        RaidSeconds("after", ref node.After);
        bool jump = node.Jump.HasValue;
        if (Check(RL("jump"), ref jump)) { node.Jump = jump ? 0 : null; node.Force = false; }
        if (jump)
        {
            float to = node.Jump ?? 0;
            if (RaidSeconds("to", ref to)) node.Jump = to;
            Check(RL("force"), ref node.Force);
        }
    }

    private bool RaidSeconds(string label, ref float time)
    {
        if (!ImGui.InputFloat(RL(label), ref time, .1f, 1f, "%.2f")) return false;
        time = float.IsFinite(time) ? Math.Clamp(time, 0, 1000000) : 0;
        return dirty = true;
    }

    private void AddCue(RaidTimeline chart, RaidNode? node)
    {
        raidCue = new() { NodeKey = node?.Key ?? "", Text = node?.Name ?? R("cue"),
            Time = node?.Time ?? (engine.Raid.Chart == chart ? engine.Raid.Time + 10 : 10) };
        chart.Cues.Add(raidCue); dirty = true;
    }

    private void DrawRaidCues(RaidTimeline chart)
    {
        if (RaidButton("free")) AddCue(chart, null);
        if (raidNode != null)
        {
            SameLineIfFits(R("bind"));
            if (RaidButton("bind")) AddCue(chart, raidNode);
            ImGui.TextUnformatted(R("selected") + "  " + raidNode.Name);
        }
        if (ImGui.BeginChild("##raidCues", new Vector2(0, 120), true))
        {
            foreach (var c in chart.Cues)
            {
                string when = chart.Due(c) is float d ? $"{d:0.0}s" : R("orphan");
                if (ImGui.Selectable($"{when}  {c.Text}##{c.Id}", raidCue == c)) raidCue = c;
            }
        }
        ImGui.EndChild();
        if (raidCue is not { } cue) return;
        ImGui.PushID(cue.Id.ToString());
        Check(RL("enabledCue"), ref cue.Enabled);
        ImGui.SameLine();
        if (RaidButton("preview")) engine.PreviewRaid(chart, cue);
        SameLineIfFits(R("dropCue"));
        if (RaidButton("dropCue")) { chart.Cues.Remove(cue); raidCue = null; dirty = true; ImGui.PopID(); return; }
        if (cue.NodeKey.Length == 0) RaidSeconds("seconds", ref cue.Time);
        else ImGui.TextUnformatted(chart.Find(cue.NodeKey)?.Name ?? R("orphan"));
        if (raidNode != null && RaidButton("rebind")) { cue.NodeKey = raidNode.Key; dirty = true; }
        Text(RL("text"), ref cue.Text);
        Slider(RL("lead"), ref cue.Lead, -30, 120, "%.1f s");
        Check(RL("center"), ref cue.Center);
        ImGui.SameLine(); Check(RL("flash"), ref cue.Flash);
        if (cue.Flash) { ImGui.SameLine(); Check(RL("low"), ref cue.LowFlash); }
        if (ImGui.BeginCombo(RL("job"), cue.Job == 0 ? R("byRole") : JobData.Find(cue.Job)?.Name ?? cue.Job.ToString()))
        {
            if (ImGui.Selectable(RL("byRole"), cue.Job == 0)) { cue.Job = 0; dirty = true; }
            foreach (var job in JobData.Roster)
                if (ImGui.Selectable(job.Name + "##job" + job.Id, cue.Job == job.Id)) { cue.Job = job.Id; dirty = true; }
            ImGui.EndCombo();
        }
        if (cue.Job == 0) EnumCombo(RL("role"), ref cue.Role);
        EnumCombo(RL("icon"), ref cue.Icon);
        if (cue.Icon != RaidIcon.None) IdPicker(R("icon"), cue.IconId, cue.Icon == RaidIcon.Action ? PickKind.Action : PickKind.Status, id => cue.IconId = id);
        if (ImGui.CollapsingHeader(RL("audio"))) DrawSoundTab(cue.Sound, raid: true);
        ImGui.PopID();
    }

    private string RaidName(RaidEvent kind, uint id) =>
        (kind == RaidEvent.GainsEffect ? data.Status(id) : data.Action(id)).Name;

    private void DrawRaidLog(RaidTimeline chart)
    {
        ImGui.TextWrapped(R("logHint"));
        ImGui.TextUnformatted(R("selected") + "  " + (raidNode?.Name ?? "—"));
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
            if (raidNode != null)
            {
                ImGui.SameLine();
                if (RaidButton("use"))
                {
                    raidNode.Kind = row.Kind; raidNode.Ids = row.Id == 0 ? [] : [row.Id];
                    raidNode.Phrase = row.Text; raidNode.Patched = true; dirty = true;
                    raidMessage = $"{raidNode.Name} ← {label}";
                }
            }
            ImGui.SameLine(); ImGui.TextUnformatted(label);
            ImGui.PopID();
        }
    }
}
