using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Remembar.Strip;

namespace Remembar.App.Views;

/// <summary>
/// The drag preview's two pieces: <see cref="Outline"/>, a translucent accent shape exactly where (and which way up) the
/// strip will sit if dropped now, and <see cref="Band"/>, a thin accent line along the whole edge it will join. Both are
/// no-activate tool windows the controller moves as the pointer does; neither takes a click (the strip holds the
/// pointer while it's dragged).
/// </summary>
internal sealed class StripGhost : Window
{
    private readonly Border _fill;
    private readonly Border _line;
    private readonly bool _outline;

    private StripGhost(bool outline)
    {
        _outline = outline;
        Title = outline ? "Remembar strip preview" : "Remembar edge preview";
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        IsHitTestVisible = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        // Two layers, so the fill can be faint while the outline stays crisp.
        _fill = new Border { Background = Ui.Brush(ThemeTokens.Accent), Opacity = outline ? 0.22 : 0.85 };
        _line = new Border
        {
            BorderBrush = Ui.Brush(ThemeTokens.Accent),
            BorderThickness = outline ? new Thickness(2) : new Thickness(0),
        };
        Content = new Panel { Children = { _fill, _line } };
    }

    /// <summary>The strip-shaped preview.</summary>
    public static StripGhost Outline() => new(outline: true);

    /// <summary>The edge highlight.</summary>
    public static StripGhost Band() => new(outline: false);

    /// <summary>Moves to <paramref name="rect"/> (physical pixels on a screen at <paramref name="scaling"/>), shaped for
    /// <paramref name="edge"/>: the outline rounds its inner corners like the strip does.</summary>
    public void Place(ScreenRect rect, double scaling, StripEdge edge)
    {
        Position = new PixelPoint(rect.X, rect.Y);
        Width = rect.Width / scaling;
        Height = rect.Height / scaling;
        CornerRadius radius = !_outline ? new CornerRadius(1.5) : edge switch
        {
            StripEdge.Right => new CornerRadius(10, 0, 0, 10),
            StripEdge.Left => new CornerRadius(0, 10, 10, 0),
            StripEdge.Top => new CornerRadius(0, 0, 10, 10),
            _ => new CornerRadius(10, 10, 0, 0),
        };
        _fill.CornerRadius = radius;
        _line.CornerRadius = radius;
    }
}
