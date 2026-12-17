using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace AuraHud;

public sealed partial class ConfigWindow
{
    private readonly OverlayRenderer overlay;
    private readonly HashSet<Guid> checkedAuras = new(), checkedGroups = new();
    private bool managing, requestRemoval;
    private RemovalPlan? removal;

    private void AuraThumbnail(Aura a)
    {
        var d = cfg.ManagedGroup(a)?.Display ?? a.Display;
        engine.TryGetState(a.Id, out var snapshot);
        uint icon = snapshot?.IconId ?? 0;
        if (icon == 0) icon = data.ResolveIcon(a);
        var lit = snapshot is not { IsFlag: true, Stacks: 0 };
        IconArt.Thumbnail(data, icon, new(22 * ImGuiHelpers.GlobalScale), d.Aspect, IconArt.Symbol(a), lit);
    }

    private void DrawIconChoice(Aura a)
    {
        // Previous versions exposed Trigger.IconActionId only on HP and gauge triggers.
        bool legacy = a.IconSource == IconSource.Auto && a.Trigger.IconActionId != 0 &&
                      a.Trigger.Type is TriggerType.JobGauge or TriggerType.TargetHp;
        var choice = legacy ? IconSource.Action : a.IconSource;
        if (EnumCombo(Loc.T("icon.source") + "##iconSource", ref choice))
        {
            a.IconSource = choice;
            a.ReplacementId = 0;
            if (legacy) a.Trigger.IconActionId = 0;
        }
        if (choice == IconSource.Auto) return;
        var kind = choice == IconSource.Action ? PickKind.Action : PickKind.Status;
        IdPicker(Loc.T("icon.replace"), legacy ? a.Trigger.IconActionId : a.ReplacementId, kind, id =>
        {
            a.IconSource = choice;
            a.ReplacementId = id;
            if (legacy) a.Trigger.IconActionId = 0;
        }, aspect: (cfg.ManagedGroup(a)?.Display ?? a.Display).Aspect);
    }

    private void SelectionBox(HashSet<Guid> ids, Guid id)
    {
        if (!managing) return;
        var selected = ids.Contains(id);
        if (ImGui.Checkbox("##select" + id, ref selected))
        {
            if (selected) ids.Add(id);
            else ids.Remove(id);
        }
        ImGui.SameLine();
    }

    private void ClearChecks()
    {
        checkedAuras.Clear();
        checkedGroups.Clear();
    }

    private void DrawManagement(bool groupList)
    {
        if (ImGui.Checkbox(Loc.T("manage.mode") + "##multi", ref managing)) ClearChecks();
        if (!managing) return;
        if (ImGui.SmallButton(Loc.T("manage.all") + "##all"))
        {
            if (groupList) checkedGroups.UnionWith(cfg.Groups.Select(g => g.Id));
            else checkedAuras.UnionWith(cfg.Auras.Select(a => a.Id));
        }
        ImGui.SameLine();
        if (ImGui.SmallButton(Loc.T("manage.none") + "##none")) ClearChecks();
        var current = cfg.SelectedGroup ?? cfg.Auras.Find(x => x.Id == cfg.SelectedAura)?.GroupId;
        if (cfg.FindGroup(current) is { } selected) ImGui.TextUnformatted(selected.Name);
        ImGui.BeginDisabled(current == null);
        if (ImGui.SmallButton(Loc.T("manage.group") + "##onlyGroup") && current is Guid id)
        {
            ClearChecks();
            if (groupList) checkedGroups.Add(id);
            else checkedAuras.UnionWith(cfg.Auras.Where(x => x.GroupId == id).Select(x => x.Id));
        }
        ImGui.EndDisabled();
        int total = checkedAuras.Count + checkedGroups.Count;
        ImGui.BeginDisabled(total == 0);
        if (ImGui.Button(Loc.TF("manage.delete", total) + "##removeSelection"))
            RequestDelete(new(cfg, checkedAuras, checkedGroups, []));
        ImGui.EndDisabled();
        ImGui.TextWrapped(Loc.TF("manage.count", checkedGroups.Count, checkedAuras.Count));
        ImGui.Separator();
    }

    private void RequestDelete(RemovalPlan plan)
    {
        removal = plan;
        requestRemoval = true;
    }

