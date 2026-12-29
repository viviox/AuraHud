using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AuraHud;

public sealed partial class OverlayRenderer
{
    // One target plus at most ten nearby rows. No game objects and no per-frame timer formatting.
    private readonly (PvpView View, UiLanguage Language, string Text)[] pvpLabels = new (PvpView, UiLanguage, string)[PvpConfig.MaxRows + 1];

    private readonly PvpAlertArbiter arbiter = new();
    private readonly (string Text, int Count, string Label)[] centerLabels = new (string, int, string)[5];
    private readonly Dictionary<string, (UiLanguage Language, string Text)> skillNames = new();
    private readonly Dictionary<(uint Job, string Rule), (UiLanguage Language, string Text)> alertNames = new();
    private readonly Guid defenseId = Guid.NewGuid();
    private (PvpDefenseBar Bar, UiLanguage Language, string Head, string Guard, string Purify) defenseLabels;
    private Vector2 stackMin, stackMax;
    private PvpMode? coordinatedMode;

    private void ResetPvpAlerts()
    {
        if (coordinatedMode == null) return;
        arbiter.Reset();
        coordinatedMode = null;
        stackMin = stackMax = default;
    }

    private string SkillLabel(PvpSkillRule rule)
    {
        if (skillNames.TryGetValue(rule.RuleId, out var cached) && cached.Language == Loc.Current)
            return cached.Text;
        string skill = rule.ActionIds.Length > 0 ? data.Action(rule.ActionIds[0]).Name :
            rule.StatusIds.Length > 0 ? data.Status(rule.StatusIds[0]).Name : "";
        if (skill.Length == 0) skill = rule.Notes.Length == 0 ? rule.RuleId : rule.Notes;
        skillNames[rule.RuleId] = (Loc.Current, skill);
        return skill;
    }

    private string AlertLabel(PvpSkillRule rule)
    {
        var key = (rule.JobId, rule.RuleId);
        if (!alertNames.TryGetValue(key, out var item) || item.Language != Loc.Current)
            alertNames[key] = item = (Loc.Current, PvpJobNames.Alert(rule, SkillLabel(rule), Loc.Current == UiLanguage.ZhCN));
        return item.Text;
    }

    private void DrawCoordinatedAlerts(ImDrawListPtr dl, float t, SamuraiView sam, SoundConfig? cue)
    {
        if (coordinatedMode != engine.CurrentPvpMode) ResetPvpAlerts();
        coordinatedMode = engine.CurrentPvpMode;
        arbiter.Begin(engine.Now);
        arbiter.SubmitSamurai(sam, cfg.Samurai, engine.SamuraiDistance,
            Loc.T(sam.Level == SamuraiLevel.Kuzushi ? "sam.markedText" : sam.Safe ? "sam.overrideText" : "sam.dangerText"), cue);
        var alerts = engine.PvpAlerts;
        for (int i = 0; i < alerts.Count; i++)
        {
            var (v, severity) = alerts[i];
            bool effects = v.Rule.ThreatRange is not { } range || (range.EntryCue ?? cfg.Pvp.RangeCue) != PvpRangeCue.Off;
            arbiter.Submit(new(v.Rule.RuleId, v.Entity, severity, v.IsTarget, v.World.Distance,
                AlertLabel(v.Rule), effects, effects ? cfg.Pvp.AlertSound : null));
        }
        arbiter.Resolve(cfg.Pvp);
        if (arbiter.Sound?.Sound is { } sound && engine.PlayPvpCue(sound, arbiter.Preempt)) arbiter.Played(cfg.Pvp);
        if (arbiter.Edge is { } edge)
            DrawEdges(dl, ImGui.GetMainViewport(), cfg.Samurai, edge.Severity == PvpSeverity.Lethal, t);
        DrawCenterStack(dl, arbiter.Lines);
    }

