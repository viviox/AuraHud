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
}
