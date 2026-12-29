using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace AuraHud;

/// <summary>
/// Draws auras.
///
/// Live mode: everything is drawn to the background draw list (click-through by construction).
///
/// Edit mode: one full-viewport transparent canvas window holds two <c>InvisibleButton</c>s per element.
/// IMPORTANT hit-test rule: ImGui gives hover to the FIRST submitted item under the mouse, so the resize grip
/// is submitted before the body, and the selected element is submitted before all others. Interaction
/// (submission + drag maths) therefore runs in one pass (selected first) and drawing in a second pass
/// (selected last, so it is on top).
///
/// Dragging reads <c>io.MouseDelta</c> into raw accumulators, so grid snapping never loses sub-pixel movement.
/// Selection is shared with the config window through <see cref="Configuration.SelectedAura"/> / SelectedGroup.
/// Reads only <see cref="AuraState"/> snapshots, never game memory.
/// </summary>
public sealed partial class OverlayRenderer
{
    private const uint Black = 0xFF000000;
    private const uint White = 0xFFFFFFFF;

    // ABGR colours for the edit chrome.
    private const uint BoxCol = 0xCCFFA040;      // light blue
    private const uint HotCol = 0xFFFFD080;
    private const uint SelCol = 0xFF20C0FF;      // amber
    private const uint MemberCol = 0x60FFFFFF;

    /// <summary>Resize grip hit area: a square centred on the bottom-right corner (extends outside the box).</summary>
    private const float GripHit = 16f;
    private const float GripVisual = 10f;

    private readonly Configuration cfg;
    private readonly TriggerEngine engine;
    private readonly GameData data;
    private readonly FontManager fonts;
    private bool dirty;

    // ---- drag state (only one element can be dragged at a time) ----
    private enum DragMode { None, Move, Resize }
    private DragMode dragMode;
    private Guid dragId;
    private bool dragIsGroup;
    private Vector2 rawPos;          // un-snapped accumulated position
    private Vector2 rawSize;         // un-snapped accumulated size
    private Vector2 dragStartSize;
    private float dragAspect = 1f;
    private readonly List<(DisplayConfig Display, float Icon, float BarW, float BarH)> groupStart = new();

    private readonly record struct LayoutEntry(Aura A, AuraState S, Vector2 Pos, Vector2 Size, int Index);
    private readonly List<LayoutEntry> layout = new();

    private struct EditResult
    {
        public bool Clicked, ResizeBegan, Moving, Resizing, BodyHot, GripHot;
        public Vector2 NewPos, Delta;
    }

    /// <summary>Hover state recorded during the interaction pass, consumed by the draw pass.</summary>
    private readonly Dictionary<Guid, (bool Body, bool Grip)> hot = new();

    private readonly Dalamud.Plugin.Services.IGameGui gameGui;
    public OverlayRenderer(Configuration cfg, TriggerEngine engine, GameData data, FontManager fonts,
        Dalamud.Plugin.Services.IGameGui gameGui)
    {
        this.cfg = cfg; this.engine = engine; this.data = data; this.fonts = fonts; this.gameGui = gameGui;
    }

    public void Draw()
    {
        if (!cfg.Enabled || !PvpAlertArbiter.Coordinates(cfg.Pvp, cfg.Unlocked, engine.Now < previewUntil))
            ResetPvpAlerts();
        if (cfg.Unlocked || !cfg.Enabled) { motion.Clear(); partyMotion.Clear(); hoverTimer.Reset(); }
        if (!cfg.Enabled && !cfg.Unlocked && engine.Now >= previewUntil) { samuraiCues.Reset(); return; }
        using var _ = fonts.Push();                       // CJK-capable font for names / labels

        var t = (float)ImGui.GetTime();                   // continuous animation phase
        if (cfg.Unlocked) DrawEditMode(t);
        else
        {
            dragMode = DragMode.None;
            hoverCandidate = null;
            if (cfg.Enabled) DrawLive(ImGui.GetBackgroundDrawList(), t);
            if (cfg.Enabled) DrawRaid(engine.RaidPreview ? ImGui.GetForegroundDrawList() : ImGui.GetBackgroundDrawList(), t, false);
            DrawSamurai(engine.Now < previewUntil ? ImGui.GetForegroundDrawList() : ImGui.GetBackgroundDrawList(), t, false);
            ShowDetails(t);
        }

        DrawPvp();

        // Persist once the mouse is released (not every frame while dragging).
        if (dirty && !ImGui.IsMouseDown(ImGuiMouseButton.Left)) { cfg.Save(); dirty = false; }
    }

    // =================================================================================
    //  Shared layout helpers
    // =================================================================================
    private static Vector2 SizeOf(Aura a, AuraGroup? group = null)
    {
        var d = group is { ManageMembers: true } ? group.Display : a.Display;
        return d.Mode == DisplayMode.Icon ? new Vector2(d.IconSize) : new Vector2(d.BarWidth, d.BarHeight);
    }

