using System.Text.Json.Serialization;

namespace Remembar.Strip;

/// <summary>A rectangle in physical screen pixels.</summary>
public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;

    public int OverlapArea(ScreenRect other)
    {
        int w = Math.Min(Right, other.Right) - Math.Max(X, other.X);
        int h = Math.Min(Bottom, other.Bottom) - Math.Max(Y, other.Y);
        return w > 0 && h > 0 ? w * h : 0;
    }
}

/// <summary>One monitor as the strip needs it: its full bounds, its working area (minus the taskbar), its DPI
/// scale, and whether it's the primary.</summary>
public readonly record struct ScreenInfo(ScreenRect Bounds, ScreenRect WorkingArea, double Scaling, bool IsPrimary);

/// <summary>The screen edge the strip hugs. On the left and right it stands upright; on the top and bottom it lies
/// flat.</summary>
public enum StripEdge { Left, Right, Top, Bottom }

/// <summary>Which end of its edge the strip's offset is measured from: the top (or, on a horizontal edge, the left),
/// or the bottom (right). The names written to settings are "Top"/"Bottom", as before horizontal edges existed.</summary>
public enum StripAnchor
{
    [JsonStringEnumMemberName("Top")] Start,
    [JsonStringEnumMemberName("Bottom")] End,
}

/// <summary>
/// Where the strip lives, stored in settings: an edge of a monitor, and a distance along that edge from whichever end
/// is nearer (in DIPs, so it survives a DPI change). The monitor is remembered by its bounds; when that exact monitor is
/// gone, the strip goes to the one that overlaps it most, else the primary (perch's placement rule).
/// </summary>
public sealed class StripPlacement
{
    public StripEdge Edge { get; set; } = StripEdge.Right;
    public StripAnchor Anchor { get; set; } = StripAnchor.Start;
    public double OffsetDip { get; set; }
    public int MonitorX { get; set; }
    public int MonitorY { get; set; }
    public int MonitorWidth { get; set; }
    public int MonitorHeight { get; set; }

    public ScreenRect Monitor => new(MonitorX, MonitorY, MonitorWidth, MonitorHeight);

    public static bool IsHorizontal(StripEdge edge) => edge is StripEdge.Top or StripEdge.Bottom;
}

/// <summary>
/// Pure geometry for the strip: resolving a stored placement to a pixel rectangle, and turning a drop back into a
/// placement. The strip has a long side (along its edge) and a short side (away from it); which of width/height each
/// becomes depends on the edge. No Avalonia, no Win32, so it's tested directly.
/// </summary>
public static class StripLayout
{
    /// <summary>The default spot when nothing is stored: the primary monitor's right edge, 30% of the way down.</summary>
    public const double DefaultStartFraction = 0.3;

