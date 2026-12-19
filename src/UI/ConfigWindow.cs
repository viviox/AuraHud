using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

namespace AuraHud;

public enum PickKind { Action, Status }
public enum ActionScope { PvE, PvP, Both }

/// <summary>
/// Settings UI: edit-mode toggle, aura list + editor, groups, global settings, a job-filtered
/// Action/Status picker, and a "Job Buff &amp; Cooldown Presets" drawer.
/// </summary>
public sealed partial class ConfigWindow : Window, IDisposable
{
    private static readonly Vector4 ActiveButton = new(0.26f, 0.59f, 0.98f, 0.85f);

    private readonly Configuration cfg;
    private readonly GameData data;
    private readonly FontManager fonts;
    private readonly TriggerEngine engine;
    private readonly SoundService sound;
    private readonly Func<ClientLanguage> clientLanguage;
    private readonly Func<uint> currentJob;

    private string status = "";
    private bool dirty;
    private int activeTab;
    private bool lastUnlocked;
    private bool gaugeShowAll;
    private static readonly float[] GridSizes = { 1f, 5f, 10f, 20f, 25f };

    // Picker state
    private bool pickerRequested;
    private PickKind pickerKind;
    private Action<uint>? pickerSetter;
    private Aura? pickerOwner;
    private bool setPvPOnly;
    private bool presetPvEOnly = true;
#if AURAHUD_ADMIN
    private int? gaugeFailures;
#endif
    private string pickerQuery = "";
    private string pickerLastQuery = "\0";
    private int pickerLastCount = -1;
    private uint pickerLastJob = uint.MaxValue;
    private bool pickerFocus;
    private bool pickerCurrentOnly;
    private bool includeShared = true;
    private ActionScope actionScope;
    private Guid? draggingAura;
    private uint pickerJob;                       // 0 = all jobs
    private List<GameEntry> pickerResults = new();
    private const int PageSize = 80;
    private int pickerPage;
    private bool resetPickerScroll;

    // Preset drawer state
    private bool presetRequested;
    private uint presetJob;
    private string presetStatus = "";
    private int presetAdded;

