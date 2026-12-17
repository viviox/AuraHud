using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AuraHud;

public sealed partial class OverlayRenderer
{
    private Dictionary<(Guid, uint, uint), Motion> partyMotion = new(), nextPartyMotion = new();
    private static readonly string[] partyNumbers = Enumerable.Range(0, 256).Select(x => x.ToString()).ToArray();
    private static readonly Dictionary<int, string> partyTimes = new();

    private static string PartyTime(float seconds)
    {
        if (seconds <= 0) return Loc.T("bar.permanent");
        // Quantize at the same precision as FormatTime. Cache only labels actually used.
        int key = seconds < 10 ? (int)MathF.Ceiling(seconds * 10) :
                  seconds < 3600 ? (int)MathF.Ceiling(seconds) * 10 :
                  Math.Clamp((int)(seconds / 3600), 1, 999) * 36000;
        if (!partyTimes.TryGetValue(key, out var text)) partyTimes[key] = text = FormatTime(key / 10f);
        return text;
    }

    private readonly record struct PartyLayout(PartyAlertConfig Panel)
    {
        public float Size => Math.Clamp(Panel.Size, 24, 80);
        public int PreviewCount => Math.Clamp(Panel.Limit, 1, 3);
        public Vector2 Cell => new(Panel.Style == PartyStyle.Icons ? Size * 1.3f : Size * 8, Size * 1.2f);
        public Vector2 Offset(int i) => new(0, (Panel.GrowUp ? -i : i) * (Cell.Y + Math.Clamp(Panel.Spacing, 0, 32)));
        public Vector2 Origin => Vector2.Min(Vector2.Zero, Offset(PreviewCount - 1));
        public Vector2 Bounds => Cell + Vector2.Abs(Offset(PreviewCount - 1));
    }

    private void InteractParty(PartyAlertConfig p)
    {
        var grid = new PartyLayout(p);
        var hit = HandleHits("party" + p.Id, p.Id, false, p.Position + grid.Origin, grid.Bounds, false);
        hot[p.Id] = (hit.BodyHot, false);
        if (hit.Clicked)
        {
            cfg.SelectedParty = p.Id;
            cfg.SelectedAura = cfg.SelectedGroup = cfg.SelectedBar = null;
            cfg.RequestedTab = 4;
        }
        if (!hit.Moving) return;
        var anchor = rawPos - grid.Origin;
        p.Position = ClampToScreen(new Vector2(Snap(anchor.X), Snap(anchor.Y)) + grid.Origin, grid.Bounds) - grid.Origin;
        dirty = true;
    }

    private void DrawPartyPreview(ImDrawListPtr dl, PartyAlertConfig p, float t)
    {
        var grid = new PartyLayout(p);
        for (int i = 0; i < grid.PreviewCount; i++)
        {
            var member = i switch
            {
                0 => new PartyMemberInfo(1, PartyRole.Healer, "H1", "WHM", "Hana", false),
                1 => new PartyMemberInfo(2, PartyRole.Tank, "T1", "DRK", "Sora", false),
                _ => new PartyMemberInfo(3, PartyRole.Dps, "D1", "SAM", "Yuki", false),
            };
            var info = data.StatusDetails(i switch { 0 => 910u, 1 => 811u, _ => 56u });
            var sample = new StatusSample(info, 0, i == 2 ? 2 : 1, 5 + i * 3, i);
            var row = new PartyRow(new(member, sample, 0), i == 2 ? PartyTier.T2 : PartyTier.T1, -1000);
            PaintPartyRow(dl, grid, row, p.Position + grid.Offset(i), t, true);
        }
        DrawChrome(dl, p.Name, p.Position + grid.Origin, grid.Bounds, cfg.SelectedParty == p.Id,
            hot.GetValueOrDefault(p.Id).Body, false, false);
    }

    private void DrawPartyLive(ImDrawListPtr dl, float t)
    {
        nextPartyMotion.Clear();
        var vp = ImGui.GetMainViewport();
        foreach (var p in cfg.PartyAlerts)
        {
            if (!p.Enabled || engine.Panel(p.Id) is not { Loaded: true } state) continue;
            var grid = new PartyLayout(p);
            float duration = Math.Clamp(p.Transition, 0, 1);
            for (int i = 0; i < state.Rows.Count; i++)
            {
                var row = state.Rows[i];
                var key = (p.Id, row.Hit.Member.Entity, row.Hit.Sample.Info.Id);
                var dest = p.Position + grid.Offset(i);
                if (!partyMotion.TryGetValue(key, out var m) || duration <= 0)
                    m = new(p.Id, null, dest, dest, t);
                else if (m.Target != dest)
                    m = new(p.Id, null, m.At(t, duration), dest, t);
                nextPartyMotion[key] = m;
                var pos = m.At(t, duration);
                var max = pos + grid.Cell;
                if (max.X <= vp.Pos.X || max.Y <= vp.Pos.Y || pos.X >= vp.Pos.X + vp.Size.X || pos.Y >= vp.Pos.Y + vp.Size.Y) continue;
                PaintPartyRow(dl, grid, row, pos, t, false);
                engine.PartyCue(p, state, row);
            }
        }
        (partyMotion, nextPartyMotion) = (nextPartyMotion, partyMotion);
    }