    /// <summary>The screen and pixel rectangle for a strip at <paramref name="placement"/> (null: the default), always
    /// inside the chosen screen's working area.</summary>
    /// <remarks>When its monitor has gone (unplugged, or rearranged so nothing overlaps where it was), the strip comes
    /// back by the shortest path: onto the nearest screen, on the same edge, as close along it as it can get to where it
    /// was, rather than jumping to the primary's default spot.</remarks>
    public static (ScreenInfo Screen, int X, int Y, int Width, int Height) Resolve(
        StripPlacement? placement, IReadOnlyList<ScreenInfo> screens, double longDip, double shortDip)
    {
        if (screens.Count == 0) return (default, 0, 0, 0, 0);
        ScreenInfo screen = placement is null ? Primary(screens) : PickScreen(placement.Monitor, screens);
        ScreenRect wa = screen.WorkingArea;
        StripEdge edge = placement?.Edge ?? StripEdge.Right;
        bool flat = StripPlacement.IsHorizontal(edge);
        int lengthPx = (int)Math.Round(longDip * screen.Scaling);
        int depthPx = (int)Math.Round(shortDip * screen.Scaling);
        (int w, int h) = flat ? (lengthPx, depthPx) : (depthPx, lengthPx);

        // Along the edge: from the start (top/left) or the end (bottom/right), clamped onto the working area.
        int alongStart = flat ? wa.X : wa.Y;
        int alongSpan = flat ? wa.Width : wa.Height;
        bool lost = placement is not null && screen.Bounds != placement.Monitor && screen.Bounds.OverlapArea(placement.Monitor) == 0;
        int along = placement is null
            ? alongStart + (int)Math.Round((alongSpan - lengthPx) * DefaultStartFraction)
            : lost
                ? WasAlong(placement, flat, lengthPx, screen.Scaling)
                : placement.Anchor == StripAnchor.Start
                    ? alongStart + (int)Math.Round(placement.OffsetDip * screen.Scaling)
                    : alongStart + alongSpan - lengthPx - (int)Math.Round(placement.OffsetDip * screen.Scaling);
        along = Math.Clamp(along, alongStart, Math.Max(alongStart, alongStart + alongSpan - lengthPx));

        return edge switch
        {
            StripEdge.Left => (screen, wa.X, along, w, h),
            StripEdge.Right => (screen, wa.Right - w, along, w, h),
            StripEdge.Top => (screen, along, wa.Y, w, h),
            _ => (screen, along, wa.Bottom - h, w, h),
        };
    }

    /// <summary>
    /// The placement for a strip dropped with the pointer at (<paramref name="pointerX"/>, <paramref name="pointerY"/>):
    /// the monitor under the pointer, the edge of its working area nearest the pointer, and the strip centred on the
    /// pointer along that edge, measured from whichever end is nearer.
    /// </summary>
    public static StripPlacement FromDrop(int pointerX, int pointerY, Func<StripEdge, double> longDip, IReadOnlyList<ScreenInfo> screens)
    {
        ScreenInfo screen = screens.FirstOrDefault(s => s.Bounds.Contains(pointerX, pointerY));
        if (screen == default) screen = Primary(screens);
        ScreenRect wa = screen.WorkingArea;

        int toLeft = Math.Abs(pointerX - wa.X), toRight = Math.Abs(wa.Right - pointerX);
        int toTop = Math.Abs(pointerY - wa.Y), toBottom = Math.Abs(wa.Bottom - pointerY);
        int nearest = Math.Min(Math.Min(toLeft, toRight), Math.Min(toTop, toBottom));
        StripEdge edge = nearest == toRight ? StripEdge.Right
                       : nearest == toLeft ? StripEdge.Left
                       : nearest == toTop ? StripEdge.Top
                       : StripEdge.Bottom;

        bool flat = StripPlacement.IsHorizontal(edge);
        int lengthPx = (int)Math.Round(longDip(edge) * screen.Scaling);
        int alongStart = flat ? wa.X : wa.Y;
        int alongSpan = flat ? wa.Width : wa.Height;
        int along = Math.Clamp((flat ? pointerX : pointerY) - lengthPx / 2, alongStart, Math.Max(alongStart, alongStart + alongSpan - lengthPx));

        int fromStart = along - alongStart;
        int fromEnd = alongStart + alongSpan - (along + lengthPx);
        bool start = fromStart <= fromEnd;
        return new StripPlacement
        {
            Edge = edge,
            Anchor = start ? StripAnchor.Start : StripAnchor.End,
            OffsetDip = Math.Round((start ? fromStart : fromEnd) / screen.Scaling, 1),
            MonitorX = screen.Bounds.X,
            MonitorY = screen.Bounds.Y,
            MonitorWidth = screen.Bounds.Width,
            MonitorHeight = screen.Bounds.Height,
        };
    }

    // Where along its edge the strip started on the monitor it was on (that monitor's bounds standing in for its working
    // area, which is no longer known), in screen pixels.
    private static int WasAlong(StripPlacement p, bool flat, int lengthPx, double scaling)
    {
        int start = flat ? p.MonitorX : p.MonitorY;
        int span = flat ? p.MonitorWidth : p.MonitorHeight;
        int offset = (int)Math.Round(p.OffsetDip * scaling);
        return p.Anchor == StripAnchor.Start ? start + offset : start + span - lengthPx - offset;
    }

