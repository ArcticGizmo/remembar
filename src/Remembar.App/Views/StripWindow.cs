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
/// The strip: a slim bar on a screen edge. First a note with a pencil, which opens Notes with a new note, and a
/// divider; then three counters, each an icon and a count in one pill: overdue (alarm clock), coming up (calendar) and
/// later (inbox), the same icons as the bucket headings in quick add and the task list. Then a divider and a plus,
/// which opens quick add. The two buttons sit at opposite ends so a note is never mistaken for a task. It stands
/// upright on the left and right edges and lies flat on the top and bottom ones.
/// </summary>
/// <remarks>
/// A click anywhere but the buttons opens the Tasks window; the plus opens quick add, the note opens Notes; a right-click opens its menu; a drag
/// from anywhere moves it (a preview shows where it will snap, and it snaps to the nearest edge on drop). It never takes focus and shows on every virtual desktop
/// (a no-activate tool window; see <see cref="Remembar.Platform.IWindowChrome"/>). <see cref="Services.StripController"/>
/// places it.
/// </remarks>
internal sealed class StripWindow : Window
{
    /// <summary>The thickness away from the edge, either way up.</summary>
    public const double ShortDip = 34;

    private const double Pad = 6;
    private const double CounterUpright = 46;   // a counter's length along an upright strip (icon over count)
    private const double CounterFlat = 54;      // and along a flat one (icon beside count)
    private const double PlusLength = 22.5;  // three-quarters of the 30 it was; the note button is the same
    private const int DragThresholdPx = 4;

    /// <summary>The strip's length along its edge.</summary>
    public static double LongDip(StripEdge edge) =>
        Pad * 2 + PlusLength + 1 + 3 * (StripPlacement.IsHorizontal(edge) ? CounterFlat : CounterUpright) + 1 + PlusLength;

    private static readonly TodoBucket[] Order = [TodoBucket.Overdue, TodoBucket.Upcoming, TodoBucket.Other];

    private readonly Border _frame;
    private readonly (Border Row, PathIcon Icon, Border Pill, TextBlock Count)[] _rows = new (Border, PathIcon, Border, TextBlock)[3];
    private Border _add = new();
    private Border _note = new();
    private BucketCounts _counts;
    private StripEdge _edge = (StripEdge)(-1);

    private bool _pressed, _dragging, _pressedOnAdd, _pressedOnNote;
    private PixelPoint _pressScreen, _pressWindow;

    /// <summary>A click anywhere but the plus or the note.</summary>
    public event Action? Clicked;

    /// <summary>The plus.</summary>
    public event Action? AddRequested;

    /// <summary>The note button: a new note.</summary>
    public event Action? NoteRequested;
    public event Action<Control>? MenuRequested;
    public event Action? DragStarted;

    /// <summary>The pointer moved during a drag, to this screen position.</summary>
    public event Action<PixelPoint>? Dragging;