    public ConfigWindow(Configuration cfg, GameData data, FontManager fonts, TriggerEngine engine, SoundService sound, OverlayRenderer overlay,
                        Func<ClientLanguage> clientLanguage, Func<uint> currentJob)
        : base("AuraHud###AuraHudConfig")
    {
        this.cfg = cfg; this.data = data; this.fonts = fonts; this.engine = engine; this.sound = sound; this.overlay = overlay;
        this.clientLanguage = clientLanguage; this.currentJob = currentJob;
        Size = new Vector2(900, 600);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(680, 440), MaximumSize = new Vector2(float.MaxValue) };
    }

    public void Dispose() => raidFiles.Reset();

    public override void OnOpen() => data.BeginIndexing();

    public override void PreDraw()
    {
        // The edit canvas is a full-screen window; make sure this window ends up above it when unlocking.
        if (cfg.Unlocked && !lastUnlocked) ImGui.SetNextWindowFocus();
        lastUnlocked = cfg.Unlocked;
    }

    public override void Draw()
    {
        using var _ = fonts.Push();   // CJK-capable font for every widget below

        DrawTopBar();
        DrawTabStrip();
        switch (activeTab)
        {
            case 0: DrawAurasTab(); break;
            case 1: DrawGroupsTab(); break;
            case 3: DrawBarsTab(); break;
            case 4: DrawPartyTab(); break;
            case 5: DrawPvpTab(); break;
            case 6: DrawRaidTab(); break;
            default: DrawSettingsTab(); break;
        }

        DrawDeleteConfirmation();
        DrawPicker();
        DrawPresets();
        raidFiles.Draw();

        // Debounced save: only after the mouse is released.
        if (dirty && !ImGui.IsMouseDown(ImGuiMouseButton.Left)) { cfg.Save(); dirty = false; }
    }

    // =================================================================================
    //  Small widget helpers (flag `dirty` on change)
    // =================================================================================
    private bool Check(string label, ref bool v) { var c = ImGui.Checkbox(label, ref v); dirty |= c; return c; }
    private bool Slider(string label, ref float v, float min, float max, string fmt = "%.1f") { var c = ImGui.SliderFloat(label, ref v, min, max, fmt); dirty |= c; return c; }
    private bool Color(string label, ref Vector4 v) { var c = ImGui.ColorEdit4(label, ref v); dirty |= c; return c; }
    private bool Drag2(string label, ref Vector2 v) { var c = ImGui.DragFloat2(label, ref v, 1f); dirty |= c; return c; }
    private bool Text(string label, ref string v) { var c = ImGui.InputText(label, ref v, 128); dirty |= c; return c; }
    private bool IntInput(string label, ref int v) { var c = ImGui.InputInt(label, ref v); dirty |= c; return c; }

    private bool EnumCombo<T>(string label, ref T value, Func<T, bool>? include = null) where T : struct, Enum
    {
        var changed = false;
        if (ImGui.BeginCombo(label, Loc.Enum(value)))
        {
            foreach (var e in Enum.GetValues<T>())
                if ((include == null || include(e)) && ImGui.Selectable(Loc.Enum(e) + "##option" + e, EqualityComparer<T>.Default.Equals(e, value))) { value = e; changed = true; }
            ImGui.EndCombo();
        }
        dirty |= changed;
        return changed;
    }

    /// <summary>ID field with icon preview, resolved name, and a "Search..." button that opens the picker.</summary>
    private void IdPicker(string label, uint value, PickKind kind, Action<uint> setter, Aura? owner = null, IconAspect aspect = IconAspect.Fit)
    {
        ImGui.PushID(label);
        var entry = kind == PickKind.Action ? data.Action(value) : data.Status(value);
        var invalid = kind == PickKind.Action && !GameData.ValidActionIcon(entry.Icon);

        var px = new Vector2(32 * ImGuiHelpers.GlobalScale);
        IconArt.Thumbnail(data, invalid ? 0 : entry.Icon, px, aspect);
        ImGui.SameLine();

        ImGui.BeginGroup();
        var mode = kind == PickKind.Action && entry.Name.Length != 0 && data.IndexReady
            ? $" [{(entry.PvP ? "PvP" : "PvE")}]" : "";
        ImGui.TextUnformatted($"{label}: {(entry.Name.Length > 0 ? entry.Name : Loc.T("trig.unknown"))}{mode}");
        if (value != 0 && (invalid || data.IconFailed(entry.Icon)))
            ImGui.TextColored(new Vector4(1f, 0.75f, 0.25f, 1f), Loc.T("picker.invalid"));
        var id = (int)value;
        ImGui.SetNextItemWidth(110 * ImGuiHelpers.GlobalScale);
        if (ImGui.InputInt("##id", ref id, 0)) { setter((uint)Math.Max(0, id)); dirty = true; }
        ImGui.SameLine();
        if (ImGui.Button(Loc.T("btn.search") + "##btn.search"))
        {
            pickerRequested = true; pickerKind = kind; pickerSetter = setter;
            pickerOwner = owner;
            setPvPOnly = value == 0;
            pickerQuery = ""; pickerLastQuery = "\0"; pickerFocus = true;
            data.BeginIndexing();
        }
        ImGui.EndGroup();
        ImGui.PopID();
    }

    // =================================================================================
    //  Top bar (edit-mode toggle) and manual tab strip
    // =================================================================================
    private void DrawTopBar()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var unlocked = cfg.Unlocked;

        if (unlocked)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.16f, 0.60f, 0.25f, 1f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.20f, 0.70f, 0.30f, 1f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.12f, 0.50f, 0.20f, 1f));
        }
        if (ImGui.Button((unlocked ? Loc.T("edit.lock") : Loc.T("edit.unlock")) + "##toggleEdit", new Vector2(300 * scale, 30 * scale)))
            cfg.Unlocked = !unlocked;
        if (unlocked) ImGui.PopStyleColor(3);

        if (cfg.Unlocked)
        {
            ImGui.SameLine();
            Check(Loc.T("edit.snap") + "##snap", ref cfg.SnapToGrid);
            if (cfg.SnapToGrid)
            {
                ImGui.SameLine();
                ImGui.SetNextItemWidth(80 * scale);
                if (ImGui.BeginCombo("##grid", $"{cfg.GridSize:0} px"))
                {
                    foreach (var gs in GridSizes)
                        if (ImGui.Selectable($"{gs:0} px", gs == cfg.GridSize)) { cfg.GridSize = gs; dirty = true; }
                    ImGui.EndCombo();
                }
            }
            ImGui.TextDisabled(Loc.T("edit.hint"));
        }
        ImGui.Separator();
    }

    // Keep existing ##tab IDs and RequestedTab destinations stable. Insert new domains before Settings, always last.
    private static readonly (int Id, string Label)[] Navigation =
    [
        (0, "tab.auras"), (1, "tab.groups"), (3, "tab.bars"), (4, "tab.party"),
        (5, "tab.pvp"), (6, "tab.raid"), (2, "tab.settings"),
    ];

    private static void SameLineIfFits(string next)
    {
        var style = ImGui.GetStyle();
        float right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        if (ImGui.GetItemRectMax().X + style.ItemSpacing.X + ImGui.CalcTextSize(next).X +
            2 * style.FramePadding.X <= right) ImGui.SameLine();
    }

    private void DrawTabStrip()
    {
        // A click on an element on screen requests the matching tab.
        if (cfg.RequestedTab >= 0) { activeTab = cfg.RequestedTab; cfg.RequestedTab = -1; }

        bool first = true;
        foreach (var (id, key) in Navigation)
        {
            var name = Loc.T(key);
            if (!first) SameLineIfFits(name);
            first = false;
            var active = activeTab == id;
            if (active) ImGui.PushStyleColor(ImGuiCol.Button, ActiveButton);
            if (ImGui.Button(name + "##tab" + id)) activeTab = id;
            if (active) ImGui.PopStyleColor();
        }
        ImGui.Separator();
    }

    // =================================================================================
    //  Auras tab
    // =================================================================================
    private void DrawAurasTab()
    {
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && !ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            draggingAura = null;
        var listW = 250 * ImGuiHelpers.GlobalScale;
        if (ImGui.BeginChild("##list", new Vector2(listW, 0), true)) DrawAuraList();
        ImGui.EndChild();

        ImGui.SameLine();
        if (ImGui.BeginChild("##editor", Vector2.Zero)) DrawEditor();
        ImGui.EndChild();
    }

    private void DrawAuraList()
    {
        if (ImGui.Button(Loc.T("btn.new") + "##btn.new"))
        {
            var a = new Aura { Name = Loc.T("aura.new"), Position = ImGui.GetIO().DisplaySize / 2f };
            cfg.ApplyCooldownDefaults(a.Trigger);
            cfg.Auras.Add(a); cfg.SelectedAura = a.Id; dirty = true;
        }
        SameLineIfFits(Loc.T("preset.btn"));
        if (ImGui.Button(Loc.T("preset.btn") + "##preset.btn"))
        {
            presetRequested = true;
            presetJob = currentJob();
            if (presetJob == 0 || JobData.Find(presetJob) == null) presetJob = JobData.Roster[0].Id;
            presetStatus = "";
            data.BeginIndexing();
        }
        SameLineIfFits(Loc.T("btn.import"));
        if (ImGui.Button(Loc.T("btn.import") + "##btn.import")) ImportFromClipboard();
        if (status.Length > 0) ImGui.TextWrapped(status);
        ImGui.Separator();

        DrawManagement(false);
        Aura? toDuplicate = null, toExport = null;
        foreach (var a in cfg.Auras)
        {
            SelectionBox(checkedAuras, a.Id);
            AuraThumbnail(a);
            ImGui.SameLine();
            var label = (a.Enabled ? "" : "(off) ") + a.Name + "##" + a.Id;
            if (ImGui.Selectable(label, cfg.SelectedAura == a.Id))
            {
                cfg.SelectedAura = a.Id;
                cfg.SelectedGroup = a.GroupId;
            }
            if (!managing && cfg.Groups.Count > 0 && ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                draggingAura = a.Id;
            if (ImGui.BeginPopupContextItem("##ctx" + a.Id))
            {
                if (ImGui.MenuItem(Loc.T("btn.duplicate") + "##btn.duplicate")) toDuplicate = a;
                if (ImGui.MenuItem(Loc.T("btn.export") + "##btn.export")) toExport = a;
                if (ImGui.MenuItem(Loc.T("btn.delete") + "##btn.delete")) RequestDelete(new(cfg, [a.Id], [], []));
                ImGui.EndPopup();
            }
        }

        if (toDuplicate != null) { var c = AuraIO.Clone(toDuplicate); cfg.Auras.Add(c); cfg.SelectedAura = c.Id; dirty = true; }
        if (toExport != null) ExportToClipboard(new[] { toExport });
    }

    private void DrawEditor()
    {
        if (draggingAura.HasValue && cfg.Auras.Find(x => x.Id == draggingAura) is { } dragged)
        {
            ImGui.TextWrapped(Loc.TF("grp.drop", dragged.Name));
            foreach (var destination in cfg.Groups)
            {
                ImGui.Button(destination.Name + "##drop" + destination.Id, new Vector2(-1f, 36f * ImGuiHelpers.GlobalScale));
                if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)) continue;
                ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), 0xFF20C0FF);
                if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
                {
                    dragged.GroupId = destination.Id;
                    cfg.SelectedAura = dragged.Id;
                    dirty = true;
                }
            }
            return;
        }
        var a = cfg.Auras.FirstOrDefault(x => x.Id == cfg.SelectedAura);
        if (a == null) { ImGui.TextWrapped(Loc.T("aura.none")); return; }

        Text(Loc.T("aura.name") + "##name", ref a.Name);
        Check(Loc.T("aura.enabled") + "##aura.enabled", ref a.Enabled);
        var managed = cfg.ManagedGroup(a);
        if (managed != null)
        {
            ImGui.TextWrapped(Loc.TF("grp.controlled", managed.Name));
            if (managed.Rules.ShowWhen == ShowWhen.NearReadyAlert && a.Trigger.Type != TriggerType.ActionCooldown)
                ImGui.TextWrapped(Loc.T("grp.noncd"));
            if (ImGui.Button(Loc.T("grp.jump") + "##jumpGroup"))
            {
                cfg.SelectedGroup = managed.Id;
                cfg.RequestedTab = 1;
            }
        }
        ImGui.Separator();

        if (!ImGui.BeginTabBar("##edtabs")) return;
        if (ImGui.BeginTabItem(Loc.T("ed.trigger") + "##ed.trigger")) { DrawTriggerTab(a); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem(Loc.T("ed.display") + "##ed.display")) { DrawDisplayTab(a); ImGui.EndTabItem(); }
        if (managed == null && ImGui.BeginTabItem(Loc.T("ed.highlight") + "##ed.highlight")) { DrawHighlightTab(a.Highlight, a.Trigger); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem(Loc.T("ed.load") + "##ed.load")) { DrawLoadTab(a); ImGui.EndTabItem(); }
        if (managed?.OverrideSound != true && ImGui.BeginTabItem(Loc.T("ed.sound") + "##ed.sound")) { DrawSoundTab(a.Sound); ImGui.EndTabItem(); }
        ImGui.EndTabBar();
    }

    // ---- Trigger ------------------------------------------------------------------
    private void DrawTriggerTab(Aura a)
    {
        var t = a.Trigger;
        if (EnumCombo(Loc.T("trig.type") + "##type", ref t.Type)
            && t.Type != TriggerType.ActionCooldown && t.ShowWhen == ShowWhen.NearReadyAlert)
            t.ShowWhen = ShowWhen.Always;
        ImGui.Spacing();

        switch (t.Type)
        {
            case TriggerType.ActionCooldown:
                IdPicker(Loc.T("trig.action"), t.Id, PickKind.Action, v => t.Id = v, a);
                break;

            case TriggerType.TargetHp:
                Slider(Loc.T("trig.hp") + "##hp", ref t.HpThresholdPct, 1f, 100f, "%.0f");
                break;

            case TriggerType.TargetCast:
                IdPicker(Loc.T("trig.castaction"), t.Id, PickKind.Action, v => t.Id = v, a);
                break;

            case TriggerType.TargetDebuff:
            case TriggerType.PlayerStatus:
                IdPicker(Loc.T("trig.status"), t.Id, PickKind.Status, v => t.Id = v);
                if (t.Type == TriggerType.TargetDebuff) Check(Loc.T("trig.own") + "##trig.own", ref t.OnlyOwnStatus);
                IntInput(Loc.T("trig.param") + "##param", ref t.ParamFilter);
                if (t.ParamFilter < -1) t.ParamFilter = -1;
                break;

            case TriggerType.JobGauge:
                DrawGaugeSelector(a);
                break;
        }

        ImGui.Spacing();
        if (cfg.ManagedGroup(a) != null) return;
        if (t.Type != TriggerType.ActionCooldown)
        {
            EnumCombo(Loc.T("trig.showwhen") + "##sw", ref t.ShowWhen, static e => e != ShowWhen.NearReadyAlert);
            return;
        }
        DrawCooldownRules(t);
    }

    private void DrawCooldownRules(TriggerConfig t)
    {
        EnumCombo(Loc.T("trig.showwhen") + "##sw", ref t.ShowWhen);
        if (t.ShowWhen != ShowWhen.NearReadyAlert)
            Check(Loc.T("alert.early") + "##early", ref t.EarlyHighlight);
        if (t.EarlyHighlight || t.ShowWhen == ShowWhen.NearReadyAlert)
        {
            DrawAlertOptions(ref t.LeadSeconds, ref t.HoldSeconds, ref t.EveryCharge);
            ImGui.TextWrapped(Loc.T("alert.hint"));
        }
    }

    private void DrawAlertOptions(ref float lead, ref float hold, ref bool everyCharge)
    {
        Slider(Loc.T("alert.lead") + "##lead", ref lead, 0f, 60f, "%.1f");
        Slider(Loc.T("alert.hold") + "##hold", ref hold, 0f, 60f, "%.1f");
        Check(Loc.T("alert.every") + "##every", ref everyCharge);
        ImGui.TextWrapped(Loc.T("alert.charges"));
    }

    /// <summary>Gauge combo filtered to the aura's load jobs (or everything), with a live value readout.</summary>
    private void DrawGaugeSelector(Aura a)
    {
        var t = a.Trigger;
        Check(Loc.T("trig.gaugeall") + "##gall", ref gaugeShowAll);

        var jobs = a.Load.ClassJobIds;
        var current = TriggerEngine.FindGauge(t.GaugeKey);
        if (ImGui.BeginCombo(Loc.T("trig.gauge") + "##gauge", current?.Name ?? Loc.T("disp.none")))
        {
            JobRole? lastRole = null;
            foreach (var role in Enum.GetValues<JobRole>())
            {
                foreach (var g in TriggerEngine.Gauges)
                {
                    var job = JobData.Find(g.JobId);
                    if (job == null || job.Role != role) continue;
                    if (!gaugeShowAll && jobs.Count > 0 && !jobs.Contains(g.JobId) && g.Key != t.GaugeKey) continue;

                    if (lastRole != role) { ImGui.TextDisabled(Loc.Enum(role)); lastRole = role; }
                    if (ImGui.Selectable(g.Name + "##" + g.Key, g.Key == t.GaugeKey)) { t.GaugeKey = g.Key; dirty = true; }
                }
            }
            ImGui.EndCombo();
        }

        if (current != null)
        {
            if (currentJob() == current.JobId && engine.TryReadGauge(current, out var v))
                ImGui.TextDisabled(Loc.TF("trig.gaugecur", v.ToString("0.#")));
            else
                ImGui.TextDisabled(Loc.T("trig.gaugeoff"));
        }
        else if (!string.IsNullOrEmpty(t.GaugeKey))
            ImGui.TextWrapped(Loc.TF("trig.missingGauge", t.GaugeKey));

        EnumCombo(Loc.T("trig.comparison") + "##cmp", ref t.GaugeComparison);
        IntInput(Loc.T("trig.threshold") + "##thr", ref t.GaugeThreshold);
    }

    // ---- Display ------------------------------------------------------------------
    private void DrawDisplayTab(Aura a)
    {
        var group = cfg.FindGroup(a.GroupId);
        if (ImGui.BeginCombo(Loc.T("disp.group") + "##grp", group?.Name ?? Loc.T("disp.none")))
        {
            if (ImGui.Selectable(Loc.T("disp.none") + "##disp.none", group == null)) { cfg.SelectedGroup = a.GroupId = null; dirty = true; }
            foreach (var g in cfg.Groups)
                if (ImGui.Selectable(g.Name + "##" + g.Id, g.Id == a.GroupId)) { cfg.SelectedGroup = a.GroupId = g.Id; dirty = true; }
            ImGui.EndCombo();
        }

        DrawIconChoice(a);
        if (a.Trigger.Type is TriggerType.PlayerStatus or TriggerType.TargetDebuff)
            DrawHover(a.Hover);
        if (cfg.ManagedGroup(a) != null) return;
        DrawDisplaySettings(a.Display);
        if (a.GroupId == null) Drag2(Loc.T("disp.pos") + "##pos", ref a.Position);
    }

    private void DrawDisplaySettings(DisplayConfig d)
    {
        EnumCombo(Loc.T("disp.mode") + "##mode", ref d.Mode);
        EnumCombo(Loc.T("icon.aspect") + "##aspect", ref d.Aspect);
        Check(Loc.T("icon.flag") + "##flagBadge", ref d.ShowFlagValue);
        if (d.Mode == DisplayMode.Icon)
        {
            Slider(Loc.T("disp.size") + "##isz", ref d.IconSize, 16f, 256f, "%.0f");
            EnumCombo(Loc.T("disp.sweep") + "##sweep", ref d.Sweep);
        }
        else
        {
            Slider(Loc.T("disp.barw") + "##bw", ref d.BarWidth, 40f, 600f, "%.0f");
            Slider(Loc.T("disp.barh") + "##bh", ref d.BarHeight, 12f, 120f, "%.0f");
            Color(Loc.T("disp.barcolor") + "##bc", ref d.BarColor);
            Check(Loc.T("disp.icon") + "##sic", ref d.ShowIcon);
            Check(Loc.T("disp.name") + "##snm", ref d.ShowName);
        }

        Check(Loc.T("disp.timer") + "##st", ref d.ShowTimer);
        Check(Loc.T("disp.stacks") + "##ss", ref d.ShowStacks);
        Check(Loc.T("disp.border") + "##sb", ref d.ShowBorder);
        Slider(Loc.T("disp.text") + "##ts", ref d.TextScale, 0.5f, 3f, "%.2f");
        Slider(Loc.T("disp.timerscale") + "##tms", ref d.TimerTextScale, 0.5f, 3f, "%.2f");
        Slider(Loc.T("disp.stackscale") + "##sks", ref d.StackTextScale, 0.5f, 3f, "%.2f");

        ImGui.Spacing();
        Check(Loc.T("disp.dim") + "##dim", ref d.DimWhenInactive);
        if (d.DimWhenInactive)
        {
            Slider(Loc.T("disp.dimbright") + "##dimb", ref d.InactiveBrightness, 0f, 1f, "%.2f");
            Slider(Loc.T("disp.dimgray") + "##dimg", ref d.InactiveDesaturate, 0f, 1f, "%.2f");
        }
    }

    // ---- Highlight / effects ----------------------------------------------------------
    private void DrawHighlightTab(HighlightConfig h, TriggerConfig rules)
    {

        // Conditions decide *when* the highlight is on.
        Check(Loc.T("hl.enabled") + "##hl.enabled", ref h.Enabled);
        if (h.Enabled)
        {
            Check(Loc.T("hl.matchall") + "##hl.matchall", ref h.MatchAll);
            ImGui.Separator();

            var remove = -1;
            for (var i = 0; i < h.Conditions.Count; i++)
            {
                var c = h.Conditions[i];
                ImGui.PushID(i);
                ImGui.SetNextItemWidth(260 * ImGuiHelpers.GlobalScale);
                EnumCombo("##kind", ref c.Kind);
                ImGui.SameLine();
                if (ImGui.Button(Loc.T("btn.remove") + "##btn.remove")) remove = i;

                switch (c.Kind)
                {
                    case HighlightKind.RemainingBelow: Slider(Loc.T("hl.value") + "##hl.value", ref c.Value, 0.5f, 60f, "%.1f"); break;
                    case HighlightKind.TargetHpBelow:  Slider(Loc.T("hl.value") + "##hl.value", ref c.Value, 1f, 100f, "%.0f"); break;
                    case HighlightKind.StacksAtLeast:  Slider(Loc.T("hl.value") + "##hl.value", ref c.Value, 1f, 100f, "%.0f"); break;
                    case HighlightKind.ActionUsable:
                    case HighlightKind.TargetCasting:
                        IdPicker(Loc.T("hl.spell"), c.SpellId, PickKind.Action, v => c.SpellId = v);
                        break;
                }
                ImGui.PopID();
                ImGui.Separator();
            }
            if (remove >= 0) { h.Conditions.RemoveAt(remove); dirty = true; }
            if (ImGui.Button(Loc.T("hl.addcond") + "##hl.addcond")) { h.Conditions.Add(new HighlightCondition()); dirty = true; }
        }
        else ImGui.TextDisabled(Loc.T("hl.needenable"));

        // Effects decide *how* it looks.
        ImGui.Spacing(); ImGui.Separator();
        ImGui.TextColored(new Vector4(1f, 0.85f, 0.4f, 1f), Loc.T("hl.effects"));

        EnumCombo(Loc.T("hl.style") + "##style", ref h.Style);
        if (h.Style != GlowStyle.None)
        {
            Color(Loc.T("hl.color") + "##gc", ref h.GlowColor);
            Color(Loc.T("hl.color2") + "##gc2", ref h.GlowColor2);
            Slider(Loc.T("hl.thick") + "##gt", ref h.GlowThickness, 1f, 8f);
            if (h.Style != GlowStyle.FlashBurst)
                Slider(Loc.T("hl.speed") + "##gs", ref h.GlowSpeed, 0f, 200f, "%.0f");
        }
        if (h.Style == GlowStyle.FlashBurst || (rules.Type == TriggerType.ActionCooldown
            && (rules.EarlyHighlight || rules.ShowWhen == ShowWhen.NearReadyAlert)))
        {
            Slider(Loc.T("hl.flashdur") + "##fd", ref h.FlashDuration, 0.2f, 2f, "%.2f");
            ImGui.TextDisabled(Loc.T("hl.flashhint"));
        }

        ImGui.Spacing();
        Check(Loc.T("hl.pop") + "##hl.pop", ref h.ReadyPop);
        if (h.ReadyPop)
        {
            Slider(Loc.T("hl.popscale") + "##pops", ref h.PopScale, 1.05f, 2.5f, "%.2f");
            Slider(Loc.T("hl.popdur") + "##popd", ref h.PopDuration, 0.1f, 1.5f, "%.2f");
        }

        Check(Loc.T("hl.pulse") + "##hl.pulse", ref h.Pulse);
        if (h.Pulse)
        {
            Slider(Loc.T("hl.amount") + "##pa", ref h.PulseAmount, 0.02f, 0.5f, "%.2f");
            Slider(Loc.T("hl.pulsespeed") + "##ps", ref h.PulseSpeed, 0.2f, 6f, "%.1f");
        }
        Check(Loc.T("hl.tint") + "##hl.tint", ref h.Tint);
        if (h.Tint) Color(Loc.T("hl.color") + "##tc", ref h.TintColor);
    }

    // ---- Sound --------------------------------------------------------------------
    private void DrawSoundTab(SoundConfig snd, bool party = false, bool samurai = false, bool raid = false)
    {
        ImGui.TextWrapped(Loc.T(raid ? "raid.sound" : samurai ? "sam.soundHint" : party ? "party.soundHint" : "snd.hint"));
        ImGui.Spacing();

        EnumCombo(Loc.T("snd.source") + "##ssrc", ref snd.Source);
        if (!party && !samurai && !raid) Check(Loc.T("snd.visible") + "##sndVisible", ref snd.VisibleOnly);

        switch (snd.Source)
        {
            case SoundSource.Game:
                if (ImGui.BeginCombo(Loc.T("snd.game") + "##sgame", Loc.TF("snd.gamese", snd.GameSoundId)))
                {
                    for (uint i = 1; i <= 16; i++)
                        if (ImGui.Selectable(Loc.TF("snd.gamese", i) + "##se" + i, snd.GameSoundId == i)) { snd.GameSoundId = i; dirty = true; }
                    ImGui.EndCombo();
                }
                var id = (int)snd.GameSoundId;
                if (ImGui.InputInt(Loc.T("snd.custom") + "##scust", ref id)) { snd.GameSoundId = (uint)Math.Clamp(id, 1, 9999); dirty = true; }
                break;

            case SoundSource.File:
                if (ImGui.InputText(Loc.T("snd.path") + "##spath", ref snd.FilePath, 260)) dirty = true;
                ImGui.TextDisabled(SoundService.IsValidWav(snd.FilePath) ? Loc.T("snd.valid") : Loc.T("snd.invalid"));
                break;
        }

        if (snd.Source != SoundSource.None)
        {
            ImGui.Spacing();
            Slider(Loc.T("snd.interval") + "##sint", ref snd.MinInterval, 0f, 10f, "%.1f");
            if (ImGui.Button(Loc.T("snd.test") + "##stest")) sound.Play(snd);   // manual test always plays
        }
    }

    // ---- Load ---------------------------------------------------------------------
    private void DrawLoadTab(Aura a)
    {
        var l = a.Load;
        var scale = ImGuiHelpers.GlobalScale;

        ImGui.TextUnformatted(Loc.T("load.jobs"));
        var cur = currentJob();
        if (ImGui.Button(Loc.T("load.addcurrent") + "##addcur") && cur != 0 && !l.ClassJobIds.Contains(cur))
        {
            l.ClassJobIds.Add(cur); dirty = true;
        }
        ImGui.SameLine();
        if (ImGui.Button(Loc.T("load.clear") + "##clearjobs")) { l.ClassJobIds.Clear(); dirty = true; }

        // Toggle buttons for every combat job, grouped by role, wrapping to the window width.
        foreach (var role in Enum.GetValues<JobRole>())
        {
            ImGui.Spacing();
            ImGui.TextDisabled(Loc.Enum(role));
            var first = true;
            foreach (var j in JobData.Roster)
            {
                if (j.Role != role) continue;

                var label = j.Name;
                var bw = ImGui.CalcTextSize(label).X + 20f * scale;
                if (!first)
                {
                    ImGui.SameLine();
                    if (ImGui.GetCursorScreenPos().X + bw > ImGui.GetWindowPos().X + ImGui.GetWindowWidth() - 16f * scale)
                        ImGui.NewLine();
                }
                first = false;

                var on = l.ClassJobIds.Contains(j.Id);
                if (on) ImGui.PushStyleColor(ImGuiCol.Button, ActiveButton);
                if (ImGui.Button($"{label}##job{j.Id}"))
                {
                    if (on) l.ClassJobIds.Remove(j.Id); else l.ClassJobIds.Add(j.Id);
                    dirty = true;
                }
                if (on) ImGui.PopStyleColor();
            }
        }

        ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
        EnumCombo(Loc.T("load.combat") + "##combat", ref l.Combat);
        EnumCombo(Loc.T("load.duty") + "##duty", ref l.Duty);
        EnumCombo(Loc.T("load.area") + "##auraArea", ref l.Area);
        ImGui.TextWrapped(Loc.T("load.den"));
        if (cfg.FindGroup(a.GroupId) is { Area: not PvpRequirement.Any } owner)
            ImGui.TextWrapped(Loc.TF("load.overridden", Loc.Enum(owner.Area)));
    }

    // =================================================================================
    //  Groups tab
    // =================================================================================
    private void DrawGroupsTab()
    {
        var listW = 230 * ImGuiHelpers.GlobalScale;
        if (ImGui.BeginChild("##glist", new Vector2(listW, 0), true))
        {
            if (ImGui.Button(Loc.T("grp.new") + "##grp.new"))
            {
                var g = new AuraGroup { Name = Loc.T("grp.new"), Position = ImGui.GetIO().DisplaySize / 2f };
                cfg.Groups.Add(g); cfg.SelectedGroup = g.Id; dirty = true;
            }
            ImGui.Separator();
            DrawManagement(true);
            if (cfg.Groups.Count == 0) ImGui.TextDisabled(Loc.T("grp.empty"));
            foreach (var g in cfg.Groups)
            {
                SelectionBox(checkedGroups, g.Id);
                if (ImGui.Selectable(g.Name + "##" + g.Id, cfg.SelectedGroup == g.Id)) cfg.SelectedGroup = g.Id;
                if (ImGui.BeginPopupContextItem("##groupMenu" + g.Id))
                {
                    if (ImGui.MenuItem(Loc.T("btn.delete") + "##deleteGroup")) RequestDelete(new(cfg, [], [g.Id], []));
                    ImGui.EndPopup();
                }
            }
        }
        ImGui.EndChild();

        ImGui.SameLine();
        if (ImGui.BeginChild("##gedit", Vector2.Zero))
        {
            var g = cfg.Groups.FirstOrDefault(x => x.Id == cfg.SelectedGroup);
            if (g != null)
            {
                Text(Loc.T("grp.name") + "##gn", ref g.Name);
                EnumCombo(Loc.T("load.area") + "##groupArea", ref g.Area);
                ImGui.TextWrapped(Loc.T("grp.areaHint"));
                if (ImGui.Button(Loc.T("grp.queue") + "##makeQueue"))
                {
                    g.MakeReadyQueue();
                    dirty = true;
                }
                Check(Loc.T("grp.manage") + "##manage", ref g.ManageMembers);
                var members = cfg.Auras.Where(x => x.GroupId == g.Id);
                int thumbs = 0;
                foreach (var member in members.Take(10))
                {
                    if (thumbs++ > 0) ImGui.SameLine();
                    AuraThumbnail(member);
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.BeginTooltip();
                        ImGui.TextUnformatted(member.Name);
                        ImGui.EndTooltip();
                    }
                }
                if (members.Any(x => (g.ManageMembers ? g.Rules : x.Trigger).ShowWhen == ShowWhen.Always))
                    ImGui.TextColored(new Vector4(1f, 0.75f, 0.25f, 1f), Loc.T("grp.always"));
                if (g.ManageMembers && g.Rules.ShowWhen == ShowWhen.NearReadyAlert &&
                    members.Any(x => x.Trigger.Type != TriggerType.ActionCooldown))
                    ImGui.TextWrapped(Loc.T("grp.noncd"));
                ImGui.TextDisabled(Loc.T("grp.draghint"));
                EnumCombo(Loc.T("grp.dir") + "##gd", ref g.Direction);
                EnumCombo(Loc.T("grp.sort") + "##gsort", ref g.Sort);
                Slider(Loc.T("grp.spacing") + "##gsp", ref g.Spacing, 0f, 64f, "%.0f");
                Slider(Loc.T("grp.slide") + "##slide", ref g.TransitionSeconds, 0f, 2f, "%.2f");
                Check(Loc.T("grp.reverse") + "##grp.reverse", ref g.Reverse);
                Drag2(Loc.T("disp.pos") + "##gpos", ref g.Position);
                if (g.ManageMembers && ImGui.BeginTabBar("##groupRules"))
                {
                    if (ImGui.BeginTabItem(Loc.T("grp.rules") + "##rules"))
                    {
                        DrawCooldownRules(g.Rules);
                        ImGui.EndTabItem();
                    }
                    if (ImGui.BeginTabItem(Loc.T("ed.display") + "##groupDisplay"))
                    {
                        DrawDisplaySettings(g.Display);
                        ImGui.EndTabItem();
                    }
                    if (ImGui.BeginTabItem(Loc.T("ed.highlight") + "##groupGlow"))
                    {
                        DrawHighlightTab(g.Highlight, g.Rules);
                        ImGui.EndTabItem();
                    }
                    if (ImGui.BeginTabItem(Loc.T("ed.sound") + "##groupSound"))
                    {
                        Check(Loc.T("grp.sound") + "##overrideSound", ref g.OverrideSound);
                        if (g.OverrideSound) DrawSoundTab(g.Sound);
                        ImGui.EndTabItem();
                    }
                    ImGui.EndTabBar();
                }
            }
        }
        ImGui.EndChild();
    }

    // =================================================================================
    //  Settings tab
    // =================================================================================
    private void DrawSettingsTab()
    {
        Check(Loc.T("set.enabled") + "##set.enabled", ref cfg.Enabled);
#if AURAHUD_ADMIN
        if (LocalAccess.Active)
        {
            if (ImGui.Button(Loc.T("set.check") + "##gaugeCheck"))
                gaugeFailures = engine.CheckGauges();
            if (gaugeFailures is int failures)
                ImGui.TextWrapped(Loc.TF("set.report", TriggerEngine.Gauges.Length, failures));

        }
#endif
        var lang = cfg.Language;
        if (EnumCombo(Loc.T("set.language") + "##lang", ref lang))
        {
            cfg.Language = lang;
            Loc.Apply(lang, clientLanguage());
        }

        ImGui.Spacing();
        var unlocked = cfg.Unlocked;
        if (ImGui.Checkbox(Loc.T("set.unlock") + "##set.unlock", ref unlocked)) cfg.Unlocked = unlocked;
        ImGui.TextDisabled(Loc.T("set.unlock.tip"));

        ImGui.Spacing(); ImGui.Separator();
        ImGui.TextUnformatted(Loc.T("alert.defaults"));
        DrawAlertOptions(ref cfg.DefaultLeadSeconds, ref cfg.DefaultHoldSeconds, ref cfg.DefaultEveryCharge);
        if (ImGui.Button(Loc.T("alert.apply") + "##applyCooldown"))
        {
            var count = 0;
            foreach (var a in cfg.Auras)
            {
                if (a.Trigger.Type != TriggerType.ActionCooldown) continue;
                cfg.ApplyCooldownDefaults(a.Trigger);
                a.Trigger.EarlyHighlight = true;
                ++count;
            }
            dirty = true;
            status = Loc.TF("alert.applied", count);
        }
        ImGui.TextWrapped(Loc.T("alert.applyhint"));
        DrawLocalCardSettings();
#if AURAHUD_ADMIN
        if (LocalAccess.Active)
        {
            DrawDictionaryExport();

        }
#endif
        ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
        if (ImGui.Button(Loc.T("set.exportall") + "##set.exportall")) ExportToClipboard();
        ImGui.SameLine();
        if (ImGui.Button(Loc.T("set.importclip") + "##set.importclip")) ImportFromClipboard();
        ImGui.TextWrapped(Loc.T("set.importhint"));
        if (status.Length > 0) ImGui.TextWrapped(status);

        ImGui.Spacing();
        ImGui.TextDisabled(Loc.T("set.cmdhint"));
#if AURAHUD_ADMIN
        DrawVersion();
#endif
    }

    private void ExportToClipboard(IEnumerable<Aura>? auras = null)
    {
        try
        {
            var text = AuraIO.Export(cfg, auras, out var bytes);
            ImGui.SetClipboardText(text);
            status = Loc.TF("status.copied", bytes, AuraIO.MaxDecompressedBytes);
        }
        catch (System.IO.InvalidDataException) { status = Loc.T("status.exportlarge"); }
    }

    private void ImportFromClipboard()
    {
        if (AuraIO.TryImport(ImGui.GetClipboardText() ?? "", out var bundle, out var err) && bundle != null)
        {
            var previousLanguage = cfg.Language;
            bundle.AppendTo(cfg);
            if (previousLanguage != cfg.Language) Loc.Apply(cfg.Language, clientLanguage());
            status = Loc.TF("status.imported", bundle.Auras.Count, bundle.Groups.Count, bundle.StatusBars.Count, bundle.PartyAlerts.Count, bundle.Timelines.Count);
            dirty = true;
        }
        else status = Loc.TF("status.importfail", err);
    }

    // =================================================================================
    //  Job Buff & Cooldown Presets drawer (modal)
    // =================================================================================
    private void DrawPresets()
    {
        const string popupId = "###AuraHudPresets";
        if (presetRequested) { ImGui.OpenPopup(popupId); presetRequested = false; }

        var scale = ImGuiHelpers.GlobalScale;
        ImGui.SetNextWindowSize(new Vector2(700, 540) * scale, ImGuiCond.Appearing);
        var open = true;
        if (!ImGui.BeginPopupModal(Loc.T("preset.title") + popupId, ref open)) return;

        var footer = -ImGui.GetFrameHeightWithSpacing();

        // Left: jobs by role.
        if (ImGui.BeginChild("##pjobs", new Vector2(190 * scale, footer), true))
        {
            foreach (var role in Enum.GetValues<JobRole>())
            {
                ImGui.TextDisabled(Loc.Enum(role));
                foreach (var j in JobData.Roster)
                    if (j.Role == role && ImGui.Selectable($"{j.Name}##pj{j.Id}", presetJob == j.Id))
                        presetJob = j.Id;
                ImGui.Spacing();
            }
        }
        ImGui.EndChild();

        ImGui.SameLine();

        // Right: resolved presets for the chosen job.
        if (ImGui.BeginChild("##pitems", new Vector2(0, footer)))
        {
            ImGui.TextDisabled(Loc.T("preset.click"));
            ImGui.Checkbox(Loc.T("preset.pve") + "##addPveOnly", ref presetPvEOnly);
            ImGui.Separator();

            var presets = data.GetPresets(presetJob);
            if (data.UsingFallback(presetJob)) ImGui.TextWrapped(Loc.T("preset.fallback"));
            if (presets == null) ImGui.TextUnformatted(Loc.T("preset.loading"));
            else
            {
                var any = false;
                foreach (var kind in Enum.GetValues<PresetKind>())
                {
                    var header = false;
                    foreach (var p in presets)
                    {
                        if (p.Kind != kind) continue;
                        if (!header)
                        {
                            header = true; any = true;
                            ImGui.TextColored(new Vector4(1f, 0.85f, 0.4f, 1f), Loc.Enum(kind));
                            ImGui.SameLine();
                            if (ImGui.SmallButton(Loc.T("preset.addall") + "##all" + kind))
                                foreach (var q in presets) if (q.Kind == kind) AddFromPreset(q, presetJob);
                        }
                        DrawPresetRow(p);
                    }
                }

                // Gauges for this job (from the registry, independent of Lumina).
                var gauges = TriggerEngine.Gauges.Where(g => g.JobId == presetJob).ToList();
                if (gauges.Count > 0)
                {
                    any = true;
                    ImGui.Spacing();
                    ImGui.TextColored(new Vector4(1f, 0.85f, 0.4f, 1f), Loc.T("preset.gauges"));
                    foreach (var g in gauges)
                    {
                        IconArt.Thumbnail(data, GaugeIcons.Lookup(g.Key), new(24 * scale), badge: IconArt.GaugeSymbol(g.Key));
                        ImGui.SameLine();
                        if (ImGui.Selectable($"{g.MetricName}##pg{g.Key}")) AddGaugePreset(g);
                    }
                }

                if (!any) ImGui.TextDisabled(Loc.T("preset.none"));
            }
        }
        ImGui.EndChild();

        if (ImGui.Button(Loc.T("btn.close") + "##btn.close")) ImGui.CloseCurrentPopup();
        if (presetStatus.Length > 0) { ImGui.SameLine(); ImGui.TextDisabled(presetStatus); }
        ImGui.EndPopup();
    }

    private void DrawPresetRow(ResolvedPreset p)
    {
        var px = new Vector2(24 * ImGuiHelpers.GlobalScale);
        IconArt.Thumbnail(data, p.Icon, px);
        ImGui.SameLine();
        if (ImGui.Selectable($"{p.Name}  [{p.Id}]##p{p.Kind}{p.Id}")) AddFromPreset(p, presetJob);
    }

    private Vector2 NextPresetPosition() =>
        ImGui.GetIO().DisplaySize / 2f + new Vector2(0f, (presetAdded++ % 10) * 52f);

    private void AddFromPreset(ResolvedPreset p, uint jobId)
    {
        var a = new Aura { Name = p.Name, Position = NextPresetPosition() };
        if (presetPvEOnly) a.Load.Area = PvpRequirement.PvEOnly;
        a.Load.ClassJobIds.Add(jobId);   // only loads on this job; edit under "Load" to change

        switch (p.Kind)
        {
            case PresetKind.Cooldown:
                a.Trigger.Type = TriggerType.ActionCooldown;
                cfg.ApplyCooldownDefaults(a.Trigger);
                a.Trigger.Id = p.Id;
                break;
            case PresetKind.SelfBuff:
                a.Trigger.Type = TriggerType.PlayerStatus;
                a.Trigger.Id = p.Id;
                a.Trigger.ShowWhen = ShowWhen.WhenActive;
                break;
            case PresetKind.TargetDebuff:
                a.Trigger.Type = TriggerType.TargetDebuff;
                a.Trigger.Id = p.Id;
                a.Trigger.OnlyOwnStatus = true;
                a.Trigger.ShowWhen = ShowWhen.WhenActive;
                break;
        }

        cfg.Auras.Add(a);
        cfg.SelectedAura = a.Id;
        presetStatus = Loc.TF("preset.added", p.Name);
        dirty = true;
    }

    private void AddGaugePreset(GaugeDef g)
    {
        var a = new Aura { Name = g.MetricName, Position = NextPresetPosition() };
        if (presetPvEOnly) a.Load.Area = PvpRequirement.PvEOnly;
        a.Load.ClassJobIds.Add(g.JobId);
        a.Trigger.Type = TriggerType.JobGauge;
        a.Trigger.GaugeKey = g.Key;
        a.Trigger.GaugeComparison = Comparison.AtLeast;
        a.Trigger.GaugeThreshold = 1;
        a.Trigger.ShowWhen = ShowWhen.Always;

        a.Display.Mode = g.Kind == GaugeKind.Flag ? DisplayMode.Icon : DisplayMode.Bar;
        a.Display.ShowIcon = true;
        a.Display.BarWidth = 180f;
        a.Display.BarHeight = 18f;

        cfg.Auras.Add(a);
        cfg.SelectedAura = a.Id;
        presetStatus = Loc.TF("preset.added", g.MetricName);
        dirty = true;
    }

    // =================================================================================
    //  Searchable Action / Status picker (modal popup) with job filter
    // =================================================================================
    private void DrawPicker()
    {
        const string popupId = "###AuraHudPicker";
        if (pickerRequested) { ImGui.OpenPopup(popupId); pickerRequested = false; }

        ImGui.SetNextWindowSize(new Vector2(460, 540) * ImGuiHelpers.GlobalScale, ImGuiCond.Appearing);
        var open = true;
        if (!ImGui.BeginPopupModal(Loc.T("picker.title") + popupId, ref open)) return;

        if (pickerFocus) { ImGui.SetKeyboardFocusHere(); pickerFocus = false; }
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##q", Loc.T("picker.search"), ref pickerQuery, 64);

        // Job filter: "current job only" toggle, otherwise an explicit job (or all jobs).
        ImGui.Checkbox(Loc.T("picker.currentjob") + "##pcur", ref pickerCurrentOnly);
        ImGui.SameLine();
        var cur = currentJob();
        if (pickerCurrentOnly)
        {
            ImGui.TextDisabled(cur != 0 ? JobData.Find(cur)?.Name ?? "?" : Loc.T("trig.unknown"));
        }
        else
        {
            var jobLabel = pickerJob == 0 ? Loc.T("picker.alljobs") : JobData.Find(pickerJob)?.Name ?? "?";
            ImGui.SetNextItemWidth(180 * ImGuiHelpers.GlobalScale);
            if (ImGui.BeginCombo("##pjobfilter", jobLabel))
            {
                if (ImGui.Selectable(Loc.T("picker.alljobs") + "##picker.alljobs", pickerJob == 0)) pickerJob = 0;
                foreach (var role in Enum.GetValues<JobRole>())
                {
                    ImGui.TextDisabled(Loc.Enum(role));
                    foreach (var j in JobData.Roster)
                        if (j.Role == role && ImGui.Selectable($"{j.Name}##pf{j.Id}", pickerJob == j.Id)) pickerJob = j.Id;
                }
                ImGui.EndCombo();
            }
        }
        var effectiveJob = pickerCurrentOnly ? cur : pickerJob;
        if (pickerKind == PickKind.Action)
        {
            ImGui.SetNextItemWidth(170 * ImGuiHelpers.GlobalScale);
            if (ImGui.BeginCombo(Loc.T("picker.scope") + "##actionScope", Loc.Enum(actionScope)))
            {
                foreach (var scope in Enum.GetValues<ActionScope>())
                    if (ImGui.Selectable(Loc.Enum(scope) + "##scope" + scope, scope == actionScope))
                    {
                        actionScope = scope;
                        pickerLastCount = -1;
                    }
                ImGui.EndCombo();
            }
            if (ImGui.Checkbox(Loc.T("picker.shared") + "##shared", ref includeShared)) pickerLastCount = -1;
            if (actionScope == ActionScope.PvP && pickerOwner != null)
                ImGui.Checkbox(Loc.T("picker.autoPvp") + "##autoPvp", ref setPvPOnly);
        }
        ImGui.TextWrapped(Loc.T("picker.jobhint"));

        var index = pickerKind == PickKind.Action ? data.ActionIndex : data.StatusIndex;
        if (index == null) ImGui.TextUnformatted(Loc.T("picker.loading"));
        else
        {
            // Re-filter only when the query, job or index changed, never per frame.
            if (pickerQuery != pickerLastQuery || index.Count != pickerLastCount || effectiveJob != pickerLastJob)
            {
                pickerLastQuery = pickerQuery; pickerLastCount = index.Count; pickerLastJob = effectiveJob;
                pickerResults = Filter(index, pickerQuery, effectiveJob, pickerKind == PickKind.Action);
                pickerPage = 0;
                resetPickerScroll = true;
            }

            if (pickerResults.Count > PageSize)
            {
                var pages = (pickerResults.Count + PageSize - 1) / PageSize;
                var oldPage = pickerPage;
                if (ImGui.SmallButton(Loc.T("picker.prev") + "##prevPage")) pickerPage = Math.Max(0, pickerPage - 1);
                ImGui.SameLine();
                ImGui.TextUnformatted(Loc.TF("picker.pages", pickerPage + 1, pages, pickerResults.Count));
                ImGui.SameLine();
                if (ImGui.SmallButton(Loc.T("picker.next") + "##nextPage")) pickerPage = Math.Min(pages - 1, pickerPage + 1);
                resetPickerScroll |= oldPage != pickerPage;
            }
            if (ImGui.BeginChild("##results", new Vector2(0, -ImGui.GetFrameHeightWithSpacing())))
            {
                if (resetPickerScroll) { ImGui.SetScrollY(0f); resetPickerScroll = false; }
                if (pickerResults.Count == 0) ImGui.TextDisabled(Loc.T("picker.none"));
                var px = new Vector2(24 * ImGuiHelpers.GlobalScale);
                var end = Math.Min(pickerResults.Count, (pickerPage + 1) * PageSize);
                for (var i = pickerPage * PageSize; i < end; ++i)
                {
                    var e = pickerResults[i];
                    IconArt.Thumbnail(data, e.Icon, px);
                    ImGui.SameLine();
                    var source = pickerKind == PickKind.Status ? Loc.T("trig.status")
                        : (e.PvP ? "PvP · " : "PvE · ") + (e.General ? Loc.T("picker.general") : e.Shared ? Loc.T("picker.cross")
                        : e.Special ? Loc.T("picker.special") : Loc.T("picker.job"));
                    if (ImGui.Selectable($"[{source}]  ID {e.Id}  {e.Name}##r{e.Id}"))
                    {
                        pickerSetter?.Invoke(e.Id);
                        if (e.PvP && actionScope == ActionScope.PvP && setPvPOnly && pickerOwner != null)
                            pickerOwner.Load.Area = PvpRequirement.PvPOnly;
                        pickerOwner = null;
                        dirty = true;
                        ImGui.CloseCurrentPopup();
                    }
                }
            }
            ImGui.EndChild();
        }

        if (ImGui.Button(Loc.T("btn.close") + "##btn.close")) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private List<GameEntry> Filter(IReadOnlyList<GameEntry> index, string query, uint job, bool isAction)
    {
        var results = new List<GameEntry>(PageSize);
        query = query.Trim();

        // Actions: the game's ClassJobCategory. Statuses: category, plus this job's resolved presets.
        var presetStatuses = !isAction && job != 0 ? data.PresetStatusIds(job) : null;
        bool JobOk(GameEntry e) => isAction ? data.PickerMatch(e, job, includeShared) :
            job == 0 || data.MatchesJob(e.Category, job) || (presetStatuses?.Contains(e.Id) ?? false);

        var isId = uint.TryParse(query, out var id);
        var sprint = isAction && (query is "冲刺" or "疾跑" || query.Equals("Sprint", StringComparison.OrdinalIgnoreCase));
        var exact = 0;
        foreach (var e in index)
        {
            if (isAction && actionScope != ActionScope.Both && e.PvP != (actionScope == ActionScope.PvP)) continue;
            if (!JobOk(e)) continue;
            var priority = (isId && e.Id == id) || (sprint && e.Id == GameData.SprintId && !e.PvP);
            var pvpSprint = sprint && e.PvP && e.Id == GameData.PvPSprintId;
            if (priority || pvpSprint || e.Name.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                (query.Length != 0 && e.Alias.Equals(query, StringComparison.OrdinalIgnoreCase)))
            {
                results.Insert(priority ? 0 : exact, e);
                ++exact;
            }
            else if (query.Length == 0 || e.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || e.Alias.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                results.Add(e);
            }
        }
        return results;
    }
}