    private void PaintPartyRow(ImDrawListPtr dl, PartyLayout grid, PartyRow row, Vector2 pos, float t, bool preview)
    {
        var p = grid.Panel;
        var sample = row.Hit.Sample;
        var member = row.Hit.Member;
        float s = grid.Size;
        bool iconOnly = p.Style == PartyStyle.Icons;
        bool urgent = row.Tier == PartyTier.T1;
        uint accent = urgent ? 0xff7365ff : 0xff65c6f5;
        uint role = member.Role switch { PartyRole.Tank => 0xffb05c34, PartyRole.Healer => 0xff538635, _ => 0xff4b449d };
        var max = pos + grid.Cell;
        dl.AddRectFilled(pos, max, 0xe9221813, 4);
        float pulse = urgent ? .7f + .3f * MathF.Sin(t * 6) : .52f;
        float burst = p.Flash ? Math.Clamp(1 - (engine.Now - row.EdgeAt) / .55f, 0, 1) : 0;
        if (burst > 0) dl.AddRectFilled(pos, max, U32(new Vector4(1, .87f, .7f, burst * .5f)), 4);
        dl.AddRect(pos, max, (accent & 0xffffff) | ((uint)(pulse * 255) << 24), 4, ImDrawFlags.None, 1 + burst * 3);
        var art = IconArt.Place(data, sample.Info.Icon, pos + new Vector2(iconOnly ? .15f : 1.05f, .1f) * s,
            new(s), IconAspect.Fit, Badge.Debuff);
        art.Draw(dl, true, 1);
        if (sample.Info.Dispellable)
        {
            dl.AddRect(art.Min, art.Max, 0xfffce461, 2, ImDrawFlags.None, 2);
            dl.AddLine(art.Min, new(art.Max.X, art.Min.Y), White, 3);
        }
        var badge = pos + (iconOnly ? new Vector2(.02f, .03f) : new Vector2(.09f, .22f)) * s;
        var badgeSize = (iconOnly ? new Vector2(.59f, .36f) : new Vector2(.86f, .76f)) * s;
        dl.AddRectFilled(badge, badge + badgeSize, role, 3);
        float fs = s * (iconOnly ? .31f : .43f);
        DrawText(dl, member.Label, badge + (badgeSize - Measure(member.Label, fs)) / 2, fs, White);
        if (sample.Stacks > 1)
        {
            var stack = partyNumbers[Math.Clamp(sample.Stacks, 0, 255)];
            float font = .39f * s;
            DrawText(dl, stack, new(pos.X + (iconOnly ? 1.26f : 2.07f) * s - Measure(stack, font).X, pos.Y), font, 0xff64efff);
        }
        var time = PartyTime(sample.Seconds);
        float timerFont = Math.Min(s * .45f, s * (iconOnly ? 1.2f : 1.63f) / Math.Max(1, Measure(time, 1).X));
        var textSize = Measure(time, timerFont);
        var timerPos = iconOnly ? new Vector2(pos.X + (grid.Cell.X - textSize.X) / 2, max.Y - textSize.Y - 1)
            : new Vector2(max.X - textSize.X - s * .16f, pos.Y + (grid.Cell.Y - textSize.Y) / 2);
        if (!iconOnly)
        {
            var start = pos + new Vector2(2.15f * s, 0);
            dl.PushClipRect(start, new(timerPos.X - s * .1f, max.Y), true);
            bool nick = p.ShowName && member.Nick.Length != 0;
            if (nick) DrawText(dl, member.Nick, start + new Vector2(0, .08f * s), s * .35f, 0xffddc9b9);
            DrawText(dl, sample.Info.Name, start + new Vector2(0, (nick ? .55f : .35f) * s), s * .48f, White);
            dl.PopClipRect();
        }
        DrawText(dl, time, timerPos, timerFont, accent);
        if (!preview) TestHover(p.Id, p.Hover, sample, pos, max, row);
    }
}
