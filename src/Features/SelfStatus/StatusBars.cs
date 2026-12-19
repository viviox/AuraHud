using System.Numerics;

namespace AuraHud;

public enum IconAspect { Fit, Square }
public enum IconSource { Auto, Action, Status }
public enum StatusFilter { All, Buff, Debuff }
public enum BarGrowth { Right, Left, Down, Up }
public enum StatusOrder { Applied, Shortest, Longest, Dispellable, Debuff }
public enum HoverKey { None, Ctrl, Shift, Alt }
public enum RowAlignment { Left, Center, Right }
public enum RowOrder { BuffsFirst, DebuffsFirst }

public sealed class StatusHover
{
    public bool Enabled = true;
    public HoverKey Modifier;
    public float Delay = 0.25f;
}

public sealed class StatusBarConfig
{
    public Guid Id = Guid.NewGuid();
    public string Name = "Status";
    public bool Enabled = true;
    public Vector2 Position = new(500, 300); // top left of the first slot, including left/up growth
    public PvpRequirement Area;
    public StatusFilter Filter;
    public bool SelfOnly;
    public bool HidePermanent;
    public bool HideFoodAndFc;
    public bool DispellableOnly;
    public List<uint> Whitelist = new();
    public List<uint> Blacklist = new();
    public BarGrowth Growth;
    public StatusOrder Order;
    public int PerLine = 10;
    public int Limit = 20;
    public float Size = 40;
    public float Spacing = 3;
    public IconAspect Aspect;
    public bool Stacks = true;
    public bool Timer = true;
    public bool HighlightDispel = true;
    public float BlinkSeconds = 4;
    public StatusHover Hover = new();
    public bool SplitRows;
    public RowOrder TopRow;
    public RowAlignment Alignment;
    public float RowGap = 8;
    public bool CollapseEmptyRows;
    public StatusOrder BuffOrder = StatusOrder.Shortest;
    public StatusOrder DebuffOrder = StatusOrder.Dispellable;
    public int BuffPerLine = 10, DebuffPerLine = 10;
    public int BuffLimit = 10, DebuffLimit = 10;

    public static StatusBarConfig StandardDual() => new()
    {
        SplitRows = true, HidePermanent = true, HideFoodAndFc = true,
    };

    public bool IsSplit() => SplitRows && Filter == StatusFilter.All;

    public bool Accepts(in StatusSample sample, uint playerId)
    {
        if (SelfOnly && sample.SourceId != playerId) return false;
        bool split = IsSplit();
        if (split && sample.Info.Category is not (1 or 2)) return false;
        if ((!split || sample.Info.Category == 1) &&
            (HidePermanent && sample.Permanent || HideFoodAndFc && sample.Info.FoodOrFc)) return false;
        if ((!split || sample.Info.Category == 2) && DispellableOnly && !sample.Info.Dispellable) return false;
        if (Filter == StatusFilter.Buff && sample.Info.Category != 1 ||
            Filter == StatusFilter.Debuff && sample.Info.Category != 2) return false;
        return !Blacklist.Contains(sample.Info.Id) && (Whitelist.Count == 0 || Whitelist.Contains(sample.Info.Id));
    }

    // Keep snapshots in Buff, Debuff order. Only the layout decides which block is on top.
    internal void Collect(List<StatusSample> statuses, uint playerId,
                          List<StatusSample> rows, List<StatusSample> debuffs)
    {
        rows.Clear();
        debuffs.Clear();
        bool split = IsSplit();
        foreach (var item in statuses)
        {
            if (!Accepts(item, playerId)) continue;
            if (split && item.Info.Category == 2) debuffs.Add(item);
            else rows.Add(item);
        }
        if (!split) { Arrange(rows); return; }
        SortAndLimit(rows, BuffOrder, BuffLimit);
        SortAndLimit(debuffs, DebuffOrder, DebuffLimit);
        rows.AddRange(debuffs);
    }

    public void Arrange(List<StatusSample> rows) => SortAndLimit(rows, Order, Limit);

    private static void SortAndLimit(List<StatusSample> rows, StatusOrder order, int limit)
    {
        rows.Sort(order switch
        {
            StatusOrder.Shortest => StatusSample.Shortest,
            StatusOrder.Longest => StatusSample.Longest,
            StatusOrder.Dispellable => StatusSample.DispelFirst,
            StatusOrder.Debuff => StatusSample.DebuffFirst,
            _ => StatusSample.Applied,
        });
        var count = Math.Clamp(limit, 1, 60);
        if (rows.Count > count) rows.RemoveRange(count, rows.Count - count);
    }
}

public sealed record StatusInfo(uint Id, string Name, uint Icon, byte Category, bool CanDispel, byte MaxStacks, string Description, bool Untimed = false, bool FoodOrFc = false)
{
    public bool Dispellable => Category == 2 && CanDispel;
}

public readonly record struct StatusSample(StatusInfo Info, uint SourceId, int Stacks, float Seconds, long Sequence)
{
    public bool Permanent => Seconds <= 0;
    public static int Applied(StatusSample a, StatusSample b) => a.Sequence.CompareTo(b.Sequence);
    private static int Tie(int primary, StatusSample a, StatusSample b) => primary == 0 ? Applied(a, b) : primary;
    public static int Shortest(StatusSample a, StatusSample b) =>
        Tie((a.Permanent ? float.PositiveInfinity : a.Seconds).CompareTo(b.Permanent ? float.PositiveInfinity : b.Seconds), a, b);
    public static int Longest(StatusSample a, StatusSample b) =>
        Tie((b.Permanent ? float.PositiveInfinity : b.Seconds).CompareTo(a.Permanent ? float.PositiveInfinity : a.Seconds), a, b);
    public static int DispelFirst(StatusSample a, StatusSample b) => Tie(b.Info.Dispellable.CompareTo(a.Info.Dispellable), a, b);
    public static int DebuffFirst(StatusSample a, StatusSample b) => Tie((b.Info.Category == 2).CompareTo(a.Info.Category == 2), a, b);
}

