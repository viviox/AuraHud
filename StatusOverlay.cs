using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace AuraHud;

public sealed partial class OverlayRenderer
{
    private (Guid Owner, StatusSample Sample, float Delay, PartyRow? Party)? hoverCandidate;
    private readonly HoverTimer hoverTimer = new();

    internal void Forget(RemovalPlan plan)
    {
        foreach (var id in plan.Auras.Concat(plan.OtherMembers).Concat(plan.Groups).Concat(plan.Bars))
        {
            motion.Remove(id);
            nextMotion.Remove(id);
            hot.Remove(id);
            if (dragId == id) dragMode = DragMode.None;
        }
        layout.Clear();
        groupStart.Clear();
        hoverCandidate = null;
        hoverTimer.Reset();
    }

    private static float TimerFont(float size) => Math.Max(8, size * .36f);

    private static StatusLayout LayoutFor(StatusBarConfig bar, IReadOnlyList<StatusSample> rows)
    {
        float fs = TimerFont(new BarGrid(bar).Size);
        return new(bar, rows, bar.IsSplit() && bar.Timer ? Math.Max(fs, Measure("0:00", fs).Y) : 0);
    }

    private void InteractStatusBar(StatusBarConfig bar)
    {
        var rows = engine.Rows(bar.Id);
        if (rows.Count == 0) return;
        var grid = LayoutFor(bar, rows);
        var (offset, bounds) = (grid.Origin, grid.Bounds);
        var result = HandleHits("status" + bar.Id, bar.Id, false, bar.Position + offset, bounds, false);
        hot[bar.Id] = (result.BodyHot, false);
        if (result.Clicked)
        {
            cfg.SelectedBar = bar.Id;
            cfg.SelectedParty = null;
            cfg.SelectedAura = cfg.SelectedGroup = null;
            cfg.RequestedTab = 3;
        }
        if (!result.Moving) return;
        // Snap the first slot rather than the far edge of a left/up grid.
        bar.Position = ClampToScreen(new Vector2(Snap(rawPos.X - offset.X), Snap(rawPos.Y - offset.Y)) + offset, bounds) - offset;
        dirty = true;
    }

    private void DrawStatusBar(ImDrawListPtr dl, StatusBarConfig bar, float t, bool editing)
    {
        var rows = engine.Rows(bar.Id);
        if (rows.Count == 0) return;
        var grid = LayoutFor(bar, rows);
        var size = new Vector2(grid.Size);
        float fs = TimerFont(grid.Size);
        for (int i = 0; i < rows.Count; i++)
        {
            var item = rows[i];
            var slot = bar.Position + grid.Offset(i);
            var icon = IconArt.Place(data, item.Info.Icon, slot, size, bar.Aspect,
                item.Info.Category == 2 ? Badge.Debuff : Badge.Buff);
            bool blink = !item.Permanent && item.Seconds <= bar.BlinkSeconds;
            icon.Draw(dl, true, blink ? .83f + .17f * MathF.Cos(t * 9f) : 1f);
            if (bar.HighlightDispel && item.Info.Dispellable)
                dl.AddRect(icon.Min, icon.Max, 0xffffe16b, 2f, ImDrawFlags.None, 2);
            if (bar.Timer && !item.Permanent)
            {
                var text = FormatTime(item.Seconds);
                float font = Math.Min(fs, fs * grid.Size / Math.Max(1, Measure(text, fs).X));
                var m = Measure(text, font);
                float y = bar.IsSplit() ? slot.Y + grid.Size + 2 : icon.Max.Y - m.Y;
                DrawText(dl, text, new Vector2((icon.Min.X + icon.Max.X - m.X) / 2, y),
                    font, blink ? 0xff66aaff : White);
            }
            if (bar.Stacks && item.Stacks > 1)
            {
                var text = item.Stacks.ToString();
                DrawText(dl, text, new Vector2(icon.Max.X - Measure(text, fs).X, icon.Min.Y), fs, 0xff55e6ff);
            }
            if (!editing) TestHover(bar.Id, bar.Hover, item, icon.Min, icon.Max);
        }
        if (!editing) return;
        DrawChrome(dl, bar.Name, bar.Position + grid.Origin, grid.Bounds, cfg.SelectedBar == bar.Id,
                   hot.GetValueOrDefault(bar.Id).Body, false, false);
        if (bar.IsSplit())
        {
            DrawRowLabel(dl, bar.Position, grid, grid.BuffY, Loc.T("bar.buffLabel"), 0xffaeef69);
            DrawRowLabel(dl, bar.Position, grid, grid.DebuffY, Loc.T("bar.debuffLabel"), 0xff846eff);
        }
    }

