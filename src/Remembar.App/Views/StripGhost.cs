using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Remembar.Strip;

namespace Remembar.App.Views;

/// <summary>
/// The drag preview, one window lying along the edge the strip will join: a thin accent line down that whole edge,
/// and a translucent accent outline exactly where (and which way up) the strip will sit if dropped now. A no-activate
/// tool window the controller moves as the pointer does; it takes no clicks (the strip holds the pointer while dragged).
/// </summary>
/// <remarks>One window, the strip's depth deep, rather than a separate hairline window for the edge: a window only a
/// few pixels thick isn't something Windows reliably draws at that size.</remarks>
internal sealed class StripGhost : Window
{
    private const double LineDip = 3;

    private readonly Canvas _canvas = new();
    private readonly Border _line;
    private readonly Border _fill;
    private readonly Border _outline;

    public StripGhost()
    {
        Title = "Remembar strip preview";
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        IsHitTestVisible = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        IBrush accent = Ui.Brush(ThemeTokens.Accent);
        _line = new Border { Background = accent, Opacity = 0.7, CornerRadius = new CornerRadius(1.5) };
        // Two layers for the outline, so the fill can be faint while its edge stays crisp.
        _fill = new Border { Background = accent, Opacity = 0.22 };
        _outline = new Border { BorderBrush = accent, BorderThickness = new Thickness(2) };
        _canvas.Children.Add(_line);
        _canvas.Children.Add(_fill);
        _canvas.Children.Add(_outline);
        Content = _canvas;
    }

    /// <summary>
    /// Lies along <paramref name="track"/> (the whole edge, the strip's depth deep) and draws the strip's outline at
    /// <paramref name="strip"/> inside it, shaped for <paramref name="edge"/>. Physical pixels on a screen at
    /// <paramref name="scaling"/>.
    /// </summary>
    public void Place(ScreenRect track, ScreenRect strip, double scaling, StripEdge edge)
    {
        Position = new PixelPoint(track.X, track.Y);
        double w = track.Width / scaling, h = track.Height / scaling;
        Width = w;
        Height = h;
        _canvas.Width = w;
        _canvas.Height = h;

        // The edge line, on the screen-edge side of the track.
        (double lx, double ly, double lw, double lh) = edge switch
        {
            StripEdge.Left => (0d, 0d, LineDip, h),
            StripEdge.Right => (w - LineDip, 0d, LineDip, h),
            StripEdge.Top => (0d, 0d, w, LineDip),
            _ => (0d, h - LineDip, w, LineDip),
        };
        Set(_line, lx, ly, lw, lh);

        CornerRadius radius = edge switch
        {
            StripEdge.Right => new CornerRadius(10, 0, 0, 10),
            StripEdge.Left => new CornerRadius(0, 10, 10, 0),
            StripEdge.Top => new CornerRadius(0, 0, 10, 10),
            _ => new CornerRadius(10, 10, 0, 0),
        };
        double sx = (strip.X - track.X) / scaling, sy = (strip.Y - track.Y) / scaling;
        double sw = strip.Width / scaling, sh = strip.Height / scaling;
        _fill.CornerRadius = radius;
        _outline.CornerRadius = radius;
        Set(_fill, sx, sy, sw, sh);
        Set(_outline, sx, sy, sw, sh);
    }

    private static void Set(Control c, double x, double y, double w, double h)
    {
        Canvas.SetLeft(c, x);
        Canvas.SetTop(c, y);
        c.Width = Math.Max(0, w);
        c.Height = Math.Max(0, h);
    }
}