public readonly record struct BarGrid(StatusBarConfig Bar)
{
    public float Size => Math.Clamp(Bar.Size, 12, 128);
    private int Wrap => Math.Clamp(Bar.PerLine, 1, 60);
    private float Step => Size + Math.Clamp(Bar.Spacing, 0, 64);

    public Vector2 Offset(int index)
    {
        int across = index % Wrap, line = index / Wrap;
        Vector2 cell = Bar.Growth switch
        {
            BarGrowth.Left => new(-across, line),
            BarGrowth.Up => new(line, -across),
            BarGrowth.Down => new(line, across),
            _ => new(across, line),
        };
        return cell * Step;
    }

    public (Vector2 Origin, Vector2 Bounds) Extent(int count)
    {
        var edge = Offset(Math.Min(Wrap, count) - 1);
        var corner = Offset(count - 1);
        var min = Vector2.Min(Vector2.Zero, Vector2.Min(edge, corner));
        return (min, Vector2.Max(Vector2.Zero, Vector2.Max(edge, corner)) - min + new Vector2(Size));
    }
}

/// <summary>One coordinate system for the drag frame, preview, live artwork and hit tests.</summary>
internal readonly struct StatusLayout
{
    private readonly BarGrid grid;
    private readonly int buffs, debuffs, buffWrap, debuffWrap;
    private readonly float spacing, stride, align;
    public readonly Vector2 Origin, Bounds;
    public readonly float BuffY, DebuffY;
    public float Size => grid.Size;

    public StatusLayout(StatusBarConfig bar, IReadOnlyList<StatusSample> rows, float textHeight)
    {
        grid = new(bar);
        if (!bar.IsSplit())
        {
            (Origin, Bounds) = grid.Extent(rows.Count);
            return;
        }
        while (buffs < rows.Count && rows[buffs].Info.Category == 1) buffs++;
        debuffs = rows.Count - buffs;
        spacing = Math.Clamp(bar.Spacing, 0, 64);
        // A centered, aspect-fit icon never exceeds Size. Allow 2px before text and 1px for its shadow.
        stride = Size + spacing + (bar.Timer ? MathF.Ceiling(textHeight) + 3 : 0);
        align = bar.Alignment switch { RowAlignment.Center => .5f, RowAlignment.Right => 1f, _ => 0 };
        buffWrap = Math.Clamp(Math.Min(bar.BuffPerLine, bar.BuffLimit), 1, 60);
        debuffWrap = Math.Clamp(Math.Min(bar.DebuffPerLine, bar.DebuffLimit), 1, 60);
        // A fixed alignment frame prevents side-to-side jumps as statuses appear and expire.
        float width = Width(Math.Max(buffWrap, debuffWrap));
        float bh = Height(buffs, buffWrap, bar.CollapseEmptyRows);
        float dh = Height(debuffs, debuffWrap, bar.CollapseEmptyRows);
        float gap = bh > 0 && dh > 0 ? Math.Clamp(bar.RowGap, 0, 128) : 0;
        if (bar.TopRow == RowOrder.DebuffsFirst) BuffY = dh + gap;
        else DebuffY = bh + gap;
        Bounds = new(width, bh + gap + dh);
    }

    private float Width(int n) => n * Size + (n - 1) * spacing;

    private float Height(int count, int wrap, bool collapse)
    {
        if (count == 0 && collapse) return 0;
        return Math.Max(1, (count + wrap - 1) / wrap) * stride - spacing;
    }

    public Vector2 Offset(int index)
    {
        if (buffWrap == 0) return grid.Offset(index);
        bool buff = index < buffs;
        int local = buff ? index : index - buffs;
        int wrap = buff ? buffWrap : debuffWrap;
        int line = local / wrap;
        int length = Math.Min(wrap, (buff ? buffs : debuffs) - line * wrap);
        return new((Bounds.X - Width(length)) * align + local % wrap * (Size + spacing),
                   (buff ? BuffY : DebuffY) + line * stride);
    }
}

public static class IconGeometry
{
    public static (Vector2 Min, Vector2 Max) Rect(Vector2 origin, Vector2 slot, int width, int height, IconAspect aspect)
    {
        var size = Fit(slot, width, height, aspect);
        var min = origin + (slot - size) * .5f;
        return (min, min + size);
    }

    public static bool Contains(Vector2 min, Vector2 max, Vector2 mouse) =>
        mouse.X >= min.X && mouse.Y >= min.Y && mouse.X < max.X && mouse.Y < max.Y;

    public static Vector2 Fit(Vector2 slot, int width, int height, IconAspect aspect)
    {
        if (aspect == IconAspect.Square || width <= 0 || height <= 0) return slot;
        return new Vector2(width, height) * Math.Min(slot.X / width, slot.Y / height);
    }
}

/// <summary>Only uninterrupted hover over the same application can complete a delay.</summary>
internal sealed class HoverTimer
{
    private (Guid Owner, uint Id, uint Source, long Sequence)? current;
    private float start;
    private Vector2 anchor;

    public void Reset() => current = null;

    public bool Ready(Guid owner, in StatusSample item, Vector2 mouse, float time, float delay)
    {
        var key = (owner, item.Info.Id, item.SourceId, item.Sequence);
        if (current != key || Vector2.DistanceSquared(mouse, anchor) > 25f)
        {
            current = key;
            start = time;
            anchor = mouse;
        }
        return time - start >= delay;
    }
}
