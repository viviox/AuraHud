using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace AuraHud;

public sealed partial class ConfigWindow
{
    private string partySearch = "";
    private int partyStatusId, partyAreaId;
    private PartyTier partyTier = PartyTier.T1;
    private PartyRole partyRole;
    private bool partyLocal;

    private void AddPanel(bool tanks)
    {
        var p = tanks ? PartyAlertConfig.TankPreset() : new PartyAlertConfig();
        p.Name = Loc.T(tanks ? "party.tanks" : "party.general") + " " + (cfg.PartyAlerts.Count + 1);
        p.Position = ImGui.GetIO().DisplaySize * .35f + new Vector2(0, cfg.PartyAlerts.Count % 4 * 88);
        cfg.PartyAlerts.Add(p);
        cfg.SelectedParty = p.Id;
        dirty = true;
    }

    private void DrawPartyTab()
    {
        if (ImGui.BeginChild("##partyList", new Vector2(195 * ImGuiHelpers.GlobalScale, 0), true))
        {
            ImGui.TextDisabled(Loc.T("party.new"));
            if (ImGui.Button(Loc.T("party.general") + "##general")) AddPanel(false);
            if (ImGui.Button(Loc.T("party.tanks") + "##tanks")) AddPanel(true);
            ImGui.Separator();
            foreach (var panel in cfg.PartyAlerts)
                if (ImGui.Selectable(panel.Name + "##panel" + panel.Id, cfg.SelectedParty == panel.Id))
                    cfg.SelectedParty = panel.Id;
        }
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##partyEditor", Vector2.Zero))
        {
            if (cfg.PartyAlerts.Find(x => x.Id == cfg.SelectedParty) is { } p)
            {
                ImGui.PushID(p.Id.ToString());
                ImGui.PushItemWidth(ImGui.GetContentRegionAvail().X * .51f);
                Check(Loc.T("aura.enabled") + "##on", ref p.Enabled);
                ImGui.SameLine();
                if (ImGui.Button(Loc.T("btn.delete") + "##remove")) ImGui.OpenPopup("##confirm");
                if (ImGui.BeginPopup("##confirm"))
                {
                    ImGui.TextUnformatted(Loc.TF("party.delete", p.Name));
                    if (ImGui.Button(Loc.T("btn.delete") + "##yes"))
                    {
                        cfg.PartyAlerts.Remove(p);
                        engine.ForgetPanel(p.Id);
                        cfg.SelectedParty = null;
                        dirty = true;
                        ImGui.CloseCurrentPopup();
                    }
                    ImGui.SameLine();
                    if (ImGui.Button(Loc.T("manage.cancel") + "##no")) ImGui.CloseCurrentPopup();
                    ImGui.EndPopup();
                }
                Text(Loc.T("aura.name") + "##name", ref p.Name);
                if (ImGui.BeginTabBar("##partyPages"))
                {
                    if (ImGui.BeginTabItem(Loc.T("party.monitor") + "##monitor")) { DrawMonitor(p); ImGui.EndTabItem(); }
                    if (ImGui.BeginTabItem(Loc.T("party.rules") + "##rules")) { DrawPartyRules(p); ImGui.EndTabItem(); }
                    if (ImGui.BeginTabItem(Loc.T("party.history") + "##history")) { DrawHistory(p); ImGui.EndTabItem(); }
                    if (ImGui.BeginTabItem(Loc.T("ed.display") + "##display"))
                    {
                        Drag2(Loc.T("disp.pos") + "##pos", ref p.Position);
                        EnumCombo(Loc.T("party.style") + "##style", ref p.Style);
                        Check(Loc.T("party.up") + "##up", ref p.GrowUp);
                        if (p.Style == PartyStyle.Compact) Check(Loc.T("party.nick") + "##nick", ref p.ShowName);
                        Slider(Loc.T("disp.size") + "##size", ref p.Size, 24, 80, "%.0f");
                        Slider(Loc.T("grp.spacing") + "##gap", ref p.Spacing, 0, 32, "%.0f");
                        Slider(Loc.T("grp.slide") + "##slide", ref p.Transition, 0, 1, "%.2f");
                        DrawHover(p.Hover);
                        ImGui.EndTabItem();
                    }
                    if (ImGui.BeginTabItem(Loc.T("party.cues") + "##cues"))
                    {
                        Check(Loc.T("party.flash") + "##flash", ref p.Flash);
                        Check(Loc.T("party.warn") + "##warn", ref p.WarnT2);
                        DrawSoundTab(p.Sound, true);
                        ImGui.EndTabItem();
                    }
                    ImGui.EndTabBar();
                }
                ImGui.PopItemWidth();
                ImGui.PopID();
            }
            else ImGui.TextWrapped(Loc.T("party.intro"));
        }
        ImGui.EndChild();
    }

