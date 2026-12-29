using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AuraHud;

public sealed partial class OverlayRenderer
{
    private readonly Guid samWarningId = Guid.NewGuid(), samTagId = Guid.NewGuid();
    private SamuraiView preview = default;
    private float previewUntil = 0;
    internal bool SamuraiPreviewing => cfg.Unlocked || engine.Now < previewUntil;
    private SamuraiView lastTag;
    private UiLanguage tagLanguage;
    private string lbLabel = "", chitenLabel = "";
    private readonly SamuraiCues samuraiCues = new();

#if AURAHUD_ADMIN
    internal void StopTools() { preview = default; previewUntil = 0; }
    internal void PreviewSamurai(SamuraiLevel level, bool active = false)
    {
        if (!LocalAccess.Active) return;
        preview = SamuraiView.Preview(level, active);
        previewUntil = level == SamuraiLevel.Hidden ? 0 : engine.Now + 6;
    }

#endif
    private void DrawSamurai(ImDrawListPtr dl, float t, bool editing)
    {
        var s = cfg.Samurai;
        bool testing = LocalAccess.Active && engine.Now < previewUntil;
        var view = testing ? preview : engine.Samurai;
        if (editing && !testing && s.Enabled) view = SamuraiView.Preview(SamuraiLevel.Lethal, false);
        bool coordinated = cfg.Enabled && PvpAlertArbiter.Coordinates(cfg.Pvp, editing, testing);
        SoundConfig? cue = null;
        if (!editing && !testing && cfg.Enabled && s.Enabled)
            cue = samuraiCues.Enter(view, s, engine.Now);
        else samuraiCues.Reset();
        if (coordinated) DrawCoordinatedAlerts(dl, t, view, cue);
        else if (cue != null) engine.SamuraiCue(cue);
        if (view.Level == SamuraiLevel.Hidden || !testing && !s.Enabled) return;

        var vp = ImGui.GetMainViewport();
        var center = vp.Pos + vp.Size / 2;
        bool lethal = view.Level == SamuraiLevel.Lethal;
        bool marked = view.Level == SamuraiLevel.Kuzushi;
        if (!coordinated && (lethal || marked) && (!editing || testing))
            DrawEdges(dl, vp, s, lethal, t);

        float alpha = Math.Clamp(s.Opacity, .1f, 1);
        if (!coordinated && (lethal || marked && s.ShowKuzushiText))
        {
            var text = Loc.T(marked ? "sam.markedText" : view.Safe ? "sam.overrideText" : "sam.dangerText");
            var fs = Math.Clamp(s.WarningSize, 16, 80) * (marked ? .65f : 1);
            fs = Math.Min(fs, fs * vp.Size.X * .93f / Math.Max(1, Measure(text, fs).X));
            var size = Measure(text, fs);
            var pos = SamuraiPosition(dl, center, size, ref s.WarningOffset, samWarningId,
                "samWarning", Loc.T("sam.warningHandle"), editing);
            var shadow = U32(new(0, 0, 0, .95f), alpha);
            dl.AddText(ImGui.GetFont(), fs, pos + new Vector2(2), shadow, text);
            dl.AddText(ImGui.GetFont(), fs, pos - Vector2.One, shadow, text);
            dl.AddText(ImGui.GetFont(), fs, pos, U32(new(1, .23f, .22f, 1), alpha), text);
        }

        if (view.Target == 0) return;
        var rounded = view with { LbLeft = MathF.Ceiling(view.LbLeft), ChitenLeft = MathF.Ceiling(view.ChitenLeft) };
        if (rounded != lastTag || tagLanguage != Loc.Current)
        {
            lastTag = rounded;
            tagLanguage = Loc.Current;
            lbLabel = Loc.TF("LbEstimate." + view.Lb, rounded.LbLeft);
            chitenLabel = view.Active ? Loc.T("sam.active") :
                rounded.ChitenLeft > 0 ? Loc.TF("sam.cooling", rounded.ChitenLeft) : Loc.T("sam.ready");
        }
        var font = Math.Clamp(s.TagSize, 12, 40);
        var left = Measure(lbLabel, font);
        var right = Measure(chitenLabel, font);
        var box = new Vector2(left.X + right.X + font * 2.4f, Math.Max(left.Y, right.Y) + font * .65f);
        var min = SamuraiPosition(dl, center, box, ref s.TagOffset, samTagId, "samTag", Loc.T("sam.tagHandle"), editing);
        if (coordinated) min = AvoidCenterStack(min, box, vp);
        var lbColor = view.Lb switch
        {
            LbEstimate.Unknown => new Vector4(1, .36f, .32f, 1),
            LbEstimate.Soon => new Vector4(1, .82f, .25f, 1),
            _ => new Vector4(.4f, .95f, .66f, 1),
        };
        dl.AddRectFilled(min, min + box, U32(new(.04f, .07f, .11f, .91f), alpha), font * .3f);
        dl.AddRect(min, min + box, U32(new(.63f, .72f, .83f, .4f), alpha), font * .3f);
        var start = min + new Vector2(.6f, .325f) * font;
        var divider = start + new Vector2(left.X + .6f * font, 0);
        dl.AddLine(divider, divider + new Vector2(0, left.Y), U32(new(.7f, .79f, .9f, .5f), alpha));
        dl.AddText(ImGui.GetFont(), font, start, U32(lbColor, alpha), lbLabel);
        dl.AddText(ImGui.GetFont(), font, divider + new Vector2(.6f * font, 0),
            U32(view.Active ? new(1, .64f, .32f, 1) : new(.88f, .93f, 1, 1), alpha), chitenLabel);
    }

