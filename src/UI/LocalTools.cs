#if AURAHUD_ADMIN
using Dalamud.Bindings.ImGui;

namespace AuraHud;

public sealed partial class ConfigWindow
{
    private string passphrase = "";
    private bool denied;
    private int taps;
    private long lastTap;
    internal void LeaveTools()
    {
        engine.StopTools();
        overlay.StopTools();
        overlay.StopPvpPreview();
        pvpExport = null;
        statusKeyword = "";
        data.CancelPlannerExport();
        passphrase = raidMessage = "";
        taps = 0;
        denied = false;
        gaugeFailures = null;
        pendingCode = null;
        raidFiles.Reset();
        confirmRaidDelete = false;
        segment = 0;
        includeIcons = false;
        exportTask = null;
    }

    public override void OnClose() { passphrase = ""; taps = 0; }

    private void DrawVersion()
    {
        ImGui.TextDisabled("AuraHud " + typeof(Plugin).Assembly.GetName().Version);
        if (LocalAccess.Active)
        {
            ImGui.SameLine();
            if (RaidButton("leaveTools")) LocalAccess.Lock();
            return;
        }
        var popup = RL("access");
        if (ImGui.IsItemClicked())
        {
            long now = Environment.TickCount64;
            taps = now - lastTap > 750 ? 1 : taps + 1;
            lastTap = now;
            if (taps == 5)
            {
                taps = 0;
                denied = false;
                passphrase = "";
                ImGui.OpenPopup(popup);
            }
        }
        if (!ImGui.BeginPopupModal(popup, ImGuiWindowFlags.AlwaysAutoResize)) return;
        bool enter = ImGui.InputText(RL("secret"), ref passphrase, 256,
            ImGuiInputTextFlags.Password | ImGuiInputTextFlags.EnterReturnsTrue);
        if (RaidButton("confirm") || enter)
        {
            denied = !LocalAccess.Unlock(passphrase);
            passphrase = "";
            if (!denied) ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (RaidButton("cancel")) { passphrase = ""; ImGui.CloseCurrentPopup(); }
        if (denied) ImGui.TextWrapped(R("denied"));
        ImGui.EndPopup();
    }
}
#endif
