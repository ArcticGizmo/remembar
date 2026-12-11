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

public enum StripEdge { Left, Right }

public enum StripAnchor { Top, Bottom }

/// <summary>
/// Where the strip lives, stored in settings: an edge of a monitor, and a distance from the nearer of that monitor's
/// top or bottom (in DIPs, so it survives a DPI change). The monitor is remembered by its bounds; when that exact
/// monitor is gone, the strip goes to the one that overlaps it most, else the primary (perch's placement rule).
/// </summary>
public sealed class StripPlacement
{
    public StripEdge Edge { get; set; } = StripEdge.Right;
    public StripAnchor Anchor { get; set; } = StripAnchor.Top;
    public double OffsetDip { get; set; }
    public int MonitorX { get; set; }
    public int MonitorY { get; set; }
    public int MonitorWidth { get; set; }
    public int MonitorHeight { get; set; }

    public ScreenRect Monitor => new(MonitorX, MonitorY, MonitorWidth, MonitorHeight);
}

/// <summary>Pure geometry for the strip: resolving a stored placement to a pixel position, and turning a drop
/// back into a placement. No Avalonia, no Win32, so it's tested directly.</summary>
public static class StripLayout
{
    /// <summary>The default spot when nothing is stored: the primary monitor's right edge, 30% of the way down.</summary>
    public const double DefaultTopFraction = 0.3;

    /// <summary>
    /// The screen and top-left pixel position for a strip of <paramref name="widthDip"/> × <paramref name="heightDip"/>
    /// at <paramref name="placement"/> (null: the default). Always inside the chosen screen's working area.
    /// </summary>
    public static (ScreenInfo Screen, int X, int Y) Resolve(StripPlacement? placement, IReadOnlyList<ScreenInfo> screens,
                                                             double widthDip, double heightDip)
    {
        if (screens.Count == 0) return (default, 0, 0);
        ScreenInfo screen = placement is null ? Primary(screens) : PickScreen(placement.Monitor, screens);
        ScreenRect wa = screen.WorkingArea;
        int w = (int)Math.Round(widthDip * screen.Scaling);
        int h = (int)Math.Round(heightDip * screen.Scaling);

        StripEdge edge = placement?.Edge ?? StripEdge.Right;
        int x = edge == StripEdge.Left ? wa.X : wa.Right - w;

        int y = placement is null
            ? wa.Y + (int)Math.Round((wa.Height - h) * DefaultTopFraction)
            : placement.Anchor == StripAnchor.Top
                ? wa.Y + (int)Math.Round(placement.OffsetDip * screen.Scaling)
                : wa.Bottom - h - (int)Math.Round(placement.OffsetDip * screen.Scaling);
        y = Math.Clamp(y, wa.Y, Math.Max(wa.Y, wa.Bottom - h));
        return (screen, x, y);
    }

    /// <summary>
    /// The placement for a strip dropped with its top at <paramref name="topY"/> while the pointer is at
    /// (<paramref name="pointerX"/>, <paramref name="pointerY"/>): the monitor under the pointer, the edge on the
    /// pointer's side of that monitor's centre, and the distance from whichever of its top or bottom is nearer.
    /// </summary>
    public static StripPlacement FromDrop(int pointerX, int pointerY, int topY, double heightDip, IReadOnlyList<ScreenInfo> screens)
    {
        ScreenInfo screen = screens.FirstOrDefault(s => s.Bounds.Contains(pointerX, pointerY));
        if (screen == default) screen = Primary(screens);
        ScreenRect wa = screen.WorkingArea;
        int h = (int)Math.Round(heightDip * screen.Scaling);
        int y = Math.Clamp(topY, wa.Y, Math.Max(wa.Y, wa.Bottom - h));

        int fromTop = y - wa.Y;
        int fromBottom = wa.Bottom - (y + h);
        bool top = fromTop <= fromBottom;
        return new StripPlacement
        {
            Edge = pointerX < wa.X + wa.Width / 2 ? StripEdge.Left : StripEdge.Right,
            Anchor = top ? StripAnchor.Top : StripAnchor.Bottom,
            OffsetDip = Math.Round((top ? fromTop : fromBottom) / screen.Scaling, 1),
            MonitorX = screen.Bounds.X,
            MonitorY = screen.Bounds.Y,
            MonitorWidth = screen.Bounds.Width,
            MonitorHeight = screen.Bounds.Height,
        };
    }

    /// <summary>The monitor with exactly these bounds, else the one overlapping them most, else the primary.</summary>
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
        return bestArea > 0 ? best : Primary(screens);
    }

    private static ScreenInfo Primary(IReadOnlyList<ScreenInfo> screens) =>
        screens.FirstOrDefault(s => s.IsPrimary) is { Bounds.Width: > 0 } p ? p : screens[0];
}
