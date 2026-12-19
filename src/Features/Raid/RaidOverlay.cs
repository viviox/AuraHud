using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AuraHud;

public sealed partial class OverlayRenderer
{
    private readonly record struct RaidRow(float Time, float End, string Name, RaidCue? Cue, bool Urgent);
    private readonly List<RaidRow> raidRows = new(16);
    private readonly SamuraiConfig raidEdge = new() { EdgeWidth = 52, EdgeAlpha = .48f, Frequency = 2 };

    private void RaidImage(ImDrawListPtr dl, RaidCue cue, Vector2 pos, float side, float opacity)
    {
        uint icon = cue.Icon == RaidIcon.Action ? data.ActionIcon(cue.IconId) : data.StatusIcon(cue.IconId);
        IconArt.Place(data, icon, pos, new(side), IconAspect.Fit, Badge.Crystal).Draw(dl, true, opacity);
    }

    private void DrawRaid(ImDrawListPtr dl, float t, bool edit)
    {
        var clock = engine.Raid;
#if AURAHUD_ADMIN
        if (!edit && engine.Replay is { Complete: true }) return;
#endif
        var chart = engine.Simulation ??
            (edit ? engine.EditingRaid ?? cfg.Timelines.FirstOrDefault(LocalAccess.Visible) : clock.Running ? clock.Chart : null);
        if (chart == null || !LocalAccess.Visible(chart) || !cfg.Timelines.Contains(chart)) return;
        var vp = ImGui.GetMainViewport();
        float now = clock.Chart == chart && clock.Running ? clock.Display : 0;
        float k = Math.Clamp(chart.Scale, .5f, 3), alpha = Math.Clamp(chart.Opacity, .1f, 1);
        int limit = Math.Clamp(chart.Rows, 1, 15);
        bool debug = LocalAccess.Debug(chart);
        float header = (debug ? 46 : 26) * k, rowH = 40 * k;
        Vector2 size = new(320 * k, header + rowH * limit);
        Vector2 pos = ClampToScreen(chart.Position, size);
        if (edit)
        {
            var hit = HandleHits("raid" + chart.Id, chart.Id, false, pos, size, false);
            if (hit.Clicked) cfg.RequestedTab = 6;
            if (hit.Moving) { chart.Position = pos = hit.NewPos; dirty = true; }
        }
        raidRows.Clear();
        void Insert(RaidRow row)
        {
            int i = 0;
            while (i < raidRows.Count && (raidRows[i].Urgent && !row.Urgent ||
                raidRows[i].Urgent == row.Urgent && raidRows[i].Time <= row.Time)) i++;
            if (i >= limit) return;
            raidRows.Insert(i, row);
            if (raidRows.Count > limit) raidRows.RemoveAt(limit);
        }

        bool flash = DrawCards(dl, chart, t, edit), low = !flash;
        if (clock.Chart == chart && clock.Running && (!edit || engine.Simulation != null))
            foreach (var c in clock.Cards.Active)
                Insert(new(c.Node.Time, c.Node.Time, c.Item.txt.Length == 0 ? c.Node.Name : c.Item.txt, null, true));
        var view = clock.Chart == chart && clock.Running ? clock.View! : chart;
        foreach (var pulse in engine.Pulses)
        {
            var cue = pulse.Cue;
            if (!view.Cues.Contains(cue)) continue;
            Insert(new(now, now, cue.Text, cue, true));
            if (cue.Flash) { flash = true; low &= cue.LowFlash; }
        }
        if (flash)
        {
            raidEdge.LowFlash = low;
            raidEdge.EdgeAlpha = .48f * alpha;
            DrawEdges(dl, vp, raidEdge, true, t);
        }
        string phase = view.Nodes.FirstOrDefault()?.Phase ?? "—";
        foreach (var n in view.Nodes)
        {
            if (n.Time <= now) phase = n.Phase;
            if (n.Time + n.Duration < now) continue;
            if (raidRows.Count == limit && n.Time > now) break;
            RaidCue? attached = null;
            float next = float.MaxValue;
            if (chart.ReferenceCues && !chart.Covers(n.Key, clock.JobName, clock.IgnoreJob))
            foreach (var cue in view.Cues)
            {
                if (cue.NodeKey != n.Key || !(clock.IgnoreJob ? cue.Enabled : cue.Allows(engine.RaidJob, engine.RaidRole))) continue;
                float at = n.Time - cue.Lead;
                if (at >= now && at < next) { next = at; attached = cue; }
            }
            if (n.Hidden && attached == null) continue;
            Insert(new(n.Time, n.Time + n.Duration, n.Name, attached, false));
        }
        if (chart.ReferenceCues)
        foreach (var cue in view.Cues)
            if (cue.NodeKey == "" && cue.Time >= now && cue.Allows(engine.RaidJob, engine.RaidRole))
                Insert(new(cue.Time, cue.Time, cue.Text, cue, false));
        if (!edit && raidRows.Count == 0 && !debug && !engine.RaidPreview) return;

        var accent = U32(new(.47f, .9f, 1, 1), alpha);
        dl.AddRectFilled(pos, pos + new Vector2(size.X, header), U32(new(.045f, .11f, .16f, .93f), alpha), 4);
        dl.PushClipRect(pos, pos + size, true);
        string title = $"{phase}    {(int)Math.Max(0, now) / 60:00}:{Math.Max(0, now) % 60:00.0}    {chart.Offset:+0.0;-0.0;0.0}s";
#if AURAHUD_ADMIN
        if (engine.Replay is { } trial)
            title = $"{phase}   {now:0.0}s   " + Loc.T(trial.Recovered ? "raid.recovered" :
                trial.Missed ? "raid.miss" : "raid.push");
        else if (engine.RaidPreview) title += "    " + Loc.T("raid.demo");
#endif
        DrawText(dl, title, pos + new Vector2(8, 4) * k, 16 * k, accent);
        if (debug)
            DrawText(dl, Loc.T("raid.last") + " " + (clock.LastAnchor is { } sync
                ? $"{sync.Time:0.0}  {Loc.Enum(sync.Kind)}  {sync.Name}" : "—"), pos + new Vector2(8, 25) * k, 13 * k, accent);
        for (int i = 0; i < raidRows.Count; i++)
        {
            var row = raidRows[i];
            var start = pos + new Vector2(0, header + i * rowH);
            var end = start + new Vector2(size.X, rowH - k);
            float remaining = Math.Max(0, (row.Time < now ? row.End : row.Time) - now);
            bool soon = row.Urgent || remaining <= chart.Highlight;
            uint color = soon ? U32(new(1, .78f, .32f, 1), alpha) : accent;
            dl.AddRectFilled(start, end, U32(row.Urgent ? new(.46f, .16f, .08f, .96f) : new Vector4(.045f, .06f, .1f, .86f), alpha));
            dl.AddRectFilled(start, start + new Vector2(3 * k, rowH - k), color);
            float left = 9;
            if (row.Cue is { Icon: not RaidIcon.None } item)
            {
                RaidImage(dl, item, start + new Vector2(6, 4) * k, 32 * k, alpha);
                left = 43;
            }
            string timer = row.Urgent ? "!" : remaining.ToString("0.0") + "s";
            var timerAt = new Vector2(end.X - Measure(timer, 16 * k).X - 8 * k, start.Y + 11 * k);
            DrawText(dl, timer, timerAt, 16 * k, color);
            dl.PushClipRect(start, new(timerAt.X - 5 * k, end.Y), true);
            bool sub = row.Cue != null && row.Cue.Text != row.Name;
            DrawText(dl, row.Name, start + new Vector2(left, sub ? 3 : 10) * k, 16 * k, soon ? color : U32(Vector4.One, alpha));
            if (sub) DrawText(dl, row.Cue!.Text, start + new Vector2(left, 21) * k, 13 * k, accent);
            dl.PopClipRect();
        }
        dl.PopClipRect();
        if (edit) DrawChrome(dl, Loc.T("raid.timeline"), pos, size, false, false, false, false);
    }
}