    private void DrawMonitor(PartyAlertConfig p)
    {
        ImGui.TextWrapped(Loc.T("party.intro"));
        EnumCombo(Loc.T("load.area") + "##area", ref p.Area);
        EnumCombo(Loc.T("load.combat") + "##combat", ref p.Combat);
        EnumCombo(Loc.T("load.duty") + "##duty", ref p.Duty);
        Check(Loc.Enum(PartyRole.Tank) + "##t", ref p.Tanks); ImGui.SameLine();
        Check(Loc.Enum(PartyRole.Healer) + "##h", ref p.Healers); ImGui.SameLine();
        Check(Loc.Enum(PartyRole.Dps) + "##d", ref p.Dps); ImGui.SameLine();
        Check(Loc.T("party.self") + "##self", ref p.IncludeSelf);
        ImGui.Separator();
        Check(Loc.T("party.dispel") + "##dispel", ref p.Dispel);
        Check(Loc.T("party.emergency") + "##heal", ref p.Emergency);
        Check(Loc.T("party.vuln") + "##vuln", ref p.Vulnerability);
        if (p.Vulnerability) DrawKeywordRule("vuln", ref p.VulnerabilityWords, ref p.VulnerabilityExclude, ref p.VulnerabilityStacks);
        Check(Loc.T("party.damage") + "##damage", ref p.Damage);
        if (p.Damage) DrawKeywordRule("damage", ref p.DamageWords, ref p.DamageExclude, ref p.DamageStacks);
        ImGui.Separator();
        Check(Loc.T("bar.hide") + "##permanent", ref p.HidePermanent);
        if (ImGui.SliderInt(Loc.T("party.crowd") + "##count", ref p.SuppressAt, 0, 8)) dirty = true;
        if (ImGui.SliderInt(Loc.T("bar.limit") + "##limit", ref p.Limit, 1, 24)) dirty = true;
        ImGui.TextWrapped(Loc.T("party.countHint"));
    }

    private void DrawKeywordRule(string key, ref string words, ref string exclude, ref int stacks)
    {
        ImGui.PushID(key);
        if (ImGui.InputText(Loc.T("party.words") + "##words", ref words, 1024)) dirty = true;
        if (ImGui.InputText(Loc.T("party.exclude") + "##exclude", ref exclude, 1024)) dirty = true;
        if (ImGui.SliderInt(Loc.T("party.stacks") + "##stacks", ref stacks, 1, 99)) dirty = true;
        ImGui.PopID();
    }

    private string AreaLabel(uint id) => id == 0 ? Loc.T("party.global") : $"{data.TerritoryName(id)} #{id}";

    private void DrawPartyRules(PartyAlertConfig p)
    {
        ImGui.TextWrapped(Loc.T("party.ruleHint"));
        ImGui.InputInt(Loc.T("party.statusId") + "##status", ref partyStatusId);
        ImGui.InputInt(Loc.T("party.area") + "##area", ref partyAreaId);
        if (ImGui.Button(Loc.T("party.here") + "##here")) partyAreaId = (int)engine.CurrentTerritory;
        ImGui.SameLine();
        ImGui.TextUnformatted(AreaLabel((uint)Math.Max(0, partyAreaId)));
        EnumCombo(Loc.T("party.tier") + "##tier", ref partyTier);
        if (partyTier != PartyTier.Ignore) EnumCombo(Loc.T("party.role") + "##role", ref partyRole);
        ImGui.BeginDisabled(partyStatusId <= 0 || partyAreaId < 0);
        if (ImGui.Button(Loc.T("party.save") + "##save"))
        {
            p.SetRule((uint)partyStatusId, (uint)partyAreaId, partyTier, partyRole);
            dirty = true;
        }
        ImGui.EndDisabled();
        ImGui.Separator();
        for (int i = 0; i < p.Rules.Count; i++)
        {
            var r = p.Rules[i];
            ImGui.PushID(i);
            var info = data.StatusDetails(r.StatusId);
            IconArt.Thumbnail(data, info.Icon, new(24 * ImGuiHelpers.GlobalScale), badge: Badge.Debuff);
            ImGui.SameLine();
            ImGui.TextUnformatted($"{info.Name} #{r.StatusId} · {AreaLabel(r.Territory)}");
            if (ImGui.Button(Loc.T("party.edit") + "##edit"))
            {
                partyStatusId = (int)r.StatusId;
                partyAreaId = (int)r.Territory;
                partyTier = r.Tier;
                partyRole = r.Role;
            }
            ImGui.SameLine();
            if (ImGui.Button(Loc.T("btn.remove") + "##remove")) { p.Rules.RemoveAt(i--); dirty = true; }
            ImGui.SameLine();
            ImGui.TextUnformatted($"{Loc.Enum(r.Tier)} · {Loc.Enum(r.Role)}");
            ImGui.PopID();
        }
    }