    private Vector2 SamuraiPosition(ImDrawListPtr dl, Vector2 center, Vector2 size, ref Vector2 offset,
                                    Guid id, string key, string label, bool editing)
    {
        var vp = ImGui.GetMainViewport();
        var safeOffset = float.IsFinite(offset.X) && float.IsFinite(offset.Y) ? offset : Vector2.Zero;
        // An offset saved on a larger monitor must not strand the tag or its edit handle.
        var pos = Vector2.Clamp(center + safeOffset - size / 2, vp.Pos, vp.Pos + Vector2.Max(Vector2.Zero, vp.Size - size));
        if (!editing) return pos;
        var hit = HandleHits(key, id, false, pos, size, false);
        if (hit.Clicked) cfg.RequestedTab = 5;
        if (hit.Moving)
        {
            pos = hit.NewPos;
            offset = pos + size / 2 - center;
            dirty = true;
        }
        DrawChrome(dl, label, pos, size, hit.Moving, hit.BodyHot, false, false);
        return pos;
    }

    private static void DrawEdges(ImDrawListPtr dl, ImGuiViewportPtr vp, SamuraiConfig s, bool lethal, float t)
    {
        float hz = !lethal ? .42f : s.LowFlash ? .68f : Math.Clamp(s.Frequency, .5f, 3);
        float wave = .5f + .5f * MathF.Sin(MathF.Tau * hz * t);
        float intensity = lethal && !s.LowFlash ? .18f + .82f * wave : .45f + .55f * wave;
        float a = Math.Clamp(s.EdgeAlpha, 0, 1) * intensity;
        uint red = U32(lethal ? new(1, .03f, .045f, a) : new(.8f, .035f, .09f, a * .78f));
        uint clear = red & 0xffffff;
        float w = Math.Min(Math.Clamp(s.EdgeWidth, 4, 220), Math.Min(vp.Size.X, vp.Size.Y) * .22f);
        var lo = vp.Pos;
        var hi = vp.Pos + vp.Size;
        var inner = lo + new Vector2(w);
        var far = hi - new Vector2(w);
        // Separate corners keep opacity bounded even where two gradients meet.
        dl.AddRectFilledMultiColor(new(inner.X, lo.Y), new(far.X, inner.Y), red, red, clear, clear);
        dl.AddRectFilledMultiColor(new(inner.X, far.Y), new(far.X, hi.Y), clear, clear, red, red);
        dl.AddRectFilledMultiColor(new(lo.X, inner.Y), new(inner.X, far.Y), red, clear, clear, red);
        dl.AddRectFilledMultiColor(new(far.X, inner.Y), new(hi.X, far.Y), clear, red, red, clear);
        dl.AddRectFilledMultiColor(lo, inner, red, red, clear, red);
        dl.AddRectFilledMultiColor(new(far.X, lo.Y), new(hi.X, inner.Y), red, red, red, clear);
        dl.AddRectFilledMultiColor(new(lo.X, far.Y), new(inner.X, hi.Y), red, clear, red, red);
        dl.AddRectFilledMultiColor(far, hi, clear, red, red, red);
    }
}
