using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.Utilities;
using Remembar.Markdown;

namespace Remembar.App.Views;

/// <summary>
/// One line of a note, edited as it reads: the words drawn formatted (bold, italic, struck, code, links), with a caret and
/// selection over them, and every keystroke mapped back into the line's markdown (<see cref="MdLine"/>). Typed text goes
/// into the markdown as typed, so <c>**bold**</c> turns bold as it closes. The keys that act across lines (Enter,
/// Backspace at the start, Up and Down at the edges, Tab) are the <see cref="MarkdownEditor"/>'s; this handles the rest.
/// </summary>
internal sealed class RichLine : Control
{
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Courier New");

    private MdLine _line = new("");
    private TextLayout? _layout;
    private double _layoutWidth = double.NaN;
    private int _caret;
    private int _anchor;
    private bool _caretOn;
    private bool _dragging;
    private double? _preferredX;
    private readonly DispatcherTimer _blink;
    private double _size = 14;
    private FontWeight _weight = FontWeight.Normal;
    private string _token = ThemeTokens.TextPrimary;
    private bool _struck;
    private string? _placeholder;
    private bool _hideText;

    public RichLine()
    {
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Ibeam);
        _blink = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) };
        _blink.Tick += (_, _) => { _caretOn = !_caretOn; InvalidateVisual(); };
        GotFocus += (_, _) => { ShowCaret(); InvalidateVisual(); };
        LostFocus += (_, _) =>
        {
            _blink.Stop();
            _caretOn = false;
            _dragging = false;
            InvalidateVisual();
        };
        PointerExited += (_, _) => ToolTip.SetTip(this, null);
    }

    /// <summary>The words changed by typing, deleting or cutting (not by <see cref="SetSource"/>).</summary>
    public event Action<RichLine>? Edited;

    /// <summary>A link was Ctrl+clicked (open it) or middle-clicked (open it in a new window: true).</summary>
    public event Action<RichLine, string, bool>? LinkOpened;

    /// <summary>A link was clicked: edit its words and where it goes.</summary>
    public event Action<RichLine, MdLink>? LinkEditRequested;

    /// <summary>A link was right-clicked: offer its menu.</summary>
    public event Action<RichLine, MdLink>? LinkMenu;

    /// <summary>Ctrl+V: the editor pastes (it may add lines).</summary>
    public event Action<RichLine>? PasteRequested;

    /// <summary>A drag that started here moved (the editor carries it into other lines when it leaves this one).</summary>
    public event Action<RichLine, PointerEventArgs>? DragMoved;

    /// <summary>The line's words as markdown (after any list or heading marker, which the editor keeps).</summary>
    public string Source => _line.Source;

    /// <summary>The words as they read.</summary>
    public string Text => _line.Text;

    public MdLine Line => _line;

    /// <summary>The caret, in <see cref="Text"/>.</summary>
    public int Caret => _caret;

    public int SelectionStart => Math.Min(_caret, _anchor);
    public int SelectionEnd => Math.Max(_caret, _anchor);
    public bool HasSelection => _caret != _anchor;

    /// <summary>Where the selection started (the end the caret isn't at).</summary>
    public int Anchor => _anchor;

    private (int Start, int End, bool Break)? _highlight;

    /// <summary>
    /// The part of the line inside a selection that runs across lines (the editor's), drawn highlighted whether or not
    /// this line has the keyboard; <c>Break</c> when the selection carries on past the line's end. The caret hides
    /// meanwhile. Null when there's none.
    /// </summary>
    public (int Start, int End, bool Break)? Highlight
    {
        get => _highlight;
        set { _highlight = value; InvalidateVisual(); }
    }

    /// <summary>Where the caret is in <see cref="Source"/>.</summary>
    public int SourceCaret => _line.ToSource(_caret);

    public double Size { get => _size; set { _size = value; Relayout(); } }
    public FontWeight Weight { get => _weight; set { _weight = value; Relayout(); } }

    /// <summary>The palette token the words are drawn in.</summary>
    public string Token { get => _token; set { _token = value; Relayout(); } }

    /// <summary>Struck through and muted: a ticked box's words.</summary>
    public bool Struck { get => _struck; set { _struck = value; Relayout(); } }

    /// <summary>Shown, faint, while the line is empty.</summary>
    public string? Placeholder { get => _placeholder; set { _placeholder = value; InvalidateVisual(); } }

    /// <summary>Keeps the line's height but doesn't draw the words (a rule's <c>---</c>, until it's edited).</summary>
    public bool HideText { get => _hideText; set { _hideText = value; InvalidateVisual(); } }

    /// <summary>Shows <paramref name="source"/>, the caret at <paramref name="caret"/> (in the words) if given.</summary>
    public void SetSource(string source, int? caret = null)
    {
        _line = new MdLine(source);
        _caret = _anchor = Math.Clamp(caret ?? _caret, 0, _line.Text.Length);
        Relayout();
    }

    /// <summary>Puts the caret at <paramref name="caret"/> (in the words), selecting back to <paramref name="anchor"/>.</summary>
    public void SetCaret(int caret, int? anchor = null)
    {
        _caret = Math.Clamp(caret, 0, _line.Text.Length);
        _anchor = Math.Clamp(anchor ?? _caret, 0, _line.Text.Length);
        _preferredX = null;
        ShowCaret();
        InvalidateVisual();
    }

    /// <summary>Types (or pastes) markdown over the selection.</summary>
    public void ReplaceSelection(string markdown)
    {
        MdLine line = _line;
        int at = SelectionStart;
        if (HasSelection) line = new MdLine(line.Delete(SelectionStart, SelectionEnd));
        (string source, int sourceCaret) = line.Insert(at, markdown);
        Apply(source, sourceCaret);
    }

    /// <summary>Applies a new markdown for the line, the caret at <paramref name="sourceCaret"/> in it, and says so.</summary>
    public void Apply(string source, int sourceCaret)
    {
        _line = new MdLine(source);
        _caret = _anchor = _line.ToDisplay(sourceCaret);
        _preferredX = null;
        Relayout();
        ShowCaret();
        Edited?.Invoke(this);
    }

    private void DeleteRange(int start, int end)
    {
        if (end <= start) return;
        _line = new MdLine(_line.Delete(start, end));
        _caret = _anchor = Math.Min(start, _line.Text.Length);
        _preferredX = null;
        Relayout();
        ShowCaret();
        Edited?.Invoke(this);
    }

    // ── Layout and drawing ──────────────────────────────────────────────────────────────────────────────────

    private void Relayout()
    {
        _layout = null;
        InvalidateMeasure();
        InvalidateVisual();
    }

    private FontFamily Family => GetValue(TextElement.FontFamilyProperty);

    private double LineHeight => Math.Ceiling(_size * 1.25);

    private TextLayout Layout(double width)
    {
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0) width = 100_000;
        if (_layout is not null && _layoutWidth == width) return _layout;
        IBrush foreground = Ui.Brush(_struck ? ThemeTokens.TextMuted : _token);
        var overrides = new List<ValueSpan<TextRunProperties>>();
        for (int i = 0; i < _line.Runs.Count; i++)
        {
            MdRun r = _line.Runs[i];
            if (r.Text.Length == 0) continue;
            bool code = r.Style.HasFlag(MdStyle.Code);
            var typeface = new Typeface(code ? Mono : Family,
                r.Style.HasFlag(MdStyle.Italic) ? FontStyle.Italic : FontStyle.Normal,
                r.Style.HasFlag(MdStyle.Bold) ? FontWeight.Bold : _weight);
            var decorations = new TextDecorationCollection();
            if (r.Style.HasFlag(MdStyle.Strike) || _struck) decorations.AddRange(TextDecorations.Strikethrough);
            if (r.Target is not null) decorations.AddRange(TextDecorations.Underline);
            IBrush brush = r.Target is not null && !_struck ? Ui.Brush(ThemeTokens.Link) : foreground;
            var props = new GenericTextRunProperties(typeface, code ? _size - 1 : _size, decorations.Count > 0 ? decorations : null,
                brush, code ? Ui.Brush(ThemeTokens.SurfaceSunken) : null);
            overrides.Add(new ValueSpan<TextRunProperties>(_line.RunStart(i), r.Text.Length, props));
        }
        _layout = new TextLayout(_line.Text, new Typeface(Family, FontStyle.Normal, _weight), _size, foreground,
            TextAlignment.Left, TextWrapping.Wrap, TextTrimming.None, null, FlowDirection.LeftToRight, width, double.PositiveInfinity,
            double.NaN, 0, 0, null, overrides);
        _layoutWidth = width;
        return _layout;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        TextLayout layout = Layout(availableSize.Width);
        double width = double.IsInfinity(availableSize.Width) ? layout.WidthIncludingTrailingWhitespace + 2 : availableSize.Width;
        return new Size(width, Math.Max(layout.Height, LineHeight));
    }

    public override void Render(DrawingContext context)
    {
        TextLayout layout = Layout(Bounds.Width);
        if (_highlight is { } h)
        {
            IBrush selection = Ui.Brush(ThemeTokens.AccentMuted);
            int start = Math.Clamp(h.Start, 0, _line.Text.Length), end = Math.Clamp(h.End, start, _line.Text.Length);
            if (end > start)
                foreach (Rect r in layout.HitTestTextRange(start, end - start))
                    context.FillRectangle(selection, new Rect(r.X, r.Y, Math.Max(r.Width, 3), r.Height));
            if (h.Break)
            {
                // The line break is selected too: a sliver past the end, so an empty line shows it's in.
                Rect at = layout.HitTestTextPosition(_line.Text.Length);
                context.FillRectangle(selection, new Rect(at.X, at.Y, 7, at.Height > 0 ? at.Height : LineHeight));
            }
        }
        else if (IsFocused && HasSelection)
        {
            IBrush selection = Ui.Brush(ThemeTokens.AccentMuted);
            foreach (Rect r in layout.HitTestTextRange(SelectionStart, SelectionEnd - SelectionStart))
                context.FillRectangle(selection, new Rect(r.X, r.Y, Math.Max(r.Width, 3), r.Height));
        }
        if (_line.Text.Length == 0 && _placeholder is not null)
        {
            var hint = new TextLayout(_placeholder, new Typeface(Family, FontStyle.Italic, FontWeight.Normal), _size, Ui.Brush(ThemeTokens.TextFaint),
                TextAlignment.Left, TextWrapping.Wrap, TextTrimming.None, null, FlowDirection.LeftToRight, Math.Max(1, Bounds.Width), double.PositiveInfinity);
            hint.Draw(context, new Point(0, 0));
        }
        if (!_hideText) layout.Draw(context, new Point(0, 0));
        if (IsFocused && _caretOn && _highlight is null)
        {
            Rect at = layout.HitTestTextPosition(_caret);
            double height = at.Height > 0 ? at.Height : LineHeight;
            context.FillRectangle(Ui.Brush(_token), new Rect(Math.Max(0, at.X - 0.5), at.Y, 1.5, height));
        }
    }

    private void ShowCaret()
    {
        _caretOn = true;
        _blink.Stop();
        if (IsFocused) _blink.Start();
        InvalidateVisual();
    }

    // ── Where things are ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Where the caret would be drawn at <paramref name="position"/>.</summary>
    public Rect CaretRect(int position) => Layout(Bounds.Width).HitTestTextPosition(Math.Clamp(position, 0, _line.Text.Length));

    /// <summary>The place in the words nearest <paramref name="p"/> (in this control's coordinates).</summary>
    public int PositionAt(Point p) => Math.Clamp(Layout(Bounds.Width).HitTestPoint(p).TextPosition, 0, _line.Text.Length);

    /// <summary>Where the words from <paramref name="start"/> to <paramref name="end"/> are drawn (all of it, when they
    /// wrap): what a link's popover hangs under.</summary>
    public Rect RangeBounds(int start, int end)
    {
        Rect? all = null;
        foreach (Rect r in Layout(Bounds.Width).HitTestTextRange(start, Math.Max(0, end - start)))
            all = all is { } a ? a.Union(r) : r;
        return all ?? CaretRect(start);
    }

    // The link under the pointer: the character hit, not the nearest caret place (a click on a link's last letter's right
    // half is still on the link).
    private MdLink? LinkAt(Point p)
    {
        TextHitTestResult hit = Layout(Bounds.Width).HitTestPoint(p);
        return hit.IsInside ? _line.LinkAt(hit.CharacterHit.FirstCharacterIndex) : null;
    }

    /// <summary>The caret is on the first line as drawn (wrapping included): Up leaves the line.</summary>
    public bool OnFirstLine
    {
        get
        {
            IReadOnlyList<TextLine> lines = Layout(Bounds.Width).TextLines;
            return lines.Count <= 1 || _caret < lines[0].FirstTextSourceIndex + lines[0].Length;
        }
    }

    /// <summary>The caret is on the last line as drawn: Down leaves the line.</summary>
    public bool OnLastLine
    {
        get
        {
            IReadOnlyList<TextLine> lines = Layout(Bounds.Width).TextLines;
            return lines.Count <= 1 || _caret >= lines[^1].FirstTextSourceIndex;
        }
    }

    /// <summary>How far across the caret is, to keep it there moving up or down a line.</summary>
    public double CaretX => _preferredX ?? Layout(Bounds.Width).HitTestTextPosition(_caret).X;

    /// <summary>Puts the caret as near <paramref name="x"/> as it goes, on the first or last line as drawn.</summary>
    public void PlaceAtX(double x, bool lastLine)
    {
        TextLayout layout = Layout(Bounds.Width);
        double y = lastLine ? Math.Max(0, layout.Height - LineHeight / 2) : LineHeight / 2;
        SetCaret(PositionAt(new Point(x, y)));
        _preferredX = x;
    }

    // ── Keys ────────────────────────────────────────────────────────────────────────────────────────────────

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (e.Handled || string.IsNullOrEmpty(e.Text)) return;
        string text = new(e.Text.Where(c => !char.IsControl(c)).ToArray());
        if (text.Length == 0) return;
        e.Handled = true;
        ReplaceSelection(text);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        string text = _line.Text;
        switch (e.Key)
        {
            case Key.Left:
                Move(HasSelection && !shift ? SelectionStart : ctrl ? MdEdit.TokenLeft(text, _caret) : Step(_caret, -1), shift);
                break;
            case Key.Right:
                Move(HasSelection && !shift ? SelectionEnd : ctrl ? MdEdit.TokenRight(text, _caret) : Step(_caret, +1), shift);
                break;
            case Key.Home:
                Move(ctrl ? 0 : VisualLineEdge(start: true), shift);
                break;
            case Key.End:
                Move(ctrl ? text.Length : VisualLineEdge(start: false), shift);
                break;
            case Key.Up or Key.Down:
            {
                TextLayout layout = Layout(Bounds.Width);
                Rect at = layout.HitTestTextPosition(_caret);
                double x = _preferredX ?? at.X;
                double y = e.Key == Key.Up ? at.Top - LineHeight / 2 : at.Bottom + LineHeight / 2;
                if (y < 0 || y > layout.Height) { Move(e.Key == Key.Up ? 0 : text.Length, shift); break; }
                Move(PositionAt(new Point(x, y)), shift);
                _preferredX = x;
                break;
            }
            case Key.Back:
                if (HasSelection) DeleteRange(SelectionStart, SelectionEnd);
                else if (_caret > 0) DeleteRange(ctrl ? MdEdit.TokenLeft(text, _caret) : Step(_caret, -1), _caret);
                break;
            case Key.Delete:
                if (HasSelection) DeleteRange(SelectionStart, SelectionEnd);
                else if (_caret < text.Length) DeleteRange(_caret, ctrl ? MdEdit.TokenRight(text, _caret) : Step(_caret, +1));
                break;
            case Key.A when ctrl:
                SetCaret(text.Length, 0);
                break;
            case Key.C when ctrl:
            case Key.Insert when ctrl:
                Copy();
                break;
            case Key.X when ctrl:
                Cut();
                break;
            case Key.V when ctrl:
            case Key.Insert when shift:
                PasteRequested?.Invoke(this);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Move(int to, bool extend)
    {
        _caret = Math.Clamp(to, 0, _line.Text.Length);
        if (!extend) _anchor = _caret;
        _preferredX = null;
        ShowCaret();
    }

    // One character along, not splitting a surrogate pair.
    private int Step(int at, int direction)
    {
        string t = _line.Text;
        int to = Math.Clamp(at + direction, 0, t.Length);
        if (to > 0 && to < t.Length && char.IsLowSurrogate(t[to]) && char.IsHighSurrogate(t[to - 1])) to += direction;
        return Math.Clamp(to, 0, t.Length);
    }

    private int VisualLineEdge(bool start)
    {
        foreach (TextLine line in Layout(Bounds.Width).TextLines)
        {
            int first = line.FirstTextSourceIndex, end = first + line.Length;
            if (_caret >= first && (_caret < end || end >= _line.Text.Length))
                return start ? first : (end >= _line.Text.Length ? _line.Text.Length : Math.Max(first, end - 1));
        }
        return start ? 0 : _line.Text.Length;
    }

    private async void Copy()
    {
        if (!HasSelection) return;
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, _line.SourceOf(SelectionStart, SelectionEnd));
        }
        catch (Exception ex) { Diagnostics.Swallowed(ex, "RichLine.Copy"); }
    }

    private void Cut()
    {
        if (!HasSelection) return;
        Copy();
        DeleteRange(SelectionStart, SelectionEnd);
    }

    // ── Mouse ───────────────────────────────────────────────────────────────────────────────────────────────

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        PointerPointProperties props = e.GetCurrentPoint(this).Properties;
        Point p = e.GetPosition(this);
        MdLink? link = LinkAt(p);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (props.IsRightButtonPressed)
        {
            e.Handled = true;
            if (link is not null) { LinkMenu?.Invoke(this, link); return; }
            Focus();
            ShowEditMenu();
            return;
        }
        if (props.IsMiddleButtonPressed && link is not null)
        {
            e.Handled = true;
            LinkOpened?.Invoke(this, link.Target, true);
            return;
        }
        if (!props.IsLeftButtonPressed) return;
        e.Handled = true;
        // A click edits a link; Ctrl+click opens it; Shift+click selects up to it, as anywhere.
        if (link is not null && !shift && e.ClickCount == 1)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) LinkOpened?.Invoke(this, link.Target, false);
            else LinkEditRequested?.Invoke(this, link);
            return;
        }
        Focus();
        int at = PositionAt(p);
        if (e.ClickCount == 2) { (int s, int end) = _line.WordAt(at); SetCaret(end, s); return; }
        if (e.ClickCount >= 3) { SetCaret(_line.Text.Length, 0); return; }
        _caret = at;
        if (!shift) _anchor = at;
        _preferredX = null;
        _dragging = true;
        e.Pointer.Capture(this);
        ShowCaret();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point p = e.GetPosition(this);
        if (_dragging && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _caret = PositionAt(p);
            ShowCaret();
            DragMoved?.Invoke(this, e);
            return;
        }
        MdLink? link = LinkAt(p);
        Cursor = new Cursor(link is null ? StandardCursorType.Ibeam : StandardCursorType.Hand);
        ToolTip.SetTip(this, link is null ? null : MarkdownEditor.LinkTip(link.Target, editable: true));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
    }

    private void ShowEditMenu()
    {
        MenuItem Item(string header, Action act, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += (_, _) => act();
            return item;
        }
        var menu = new MenuFlyout
        {
            Placement = PlacementMode.Pointer,
            Items =
            {
                Item("Cut", Cut, HasSelection),
                Item("Copy", Copy, HasSelection),
                Item("Paste", () => PasteRequested?.Invoke(this)),
            },
        };
        menu.ShowAt(this, showAtPointer: true);
    }
}