    private void DrawHistory(PartyAlertConfig p)
    {
        ImGui.TextWrapped(Loc.T("party.historyHint"));
        ImGui.InputText(Loc.T("party.search") + "##search", ref partySearch, 128);
        if (ImGui.Button(Loc.T("party.clear") + "##clear")) engine.History.Clear();
        ImGui.SameLine();
        ImGui.Checkbox(Loc.T("party.local") + "##local", ref partyLocal);
        if (ImGui.BeginChild("##historyRows", Vector2.Zero))
            DrawHistoryRows(p);
        ImGui.EndChild();
    }

    private void DrawHistoryRows(PartyAlertConfig p)
    {
        var panel = engine.Panel(p.Id);
        float rowHeight = Math.Max(26 * ImGuiHelpers.GlobalScale, ImGui.GetTextLineHeight()) +
                          ImGui.GetFrameHeightWithSpacing() * 2 + ImGui.GetStyle().ItemSpacing.Y * 2;
        foreach (var entry in engine.History.Items)
        {
            var hit = entry.Hit;
            var info = hit.Sample.Info;
            if (partySearch.Length > 0 && !info.Name.Contains(partySearch, StringComparison.OrdinalIgnoreCase) &&
                !info.Id.ToString().Contains(partySearch) &&
                !AreaLabel(hit.Territory).Contains(partySearch, StringComparison.OrdinalIgnoreCase)) continue;
            float y = ImGui.GetCursorPosY();
            if (!ImGui.IsRectVisible(new Vector2(1, rowHeight)))
            {
                ImGui.Dummy(new Vector2(1, rowHeight - ImGui.GetStyle().ItemSpacing.Y));
                continue;
            }
            var area = AreaLabel(hit.Territory);
            ImGui.PushID($"{hit.Territory}/{info.Id}");
            ImGui.Separator();
            IconArt.Thumbnail(data, info.Icon, new(26 * ImGuiHelpers.GlobalScale), badge: Badge.Debuff);
            ImGui.SameLine();
            ImGui.TextUnformatted($"{info.Name} #{info.Id} · {Loc.T(info.Dispellable ? "bar.dispel" : "party.fixed")} · {area}");
            var verdict = p.Judge(hit, entry.Count);
            var reason = verdict.Reason;
            if (reason == PartyReason.Matched && engine.History.IsCurrent(entry))
            {
                if (panel?.Loaded != true) reason = PartyReason.Inactive;
                else if (!panel.Rows.Exists(x => x.Hit.Key == hit.Key)) reason = PartyReason.Limit;
            }
            ImGui.TextUnformatted(Loc.TF("party.peak", entry.Peak, hit.Member.Label, hit.Member.Job,
                reason == PartyReason.Matched ? Loc.Enum(verdict.Tier) : Loc.Enum(reason)));
            var scope = partyLocal ? hit.Territory : 0;
            if (ImGui.SmallButton(Loc.T("party.t1") + "##t1")) { p.SetRule(info.Id, scope, PartyTier.T1); dirty = true; }
            ImGui.SameLine();
            if (ImGui.SmallButton(Loc.T("party.t2") + "##t2")) { p.SetRule(info.Id, scope, PartyTier.T2); dirty = true; }
            ImGui.SameLine();
            if (ImGui.SmallButton(Loc.T("party.block") + "##block")) { p.SetRule(info.Id, 0, PartyTier.Ignore); dirty = true; }
            ImGui.SameLine();
            ImGui.BeginDisabled(hit.Territory == 0);
            if (ImGui.SmallButton(Loc.T("party.blockHere") + "##here")) { p.SetRule(info.Id, hit.Territory, PartyTier.Ignore); dirty = true; }
            ImGui.EndDisabled();
            ImGui.SetCursorPosY(y + rowHeight - ImGui.GetStyle().ItemSpacing.Y);
            ImGui.Dummy(Vector2.Zero);
            ImGui.PopID();
        }
    }
}