    private static Vector2 Advance(AuraGroup g, Vector2 size) =>
        g.Direction == GroupDirection.Horizontal ? new Vector2(size.X + g.Spacing, 0) : new Vector2(0, size.Y + g.Spacing);

    /// <summary>Fills <see cref="layout"/> with the visible members of a group and returns the bounding size.</summary>
    private Vector2 BuildLayout(AuraGroup g)
    {
        layout.Clear();
        var cursor = g.Position;
        var total = Vector2.Zero;
        var n = cfg.Auras.Count;
        for (var k = 0; k < n; k++)
        {
            var a = cfg.Auras[k];
            if (a.GroupId != g.Id || !engine.TryGetState(a.Id, out var s) || !s.Visible) continue;
            if (!cfg.Unlocked && (g.ManageMembers ? g.Rules : a.Trigger).ShowWhen == ShowWhen.NearReadyAlert
                && (a.Trigger.Type != TriggerType.ActionCooldown || !s.CooldownAlert)) continue;
            layout.Add(new LayoutEntry(a, s, default, SizeOf(a, g), k));
        }

        // Dummy timers must not move the resize targets. Use list order as a stable tie-breaker.
        if (!cfg.Unlocked && g.Sort == GroupSort.FirstShown)
            layout.Sort(static (x, y) => CompareOrder(x.S.ShownAt ?? 0f, y.S.ShownAt ?? 0f, x.Index, y.Index));
        else if (!cfg.Unlocked && g.Sort == GroupSort.Remaining)
            layout.Sort(static (x, y) => CompareOrder(x.S.Remaining, y.S.Remaining, x.Index, y.Index));
        if (g.Reverse) layout.Reverse();

        for (var i = 0; i < layout.Count; i++)
        {
            layout[i] = layout[i] with { Pos = cursor };
            var size = layout[i].Size;
            cursor += Advance(g, size);

            var gap = i > 0 ? g.Spacing : 0f;
            total = g.Direction == GroupDirection.Horizontal
                ? new Vector2(total.X + size.X + gap, Math.Max(total.Y, size.Y))
                : new Vector2(Math.Max(total.X, size.X), total.Y + size.Y + gap);
        }
        return total;
    }

    private static int CompareOrder(float a, float b, int i, int j) =>
        a == b ? i.CompareTo(j) : a.CompareTo(b);

    // =================================================================================
    //  Live mode
    // =================================================================================
    private readonly record struct Motion(Guid Group, float? ShownAt, Vector2 From, Vector2 Target, float Start)
    {
        public Vector2 At(float now, float duration) => duration <= 0f ? Target :
            Vector2.Lerp(From, Target, Math.Clamp((now - Start) / duration, 0f, 1f));
    }

    private Dictionary<Guid, Motion> motion = new(), nextMotion = new();

    private Vector2 Slide(AuraGroup g, LayoutEntry e, float now)
    {
        var duration = Math.Clamp(g.TransitionSeconds, 0f, 2f);
        if (!motion.TryGetValue(e.A.Id, out var m) || m.Group != g.Id || m.ShownAt != e.S.ShownAt || duration <= 0f)
            m = new(g.Id, e.S.ShownAt, e.Pos, e.Pos, now);
        else if (m.Target != e.Pos)
            m = new(g.Id, e.S.ShownAt, m.At(now, duration), e.Pos, now);
        nextMotion[e.A.Id] = m;
        return m.At(now, duration);
    }

    private void DrawLive(ImDrawListPtr dl, float t)
    {
        nextMotion.Clear();
        foreach (var bar in cfg.StatusBars)
            if (bar.Enabled) DrawStatusBar(dl, bar, t, false);
        // Grouped auras: only active ones are laid out, so gaps close automatically.
        foreach (var g in cfg.Groups)
        {
            BuildLayout(g);
            foreach (var e in layout) DrawAura(dl, e.A, e.S, Slide(g, e, t), e.Size, t, g);
        }
        (motion, nextMotion) = (nextMotion, motion);

        foreach (var a in cfg.Auras)
        {
            if (cfg.FindGroup(a.GroupId) != null) continue;
            if (!engine.TryGetState(a.Id, out var s) || !s.Visible) continue;
            DrawAura(dl, a, s, a.Position, SizeOf(a), t);
        }
        DrawPartyLive(dl, t);
    }

