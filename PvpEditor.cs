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
}