    private void DrawCenterStack(ImDrawListPtr dl, IReadOnlyList<PvpAlertLine> lines)
    {
        stackMin = stackMax = default;
        if (lines.Count == 0) return;
        var vp = ImGui.GetMainViewport();
        var s = cfg.Samurai;
        var anchor = vp.Pos + vp.Size / 2;
        if (float.IsFinite(s.WarningOffset.X) && float.IsFinite(s.WarningOffset.Y)) anchor += s.WarningOffset;
        float main = Math.Min(Math.Clamp(s.WarningSize, 16, 80), vp.Size.Y / (lines.Count * 1.15f));
        float secondary = main * .78f, step = secondary + main * .13f;
        float extra = (lines.Count - 1) * step;
        float top = vp.Pos.Y + main / 2 + (cfg.Pvp.StackUp ? extra : 0);
        anchor.Y = Math.Clamp(anchor.Y, top, Math.Max(top, vp.Pos.Y + vp.Size.Y - main / 2 - (cfg.Pvp.StackUp ? 0 : extra)));
        float alpha = Math.Clamp(s.Opacity, .1f, 1);
        for (int i = 0; i < lines.Count; i++)
        {
            var (a, count) = lines[i];
            ref var cached = ref centerLabels[i];
            if (cached.Text != a.Text || cached.Count != count)
                cached = (a.Text!, count, lines[i].Label);
            var label = cached.Label;
            float font = i == 0 ? main : secondary;
            font = Math.Min(font, font * vp.Size.X * .93f / Math.Max(1, Measure(label, font).X));
            var size = Measure(label, font);
            var pos = anchor - size / 2;
            pos.X = Math.Clamp(pos.X, vp.Pos.X, vp.Pos.X + Math.Max(0, vp.Size.X - size.X));
            pos.Y += (cfg.Pvp.StackUp ? -1 : 1) * i * step;
            stackMin = i == 0 ? pos : Vector2.Min(stackMin, pos);
            stackMax = i == 0 ? pos + size : Vector2.Max(stackMax, pos + size);
            var color = a.Severity >= PvpSeverity.Critical ? new Vector4(1, .23f, .22f, 1) : new Vector4(1, .85f, .28f, 1);
            dl.AddText(ImGui.GetFont(), font, pos + new Vector2(2), U32(new(0, 0, 0, .95f), alpha), label);
            dl.AddText(ImGui.GetFont(), font, pos, U32(color, alpha), label);
        }
    }

    private Vector2 AvoidCenterStack(Vector2 min, Vector2 size, ImGuiViewportPtr vp)
    {
        if (stackMax == stackMin || min.X >= stackMax.X || min.X + size.X <= stackMin.X ||
            min.Y >= stackMax.Y || min.Y + size.Y <= stackMin.Y) return min;
        float below = stackMax.Y + 5, above = stackMin.Y - size.Y - 5;
        min.Y = below + size.Y <= vp.Pos.Y + vp.Size.Y ? below : Math.Max(vp.Pos.Y, above);
        return min;
    }

    private void DrawDefenseBar(ImDrawListPtr dl, PvpDefenseBar bar, bool editing)
    {
        var c = cfg.Pvp;
        var vp = ImGui.GetMainViewport();
        if (defenseLabels.Bar != bar || defenseLabels.Language != Loc.Current)
        {
            string active = Loc.Enum(PvpState.Active), unknown = Loc.Enum(PvpState.Unknown);
            string job = PvpJobNames.Short(bar.Job, Loc.Current == UiLanguage.ZhCN);
            defenseLabels = (bar, Loc.Current, $"{job} · {bar.Name}",
                $"{Loc.T("pvp.guard")}  {bar.Guard.Format(active, unknown)}",
                $"{Loc.T("pvp.purify")}  {bar.Purify.Format(active, unknown)}");
        }
        var (_, _, head, guard, purify) = defenseLabels;
        float font = c.Defense.FontSize, opacity = c.DefenseOpacity;
        float header = Measure(head, font).X + font * 1.5f;
        float slot = Math.Max(font * 8, Math.Max(Measure(guard, font).X, Measure(purify, font).X) + font);
        float scale = Math.Min(1, vp.Size.X * .96f / (header + 2 * slot));
        font *= scale;
        header *= scale;
        slot *= scale;
        var size = new Vector2(header + 2 * slot, font + 12);
        var min = SamuraiPosition(dl, vp.Pos + vp.Size / 2, size, ref c.Defense.Offset,
            defenseId, "pvpDefense", Loc.T("pvp.defense"), editing);
        if (!editing) min = AvoidCenterStack(min, size, vp);
        dl.AddRectFilled(min, min + size, U32(new(.06f, .09f, .13f, .9f), opacity), 5);
        var start = min + new Vector2(font * .6f, 6);
        dl.AddText(ImGui.GetFont(), font, start, U32(new(.85f, .91f, 1, 1), opacity), head);
        void DrawSlot(float x, string text, PvpState state)
        {
            Vector4 color = state switch
            {
                PvpState.Active => new(.45f, 1, .71f, 1),
                PvpState.Estimated => new(1, .82f, .42f, 1),
                _ => new(.76f, .79f, .84f, 1),
            };
            dl.AddLine(min + new Vector2(x, 5), min + new Vector2(x, size.Y - 5), U32(new(1, 1, 1, .25f), opacity));
            dl.AddText(ImGui.GetFont(), font, start + new Vector2(x, 0), U32(color, opacity), text);
        }
        DrawSlot(header, guard, bar.Guard.State);
        DrawSlot(header + slot, purify, bar.Purify.State);
    }