    // =================================================================================
    //  Edit mode
    // =================================================================================
    private void DrawEditMode(float t)
    {
        var vp = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(vp.Pos);
        ImGui.SetNextWindowSize(vp.Size);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove
                  | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoBackground
                  | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoCollapse
                  | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoFocusOnAppearing;

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        var visible = ImGui.Begin("##AuraHudEditCanvas", flags);
        ImGui.PopStyleVar(2);

        if (visible)
        {
            var dl = ImGui.GetWindowDrawList();
            hot.Clear();

            // Banner first: its Lock button must win hover over any element underneath it.
            DrawBanner(dl, vp);
            DrawSamurai(dl, t, true);
            DrawRaid(dl, t, true);

            // Pass A - interaction. First submitted wins hover, so the selected element goes first.
            for (var pass = 0; pass < 2; pass++)
            {
                var selectedPass = pass == 0;
                foreach (var panel in cfg.PartyAlerts)
                    if ((cfg.SelectedParty == panel.Id) == selectedPass) InteractParty(panel);
                foreach (var bar in cfg.StatusBars)
                    if ((cfg.SelectedBar == bar.Id) == selectedPass) InteractStatusBar(bar);
                foreach (var g in cfg.Groups)
                    if ((cfg.SelectedGroup == g.Id) == selectedPass) InteractGroup(g);
                foreach (var a in cfg.Auras)
                {
                    if (cfg.FindGroup(a.GroupId) != null) continue;
                    if ((cfg.SelectedAura == a.Id) == selectedPass) InteractAura(a);
                }
            }

            // Pass B - drawing. Selected last, so it ends up on top.
            for (var pass = 0; pass < 2; pass++)
            {
                var selectedPass = pass == 1;
                foreach (var panel in cfg.PartyAlerts)
                    if ((cfg.SelectedParty == panel.Id) == selectedPass) DrawPartyPreview(dl, panel, t);
                foreach (var bar in cfg.StatusBars)
                    if ((cfg.SelectedBar == bar.Id) == selectedPass) DrawStatusBar(dl, bar, t, true);
                foreach (var g in cfg.Groups)
                    if ((cfg.SelectedGroup == g.Id) == selectedPass) DrawEditGroup(dl, g, t);
                foreach (var a in cfg.Auras)
                {
                    if (cfg.FindGroup(a.GroupId) != null) continue;
                    if ((cfg.SelectedAura == a.Id) == selectedPass) DrawEditAura(dl, a, t);
                }
            }
        }
        ImGui.End();
    }

    // ---- single aura -----------------------------------------------------------------
    private void InteractAura(Aura a)
    {
        if (!engine.TryGetState(a.Id, out var s) || !s.Visible) return;

        var io = ImGui.GetIO();
        var res = HandleHits("a" + a.Id, a.Id, false, a.Position, SizeOf(a), canResize: true);
        hot[a.Id] = (res.BodyHot, res.GripHot);

        if (res.Clicked)
        {
            cfg.SelectedBar = cfg.SelectedParty = null;
            cfg.SelectedAura = a.Id;
            cfg.SelectedGroup = null;
            cfg.RequestedTab = 0;
        }
        if (res.Moving) { a.Position = res.NewPos; dirty = true; }
        if (res.Resizing)
        {
            var isIcon = a.Display.Mode == DisplayMode.Icon;
            // Icons stay square. Bars are free-form; Shift keeps the starting aspect ratio.
            var raw = AdvanceResize(res.Delta, square: isIcon, lockAspect: io.KeyShift);
            if (isIcon) a.Display.IconSize = Math.Clamp(Snap(raw.X), 16f, 256f);
            else
            {
                a.Display.BarWidth = Math.Clamp(Snap(raw.X), 40f, 600f);
                a.Display.BarHeight = Math.Clamp(Snap(raw.Y), 12f, 120f);
            }
            dirty = true;
        }
    }

    private void DrawEditAura(ImDrawListPtr dl, Aura a, float t)
    {
        if (!engine.TryGetState(a.Id, out var s) || !s.Visible) return;
        hot.TryGetValue(a.Id, out var h);

        var pos = a.Position;
        var size = SizeOf(a);
        DrawAura(dl, a, s, pos, size, t);
        DrawChrome(dl, a.Enabled ? a.Name : a.Name + " (off)", pos, size,
                   cfg.SelectedAura == a.Id, h.Body, h.Grip, canResize: true);
    }

    // ---- group -----------------------------------------------------------------------
    private void InteractGroup(AuraGroup g)
    {
        var total = BuildLayout(g);
        var empty = layout.Count == 0;
        var size = empty ? new Vector2(64, 28) : total;       // empty groups remain grabbable
        var res = HandleHits("g" + g.Id, g.Id, true, g.Position, size, canResize: !empty);
        hot[g.Id] = (res.BodyHot, res.GripHot);

        if (res.Clicked)
        {
            cfg.SelectedBar = cfg.SelectedParty = null;
            cfg.SelectedGroup = g.Id;
            var picked = false;
            if (!res.ResizeBegan)
            {
                // Clicking directly on a member also selects that member for the aura editor.
                var m = ImGui.GetMousePos();
                foreach (var e in layout)
                {
                    if (m.X >= e.Pos.X && m.X <= e.Pos.X + e.Size.X && m.Y >= e.Pos.Y && m.Y <= e.Pos.Y + e.Size.Y)
                    {
                        cfg.SelectedAura = e.A.Id;
                        picked = true;
                    }
                }
            }
            cfg.RequestedTab = picked ? 0 : 1;
        }

        if (res.ResizeBegan)
        {
            // Remember every member's starting dimensions; scaling is always applied from these.
            groupStart.Clear();
            foreach (var e in layout)
            {
                var d = g.ManageMembers ? g.Display : e.A.Display;
                groupStart.Add((d, d.IconSize, d.BarWidth, d.BarHeight));
                if (g.ManageMembers) break;
            }
        }

        if (res.Moving) { g.Position = res.NewPos; dirty = true; }

        if (res.Resizing)
        {
            // Uniformly scale member icons / bars by the drag ratio.
            var raw = AdvanceResize(res.Delta, square: false, lockAspect: false);
            var fx = raw.X / Math.Max(1f, dragStartSize.X);
            var fy = raw.Y / Math.Max(1f, dragStartSize.Y);
            var f = Math.Clamp((fx + fy) * 0.5f, 0.25f, 4f);
            foreach (var m in groupStart)
            {
                m.Display.IconSize = Math.Clamp(Snap(m.Icon * f), 16f, 256f);
                m.Display.BarWidth = Math.Clamp(Snap(m.BarW * f), 40f, 600f);
                m.Display.BarHeight = Math.Clamp(Snap(m.BarH * f), 12f, 120f);
            }
            dirty = true;
        }
    }

