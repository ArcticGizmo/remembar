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
/// The strip: a slim bar on a screen edge with three counters, each an icon and a count: overdue (alarm clock), coming
/// up (calendar) and later (inbox), the same icons as the bucket headings in quick add and the task list. Then a
/// divider and a pencil, which opens the Remembar window. It stands upright on the left and right edges and lies flat
/// on the top and bottom ones.
/// </summary>
/// <remarks>
/// A click on the counters opens quick add; the pencil opens the window; a right-click opens its menu; a drag from
/// anywhere moves it (it snaps to the nearest edge on drop). It never takes focus and shows on every virtual desktop
/// (a no-activate tool window; see <see cref="Remembar.Platform.IWindowChrome"/>). <see cref="Services.StripController"/>
/// places it.
/// </remarks>
internal sealed class StripWindow : Window
{
    /// <summary>The thickness away from the edge, either way up.</summary>
    public const double ShortDip = 34;

    private const double Pad = 6;
    private const double CounterUpright = 40;   // a counter's length along an upright strip (icon over count)
    private const double CounterFlat = 52;      // and along a flat one (icon beside count)
    private const double PencilLength = 30;
    private const int DragThresholdPx = 4;

    /// <summary>The strip's length along its edge.</summary>
    public static double LongDip(StripEdge edge) =>
        Pad * 2 + 3 * (StripPlacement.IsHorizontal(edge) ? CounterFlat : CounterUpright) + 1 + PencilLength;

    private static readonly TodoBucket[] Order = [TodoBucket.Overdue, TodoBucket.Upcoming, TodoBucket.Other];

    private readonly Border _frame;
    private readonly (Border Row, PathIcon Icon, Border Pill, TextBlock Count)[] _rows = new (Border, PathIcon, Border, TextBlock)[3];
    private Border _edit = new();
    private BucketCounts _counts;
    private StripEdge _edge = (StripEdge)(-1);

    private bool _pressed, _dragging, _pressedOnEdit;
    private PixelPoint _pressScreen, _pressWindow;

    public event Action? Clicked;
    public event Action? EditRequested;
    public event Action<Control>? MenuRequested;
    public event Action? DragStarted;

    /// <summary>A drag ended, with the pointer's screen position.</summary>
    public event Action<PixelPoint>? Dropped;

    public StripWindow()
    {
        Title = "Remembar strip";
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        _frame = new Border
        {
            Background = Ui.Brush(ThemeTokens.Overlay),
            BorderBrush = Ui.Brush(ThemeTokens.Border),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        Content = _frame;
        SetEdge(StripEdge.Right);

        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
    }

    /// <summary>Lays the strip out for <paramref name="edge"/>: upright or flat, with the inner corners rounded and no
    /// border on the screen-edge side.</summary>
    public void SetEdge(StripEdge edge)
    {
        if (edge == _edge) return;
        _edge = edge;
        bool flat = StripPlacement.IsHorizontal(edge);
        Width = flat ? LongDip(edge) : ShortDip;
        Height = flat ? ShortDip : LongDip(edge);

        _frame.CornerRadius = edge switch
        {
            StripEdge.Right => new CornerRadius(10, 0, 0, 10),
            StripEdge.Left => new CornerRadius(0, 10, 10, 0),
            StripEdge.Top => new CornerRadius(0, 0, 10, 10),
            _ => new CornerRadius(10, 10, 0, 0),
        };
        _frame.BorderThickness = edge switch
        {
            StripEdge.Right => new Thickness(1, 1, 0, 1),
            StripEdge.Left => new Thickness(0, 1, 1, 1),
            StripEdge.Top => new Thickness(1, 0, 1, 1),
            _ => new Thickness(1, 1, 1, 0),
        };
        _frame.Child = Build(flat);
        SetCounts(_counts);
    }

    private Control Build(bool flat)
    {
        Orientation along = flat ? Orientation.Horizontal : Orientation.Vertical;
        var stack = new StackPanel { Orientation = along, Margin = flat ? new Thickness(Pad, 0) : new Thickness(0, Pad) };
        for (int i = 0; i < 3; i++)
        {
            (string iconPath, _, string token) = Ui.Bucket(Order[i]);
            PathIcon icon = Ui.Icon(iconPath, 13, token);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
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
                Height = 17,
                CornerRadius = new CornerRadius(8.5),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = count,
            };
            var row = new Border
            {
                Width = flat ? CounterFlat : double.NaN,
                Height = flat ? double.NaN : CounterUpright,
                Background = Brushes.Transparent, // so the whole counter takes the tooltip, not just its ink
                Child = new StackPanel
                {
                    Orientation = along,
                    Spacing = flat ? 4 : 3,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { icon, pill },
                },
            };
            _rows[i] = (row, icon, pill, count);
            stack.Children.Add(row);
        }

        stack.Children.Add(new Border
        {
            Width = flat ? 1 : double.NaN,
            Height = flat ? double.NaN : 1,
            Margin = flat ? new Thickness(0, 7) : new Thickness(7, 0),
            Background = Ui.Brush(ThemeTokens.Separator),
        });

        _edit = new Border
        {
            Width = flat ? PencilLength : double.NaN,
            Height = flat ? double.NaN : PencilLength,
            Margin = flat ? new Thickness(0, 4) : new Thickness(4, 0),
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            Child = Ui.Icon(Icons.Edit, 14, ThemeTokens.TextMuted),
        };
        ToolTip.SetTip(_edit, "Open Remembar to edit your tasks");
        Border edit = _edit;
        edit.PointerEntered += (_, _) => edit.Background = Ui.Brush(ThemeTokens.SurfaceRaisedHover);
        edit.PointerExited += (_, _) => edit.Background = Brushes.Transparent;
        stack.Children.Add(edit);
        return stack;
    }

    public void SetCounts(BucketCounts c)
    {
        _counts = c;
        int[] values = [c.Overdue, c.Upcoming, c.Other];
        for (int i = 0; i < 3; i++)
        {
            (Border row, PathIcon icon, Border pill, TextBlock count) = _rows[i];
            (_, string label, string token) = Ui.Bucket(Order[i]);
            int n = values[i];
            count.Text = n > 99 ? "99+" : n.ToString();

            // Overdue and coming up fill their pill in their colour when there's something in them; at zero the whole
            // counter goes quiet (faint icon, faint "0") rather than shouting. Later is never alarming.
            bool coloured = i < 2 && n > 0;
            pill.Background = coloured ? Ui.Brush(token) : i == 2 && n > 0 ? Ui.Brush(ThemeTokens.SurfaceSunken) : Brushes.Transparent;
            count.Foreground = coloured ? Ui.Brush(ThemeTokens.OnAccent) : Ui.Brush(n > 0 ? ThemeTokens.TextPrimary : ThemeTokens.TextFaint);
            icon.Foreground = Ui.Brush(n > 0 ? token : ThemeTokens.TextFaint);
            ToolTip.SetTip(row, $"{n} {label.ToLowerInvariant()}\nClick for quick add · drag to move · right-click for more");
        }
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
        _pressedOnEdit = _edit.IsPointerOver;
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
        if (!_dragging)
        {
            if (Math.Abs(dx) + Math.Abs(dy) < DragThresholdPx) return;
            _dragging = true;
            DragStarted?.Invoke();
        }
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
            Dropped?.Invoke(this.PointToScreen(e.GetPosition(this)));
        }
        else if (_pressedOnEdit) EditRequested?.Invoke();
        else Clicked?.Invoke();
    }
}