    private bool Project(Vector3 pos, ImGuiViewportPtr vp, out Vector2 point)
    {
        point = default;
        if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || !float.IsFinite(pos.Z)) return false;
        bool front = gameGui.WorldToScreen(pos, out point, out bool inView);
        return PvpProjection.Visible(front && inView, point, vp.Pos, vp.Size);
    }

    private void DrawHighlight(ImDrawListPtr dl, PvpWorld world, string label)
    {
        var vp = ImGui.GetMainViewport();
        if (!Project(world.Position, vp, out var feet) || !Project(world.Head, vp, out var head) ||
            !PvpProjection.ValidBody(head, feet, vp.Size)) return;

        float height = feet.Y - head.Y;
        float half = Math.Max(4, height * .21f);
        var lo = new Vector2(Math.Min(head.X, feet.X) - half, head.Y);
        var hi = new Vector2(Math.Max(head.X, feet.X) + half, feet.Y);
        var gold = new Vector4(1, .87f, .05f, 1);
        if (cfg.Pvp.HighlightStyle == PvpHighlightStyle.Glow)
        {
            dl.AddRectFilled(lo - new Vector2(3), hi + new Vector2(3), U32(gold, .10f), half);
            dl.AddRectFilled(lo, hi, U32(gold, .17f), half);
        }
        dl.AddRect(lo, hi, U32(gold, .9f), half * .65f, ImDrawFlags.None, 2);
        var tip = head - new Vector2(0, 3);
        dl.AddTriangleFilled(tip, tip - new Vector2(8, 12), tip + new Vector2(8, -12), U32(gold));
        var size = ImGui.CalcTextSize(label);
        var pos = head - new Vector2(size.X / 2, size.Y + 20);
        pos = Vector2.Clamp(pos, vp.Pos, vp.Pos + Vector2.Max(Vector2.Zero, vp.Size - size));
        dl.AddRectFilled(pos - new Vector2(4, 2), pos + size + new Vector2(4, 2), 0xDE17120E, 3);
        dl.AddText(pos, U32(gold), label);
    }

    private static readonly PvpSkillRule dancer = PvpSkillData.BuiltIn.Rules.Single(r => r.RuleId == "dnc.lb");
    private static PvpDefenseBar DefensePlaceholder() => new(0, dancer.JobId, Loc.T("pvp.target"));

#if AURAHUD_ADMIN
    private float pvpPreviewUntil;
    private readonly PvpAlertArbiter demoAlerts = new();
    private (UiLanguage Language, PvpMode Mode, string? Label) demoLabel;
    internal void PreviewPvp(bool start)
    {
        if (!LocalAccess.Active) return;
        pvpPreviewUntil = start ? engine.Now + 6 : 0;
    }
    internal void StopPvpPreview() => pvpPreviewUntil = 0;