    private static void DrawRowLabel(ImDrawListPtr dl, Vector2 pos, StatusLayout grid, float y, string label, uint color)
    {
        float font = Math.Min(grid.Size, ImGui.GetFontSize());
        var size = Measure(label, font);
        float x = pos.X - size.X - 6;
        if (x < 0) x = pos.X + grid.Bounds.X + 6;
        DrawText(dl, label, new(x, pos.Y + y + (grid.Size - size.Y) / 2), font, color);
    }

    private void TestHover(Guid owner, StatusHover options, StatusSample sample, Vector2 min, Vector2 max, PartyRow? party = null)
    {
        if (!options.Enabled) return;
        var mouse = ImGui.GetMousePos();
        if (!IconGeometry.Contains(min, max, mouse)) return;
        var io = ImGui.GetIO();
        bool key = options.Modifier switch
        {
            HoverKey.Ctrl => io.KeyCtrl, HoverKey.Shift => io.KeyShift, HoverKey.Alt => io.KeyAlt,
            _ => true,
        };
        if (key) hoverCandidate = (owner, sample, Math.Clamp(options.Delay, 0, 5), party);
    }

    private void ShowDetails(float t)
    {
        if (hoverCandidate is not { } hit || ImGui.IsMouseDown(ImGuiMouseButton.Left) ||
            ImGui.IsMouseDown(ImGuiMouseButton.Right) || ImGui.IsMouseDown(ImGuiMouseButton.Middle) ||
            ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow) || ImGui.IsAnyItemActive())
        {
            hoverTimer.Reset();
            return;
        }
        var mouse = ImGui.GetMousePos();
        var item = hit.Sample;
        var info = item.Info;
        if (!hoverTimer.Ready(hit.Owner, item, mouse, t, hit.Delay)) return;

        var vp = ImGui.GetMainViewport();
        float scale = ImGuiHelpers.GlobalScale;
        float width = Math.Min(330f * scale, vp.Size.X * .46f);
        bool left = mouse.X + width + 45 * scale > vp.Pos.X + vp.Size.X;
        float offset = (left ? -1 : 1) * 16f * scale;
        var pivot = new Vector2(left ? 1 : 0, Math.Clamp((mouse.Y - vp.Pos.Y) / Math.Max(1, vp.Size.Y), 0, 1));
        ImGui.SetNextWindowPos(mouse + new Vector2(offset, 0), ImGuiCond.Always, pivot);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoFocusOnAppearing |
            ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoSavedSettings |
            ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoNav;
        if (ImGui.Begin("##AuraHudStatusDetails", flags))
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
            if (hit.Party is { } party)
            {
                var m = party.Hit.Member;
                ImGui.TextUnformatted($"{m.Label} · {m.Job} {m.Nick} · {Loc.Enum(party.Tier)}");
            }
            ImGui.TextUnformatted(info.Name);
            var type = Loc.T(info.Category switch { 1 => "StatusFilter.Buff", 2 => "StatusFilter.Debuff", _ => "trig.status" });
            ImGui.TextUnformatted(info.Dispellable ? type + " · " + Loc.T("bar.dispel") : type);
            ImGui.TextUnformatted(Loc.TF("bar.time", item.Stacks, item.Permanent
                ? Loc.T("bar.permanent") : Loc.TF("bar.seconds", item.Seconds)));
            ImGui.Separator();
            ImGui.TextUnformatted(info.Description.Length > 0 ? info.Description : Loc.T("bar.nodesc"));
            ImGui.Separator();
            if (hit.Party is { } detail)
                ImGui.TextUnformatted(Loc.TF("party.territory", detail.Hit.Territory));
            else if (item.SourceId is not (0 or 0xE0000000))
                ImGui.TextUnformatted(Loc.TF("bar.source", engine.SourceName(item.SourceId), item.SourceId));
            ImGui.TextUnformatted($"Status ID  {info.Id}");
            ImGui.PopTextWrapPos();
        }
        ImGui.End();
    }
}