    /// <summary>A drag ended without a drop (the pointer was taken away mid-drag).</summary>
    public event Action? DragCancelled;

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
            BorderBrush = DevChrome.StripBorder ?? Ui.Brush(ThemeTokens.Border), // pink on a dev build
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        Content = _frame;
        SetEdge(StripEdge.Right);

        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
        // Lost mid-press (another window grabbed the pointer, a UAC prompt): never leave a drag, or its preview, hanging.
        _frame.PointerCaptureLost += (_, _) =>
        {
            if (!_pressed) return; // a normal release clears this first
            _pressed = false;
            ToolTip.SetServiceEnabled(_frame, true);
            if (_dragging)
            {
                _dragging = false;
                DragCancelled?.Invoke();
            }
        };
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
        double b = DevChrome.Active ? 2 : 1; // a dev build's pink border is thick enough to spot
        _frame.BorderThickness = edge switch
        {
            StripEdge.Right => new Thickness(b, b, 0, b),
            StripEdge.Left => new Thickness(0, b, b, b),
            StripEdge.Top => new Thickness(b, 0, b, b),
            _ => new Thickness(b, b, b, 0),
        };
        _frame.Child = Build(flat);
        SetCounts(_counts);
    }

    private Control Build(bool flat)
    {
        Orientation along = flat ? Orientation.Horizontal : Orientation.Vertical;
        var stack = new StackPanel { Orientation = along, Margin = flat ? new Thickness(Pad, 0) : new Thickness(0, Pad) };
        _note = EndButton(flat, Icons.NoteEdit, "New note");
        stack.Children.Add(_note);
        stack.Children.Add(Divider(flat));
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
            // One pill holds the icon and its count, so the colour says they belong together.
            var pill = new Border
            {
                MinWidth = flat ? 0 : 26,
                Padding = flat ? new Thickness(6, 2, 7, 2) : new Thickness(2, 5, 2, 4),
                CornerRadius = new CornerRadius(flat ? 9 : 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    Orientation = along,
                    Spacing = flat ? 4 : 2,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { icon, count },
                },
            };
            var row = new Border
            {
                Width = flat ? CounterFlat : double.NaN,
                Height = flat ? double.NaN : CounterUpright,
                Background = Brushes.Transparent, // so the whole counter takes the tooltip, not just its ink
                Child = pill,
            };
            _rows[i] = (row, icon, pill, count);
            stack.Children.Add(row);
        }

        stack.Children.Add(Divider(flat));
        _add = EndButton(flat, Icons.Add, "Quick add");
        stack.Children.Add(_add);
        return stack;
    }

    private static Border Divider(bool flat) => new()
    {
        Width = flat ? 1 : double.NaN,
        Height = flat ? double.NaN : 1,
        Margin = flat ? new Thickness(0, 7) : new Thickness(7, 0),
        Background = Ui.Brush(ThemeTokens.Separator),
    };

    // The plus at one end, the note at the other: a small square that lights up under the pointer.
    private static Border EndButton(bool flat, string icon, string tip)
    {
        var button = new Border
        {
            Width = flat ? PlusLength : double.NaN,
            Height = flat ? double.NaN : PlusLength,
            Margin = flat ? new Thickness(0, 4) : new Thickness(4, 0),
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            Child = Ui.Icon(icon, 12, ThemeTokens.TextMuted),
        };
        ToolTip.SetTip(button, tip);
        button.PointerEntered += (_, _) => button.Background = Ui.Brush(ThemeTokens.SurfaceRaisedHover);
        button.PointerExited += (_, _) => button.Background = Brushes.Transparent;
        return button;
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

            // Overdue and coming up fill their pill (icon and count) in their colour when there's something in them; at
            // zero the whole counter goes quiet (faint icon, faint "0") rather than shouting. Later is never alarming.
            bool coloured = i < 2 && n > 0;
            pill.Background = coloured ? Ui.Brush(token) : i == 2 && n > 0 ? Ui.Brush(ThemeTokens.SurfaceSunken) : Brushes.Transparent;
            count.Foreground = coloured ? Ui.Brush(ThemeTokens.OnAccent) : Ui.Brush(n > 0 ? ThemeTokens.TextPrimary : ThemeTokens.TextFaint);
            icon.Foreground = Ui.Brush(coloured ? ThemeTokens.OnAccent : n > 0 ? token : ThemeTokens.TextFaint);
            ToolTip.SetTip(row, $"{n} {label.ToLowerInvariant()}\nClick to see your tasks · drag to move · right-click for more");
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
        _pressedOnAdd = _add.IsPointerOver;
        _pressedOnNote = _note.IsPointerOver;
        _pressScreen = this.PointToScreen(e.GetPosition(this));
        // No tooltips from press to release: a drag would otherwise pop one up whenever the strip, a frame behind the
        // pointer, passes under it.
        ToolTip.SetServiceEnabled(_frame, false);
        foreach (var r in _rows) ToolTip.SetIsOpen(r.Row, false);
        ToolTip.SetIsOpen(_add, false);
        ToolTip.SetIsOpen(_note, false);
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
        Dragging?.Invoke(now);
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_pressed) return;
        _pressed = false;
        ToolTip.SetServiceEnabled(_frame, true);
        e.Pointer.Capture(null);
        if (_dragging)
        {
            _dragging = false;
            Dropped?.Invoke(this.PointToScreen(e.GetPosition(this)));
        }
        else if (_pressedOnAdd) AddRequested?.Invoke();
        else if (_pressedOnNote) NoteRequested?.Invoke();
        else Clicked?.Invoke();
    }
}
