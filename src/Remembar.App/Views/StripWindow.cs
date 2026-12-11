using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Remembar.Strip;
using Remembar.Todos;

namespace Remembar.App.Views;

/// <summary>
/// The strip: a narrow pill on a screen edge with three stacked counters (overdue, coming up, later). A click opens
/// the quick-add palette beside it, a right-click opens its menu, and a drag moves it (along its edge, onto the other
/// edge, or onto another monitor). It never takes focus and shows on every virtual desktop (a no-activate tool
/// window; see <see cref="Remembar.Platform.IWindowChrome"/>). <see cref="Services.StripController"/> places it.
/// </summary>
internal sealed class StripWindow : Window
{
    public const double WidthDip = 34;
    private const double RowHeight = 26;
    private const double Pad = 6;
    public const double HeightDip = Pad * 2 + RowHeight * 3;
    private const int DragThresholdPx = 4;

    private readonly Border _frame;
    private readonly (Border Pill, TextBlock Count)[] _rows = new (Border, TextBlock)[3];

    private bool _pressed, _dragging;
    private PixelPoint _pressScreen, _pressWindow;

    /// <summary>A left click that wasn't a drag.</summary>
    public event Action? Clicked;

    /// <summary>A right click, with the control to anchor a menu to.</summary>
    public event Action<Control>? MenuRequested;

    /// <summary>A drag ended: the pointer's screen position and the window's top edge.</summary>
    public event Action<PixelPoint, int>? Dropped;

    public StripWindow()
    {
        Title = "Remembar strip";
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = WidthDip;
        Height = HeightDip;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        var stack = new StackPanel { Margin = new Thickness(0, Pad) };
        string[] tokens = [ThemeTokens.Danger, ThemeTokens.Warning, ThemeTokens.SurfaceSunken];
        for (int i = 0; i < 3; i++)
        {
            var count = new TextBlock
            {
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var pill = new Border
            {
                Width = 24,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = count,
                Tag = tokens[i],
            };
            _rows[i] = (pill, count);
            stack.Children.Add(new Border { Height = RowHeight, Child = pill });
        }

        _frame = new Border
        {
            Background = Ui.Brush(ThemeTokens.Overlay),
            BorderBrush = Ui.Brush(ThemeTokens.Border),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = stack,
        };
        Content = _frame;
        SetEdge(StripEdge.Right);
        SetCounts(new BucketCounts(0, 0, 0));

        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
    }

    /// <summary>Rounds the inner corners and drops the border on the screen-edge side.</summary>
    public void SetEdge(StripEdge edge)
    {
        _frame.CornerRadius = edge == StripEdge.Right ? new CornerRadius(10, 0, 0, 10) : new CornerRadius(0, 10, 10, 0);
        _frame.BorderThickness = edge == StripEdge.Right ? new Thickness(1, 1, 0, 1) : new Thickness(0, 1, 1, 1);
    }

    public void SetCounts(BucketCounts c)
    {
        int[] values = [c.Overdue, c.Upcoming, c.Other];
        for (int i = 0; i < 3; i++)
        {
            (Border pill, TextBlock count) = _rows[i];
            int n = values[i];
            count.Text = n > 99 ? "99+" : n.ToString();
            bool coloured = i < 2 && n > 0; // an empty overdue/coming-up pill goes quiet rather than shouting "0"
            pill.Background = coloured ? Ui.Brush((string)pill.Tag!) : i == 2 && n > 0 ? Ui.Brush(ThemeTokens.SurfaceSunken) : Brushes.Transparent;
            count.Foreground = coloured ? Ui.Brush(ThemeTokens.OnAccent) : Ui.Brush(n > 0 ? ThemeTokens.TextPrimary : ThemeTokens.TextFaint);
        }
        ToolTip.SetTip(_frame, c.Total == 0
            ? "Nothing outstanding\nClick to add · drag to move"
            : $"{c.Overdue} overdue · {c.Upcoming} coming up · {c.Other} later\nClick to add · drag to move");
    }

    // ── Click vs drag ─────────────────────────────────────────────────────────────────────────────────────

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        PointerPointProperties props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed)
        {
            e.Handled = true;
            MenuRequested?.Invoke(_frame);
            return;
        }
        if (!props.IsLeftButtonPressed) return;
        _pressed = true;
        _dragging = false;
        _pressScreen = this.PointToScreen(e.GetPosition(this));
        _pressWindow = Position;
        e.Pointer.Capture(_frame);
        e.Handled = true;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (!_pressed) return;
        PixelPoint now = this.PointToScreen(e.GetPosition(this));
        int dx = now.X - _pressScreen.X, dy = now.Y - _pressScreen.Y;
        if (!_dragging && Math.Abs(dx) + Math.Abs(dy) < DragThresholdPx) return;
        _dragging = true;
        Position = new PixelPoint(_pressWindow.X + dx, _pressWindow.Y + dy);
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_pressed) return;
        _pressed = false;
        e.Pointer.Capture(null);
        if (_dragging)
        {
            _dragging = false;
            Dropped?.Invoke(this.PointToScreen(e.GetPosition(this)), Position.Y);
        }
        else Clicked?.Invoke();
    }
}