    private void DrawEditGroup(ImDrawListPtr dl, AuraGroup g, float t)
    {
        var total = BuildLayout(g);                           // after the interaction pass: up to date
        var size = layout.Count == 0 ? new Vector2(64, 28) : total;
        hot.TryGetValue(g.Id, out var h);

        foreach (var e in layout)
        {
            DrawAura(dl, e.A, e.S, e.Pos, e.Size, t, g);
            var memberSel = cfg.SelectedAura == e.A.Id;
            dl.AddRect(e.Pos, e.Pos + e.Size, memberSel ? SelCol : MemberCol, 0f, ImDrawFlags.None, memberSel ? 2f : 1f);
        }
        DrawChrome(dl, "[" + g.Name + "]", g.Position, size, cfg.SelectedGroup == g.Id,
                   h.Body, h.Grip, canResize: layout.Count > 0);
    }

    // ---- hit-testing & drag mechanics --------------------------------------------------

    /// <summary>
    /// Submits the grip button and then the body button for one element and translates ImGui's active/hover
    /// state into move / resize deltas. Order matters: ImGui routes hover to the first submitted item, so the
    /// grip (a <see cref="GripHit"/> square centred on the bottom-right corner, partly outside the box) always
    /// beats the body, and while the grip is hovered or active the body logic is skipped entirely.
    /// Does not mutate the configuration itself.
    /// </summary>
    private EditResult HandleHits(string key, Guid id, bool isGroup, Vector2 pos, Vector2 size, bool canResize)
    {
        var io = ImGui.GetIO();
        var r = new EditResult { NewPos = pos };

        // 1) Resize grip FIRST.
        if (canResize)
        {
            var corner = pos + size;
            ImGui.SetCursorScreenPos(corner - new Vector2(GripHit * 0.5f));
            ImGui.InvisibleButton("##g" + key, new Vector2(GripHit));
            r.GripHot = ImGui.IsItemHovered() || ImGui.IsItemActive();

            if (ImGui.IsItemActivated())
            {
                r.Clicked = true; r.ResizeBegan = true;
                dragMode = DragMode.Resize; dragId = id; dragIsGroup = isGroup;
                rawSize = size; dragStartSize = size;
                dragAspect = size.X / Math.Max(1f, size.Y);
            }
            if (ImGui.IsItemActive() && dragMode == DragMode.Resize && dragId == id && dragIsGroup == isGroup)
            {
                r.Resizing = true;
                r.Delta = io.MouseDelta;
            }
            if (ImGui.IsItemDeactivated() && dragMode == DragMode.Resize && dragId == id && dragIsGroup == isGroup)
                dragMode = DragMode.None;
        }

        // 2) Body: drag to move. Skipped while the grip is hovered / active.
        ImGui.SetCursorScreenPos(pos);
        ImGui.InvisibleButton("##b" + key, Vector2.Max(size, new Vector2(4f)));
        var bodyHover = ImGui.IsItemHovered();

        if (!r.GripHot && ImGui.IsItemActivated())
        {
            r.Clicked = true;
            dragMode = DragMode.Move; dragId = id; dragIsGroup = isGroup;
            rawPos = pos;
        }
        if (!r.GripHot && ImGui.IsItemActive() && dragMode == DragMode.Move && dragId == id && dragIsGroup == isGroup)
        {
            rawPos += io.MouseDelta;
            r.Moving = true;
            r.NewPos = ClampToScreen(new Vector2(Snap(rawPos.X), Snap(rawPos.Y)), size);
        }
        if (ImGui.IsItemDeactivated() && dragMode == DragMode.Move && dragId == id && dragIsGroup == isGroup)
            dragMode = DragMode.None;

        r.BodyHot = (bodyHover && !r.GripHot) || r.Moving;
        if (r.GripHot) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNwse);
        else if (r.BodyHot) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        return r;
    }

    /// <summary>Accumulates a resize delta into <see cref="rawSize"/>, honouring square / aspect locks.</summary>
    private Vector2 AdvanceResize(Vector2 delta, bool square, bool lockAspect)
    {
        if (square)
        {
            rawSize += new Vector2((delta.X + delta.Y) * 0.5f);
        }
        else if (lockAspect)
        {
            rawSize.X += (delta.X + delta.Y * dragAspect) * 0.5f;
            rawSize.Y = rawSize.X / dragAspect;
        }
        else rawSize += delta;
        return rawSize;
    }

    private float Snap(float v)
    {
        var grid = cfg.SnapToGrid && cfg.GridSize >= 1f ? cfg.GridSize : 1f;   // always whole pixels
        return MathF.Round(v / grid) * grid;
    }

    private static Vector2 ClampToScreen(Vector2 p, Vector2 size)
    {
        var vs = ImGui.GetMainViewport().Size;
        return new Vector2(Math.Clamp(p.X, -size.X + 24f, vs.X - 24f), Math.Clamp(p.Y, -size.Y + 24f, vs.Y - 24f));
    }

    // ---- edit chrome -------------------------------------------------------------------
    private static void DrawChrome(ImDrawListPtr dl, string name, Vector2 pos, Vector2 size,
                                   bool selected, bool bodyHot, bool gripHot, bool canResize)
    {
        var col = selected ? SelCol : bodyHot ? HotCol : BoxCol;
        var max = pos + size;

        if (selected) dl.AddRectFilled(pos, max, 0x2220C0FF);
        dl.AddRect(pos - new Vector2(1), max + new Vector2(1), col, 0f, ImDrawFlags.None, selected ? 2.5f : 1.5f);

        if (canResize)
        {
            // Handle centred on the corner, matching the hit area; brighter while hovered / dragged.
            if (gripHot) dl.AddRectFilled(max - new Vector2(GripHit * 0.5f), max + new Vector2(GripHit * 0.5f), 0x60FFFFFF);
            var h = GripVisual * 0.5f;
            dl.AddRectFilled(max - new Vector2(h), max + new Vector2(h), gripHot ? White : col);
            dl.AddRect(max - new Vector2(h), max + new Vector2(h), Black, 0f, ImDrawFlags.None, 1f);
        }

        // Label with live geometry: name (X, Y | W×H)
        var text = $"{name}  ({pos.X:0}, {pos.Y:0} | {size.X:0}×{size.Y:0})";
        var ts = ImGui.CalcTextSize(text);
        var lp = new Vector2(pos.X, pos.Y - ts.Y - 4f);
        if (lp.Y < 2f) lp.Y = max.Y + 3f;                        // keep it on screen near the top edge
        dl.AddRectFilled(lp - new Vector2(3, 1), lp + ts + new Vector2(3, 1), 0xB0000000);
        dl.AddText(lp, selected ? SelCol : White, text);
    }

    private void DrawBanner(ImDrawListPtr dl, ImGuiViewportPtr vp)
    {
        var hint = Loc.T("edit.hint");
        var ts = ImGui.CalcTextSize(hint);
        var btn = new Vector2(220f * ImGuiHelpers.GlobalScale, ImGui.GetFrameHeight());
        var w = Math.Max(ts.X, btn.X) + 28f;
        var h = ts.Y + btn.Y + 26f;
        var min = new Vector2(vp.Pos.X + (vp.Size.X - w) * 0.5f, vp.Pos.Y + 10f);

        dl.AddRectFilled(min, min + new Vector2(w, h), 0xC0201810, 6f);
        dl.AddText(min + new Vector2((w - ts.X) * 0.5f, 8f), White, hint);

        ImGui.SetCursorScreenPos(min + new Vector2((w - btn.X) * 0.5f, 14f + ts.Y));
        if (ImGui.Button(Loc.T("edit.lockbtn") + "##lockBanner", btn)) cfg.Unlocked = false;
    }

    // =================================================================================
    //  Single aura rendering
    // =================================================================================
    private static bool IsInactive(Aura a, AuraState s) =>
        a.Trigger.Type == TriggerType.ActionCooldown ? s.MaxCharges > 0 && s.Charges < 1 : !s.Active;

    private void DrawAura(ImDrawListPtr dl, Aura a, AuraState s, Vector2 pos, Vector2 size, float t, AuraGroup? group = null)
    {
        var managed = group is { ManageMembers: true } ? group : null;
        var d = managed?.Display ?? a.Display;
        var h = managed?.Highlight ?? a.Highlight;
        var hl = s.Highlight && (h.Enabled || s.CooldownAlert);
        var age = engine.Now - s.TriggerTime;                 // seconds since the last ready / triggered edge
        var min = pos;
        var max = pos + size;

        // Scale animations around the centre (layout size is unaffected): continuous pulse + ready pop.
        var scale = 1f;
        if (hl && h.Pulse)
            scale *= 1f + h.PulseAmount * (0.5f + 0.5f * MathF.Sin(t * MathF.Tau * h.PulseSpeed));
        if (h.ReadyPop && age >= 0f && age < h.PopDuration)
        {
            var p = age / Math.Max(0.05f, h.PopDuration);
            scale *= 1f + (h.PopScale - 1f) * MathF.Sin(MathF.PI * p) * (1f - 0.35f * p);   // damped bounce
        }
        if (scale != 1f)
        {
            var c = (min + max) * 0.5f;
            var half = size * 0.5f * scale;
            min = c - half; max = c + half; size = max - min;
        }

        var dim = s.IsFlag ? s.Stacks == 0 : !s.CooldownAlert && d.DimWhenInactive && IsInactive(a, s);
        if (d.Mode == DisplayMode.Icon)
        {
            var icon = IconArt.Place(data, s.IconId, min, size, d.Aspect, IconArt.Symbol(a));
            min = icon.Min;
            max = icon.Max;
            DrawIcon(dl, d, s, min, max, max - min, dim, icon);
        }
        else DrawBar(dl, a, d, h, s, min, max, size, hl && h.Tint, dim);

        if (!cfg.Unlocked && s.Status is { } sample)
            TestHover(a.Id, a.Hover, sample, min, max);

        if (hl)
        {
            if (h.Tint && d.Mode == DisplayMode.Icon)
            {
                var pulse = 0.75f + 0.25f * MathF.Sin(t * 6f);
                dl.AddRectFilled(min, max, U32(h.TintColor, pulse));
            }
            switch (h.Style)
            {
                case GlowStyle.MarchingAnts: DrawMarchingAnts(dl, min - new Vector2(1), max + new Vector2(1), h, t); break;
                case GlowStyle.OrbitingSparks: DrawSparks(dl, min - new Vector2(1), max + new Vector2(1), h, t); break;
                case GlowStyle.SoftHalo: DrawHalo(dl, min, max, h, t); break;
                case GlowStyle.FlashBurst when s.CooldownAlert: DrawHalo(dl, min, max, h, t); break;
            }
        }

        // Trigger flash plays on the ready edge, whether or not the highlight conditions currently hold.
        if ((h.Style == GlowStyle.FlashBurst || s.CooldownAlert) && age >= 0f && age < h.FlashDuration)
            DrawFlash(dl, h, min, max, age);
    }

    private void DrawIcon(ImDrawListPtr dl, DisplayConfig d, AuraState s, Vector2 min, Vector2 max, Vector2 size, bool dim, IconArt icon)
    {
        var b = dim ? Math.Clamp(d.InactiveBrightness, 0f, 1f) : 1f;
        icon.Draw(dl, !dim, s.IsFlag && dim ? Math.Min(.42f, b) : b);

        if (dim && d.InactiveDesaturate > 0f)   // gray veil approximates desaturation (no shader available)
            dl.AddRectFilled(min, max, U32(new Vector4(0.5f, 0.5f, 0.5f, Math.Clamp(d.InactiveDesaturate, 0f, 1f) * 0.6f)));

        if (d.Sweep != SweepStyle.None && s.Remaining > 0f && s.Progress > 0f)
        {
            const uint sweepDim = 0xB0000000;
            if (d.Sweep == SweepStyle.Radial) DrawRadialSweep(dl, min, max, s.Progress, sweepDim);
            else dl.AddRectFilled(min, new Vector2(max.X, min.Y + size.Y * s.Progress), sweepDim);
        }

        if (d.ShowBorder) dl.AddRect(min, max, 0xFF000000, 0f, ImDrawFlags.None, 1.5f);

        var baseFs = ImGui.GetFontSize() * d.TextScale * Math.Clamp(size.Y / 40f, 0.7f, 3f);
        if (d.ShowTimer && !s.IsFlag)
        {
            var fs = baseFs * d.TimerTextScale;
            var txt = s.Label ?? (s.Remaining > 0f ? FormatTime(s.Remaining) : null);
            if (txt != null)
            {
                var m = Measure(txt, fs);
                DrawText(dl, txt, (min + max) * 0.5f - m * 0.5f, fs, White);
            }
        }
        if (s.IsFlag ? d.ShowFlagValue : d.ShowStacks && s.Stacks > 0 && (s.Stacks > 1 || s.StackBadge) && (!d.ShowTimer || s.Label == null))
        {
            var txt = s.Stacks.ToString();
            var sfs = baseFs * 0.8f * d.StackTextScale;
            var m = Measure(txt, sfs);
            DrawText(dl, txt, max - m - new Vector2(3, 1), sfs, 0xFF55E6FF);
        }
    }

    private void DrawBar(ImDrawListPtr dl, Aura a, DisplayConfig d, HighlightConfig h, AuraState s, Vector2 min, Vector2 max, Vector2 size, bool tint, bool dim)
    {
        // BarWidth includes the icon. Even a tall narrow bar must have a positive text/fill region.
        var side = d.ShowIcon ? Math.Min(size.Y, size.X * 0.45f) : 0f;
        var barMin = min + new Vector2(d.ShowIcon ? side + 2f : 0f, 0f);

        dl.AddRectFilled(barMin, max, 0xCC202020);
        var fillW = (max.X - barMin.X) * Math.Clamp(s.Progress, 0f, 1f);
        if (fillW > 0f)
        {
            var col = tint ? Vector4.Lerp(d.BarColor, h.TintColor with { W = 1f }, 0.6f) : d.BarColor;
            if (dim)
            {
                var gray = (col.X + col.Y + col.Z) / 3f;
                col = Vector4.Lerp(col, new Vector4(gray, gray, gray, col.W), Math.Clamp(d.InactiveDesaturate, 0f, 1f));
                var br = Math.Clamp(d.InactiveBrightness, 0f, 1f);
                col = new Vector4(col.X * br, col.Y * br, col.Z * br, col.W);
            }
            dl.AddRectFilled(barMin, new Vector2(barMin.X + fillW, max.Y), U32(col));
        }
        if (d.ShowBorder) dl.AddRect(barMin, max, Black, 0f, ImDrawFlags.None, 1.5f);

        var baseFs = ImGui.GetFontSize() * d.TextScale * Math.Clamp(size.Y / 24f, 0.7f, 3f);
        var cy = (min.Y + max.Y) * 0.5f;
        var nameRight = max.X - 4f;
        dl.PushClipRect(barMin, max, true);
        if (s.IsFlag ? d.ShowFlagValue : d.ShowTimer)
        {
            var fs = baseFs * d.TimerTextScale;
            var txt = s.Label ?? (s.Remaining > 0f ? FormatTime(s.Remaining) : null);
            if (txt != null)
            {
                var m = Measure(txt, fs);
                var timerLeft = max.X - m.X - 4f;
                DrawText(dl, txt, new Vector2(timerLeft, cy - m.Y * 0.5f), fs, White);
                nameRight = timerLeft - 4f;
            }
        }
        if (d.ShowName && !string.IsNullOrEmpty(a.Name) && nameRight > barMin.X + 4f)
        {
            dl.PushClipRect(barMin, new Vector2(nameRight, max.Y), true);
            DrawText(dl, a.Name, new Vector2(barMin.X + 4f, cy - Measure(a.Name, baseFs).Y * 0.5f), baseFs, White);
            dl.PopClipRect();
        }
        dl.PopClipRect();

        // Draw the icon last, outside the bar clip, including while the status is inactive.
        if (!d.ShowIcon) return;
        var iconMin = new Vector2(min.X, cy - side * 0.5f);
        var icon = IconArt.Place(data, s.IconId, iconMin, new Vector2(side), d.Aspect, IconArt.Symbol(a));
        var b = dim ? Math.Clamp(d.InactiveBrightness, 0f, 1f) : 1f;
        icon.Draw(dl, !dim, s.IsFlag && dim ? Math.Min(.42f, b) : b);
        if (dim && d.InactiveDesaturate > 0f)
            dl.AddRectFilled(icon.Min, icon.Max, U32(new Vector4(0.5f, 0.5f, 0.5f, Math.Clamp(d.InactiveDesaturate, 0f, 1f) * 0.6f)));
    }

    // =================================================================================
    //  Effects
    // =================================================================================

    /// <summary>Dark pie covering the *remaining* fraction, clockwise from 12 o'clock (triangle fan, concave-safe).</summary>
    private static void DrawRadialSweep(ImDrawListPtr dl, Vector2 min, Vector2 max, float fraction, uint col)
    {
        var c = (min + max) * 0.5f;
        var r = (max - min).Length() * .51f;                        // > half-diagonal; clipped to the icon
        var segs = Math.Max(2, (int)(48 * fraction));
        var a0 = -MathF.PI / 2f;
        var span = MathF.Tau * Math.Clamp(fraction, 0f, 1f);

        dl.PushClipRect(min, max, true);
        var prev = c + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * r;
        for (var i = 1; i <= segs; i++)
        {
            var a = a0 + span * i / segs;
            var p = c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r;
            dl.AddTriangleFilled(c, prev, p, col);
            prev = p;
        }
        dl.PopClipRect();
    }

    /// <summary>Marching ants: dashes in the primary colour travelling over a faint secondary-colour border.</summary>
    private static void DrawMarchingAnts(ImDrawListPtr dl, Vector2 min, Vector2 max, HighlightConfig h, float time)
    {
        var w = max.X - min.X; var hh = max.Y - min.Y;
        var perimeter = 2f * (w + hh);
        const float dash = 7f, gap = 5f;
        var count = Math.Max(4, (int)(perimeter / (dash + gap)));
        var step = perimeter / count;                            // stretch so the pattern closes seamlessly
        var offset = h.GlowSpeed * time;
        var col = U32(h.GlowColor);

        dl.AddRect(min, max, U32(h.GlowColor2, 0.35f), 0f, ImDrawFlags.None, h.GlowThickness);
        for (var i = 0; i < count; i++)
        {
            var s0 = i * step + offset;
            var p0 = OnPerimeter(min, max, s0);
            var p1 = OnPerimeter(min, max, s0 + dash * 0.5f);
            var p2 = OnPerimeter(min, max, s0 + dash);
            dl.AddLine(p0, p1, col, h.GlowThickness);
            dl.AddLine(p1, p2, col, h.GlowThickness);
        }
    }

    /// <summary>AutoCast-style: 8 sparks with fading tails orbiting the border, alternating primary / secondary colour.</summary>
    private static void DrawSparks(ImDrawListPtr dl, Vector2 min, Vector2 max, HighlightConfig h, float time)
    {
        var perimeter = 2f * ((max.X - min.X) + (max.Y - min.Y));
        const int count = 8;
        var offset = time * h.GlowSpeed * 1.5f;
        var radius = Math.Max(1.5f, h.GlowThickness * 0.9f);

        for (var i = 0; i < count; i++)
        {
            var d = i * perimeter / count + offset;
            var color = i % 2 == 0 ? h.GlowColor : h.GlowColor2;
            for (var tail = 0; tail < 3; tail++)
            {
                var p = OnPerimeter(min, max, d - tail * radius * 2.4f);
                dl.AddCircleFilled(p, radius * (1f - tail * 0.2f), U32(color, 1f - tail * 0.35f), 8);
            }
        }
    }

    /// <summary>Soft layered halo: concentric rounded rects fading outward, breathing slowly.</summary>
    private static void DrawHalo(ImDrawListPtr dl, Vector2 min, Vector2 max, HighlightConfig h, float time)
    {
        const int layers = 6;
        var breathe = 0.7f + 0.3f * MathF.Sin(time * MathF.Tau * (h.GlowSpeed / 60f));
        var line = Math.Max(1.5f, h.GlowThickness * 0.9f);

        for (var i = layers; i >= 1; i--)
        {
            var f = i / (float)layers;
            var expand = f * h.GlowThickness * 3f + 1f;
            var alpha = ((1f - f) * 0.55f + 0.05f) * breathe;
            var color = Vector4.Lerp(h.GlowColor, h.GlowColor2, f);
            dl.AddRect(min - new Vector2(expand), max + new Vector2(expand), U32(color, alpha), expand * 0.6f, ImDrawFlags.None, line);
        }
        dl.AddRect(min, max, U32(h.GlowColor, breathe), 0f, ImDrawFlags.None, Math.Max(1f, h.GlowThickness * 0.6f));
    }

    /// <summary>Trigger flash: an interior flash plus two expanding, fading rings.</summary>
    private static void DrawFlash(ImDrawListPtr dl, HighlightConfig h, Vector2 min, Vector2 max, float age)
    {
        var p = Math.Clamp(age / Math.Max(0.1f, h.FlashDuration), 0f, 1f);
        var spread = Math.Max(max.X - min.X, max.Y - min.Y) * 0.55f;

        dl.AddRectFilled(min, max, U32(h.GlowColor, (1f - p) * (1f - p) * 0.6f));
        for (var k = 0; k < 2; k++)
        {
            var pk = p - k * 0.18f;
            if (pk <= 0f) continue;
            var expand = pk * spread;
            var thickness = Math.Max(1f, h.GlowThickness * (1f - pk) + 1f);
            dl.AddRect(min - new Vector2(expand), max + new Vector2(expand),
                       U32(k == 0 ? h.GlowColor : h.GlowColor2, 1f - pk), expand * 0.35f, ImDrawFlags.None, thickness);
        }
    }

    private static Vector2 OnPerimeter(Vector2 min, Vector2 max, float d)
    {
        var w = max.X - min.X; var h = max.Y - min.Y;
        var per = 2f * (w + h);
        d %= per; if (d < 0) d += per;
        if (d < w) return new Vector2(min.X + d, min.Y);
        d -= w; if (d < h) return new Vector2(max.X, min.Y + d);
        d -= h; if (d < w) return new Vector2(max.X - d, max.Y);
        d -= w; return new Vector2(min.X, max.Y - d);
    }

    private static string FormatTime(float s) =>
        s >= 3600f ? $"{(int)(s / 3600f)}h"
        : s >= 60f ? $"{(int)s / 60}:{(int)s % 60:00}"
        : s >= 10f ? ((int)MathF.Ceiling(s)).ToString()
        : s.ToString("0.0");

    private static Vector2 Measure(string text, float fontSize) =>
        ImGui.CalcTextSize(text) * (fontSize / ImGui.GetFontSize());

    private static void DrawText(ImDrawListPtr dl, string text, Vector2 pos, float fontSize, uint col)
    {
        var font = ImGui.GetFont();
        dl.AddText(font, fontSize, pos + new Vector2(1, 1), Black, text);   // cheap drop shadow for legibility
        dl.AddText(font, fontSize, pos, col, text);
    }

    private static uint U32(Vector4 c, float alphaMul = 1f) =>
        ImGui.GetColorU32(c with { W = Math.Clamp(c.W * alphaMul, 0f, 1f) });
}