    /// <summary>
    /// <paramref name="window"/> moved the least distance that puts it wholly inside <paramref name="area"/> (unchanged
    /// when it's already in). The last word on placement: a window whose real size came out different from the sums
    /// (Windows rescales it on a monitor of another DPI) is nudged back into reach rather than left hanging off an edge.
    /// </summary>
    public static ScreenRect KeepInside(ScreenRect window, ScreenRect area)
    {
        int x = Math.Clamp(window.X, area.X, Math.Max(area.X, area.Right - window.Width));
        int y = Math.Clamp(window.Y, area.Y, Math.Max(area.Y, area.Bottom - window.Height));
        return window with { X = x, Y = y };
    }

    /// <summary>
    /// Where a strip being dragged would land if dropped now: exactly what <see cref="FromDrop"/> then
    /// <see cref="Resolve"/> give, so the preview can't disagree with the drop.
    /// </summary>
    public static (StripPlacement Placement, ScreenInfo Screen, ScreenRect Rect) Preview(
        int pointerX, int pointerY, Func<StripEdge, double> longDip, double shortDip, IReadOnlyList<ScreenInfo> screens)
    {
        StripPlacement placement = FromDrop(pointerX, pointerY, longDip, screens);
        (ScreenInfo screen, int x, int y, int w, int h) = Resolve(placement, screens, longDip(placement.Edge), shortDip);
        return (placement, screen, new ScreenRect(x, y, w, h));
    }

    /// <summary>A band <paramref name="thicknessPx"/> deep along the whole of <paramref name="edge"/> of the screen's
    /// working area: the drag preview's "this edge" highlight.</summary>
    public static ScreenRect EdgeBand(ScreenInfo screen, StripEdge edge, int thicknessPx)
    {
        ScreenRect wa = screen.WorkingArea;
        int t = Math.Max(1, thicknessPx);
        return edge switch
        {
            StripEdge.Left => new ScreenRect(wa.X, wa.Y, t, wa.Height),
            StripEdge.Right => new ScreenRect(wa.Right - t, wa.Y, t, wa.Height),
            StripEdge.Top => new ScreenRect(wa.X, wa.Y, wa.Width, t),
            _ => new ScreenRect(wa.X, wa.Bottom - t, wa.Width, t),
        };
    }

    /// <summary>The monitor with exactly these bounds, else the one overlapping them most, else the nearest (the shortest
    /// way back for a strip whose monitor has gone).</summary>
    public static ScreenInfo PickScreen(ScreenRect monitor, IReadOnlyList<ScreenInfo> screens)
    {
        foreach (ScreenInfo s in screens) if (s.Bounds == monitor) return s;
        ScreenInfo best = default;
        int bestArea = 0;
        foreach (ScreenInfo s in screens)
        {
            int area = s.Bounds.OverlapArea(monitor);
            if (area > bestArea) { best = s; bestArea = area; }
        }
        if (bestArea > 0) return best;
        // Nothing overlaps: the screen closest to where the monitor was, the primary winning a tie.
        return screens.OrderBy(s => Gap(s.Bounds, monitor)).ThenBy(s => s.IsPrimary ? 0 : 1).First();
    }

    // The straight-line gap between two rectangles (0 when they touch or overlap), squared: only compared.
    private static long Gap(ScreenRect a, ScreenRect b)
    {
        long dx = Math.Max(0, Math.Max(a.X - b.Right, b.X - a.Right));
        long dy = Math.Max(0, Math.Max(a.Y - b.Bottom, b.Y - a.Bottom));
        return dx * dx + dy * dy;
    }

    private static ScreenInfo Primary(IReadOnlyList<ScreenInfo> screens) =>
        screens.FirstOrDefault(s => s.IsPrimary) is { Bounds.Width: > 0 } p ? p : screens[0];
}
