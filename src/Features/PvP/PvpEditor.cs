using Dalamud.Bindings.ImGui;

namespace AuraHud;

public sealed partial class ConfigWindow
{
    private void DrawPvpTab()
    {
        if (!ImGui.BeginTabBar("##pvpModules")) return;
        if (ImGui.BeginTabItem(Loc.T("sam.module") + "##samurai"))
        {
            DrawSamuraiEditor(cfg.Samurai);
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem(Loc.T("pvp.jobs") + "##allJobs"))
        {
            DrawPvpSettings(cfg.Pvp);
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    private void DrawSamuraiEditor(SamuraiConfig s)
    {
        ImGui.PushID("sam");
        Check(Loc.T("sam.enable") + "##enabled", ref s.Enabled);
        ImGui.SameLine();
        Check(Loc.T("sam.den") + "##den", ref s.IncludeDen);
        ImGui.SameLine();
        if (ImGui.Button(Loc.T("sam.clear") + "##clear")) engine.ClearSamurai();
        ImGui.TextWrapped(Loc.T("sam.hint"));
        ImGui.TextDisabled(Loc.TF("sam.tracked", engine.SamuraiCount));
#if AURAHUD_ADMIN
        if (LocalAccess.Active)
        {
            if (ImGui.CollapsingHeader(Loc.T("sam.debug") + "##samDebug")) DrawSamuraiDiagnostics();
            ImGui.Separator();

            ImGui.TextUnformatted(Loc.T("sam.preview"));
            if (ImGui.Button(Loc.T("sam.lethal") + "##lethal")) overlay.PreviewSamurai(SamuraiLevel.Lethal);
            ImGui.SameLine();
            if (ImGui.Button(Loc.T("sam.kuzushi") + "##kuzushi")) overlay.PreviewSamurai(SamuraiLevel.Kuzushi);
            ImGui.SameLine();
            if (ImGui.Button(Loc.T("sam.silent") + "##silent")) overlay.PreviewSamurai(SamuraiLevel.Green, true);
            if (ImGui.Button(Loc.T("sam.red") + "##red")) overlay.PreviewSamurai(SamuraiLevel.Red);
            ImGui.SameLine();
            if (ImGui.Button(Loc.T("sam.yellow") + "##yellow")) overlay.PreviewSamurai(SamuraiLevel.Yellow);
            ImGui.SameLine();
            if (ImGui.Button(Loc.T("sam.green") + "##green")) overlay.PreviewSamurai(SamuraiLevel.Green);
            ImGui.SameLine();
            if (ImGui.Button(Loc.T("sam.stop") + "##stop")) overlay.PreviewSamurai(SamuraiLevel.Hidden);
            ImGui.Separator();

        }
#endif
        ImGui.PushItemWidth(ImGui.GetContentRegionAvail().X * .52f);
        Check(Loc.T("sam.low") + "##low", ref s.LowFlash);
        Check(Loc.T("sam.always") + "##always", ref s.WarnDuringCooldown);
        Check(Loc.T("sam.fallback") + "##fallback", ref s.FallbackKuzushi);
        Check(Loc.T("sam.show") + "##text", ref s.ShowKuzushiText);
        Slider(Loc.T("sam.lb") + "##lb", ref s.LbSeconds, 1, 300, "~%.0f s");
        Slider(Loc.T("sam.open") + "##open", ref s.OpeningSeconds, 0, 300, "~%.0f s");
        Slider(Loc.T("sam.buffer") + "##buffer", ref s.BufferSeconds, 0, 120, "~%.0f s");
        Slider(Loc.T("sam.chiten") + "##chiten", ref s.ChitenSeconds, 1, 90, "~%.0f s");
        ImGui.TextWrapped(Loc.T("sam.startHint"));
        ImGui.Separator();

        Drag2(Loc.T("sam.warningPos") + "##warning", ref s.WarningOffset);
        Drag2(Loc.T("sam.tagPos") + "##tag", ref s.TagOffset);
        Slider(Loc.T("sam.warningSize") + "##warnSize", ref s.WarningSize, 16, 80, "%.0f px");
        Slider(Loc.T("sam.tagSize") + "##tagSize", ref s.TagSize, 12, 40, "%.0f px");
        Slider(Loc.T("sam.opacity") + "##opacity", ref s.Opacity, .1f, 1, "%.2f");
        Slider(Loc.T("sam.width") + "##width", ref s.EdgeWidth, 4, 220, "%.0f px");
        Slider(Loc.T("sam.alpha") + "##alpha", ref s.EdgeAlpha, 0, 1, "%.2f");
        ImGui.BeginDisabled(s.LowFlash);
        Slider(Loc.T("sam.hz") + "##hz", ref s.Frequency, .5f, 3, "%.1f Hz");
        ImGui.EndDisabled();
        if (ImGui.CollapsingHeader(Loc.T("sam.lethalSound") + "##lethalSound"))
        {
            ImGui.PushID("danger");
            DrawSoundTab(s.LethalSound, samurai: true);
            ImGui.PopID();
        }
        if (ImGui.CollapsingHeader(Loc.T("sam.kuzushiSound") + "##kuzushiSound"))
        {
            ImGui.PushID("mark");
            DrawSoundTab(s.KuzushiSound, samurai: true);
            ImGui.PopID();
        }
        ImGui.PopItemWidth();
        ImGui.PopID();
    }

#if AURAHUD_ADMIN
    private void DrawSamuraiDiagnostics()
    {
        if (!LocalAccess.Active) return;
        var d = engine.RequestSamuraiDiagnostics();
        if (d == null) return;
        var v = engine.Samurai;
        ImGui.TextWrapped($"TerritoryType={d.Area}  IsPvP={d.Pvp}  IsPvPExcludingDen={d.ExcludingDen}  InDuelingArea={d.DuelArea}");
        ImGui.TextUnformatted(Loc.TF("sam.moduleState", Loc.T(d.Module)));
        if (overlay.SamuraiPreviewing) ImGui.TextWrapped(Loc.T("sam.previewing"));
        if (d.ReadError) ImGui.TextWrapped(Loc.T("sam.readError"));
        ImGui.TextWrapped($"EntityId={d.Id}  {d.Kind} / {d.Wrapper}  ClassJob={d.Job}  IsTargetable={d.Targetable}");
        ImGui.TextWrapped($"HP={d.Hp}  IsDead={d.Dead}  CanUseActionOnTarget({SamuraiTracker.Zantetsuken})={d.AttackTarget?.ToString() ?? "—"}");
        ImGui.TextWrapped($"PlayerObjects={d.InTable}  {Loc.T(d.ResolvedFromTable ? "sam.table" : "sam.direct")}");
        ImGui.TextWrapped($"StatusFlags={d.Flags}  Hostile={d.Flags.HasFlag(Dalamud.Game.ClientState.Objects.Enums.StatusFlags.Hostile)}  ClassifyTarget={d.Relation?.ToString() ?? "—"}");
        ImGui.TextWrapped(Loc.TF("sam.gate", d.Gate.Accepted, Loc.T(d.Gate.Reason)));
        static string Ids(List<uint> ids) => ids.Count == 0 ? "—" : string.Join(", ", ids);
        ImGui.TextWrapped(Loc.TF("sam.ids", Ids(d.Statuses)));
        ImGui.TextWrapped(Loc.TF("sam.marks", d.Sources.Count == 0 ? "—" : $"{SamuraiTracker.Kuzushi}  SourceId={Ids(d.Sources)}"));
        var why = v.Level switch
        {
            SamuraiLevel.Hidden => d.Module != "sam.running" ? d.Module : d.Gate.Reason,
            SamuraiLevel.Lethal => v.Safe ? "sam.forced" : "sam.combo",
            SamuraiLevel.Kuzushi => "sam.mark",
            _ when v.Active && v.Safe => "sam.suppressed",
            _ => "sam.estimate",
        };
        ImGui.TextWrapped(Loc.TF("sam.result", Loc.Enum(v.Level), Loc.T(why)));
        if (v.Target != 0)
        {
            var lb = Loc.TF("LbEstimate." + v.Lb, MathF.Ceiling(v.LbLeft));
            var chiten = v.Active ? Loc.T("sam.active") : v.ChitenLeft > 0
                ? Loc.TF("sam.cooling", MathF.Ceiling(v.ChitenLeft)) : Loc.T("sam.ready");
            ImGui.TextWrapped($"{lb} ({v.Lb})   {chiten}");
            if (v.Active && v.ChitenLeft > 0) ImGui.TextUnformatted(Loc.TF("sam.cooling", MathF.Ceiling(v.ChitenLeft)));
        }
        else ImGui.TextUnformatted(Loc.T("sam.noTag"));
        ImGui.TextUnformatted(Loc.T("sam.sheets"));
        ImGui.TextUnformatted(data.SamuraiSheetRows());
    }
#endif

    private PvpMode editLayout = PvpMode.CrystallineConflict;

    private static readonly IGrouping<uint, PvpSkillRule>[] pvpGroups =
        PvpSkillData.BuiltIn.Rules.GroupBy(r => r.JobId).ToArray();

    private string RuleLabel(PvpSkillRule rule)
    {
        var name = data.Action(rule.ActionIds[0]).Name;
        return $"{(name.Length == 0 ? rule.Notes : name)} · {Loc.Enum(rule.Category)}";
    }

    private void DrawPvpSettings(PvpConfig c)
    {
        ImGui.PushID("pvpJobs");
        Check(Loc.T("pvp.enable") + "##enable", ref c.Enabled);
        ImGui.TextDisabled(Loc.TF("pvp.detected", Loc.Enum(engine.CurrentPvpMode)));
        if (PvpSkillData.BuiltIn.Rules.Length == 0) ImGui.TextWrapped(Loc.T("pvp.empty"));
        if (ImGui.CollapsingHeader(Loc.T("pvp.presets") + "##presets", ImGuiTreeNodeFlags.DefaultOpen))
        {
            Check(Loc.T("pvp.cc") + "##cc", ref c.CcPreset);
            Check(Loc.T("pvp.fl") + "##fl", ref c.FlPreset);
            if (ImGui.SliderInt(Loc.T("pvp.limit") + "##rows", ref c.NearbyLimit, 0, PvpConfig.MaxRows))
            {
                c.NearbyLimit = Math.Clamp(c.NearbyLimit, 0, PvpConfig.MaxRows);
                dirty = true;
            }
            if (Slider(Loc.T("pvp.distance") + "##distance", ref c.NearbyDistance, 1, 100, "%.0f"))
                c.NearbyDistance = Math.Clamp(c.NearbyDistance, 1, 100);
            ImGui.TextWrapped(Loc.T("pvp.defaultsHint"));
            foreach (var group in pvpGroups)
            {
                string job = group.Key == 0 ? Loc.T("pvp.common") : PvpJobNames.Short(group.Key, Loc.Current == UiLanguage.ZhCN);
                if (!ImGui.TreeNode(job + "##pvpJob" + group.Key)) continue;
                foreach (var r in group)
                {
                    if (r.DefenseSlot)
                    {
                        ImGui.TextDisabled($"{RuleLabel(r)} · {Loc.T("pvp.defense")}");
                        continue;
                    }
                    ImGui.PushID(r.RuleId);
                    bool manual = c.Overrides.TryGetValue(r.RuleId, out bool value);
                    string choice = Loc.T(!manual ? "pvp.default" : value ? "pvp.on" : "pvp.off");
                    ImGui.SetNextItemWidth(130);
                    if (ImGui.BeginCombo("##override", choice))
                    {
                        if (ImGui.Selectable(Loc.T("pvp.default") + "##auto", !manual)) dirty |= c.Overrides.Remove(r.RuleId);
                        if (ImGui.Selectable(Loc.T("pvp.on") + "##on", manual && value)) { c.Overrides[r.RuleId] = true; dirty = true; }
                        if (ImGui.Selectable(Loc.T("pvp.off") + "##off", manual && !value)) { c.Overrides[r.RuleId] = false; dirty = true; }
                        ImGui.EndCombo();
                    }
                    ImGui.SameLine();
                    ImGui.TextUnformatted(RuleLabel(r));
                    ImGui.SameLine();
                    string presets = r.DefaultInFl ? "CC / FL" : "CC";
                    ImGui.TextDisabled(cfg.Samurai.Enabled && r.SamuraiHandled ? Loc.T("pvp.samHandled") : presets);
                    ImGui.PopID();
                }
                ImGui.TreePop();
            }
        }
        if (ImGui.CollapsingHeader(Loc.T("pvp.alerts") + "##alerts"))
        {
            ImGui.TextWrapped(Loc.T("pvp.style"));
            dirty |= ImGui.SliderInt(Loc.T("pvp.lines") + "##lines", ref c.CenterLines, 1, 5);
            Check(Loc.T("pvp.up") + "##stackUp", ref c.StackUp);
            Slider(Loc.T("pvp.hold") + "##hold", ref c.EdgeHold, 0, 2, "%.2f s");
            Slider(Loc.T("pvp.globalGap") + "##globalGap", ref c.GlobalSoundGap, 0, 10, "%.2f s");
            Slider(Loc.T("pvp.ruleGap") + "##ruleGap", ref c.RuleSoundGap, 0, 30, "%.1f s");
            ImGui.TextUnformatted(Loc.T("pvp.sound"));
            DrawSoundTab(c.AlertSound, samurai: true);
            c.NormalizeAlerts();
        }
        if (ImGui.CollapsingHeader(Loc.T("pvp.defense") + "##defense"))
        {
            ImGui.TextWrapped(Loc.T("pvp.defenseHint"));
            Drag2(Loc.T("pvp.offset") + "##defenseOffset", ref c.Defense.Offset);
            Slider(Loc.T("pvp.size") + "##defenseFont", ref c.Defense.FontSize, 12, 36, "%.0f px");
            Slider(Loc.T("pvp.opacity") + "##defenseOpacity", ref c.DefenseOpacity, .1f, 1, "%.2f");
            c.Defense.Normalize();
            c.DefenseOpacity = Math.Clamp(c.DefenseOpacity, .1f, 1);
        }
        if (ImGui.CollapsingHeader(Loc.T("pvp.range") + "##range"))
        {
            EnumCombo(Loc.T("pvp.highlight") + "##highlight", ref c.HighlightStyle);
            dirty |= ImGui.SliderInt(Loc.T("pvp.highlightLimit") + "##ringLimit", ref c.RingLimit, 0, 12);
            Check(Loc.T("pvp.dash") + "##includeDash", ref c.IncludeDash);
            Check(Loc.T("pvp.unknown") + "##lbUnknown", ref c.ShowWhenLbUnknown);
            ImGui.TextWrapped(Loc.T("pvp.gauge"));
            dirty |= ImGui.SliderInt(Loc.T("pvp.lbPercent") + "##lbPercent", ref c.LbEstimatePercent, 0, 100);
            ImGui.TextWrapped(Loc.T("pvp.dancerRange"));
            Check(Loc.T("pvp.enter") + "##entryText", ref c.EnterRangeAlert);
            if (c.EnterRangeAlert) EnumCombo(Loc.T("pvp.cue") + "##entryCue", ref c.RangeCue);
            c.NormalizeAlerts();
        }
        if (ImGui.CollapsingHeader(Loc.T("pvp.layout") + "##layout"))
        {
            EnumCombo(Loc.T("pvp.mode") + "##layoutMode", ref editLayout, m => m != PvpMode.None);
            var hud = c.Layout(editLayout);
            Drag2(Loc.T("pvp.offset") + "##offset", ref hud.Offset);
            Slider(Loc.T("pvp.size") + "##font", ref hud.FontSize, 12, 36, "%.0f px");
            hud.Normalize();
        }
#if AURAHUD_ADMIN
        if (LocalAccess.Active && ImGui.CollapsingHeader(Loc.T("pvp.tools") + "##tools"))
            DrawPvpTools(c);
#endif
        ImGui.PopID();
    }

#if AURAHUD_ADMIN
    private string statusKeyword = "";
    private Task<(int Actions, int Statuses)>? pvpExport;

    private void DrawPvpTools(PvpConfig c)
    {
        if (!LocalAccess.Active) return;
        EnumCombo(Loc.T("pvp.previewMode") + "##mode", ref c.ModeOverride);
        ImGui.TextWrapped(Loc.T("pvp.testHint"));
        if (ImGui.Button(Loc.T("pvp.preview") + "##preview")) overlay.PreviewPvp(true);
        ImGui.SameLine();
        if (ImGui.Button(Loc.T("sam.stop") + "##stop")) overlay.PreviewPvp(false);
        ImGui.TextWrapped(Loc.T("pvp.tableHint"));
        if (ImGui.BeginTable("##rules", 4, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg))
        {
            ImGui.TableSetupColumn(Loc.T("pvp.rule"));
            ImGui.TableSetupColumn(Loc.T("pvp.observe"));
            ImGui.TableSetupColumn("CC");
            ImGui.TableSetupColumn("FL");
            ImGui.TableHeadersRow();
            foreach (var r in PvpSkillData.BuiltIn.Rules)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                string job = r.JobId == 0 ? Loc.T("pvp.common") : PvpJobNames.Short(r.JobId, Loc.Current == UiLanguage.ZhCN);
                ImGui.TextUnformatted($"{job} · {RuleLabel(r)}");
                if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{(Loc.Current == UiLanguage.ZhCN ? job : r.RuleId)} · {r.Scope} · {r.Priority}\nActionId {r.ActionIds[0]}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(r.ObserveType.ToString());
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(Loc.T(c.Allows(r, PvpMode.CrystallineConflict, cfg.Samurai.Enabled) ? "pvp.on" : "pvp.off"));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(Loc.T(c.Allows(r, PvpMode.Frontline, cfg.Samurai.Enabled) ? "pvp.on" : "pvp.off"));
            }
            ImGui.EndTable();
        }
        ImGui.Separator();
        ImGui.TextWrapped(Loc.T("pvp.exportHint"));
        ImGui.InputTextWithHint("##keyword", Loc.T("pvp.keyword"), ref statusKeyword, 100);
        if (pvpExport is { IsCompleted: false }) ImGui.TextUnformatted(Loc.T("raid.building"));
        else if (ImGui.Button(Loc.T("pvp.export") + "##export"))
            pvpExport = data.ExportPvpSkills(statusKeyword, clientLanguage().ToString());
        ImGui.TextWrapped(data.PvpExportPath);
        if (pvpExport is { IsCompletedSuccessfully: true })
            ImGui.TextWrapped(Loc.TF("pvp.exportDone", pvpExport.Result.Actions, pvpExport.Result.Statuses));
        if (pvpExport?.Exception is { } error) ImGui.TextWrapped(error.GetBaseException().Message);
    }
#endif
}