#endif

    private void DrawPvp()
    {
        var mode = engine.CurrentPvpMode;
        var settings = cfg.Pvp;
#if AURAHUD_ADMIN
        if (LocalAccess.Active && engine.Now < pvpPreviewUntil)
        {
            mode = settings.Preview(mode);
            var layout = settings.Layout(mode);
            var preview = ImGui.GetForegroundDrawList();
            if (engine.DenPreviewWorld is { } world) DrawHighlight(preview, world, AlertLabel(dancer));
            if (!SamuraiPreviewing && arbiter.Edge == null && arbiter.Lines.Count == 0)
            {
                demoAlerts.Begin(engine.Now);
                demoAlerts.Submit(new("demo.other", 1, PvpSeverity.Info, true, 0, Loc.T("pvp.testSub"), false, null));
                for (uint id = 2; id <= 3; id++)
                    demoAlerts.Submit(new(dancer.RuleId, id, PvpSeverity.Warning, false, 0, AlertLabel(dancer), false, null));
                demoAlerts.Resolve(settings);
                DrawCenterStack(preview, demoAlerts.Lines);
            }
            DrawDefenseBar(preview, DefensePlaceholder(), cfg.Unlocked);
            if (demoLabel.Label == null || demoLabel.Language != Loc.Current || demoLabel.Mode != mode)
                demoLabel = (Loc.Current, mode, Loc.TF("pvp.sample", Loc.Enum(mode)));
            int previewRows = settings.NearbyLimit > 0 ? 1 : 0;
            PvpLine(preview, layout, 0, previewRows, demoLabel.Label, PvpState.Active);
            if (settings.NearbyLimit > 0) PvpLine(preview, layout, 1, previewRows, Loc.T("pvp.sampleNearby"), PvpState.Casting);
            return;
        }
#endif
        if (!settings.Enabled) return;
        if (cfg.Unlocked)
        {
            DrawDefenseBar(ImGui.GetForegroundDrawList(), DefensePlaceholder(), true);
            return;
        }
        if (!cfg.Enabled || mode == PvpMode.None) return;
        var dl = ImGui.GetBackgroundDrawList();
        var highlights = engine.PvpHighlights;
        for (int i = 0; i < Math.Min(settings.RingLimit, highlights.Count); i++)
        {
            var v = highlights[i];
            DrawHighlight(dl, v.World, AlertLabel(v.Rule));
        }
        var hud = settings.Layout(mode);
        var nearby = engine.PvpNearby;
        int rows = Math.Min(settings.NearbyLimit, nearby.Count);
        if (engine.PvpTarget is { } target) PvpLine(dl, hud, 0, rows, PvpText(target, 0), target.State);
        for (int i = 0; i < rows; i++)
            PvpLine(dl, hud, i + 1, rows, PvpText(nearby[i], i + 1), nearby[i].State);
        if (engine.PvpDefense is { } bar) DrawDefenseBar(dl, bar, false);
    }

    private string PvpText(PvpView v, int slot)
    {
        v = v with { World = default, Lb = default, Recent = v.Recent && v.State == PvpState.Unknown };
        ref var cached = ref pvpLabels[slot];
        if (cached.View == v && cached.Language == Loc.Current) return cached.Text;
        var rule = v.Rule;
        string skill = SkillLabel(rule);
        if (v.State == PvpState.Active && rule.StatusIds.Length == 1)
        {
            var status = data.Status(rule.StatusIds[0]).Name;
            if (status.Length > 0 && status != skill) skill += " · " + status;
        }
        string state = v.State switch
        {
            PvpState.Estimated when rule.Category == PvpCategory.LB => Loc.T("pvp.lbEstimate"),
            PvpState.Unknown when v.Recent => Loc.T("pvp.used"),
            _ => Loc.Enum(v.State),
        };
        string who = slot == 0 ? Loc.T("pvp.target") : v.Name;
        string time = v.Seconds > 0 ? $" {v.Seconds}s" : "";
        string charges = rule.Charges > 1 && v.Recharging > 0
            ? Loc.TF("pvp.recharging", v.Recharging, rule.Charges) : "";
        cached = (v, Loc.Current, $"{who} · {PvpJobNames.Short(rule.JobId, Loc.Current == UiLanguage.ZhCN)}  {skill}  {state}{time}{charges}");
        return cached.Text;
    }

    private static void PvpLine(ImDrawListPtr dl, PvpLayout hud, int row, int rows, string label, PvpState state)
    {
        var vp = ImGui.GetMainViewport();
        float font = row == 0 ? hud.FontSize : hud.FontSize * .88f;
        font = Math.Min(font, font * vp.Size.X * .92f / Math.Max(1, Measure(label, font).X));
        var size = Measure(label, font) + new Vector2(18, 8);
        // Clamp the stack together so rows do not pile up at the bottom of the viewport.
        float step = hud.FontSize + 12;
        var center = vp.Pos + vp.Size / 2 + hud.Offset;
        float top = vp.Pos.Y + step / 2;
        center.Y = Math.Clamp(center.Y, top, Math.Max(top, vp.Pos.Y + vp.Size.Y - (rows + .5f) * step)) + row * step;
        var min = Vector2.Clamp(center - size / 2, vp.Pos, vp.Pos + Vector2.Max(Vector2.Zero, vp.Size - size));
        uint color = state switch
        {
            PvpState.Active => 0xFF8888FF, PvpState.Casting => 0xFF74DEFF,
            PvpState.Estimated => 0xFFFFDD99, _ => 0xFFCCCCCC,
        };
        dl.AddRectFilled(min, min + size, 0xDE201915, 4);
        dl.AddText(ImGui.GetFont(), font, min + new Vector2(9, 4), color, label);
    }
}