    private void DrawDeleteConfirmation()
    {
        if (removal is not { } plan) return;
        // Open at the parent window level after leaving list children and context menus.
        const string key = "###AuraHudRemove";
        if (requestRemoval)
        {
            ImGui.OpenPopup(key);
            requestRemoval = false;
        }
        bool open = true;
        if (ImGui.BeginPopupModal(Loc.T("manage.title") + key, ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            if (plan.Bars.Count != 0)
                ImGui.TextUnformatted(Loc.TF("manage.bars", plan.Bars.Count));
            else
                ImGui.TextUnformatted(Loc.TF("manage.summary", plan.Groups.Count, plan.Auras.Count));
            bool extra = plan.OtherMembers.Count != 0;
            if (extra) ImGui.TextUnformatted(Loc.TF("manage.other", plan.OtherMembers.Count));
            bool keep = ImGui.Button(Loc.T(extra ? "manage.keep" : "btn.delete") + "##confirm");
            bool include = extra && ImGui.Button(Loc.TF("manage.include", plan.OtherMembers.Count + plan.Auras.Count) + "##include");
            if (keep || include)
            {
                plan.Apply(cfg, include);
                engine.Forget(plan);
                overlay.Forget(plan);
                draggingAura = null;
                pickerOwner = null;
                pickerSetter = null;
                ClearChecks();
                dirty = true;
                ImGui.CloseCurrentPopup();
                removal = null;
            }
            if (ImGui.Button(Loc.T("manage.cancel") + "##cancel"))
            {
                ImGui.CloseCurrentPopup();
                removal = null;
            }
            ImGui.EndPopup();
        }
        else removal = null;
    }

    private void DrawHover(StatusHover hover)
    {
        Check(Loc.T("bar.hover") + "##hover", ref hover.Enabled);
        if (!hover.Enabled) return;
        EnumCombo(Loc.T("bar.key") + "##key", ref hover.Modifier);
        Slider(Loc.T("bar.delay") + "##delay", ref hover.Delay, 0, 3, "%.2f s");
    }

    private void AddStatusBar(StatusBarConfig bar)
    {
        bar.Name = Loc.TF(bar.IsSplit() ? "bar.dualName" : "bar.name", cfg.StatusBars.Count + 1);
        bar.Position = ImGui.GetIO().DisplaySize * .35f + new Vector2(0, cfg.StatusBars.Count % 4 * 92);
        cfg.StatusBars.Add(bar);
        cfg.SelectedBar = bar.Id;
        dirty = true;
    }

    private void DrawBarsTab()
    {
        if (ImGui.BeginChild("##statusList", new Vector2(230 * ImGuiHelpers.GlobalScale, 0), true))
        {
            if (ImGui.Button(Loc.T("bar.new") + "##newBar")) AddStatusBar(new());
            if (ImGui.Button(Loc.T("bar.newDual") + "##newDual")) AddStatusBar(StatusBarConfig.StandardDual());
            ImGui.Separator();
            foreach (var b in cfg.StatusBars)
            {
                if (ImGui.Selectable(b.Name + "##" + b.Id, cfg.SelectedBar == b.Id)) cfg.SelectedBar = b.Id;
                if (ImGui.BeginPopupContextItem("##barContext" + b.Id))
                {
                    if (ImGui.MenuItem(Loc.T("btn.delete") + "##deleteBar")) RequestDelete(new(cfg, [], [], [b.Id]));
                    ImGui.EndPopup();
                }
            }
        }
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##statusEdit", Vector2.Zero))
        {
            if (cfg.StatusBars.Find(b => b.Id == cfg.SelectedBar) is { } bar)
            {
                ImGui.PushID(bar.Id.ToString());
                DrawBarEditor(bar);
                ImGui.PopID();
            }
            else ImGui.TextWrapped(Loc.T("bar.hint"));
        }
        ImGui.EndChild();
    }

    private void DrawBarEditor(StatusBarConfig bar)
    {
        Text(Loc.T("aura.name") + "##barName", ref bar.Name);
        Check(Loc.T("aura.enabled") + "##barEnabled", ref bar.Enabled);
        Drag2(Loc.T("disp.pos") + "##barPos", ref bar.Position);
        EnumCombo(Loc.T("load.area") + "##barArea", ref bar.Area);
        ImGui.TextDisabled(Loc.T("load.den"));
        ImGui.Separator();
        EnumCombo(Loc.T("bar.filter") + "##filter", ref bar.Filter);
        if (bar.Filter == StatusFilter.All)
            Check(Loc.T("bar.split") + "##split", ref bar.SplitRows);
        Check(Loc.T("bar.self") + "##self", ref bar.SelfOnly);
        bool split = bar.IsSplit();
        Check(Loc.T(split ? "bar.buffHide" : "bar.hide") + "##permanent", ref bar.HidePermanent);
        Check(Loc.T(split ? "bar.buffFood" : "bar.food") + "##food", ref bar.HideFoodAndFc);
        Check(Loc.T(split ? "bar.debuffOnly" : "bar.onlyDispel") + "##dispel", ref bar.DispellableOnly);
        if (bar.DispellableOnly && bar.Filter == StatusFilter.Buff)
            ImGui.TextWrapped(Loc.T("bar.conflict"));
        ImGui.TextWrapped(Loc.T("bar.listhint"));
        EditStatusIds("bar.allow", bar.Whitelist);
        EditStatusIds("bar.block", bar.Blacklist);
        ImGui.Separator();
        if (split)
        {
            EnumCombo(Loc.T("bar.top") + "##top", ref bar.TopRow);
            EnumCombo(Loc.T("bar.align") + "##align", ref bar.Alignment);
            Slider(Loc.T("bar.gap") + "##gap", ref bar.RowGap, 0, 128, "%.0f px");
            Check(Loc.T("bar.collapse") + "##collapse", ref bar.CollapseEmptyRows);
            ImGui.TextWrapped(Loc.T("bar.dualHint"));
            EnumCombo(Loc.T("bar.buffOrder") + "##buffOrder", ref bar.BuffOrder,
                x => x is not (StatusOrder.Dispellable or StatusOrder.Debuff));
            if (ImGui.SliderInt(Loc.T("bar.buffWrap") + "##buffWrap", ref bar.BuffPerLine, 1, 60)) dirty = true;
            if (ImGui.SliderInt(Loc.T("bar.buffLimit") + "##buffLimit", ref bar.BuffLimit, 1, 60)) dirty = true;
            EnumCombo(Loc.T("bar.debuffOrder") + "##debuffOrder", ref bar.DebuffOrder, x => x != StatusOrder.Debuff);
            if (ImGui.SliderInt(Loc.T("bar.debuffWrap") + "##debuffWrap", ref bar.DebuffPerLine, 1, 60)) dirty = true;
            if (ImGui.SliderInt(Loc.T("bar.debuffLimit") + "##debuffLimit", ref bar.DebuffLimit, 1, 60)) dirty = true;
            ImGui.Separator();
        }
        else
        {
            EnumCombo(Loc.T("bar.growth") + "##growth", ref bar.Growth);
            EnumCombo(Loc.T("bar.order") + "##order", ref bar.Order);
            if (ImGui.SliderInt(Loc.T("bar.wrap") + "##wrap", ref bar.PerLine, 1, 60)) dirty = true;
            if (ImGui.SliderInt(Loc.T("bar.limit") + "##limit", ref bar.Limit, 1, 60)) dirty = true;
        }
        Slider(Loc.T("disp.size") + "##size", ref bar.Size, 12, 128, "%.0f");
        Slider(Loc.T("grp.spacing") + "##space", ref bar.Spacing, 0, 64, "%.0f");
        EnumCombo(Loc.T("icon.aspect") + "##aspect", ref bar.Aspect);
        Check(Loc.T("disp.timer") + "##timer", ref bar.Timer);
        Check(Loc.T("disp.stacks") + "##stack", ref bar.Stacks);
        Check(Loc.T("bar.outline") + "##outline", ref bar.HighlightDispel);
        Slider(Loc.T("bar.blink") + "##blink", ref bar.BlinkSeconds, 0, 30, "%.1f s");
        ImGui.Separator();
        DrawHover(bar.Hover);
    }

    private Guid? inputBar;
    private string allowInput = "", blockInput = "";

    private void EditStatusIds(string label, List<uint> ids)
    {
        if (inputBar != cfg.SelectedBar)
        {
            inputBar = cfg.SelectedBar;
            allowInput = blockInput = "";
        }
        ImGui.PushID(label);
        ref var input = ref (label == "bar.allow" ? ref allowInput : ref blockInput);
        ImGui.SetNextItemWidth(180 * ImGuiHelpers.GlobalScale);
        ImGui.InputText(Loc.T(label) + "##ids", ref input, 512);
        ImGui.SameLine();
        if (ImGui.SmallButton(Loc.T("bar.add") + "##add"))
        {
            var parts = input.Split(new[] { ',', '，', ' ', ';', '、' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts)
                if (uint.TryParse(part, out uint id) && id > 0 && !ids.Contains(id)) { ids.Add(id); dirty = true; }
            input = "";
        }
        for (var i = 0; i < ids.Count; i++)
        {
            var id = ids[i];
            if (ImGui.SmallButton($"×##remove{i}")) { ids.RemoveAt(i--); dirty = true; continue; }
            ImGui.SameLine();
            ImGui.TextUnformatted($"[{id}] {data.StatusDetails(id).Name}");
        }
        ImGui.PopID();
    }
}
