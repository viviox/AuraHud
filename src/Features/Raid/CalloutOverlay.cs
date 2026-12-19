using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AuraHud;

public sealed partial class OverlayRenderer
{
    private readonly Guid cardGrip = Guid.NewGuid();

    private bool DrawCards(ImDrawListPtr dl, RaidTimeline chart, float t, bool edit)
    {
        var settings = cfg.Cards;
        float scale = Math.Clamp(settings.Scale, .5f, 2);
        var size = new Vector2(470, 98) * scale;
        var pos = ClampToScreen(settings.Position, size);
        if (edit)
        {
            var hit = HandleHits("raidCards", cardGrip, false, pos, size, true);
            if (hit.Moving) { pos = settings.Position = hit.NewPos; dirty = true; }
            if (hit.Resizing)
            {
                settings.Scale = Math.Clamp(AdvanceResize(hit.Delta, false, true).X / 470, .5f, 2);
                dirty = true;
            }
        }
        int count = 0;
        bool border = false;
        if (engine.Raid.Chart == chart && engine.Raid.Running && (!edit || engine.Simulation != null))
        {
            foreach (var card in engine.Raid.Cards.Active)
            {
                var x = card.Item;
                var name = card.Node.Name;
                Paint(string.IsNullOrWhiteSpace(x.txt) ? name : x.txt, x.orig == 1 && x.txt.Length > 0 ? name : "",
                    x.p, x.act, x.tier, x.col, card.Digit, card.Left);
                border |= x.fl == 1;
            }
        }
        var view = engine.Raid.Chart == chart && engine.Raid.Running ? engine.Raid.View! : chart;
        foreach (var pulse in engine.Pulses)
        {
            var cue = pulse.Cue;
            if (!cue.Center || !view.Cues.Contains(cue)) continue;
            Paint(cue.Text, "", "", [], 1, "#ffcb59", 0, 0, cue);
        }
        if (edit)
        {
            if (count == 0) Paint(Loc.T("raid.cards"), chart.Name, Loc.T("raid.dragCard"), [], 2, "#58a6ff", 3, 3);
            DrawChrome(dl, Loc.T("raid.cards"), pos, size, false, false, false, true);
        }
        return border;

        void Paint(string title, string subtitle, string note, uint[] actions, int tier, string hex,
            int digit, float left, RaidCue? legacy = null)
        {
            if (count >= 8) return;
            Vector2 at = pos + new Vector2(0, count++ * 104 * scale);
            var end = at + size;
            var rgb = Convert.ToUInt32(hex[1..], 16);
            var colour = new Vector4((rgb >> 16) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f, 1);
            uint accent = U32(colour, 1);
            dl.AddRectFilled(at, end, U32(new(.035f,.054f,.092f,1), settings.Opacity), 9 * scale);
            float pulse = .7f + .25f * MathF.Sin(t * 6);
            dl.AddRect(at, end, U32(colour, tier == 3 ? pulse : .24f + .2f * tier),
                9 * scale, ImDrawFlags.None, (1 + tier * .55f) * scale);
            dl.AddRectFilled(at + new Vector2(4,7)*scale, at + new Vector2(8+tier,91)*scale, accent, 3 * scale);
            float x = 19;
            if (legacy is { Icon: not RaidIcon.None })
            {
                RaidImage(dl, legacy, at + new Vector2(x,20)*scale, 56*scale, 1);
                x += 66;
            }
            int icons = Math.Min(actions.Length, 6);
            float side = icons > 2 ? 35 : 55;
            for (int i = 0; i < icons; ++i)
            {
                int cols = icons > 2 ? (icons+1)/2 : icons;
                var iconPos = at + new Vector2(x + (i%cols)*(side+4), icons > 2 ? 11+i/cols*39 : 21) * scale;
                IconArt.Place(data, data.ActionIcon(actions[i]), iconPos, new(side*scale), IconAspect.Fit, Badge.Crystal)
                    .Draw(dl, true, 1);
            }
            if (icons != 0) x += (icons > 2 ? (icons+1)/2 : icons)*(side+4)+6;
            dl.PushClipRect(at, end - new Vector2(75*scale, 0), true);
            void Line(string text, float y, float font, uint color)
            {
                if (text.Length == 0) return;
                font *= scale;
                font *= Math.Clamp((389-x)*scale/Math.Max(1, Measure(text,font).X), .58f, 1);
                DrawText(dl, text, at+new Vector2(x,y)*scale, font, color);
            }
            Line(subtitle, 7, 16, accent);
            Line(title, subtitle.Length > 0 ? 30 : note.Length > 0 ? 18 : 32, 25+tier*2, 0xffffffff);
            Line(note, 70, 16, 0xffeddfcb);
            dl.PopClipRect();
            if (digit <= 0) return;
            string number = digit.ToString();
            float font = (digit >= 10 ? 40 : 53) * scale * (1 + .2f * MathF.Max(0, 1-(digit-left)*4));
            DrawText(dl, number, at+new Vector2(431,49)*scale-Measure(number,font)/2, font, accent);
        }
    }
}
