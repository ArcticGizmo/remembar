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
/// The strip: a narrow pill on a screen edge with three stacked counters, each an icon over a count: overdue (alarm
/// clock), coming up (calendar) and later (inbox), the same icons as the bucket headings in the palette and the list.
/// A click on the counters opens the quick-add palette beside it; the pencil at the foot opens the Remembar window with
/// the most pressing item in the editor. A right-click opens its menu, and a drag (from anywhere on it) moves it (along its edge,
/// onto the other edge, or onto another monitor). It never takes focus and shows on every virtual desktop (a
/// no-activate tool window; see <see cref="Remembar.Platform.IWindowChrome"/>). <see cref="Services.StripController"/>
/// places it.
/// </summary>
internal sealed class StripWindow : Window
{
    public const double WidthDip = 34;
    private const double RowHeight = 40;
    private const double Pad = 6;
    private const double EditHeight = 30;
    public const double HeightDip = Pad * 2 + RowHeight * 3 + 1 + EditHeight; // + the divider above the pencil
    private const int DragThresholdPx = 4;

    private static readonly TodoBucket[] Order = [TodoBucket.Overdue, TodoBucket.Upcoming, TodoBucket.Other];

    private readonly Border _frame;
    private readonly (Border Row, PathIcon Icon, Border Pill, TextBlock Count)[] _rows = new (Border, PathIcon, Border, TextBlock)[3];

    private readonly Border _edit;
    private bool _pressed, _dragging, _pressedOnEdit;
    private PixelPoint _pressScreen, _pressWindow;

    /// <summary>A left click that wasn't a drag.</summary>
    public event Action? Clicked;

    /// <summary>A click (not a drag) on the pencil at the foot.</summary>
    public event Action? EditRequested;

    /// <summary>A right click, with the control to anchor a menu to.</summary>
    public event Action<Control>? MenuRequested;

    /// <summary>The pointer moved far enough that this is a drag, not a click.</summary>
    public event Action? DragStarted;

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
        for (int i = 0; i < 3; i++)
        {
            (string iconPath, _, string token) = Ui.Bucket(Order[i]);
            PathIcon icon = Ui.Icon(iconPath, 13, token);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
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
                Child = count,
            };
            var row = new Border
            {
                Height = RowHeight,
                Background = Brushes.Transparent, // so the whole row takes the tooltip, not just its ink
                Child = new StackPanel
                {
                    Spacing = 3,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { icon, pill },
                },
            };
            _rows[i] = (row, icon, pill, count);
            stack.Children.Add(row);
        }

        stack.Children.Add(new Border { Height = 1, Margin = new Thickness(7, 0), Background = Ui.Brush(ThemeTokens.Separator) });
        _edit = new Border
        {
            Height = EditHeight,
            Margin = new Thickness(4, 0),
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            Child = Ui.Icon(Icons.Edit, 14, ThemeTokens.TextMuted),
        };
        ToolTip.SetTip(_edit, "Open Remembar to edit your to-dos");
        _edit.PointerEntered += (_, _) => _edit.Background = Ui.Brush(ThemeTokens.SurfaceRaisedHover);
        _edit.PointerExited += (_, _) => _edit.Background = Brushes.Transparent;
        stack.Children.Add(_edit);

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
            (Border row, PathIcon icon, Border pill, TextBlock count) = _rows[i];
            (_, string label, string token) = Ui.Bucket(Order[i]);
            int n = values[i];
            count.Text = n > 99 ? "99+" : n.ToString();

            // Overdue and coming up fill their pill in their colour when there's something in them; at zero the
            // whole row goes quiet (faint icon, faint "0") rather than shouting. Later is never alarming.
            bool coloured = i < 2 && n > 0;
            pill.Background = coloured ? Ui.Brush(token) : i == 2 && n > 0 ? Ui.Brush(ThemeTokens.SurfaceSunken) : Brushes.Transparent;
            count.Foreground = coloured ? Ui.Brush(ThemeTokens.OnAccent) : Ui.Brush(n > 0 ? ThemeTokens.TextPrimary : ThemeTokens.TextFaint);
            icon.Foreground = Ui.Brush(n > 0 ? token : ThemeTokens.TextFaint);
            ToolTip.SetTip(row, $"{n} {label.ToLowerInvariant()}\nClick to add · drag to move · right-click for more");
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
            ToolTip.SetIsOpen(this, false);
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
            Dropped?.Invoke(this.PointToScreen(e.GetPosition(this)), Position.Y);
        }
        else if (_pressedOnEdit) EditRequested?.Invoke();
        else Clicked?.Invoke();
    }
}
