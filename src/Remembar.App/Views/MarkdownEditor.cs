using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Remembar.Markdown;
using Remembar.Platform;

namespace Remembar.App.Views;

/// <summary>
/// A note edited as it reads, as in Tiptap or Notion: headings, bullets, numbered items, boxes to tick, quotes, code,
/// tables and links, all shown formatted while you type in them. What's saved is markdown; a line you don't touch is
/// never rewritten.
/// </summary>
/// <remarks>
/// <para>Every line is a row: its marker drawn in a gutter (a bullet, a number, a checkbox, a quote's bar) or as its look
/// (a heading's size), and its words in a <see cref="RichLine"/> that edits them formatted. A marker is never text you
/// edit: typing <c>### </c> at the start of a line makes it a heading, <c>- </c> a bullet, <c>1. </c> a numbered item,
/// <c>[ ] </c> a box to tick, <c>&gt; </c> a quote, and <c>```</c> then Enter a code block. A code block or table
/// switches to its plain text while it's being edited.</para>
/// <para>Keys: Enter carries a list on (on an empty item it steps out a level, then ends the list; Shift+Enter starts a
/// plain line), Tab and Shift+Tab nest a list item, Backspace at the start of an item takes its marker off and then joins
/// the line to the one above, the arrows cross lines, Ctrl+B / Ctrl+I make bold and italic, Ctrl+Z / Ctrl+Y undo and redo
/// across lines, Esc stops editing. A selection can run across lines (Shift with the arrows, a drag, Shift+click, Ctrl+A):
/// copying it copies the markdown underneath, markers and all, and typing, Backspace, Tab or a paste acts on all of it.
/// Pasting a link over selected words links them; pasting or dropping files adds links
/// to them. Clicking a link opens a <see cref="LinkPopover"/> under it to change its words and where it goes; Ctrl+click
/// opens it (through <see cref="ILinkOpener"/>), a middle-click opens a web page in a new browser window, and right-click
/// offers its folder and a copy. In a table a click edits the table, as anywhere in one.</para>
/// </remarks>
internal sealed class MarkdownEditor : Border
{
    /// <summary>The style class that makes a text box blend into the note (see <see cref="Ui.MainWindowStyles"/>).</summary>
    public const string LineClass = "md-line";

    private const double IndentStep = 22;
    private const int UndoDepth = 200;

    private readonly ILinkOpener _links;
    private readonly string _placeholder;
    private readonly double _size;
    private readonly StackPanel _rows = new();
    private readonly TextBox _raw;
    private readonly TextBox _source;
    private readonly Border _sink = new() { Focusable = true, Width = 0, Height = 0 };
    private readonly TextBlock _status;
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _typingTimer;
    private readonly Button _modeButton;
    private readonly Popup _linkPopup = new()
    {
        ShouldUseOverlayLayer = true, // inside the window: no focus taken from another app, and it renders headless
        IsLightDismissEnabled = true,
        OverlayDismissEventPassThrough = true, // a click elsewhere in the note lands there too
        Placement = PlacementMode.BottomEdgeAlignedLeft,
        VerticalOffset = 4,
    };
    private (RichLine Line, int End)? _linkAt;
    private List<string> _lines = [""];
    private int _rawLine = -1;
    private (int First, int Count) _rawRange;
    private bool _settingRaw;
    private bool _sourceMode;
    private bool _settingSource;
    private bool _rebuilding;
    private readonly List<Snapshot> _undo = [];
    private readonly List<Snapshot> _redo = [];
    private Snapshot _shadow;
    private bool _typingRun;
    private Pos? _crossAnchor;
    private Pos? _crossFocus;
    private Pos? _dragFrom;

    /// <summary>A place in the note for a selection across lines: a row (in order) and a place in its words. A code
    /// block or table is taken whole: 0 is before it, 1 after.</summary>
    private readonly record struct Pos(int Row, int Offset) : IComparable<Pos>
    {
        public int CompareTo(Pos other) => Row != other.Row ? Row.CompareTo(other.Row) : Offset.CompareTo(other.Offset);
    }

    private sealed record Snapshot(string[] Lines, (int Line, int Col)? At);

    /// <summary>One block of the note on screen. For a line of words, <see cref="Line"/> edits what comes after
    /// <see cref="Prefix"/> (its marker: <c>"  - [ ] "</c>, <c>"## "</c>).</summary>
    private sealed class Row : Border
    {
        public MdBlock Block = new();
        public RichLine? Line;
        public string Prefix = "";
    }

    /// <summary>
    /// A task's checkbox: a rounded square that fills with the accent colour and a tick when ticked. Clicking it toggles
    /// it; it never takes the keyboard, so the caret stays in the text.
    /// </summary>
    private sealed class TickBox : Border
    {
        private bool _ticked;

        public TickBox(bool ticked)
        {
            Width = 15;
            Height = 15;
            CornerRadius = new CornerRadius(3.5);
            BorderThickness = new Thickness(1.5);
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Center;
            Cursor = new Cursor(StandardCursorType.Hand);
            ToolTip.SetTip(this, "Tick or untick");
            Paint(ticked, hover: false);
            PointerEntered += (_, _) => Paint(_ticked, hover: true);
            PointerExited += (_, _) => Paint(_ticked, hover: false);
            PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                Paint(!_ticked, hover: true);
                Toggled?.Invoke(_ticked);
            };
        }

        public event Action<bool>? Toggled;

        private void Paint(bool ticked, bool hover)
        {
            _ticked = ticked;
            BorderBrush = Ui.Brush(ticked || hover ? ThemeTokens.Accent : ThemeTokens.TextMuted);
            Background = ticked ? Ui.Brush(ThemeTokens.Accent) : hover ? Ui.Brush(ThemeTokens.AccentMuted) : Brushes.Transparent;
            Child = ticked ? Ui.Icon(Icons.Check, 12, ThemeTokens.OnAccent) : null;
        }
    }

    /// <summary>Where a table cell's words came from, for its links.</summary>
    private sealed record InlineMap(List<(int At, MdRun Run)> Runs);

    /// <summary>A code block's text, from the line after its opening fence.</summary>
    private sealed record CodeMap(int FirstLine);

    /// <summary>Raised on every change to the text. True when it should be saved at once (a box ticked, files dropped)
    /// rather than after a pause in typing.</summary>
    public event Action<bool>? Edited;

    /// <summary>Editing stopped (Esc, or the focus left the note): a good moment to save.</summary>
    public event Action? EditEnded;

    /// <param name="links">Opens what a link points at.</param>
    /// <param name="placeholder">Shown while the note is empty.</param>
    /// <param name="scrolls">Scroll inside the editor (it fills a pane) rather than grow with the text.</param>
    /// <param name="size">The body text size.</param>
    public MarkdownEditor(ILinkOpener links, string placeholder, bool scrolls, double size = 14)
    {
        _links = links;
        _placeholder = placeholder;
        _size = size;

        _raw = new TextBox
        {
            AcceptsReturn = true,
            NewLine = "\n",
            TextWrapping = TextWrapping.Wrap,
            FontFamily = RichLine.Mono,
            FontSize = size - 1,
            MinHeight = 0,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            IsUndoEnabled = false, // undo is the note's (see Undo)
        };
        _raw.Classes.Add(LineClass);
        _raw.TextChanged += (_, _) => OnRawTyped();
        _raw.LostFocus += (_, _) => Dispatcher.UIThread.Post(StopIfFocusLeft, DispatcherPriority.Background);

        _source = new TextBox
        {
            AcceptsReturn = true,
            NewLine = "\n",
            TextWrapping = TextWrapping.Wrap,
            FontFamily = RichLine.Mono,
            FontSize = size - 1,
            MinHeight = 0,
            Padding = new Thickness(6, 2),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            VerticalContentAlignment = VerticalAlignment.Top,
            IsVisible = false,
        };
        _source.Classes.Add(LineClass);
        _source.TextChanged += (_, _) => OnSourceTyped();
        _source.LostFocus += (_, _) => EditEnded?.Invoke();

        _status = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 6, 6, 0), IsVisible = false };
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _statusTimer.Tick += (_, _) => { _statusTimer.Stop(); _status.IsVisible = false; };
        _typingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        _typingTimer.Tick += (_, _) => { _typingTimer.Stop(); _typingRun = false; };

        _modeButton = Ui.IconButton(Icons.Code, "", ToggleSourceMode, 15);
        PaintModeButton();

        // A new popover may open in the same click that dismissed the last: only clear up when none is showing.
        _linkPopup.Closed += (_, _) =>
        {
            if (!_linkPopup.IsOpen) _linkPopup.Child = null;
        };

        // Clicking below the last line edits the end of the note.
        var below = new Border { Background = Brushes.Transparent, MinHeight = 24, Cursor = new Cursor(StandardCursorType.Ibeam) };
        below.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(below).Properties.IsLeftButtonPressed || _sourceMode) return;
            e.Handled = true;
            FocusEnd();
        };
        var stack = new DockPanel();
        DockPanel.SetDock(_status, Dock.Bottom);
        DockPanel.SetDock(_rows, Dock.Top);
        DockPanel.SetDock(_source, Dock.Top);
        DockPanel.SetDock(_sink, Dock.Top);
        DockPanel.SetDock(_linkPopup, Dock.Top);
        stack.Children.Add(_linkPopup);
        stack.Children.Add(_status);
        stack.Children.Add(_sink);
        stack.Children.Add(_rows);
        stack.Children.Add(_source);
        stack.Children.Add(below);
        Child = scrolls
            ? new ScrollViewer { Content = stack, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }
            : stack;

        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, OnTextInputTunnel, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnPressTunnel, RoutingStrategies.Tunnel);

        // Files dropped on the note become links to them.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Link : DragDropEffects.None;
            e.Handled = true;
        });
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            string? links = FileLinks(e.DataTransfer.TryGetFiles());
            if (links is null || _sourceMode) return;
            e.Handled = true;
            if (FocusedLine() is { } at) InsertLines(at.Row, at.Line, links, immediate: true);
            else AppendLines(links);
        });

        _shadow = Capture();
        Rebuild();
    }

    /// <summary>The note, as markdown.</summary>
    public string Text => MdBlocks.Join(_lines);

    /// <summary>Something in the note has the keyboard: a line, a code block, or the markdown view; or a link's popover
    /// is open.</summary>
    public bool IsEditing => _linkPopup.IsOpen
                             || (Focused() is Visual v && (v is RichLine || v == _raw || v == _source) && v.FindAncestorOfType<MarkdownEditor>() == this);

    /// <summary>The button that switches between the formatted note and its markdown. The host places it.</summary>
    public Button ModeButton => _modeButton;

    /// <summary>Shows <paramref name="text"/>, not editing, with nothing to undo.</summary>
    public void SetText(string? text)
    {
        _rawLine = -1;
        _lines = MdBlocks.Lines(text);
        _undo.Clear();
        _redo.Clear();
        _typingRun = false;
        _shadow = Capture();
        if (_sourceMode) SetSource(Text);
        if (IsEditing) _sink.Focus();
        Rebuild(keepFocus: false);
    }

    /// <summary>Takes the keyboard focus somewhere harmless (an invisible stand-in in the editor), so whatever had it
    /// lets go without anything else being edited.</summary>
    public void ParkFocus() => _sink.Focus();

    /// <summary>Puts the cursor at the start of the note.</summary>
    public void FocusStart()
    {
        if (_sourceMode)
        {
            _source.Focus();
            _source.CaretIndex = 0;
            return;
        }
        FocusLine(0, 0);
    }

    /// <summary>Puts the cursor at the end of the note.</summary>
    public void FocusEnd()
    {
        if (_sourceMode)
        {
            _source.Focus();
            _source.CaretIndex = _source.Text?.Length ?? 0;
            return;
        }
        FocusLine(_lines.Count - 1, int.MaxValue / 2);
    }

    /// <summary>Esc: stops editing. True when something was being edited.</summary>
    public bool HandleEscape()
    {
        if (_linkPopup.IsOpen) { CloseLinkPopover(refocus: true); return true; }
        if (CrossActive) { CollapseCross(toEnd: _crossFocus!.Value.CompareTo(_crossAnchor!.Value) >= 0); return true; }
        if (!IsEditing && _rawLine < 0) return false;
        _sink.Focus();
        StopIfFocusLeft();
        return true;
    }

    /// <summary>Headless render only: puts the cursor on a line, at <paramref name="col"/> in its markdown.</summary>
    internal void PoseEdit(int line, int col) => FocusLine(Math.Min(line, _lines.Count - 1), col);

    /// <summary>Headless render only: the middle of the checkbox on <paramref name="line"/>, in
    /// <paramref name="relativeTo"/>'s coordinates, to click it.</summary>
    internal Point? PoseTickPoint(int line, Visual relativeTo) =>
        RowAt(line)?.GetVisualDescendants().OfType<TickBox>().FirstOrDefault() is { } box
            ? box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), relativeTo)
            : null;

    /// <summary>Headless render only: selects the whole note, and returns what a copy would put on the clipboard.</summary>
    internal string PoseSelectAll()
    {
        SelectAll();
        return CrossActive ? CrossMarkdown() : Text;
    }

    /// <summary>Headless render only: where a place in a line's words is, in <paramref name="relativeTo"/>'s coordinates
    /// (to press or drag there).</summary>
    internal Point? PoseLinePoint(int line, int offset, Visual relativeTo)
    {
        if (RowAt(Math.Min(line, _lines.Count - 1))?.Line is not { } rich) return null;
        Rect at = rich.CaretRect(offset);
        return rich.TranslatePoint(new Point(at.X, at.Y + at.Height / 2), relativeTo);
    }

    /// <summary>Headless render only: what a copy of the selection would put on the clipboard (across lines, or within
    /// the line that has the keyboard).</summary>
    internal string PoseAnySelection() => CrossActive ? CrossMarkdown() : FocusedLine() is { } f && f.Line.HasSelection ? LineSelectionMarkdown(f.Row, f.Line) : "";

    /// <summary>Headless render only: what a copy of the selection across lines would put on the clipboard.</summary>
    internal string PoseSelection() => CrossActive ? CrossMarkdown() : "";

    /// <summary>Headless render only: types into an open link popover's boxes.</summary>
    internal void PoseLinkTyped(string? text, string? target) => (_linkPopup.Child as LinkPopover)?.PoseTyped(text, target);

    /// <summary>Headless render only: shows the markdown.</summary>
    internal void PoseSource() { if (!_sourceMode) ToggleSourceMode(); }

    // ── Rows ──────────────────────────────────────────────────────────────────────────────────────────────

    private IEnumerable<Row> Rows => _rows.Children.OfType<Row>();

    private Row? RowAt(int line) => Rows.FirstOrDefault(r => line >= r.Block.FirstLine && line < r.Block.EndLine);

    private bool EmptyNote => _lines.Count == 1 && _lines[0].Length == 0;

    private static double HeadingSize(double size, int level) => level switch
    {
        1 => Math.Round(size * 1.55),
        2 => Math.Round(size * 1.3),
        3 => Math.Round(size * 1.14),
        _ => size,
    };

    private static Thickness RowPadding(MdBlock b) => b.Kind switch
    {
        MdKind.Heading => new Thickness(6, b.Level <= 2 ? 10 : 6, 6, 2),
        MdKind.Code or MdKind.Table => new Thickness(6, 4, 6, 4),
        _ => new Thickness(6, 1.5, 6, 1.5),
    };

    // Lays the rows out for the lines, reusing every row whose block didn't change. The keyboard stays where it was (on
    // the same line, at the same place) unless `focus` says where it goes: a line and a column in its markdown.
    private void Rebuild((int Line, int Col)? focus = null, bool keepFocus = true)
    {
        (int Line, int Caret, int Anchor, string Source)? keep = null;
        if (keepFocus && focus is null && FocusedLine() is { } f)
            keep = (f.Row.Block.FirstLine, f.Line.Caret, f.Line.Caret == f.Line.SelectionStart ? f.Line.SelectionEnd : f.Line.SelectionStart, f.Line.Source);

        ClearCross();
        _rebuilding = true;
        List<MdBlock> blocks = MdBlocks.Split(_lines);
        var pool = new Dictionary<string, Queue<Row>>();
        foreach (Row r in Rows)
        {
            if (r.Tag is not string key) continue;
            if (!pool.TryGetValue(key, out Queue<Row>? q)) pool[key] = q = new Queue<Row>();
            q.Enqueue(r);
        }
        if (_rawLine >= 0 && !blocks.Any(b => b.IsMultiLine && b.FirstLine == _rawLine)) _rawLine = -1;
        bool empty = EmptyNote;
        var rows = new List<Row>(blocks.Count);
        foreach (MdBlock b in blocks)
        {
            bool raw = b.IsMultiLine && b.FirstLine == _rawLine;
            string key = $"{(int)b.Kind}\u0001{(empty ? "empty" : "")}\u0001{MdBlocks.Join(_lines.GetRange(b.FirstLine, b.LineCount))}";
            Row row = !raw && pool.TryGetValue(key, out Queue<Row>? q) && q.Count > 0 ? q.Dequeue() : BuildRow(b, raw, empty);
            row.Block = b;
            row.Tag = raw ? null : key;
            rows.Add(row);
        }
        _rows.Children.Clear();
        _rows.Children.AddRange(rows);
        _rebuilding = false;

        if (focus is { } at) FocusLine(at.Line, at.Col);
        else if (keep is { } k && RowAt(k.Line) is { Line: { } line } && line.Source == k.Source)
        {
            line.Focus();
            line.SetCaret(k.Caret, k.Anchor);
        }
    }

    private Row BuildRow(MdBlock b, bool raw, bool emptyNote)
    {
        var row = new Row { Block = b, Padding = RowPadding(b), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Ibeam) };
        if (b.Kind == MdKind.Code)
        {
            row.Child = raw ? RawCode(b) : CodeBlock(b);
            if (!raw) row.PointerPressed += (_, e) => OnBlockPressed(row, e);
            return row;
        }
        if (b.Kind == MdKind.Table)
        {
            row.Child = raw ? RawTable(b) : Table(b);
            if (!raw) row.PointerPressed += (_, e) => OnBlockPressed(row, e);
            return row;
        }

        string text = _lines[b.FirstLine];
        // Plain lines and rules have no marker to keep apart: their words are the whole line.
        bool plain = b.Kind is MdKind.Paragraph or MdKind.Blank or MdKind.Rule;
        row.Prefix = plain ? "" : text[..b.ContentStart];
        var line = new RichLine { Size = _size, Placeholder = emptyNote ? _placeholder : null };
        line.SetSource(plain ? text : text[b.ContentStart..], 0);
        row.Line = line;
        line.Edited += _ => OnLineEdited(row);
        line.LinkOpened += (_, target, newWindow) => Open(target, reveal: false, newWindow);
        line.LinkEditRequested += (_, link) => EditLink(row, line, link);
        line.LinkMenu += (_, link) => LinkMenu(line, link.Target, () => EditLink(row, line, link));
        line.PasteRequested += _ => Paste(row);
        line.DragMoved += (_, e) => OnDragMoved(row, line, e);
        line.LostFocus += (_, _) => Dispatcher.UIThread.Post(StopIfFocusLeft, DispatcherPriority.Background);

        Control body = line;
        switch (b.Kind)
        {
            case MdKind.Heading:
                line.Size = HeadingSize(_size, b.Level);
                line.Weight = FontWeight.SemiBold;
                line.Token = ThemeTokens.TextTitle;
                break;
            case MdKind.Bullet or MdKind.Numbered or MdKind.Task:
                line.Struck = b.Checked;
                body = ListItem(row, b, line);
                break;
            case MdKind.Quote:
                line.Token = ThemeTokens.TextMuted;
                body = new Border
                {
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    BorderBrush = Ui.Brush(ThemeTokens.TextFaint),
                    Padding = new Thickness(10, 0, 0, 0),
                    Child = line,
                };
                break;
            case MdKind.Rule:
            {
                // A line across, until it's edited: then its "---".
                var rule = new Border { Height = 1, Background = Ui.Brush(ThemeTokens.Separator), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
                line.HideText = true;
                line.GotFocus += (_, _) => { line.HideText = false; rule.IsVisible = false; };
                line.LostFocus += (_, _) => { line.HideText = true; rule.IsVisible = true; };
                body = new Panel { Children = { line, rule } };
                break;
            }
        }
        row.Child = body;
        row.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            FocusLine(row.Block.FirstLine, int.MaxValue / 2);
        };
        return row;
    }

    // A bullet, a number or a checkbox, in a gutter, then the item's words.
    private Grid ListItem(Row row, MdBlock b, RichLine line)
    {
        Control mark;
        if (b.Kind == MdKind.Task)
        {
            var box = new TickBox(b.Checked);
            box.Toggled += ticked => Tick(row, ticked);
            mark = box;
        }
        else if (b.Kind == MdKind.Numbered)
        {
            mark = new TextBlock
            {
                Text = b.Marker,
                FontSize = _size,
                Foreground = Ui.Brush(ThemeTokens.TextMuted),
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        else
        {
            bool hollow = b.Depth % 2 == 1;
            mark = new Ellipse
            {
                Width = 5.5,
                Height = 5.5,
                Fill = hollow ? Brushes.Transparent : Ui.Brush(ThemeTokens.TextMuted),
                Stroke = Ui.Brush(ThemeTokens.TextMuted),
                StrokeThickness = hollow ? 1.2 : 0,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        // One line tall, so the mark sits beside the first line of a long item.
        var gutter = new Panel
        {
            MinWidth = IndentStep,
            Height = Math.Ceiling(_size * 1.25),
            Margin = new Thickness(b.Depth * IndentStep, 0, b.Kind == MdKind.Numbered ? 6 : 2, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Children = { mark },
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { gutter, line } };
        Grid.SetColumn(line, 1);
        return grid;
    }

    private Control CodeBlock(MdBlock b)
    {
        (int first, int count) = MdBlocks.CodeLines(_lines, b);
        var code = new TextBlock
        {
            Text = count > 0 ? MdBlocks.Join(_lines.GetRange(first, count)) : " ",
            FontFamily = RichLine.Mono,
            FontSize = _size - 1,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Ui.Brush(ThemeTokens.TextPrimary),
            Tag = new CodeMap(first),
        };
        return CodeFrame(b, code);
    }

    private Control RawCode(MdBlock b)
    {
        _rawRange = MdBlocks.CodeLines(_lines, b);
        LoadRaw();
        return CodeFrame(b, _raw);
    }

    private static Border CodeFrame(MdBlock b, Control content)
    {
        var panel = new Grid { Children = { content } };
        if (b.Language.Length > 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = b.Language,
                FontSize = 11,
                Foreground = Ui.Brush(ThemeTokens.TextFaint),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -4, -6, 0),
                IsHitTestVisible = false,
            });
        }
        return new Border
        {
            Background = Ui.Brush(ThemeTokens.SurfaceSunken),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 8),
            Child = panel,
        };
    }

    private Control RawTable(MdBlock b)
    {
        _rawRange = (b.FirstLine, b.LineCount);
        LoadRaw();
        return new Border
        {
            Background = Ui.Brush(ThemeTokens.SurfaceSunken),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6),
            Child = _raw,
        };
    }

    // The raw box holds the block's text, and comes away from wherever it was last shown.
    private void LoadRaw()
    {
        _settingRaw = true;
        string text = MdBlocks.Join(_lines.GetRange(_rawRange.First, _rawRange.Count));
        if (_raw.Text != text) _raw.Text = text;
        _settingRaw = false;
        switch (_raw.Parent)
        {
            case Panel p: p.Children.Remove(_raw); break;
            case Decorator d: d.Child = null; break;
        }
    }

    private Control Table(MdBlock b)
    {
        List<string> header = MdBlocks.Cells(_lines[b.FirstLine]);
        List<MdAlign> aligns = MdBlocks.Alignments(_lines[b.FirstLine + 1]);
        var rows = new List<List<string>> { header };
        for (int i = b.FirstLine + 2; i < b.EndLine; i++) rows.Add(MdBlocks.Cells(_lines[i]));
        var grid = new Grid();
        for (int c = 0; c < header.Count; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        for (int r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int c = 0; c < header.Count; c++)
            {
                TextBlock cell = Cell(c < rows[r].Count ? rows[r][c] : "", r == 0);
                cell.TextAlignment = c < aligns.Count ? aligns[c] switch
                {
                    MdAlign.Center => TextAlignment.Center,
                    MdAlign.Right => TextAlignment.Right,
                    _ => TextAlignment.Left,
                } : TextAlignment.Left;
                var border = new Border
                {
                    BorderBrush = Ui.Brush(ThemeTokens.Border),
                    BorderThickness = new Thickness(c == 0 ? 0 : 1, r == 0 ? 0 : 1, 0, 0),
                    Background = r == 0 ? Ui.Brush(ThemeTokens.SurfaceSunken) : Brushes.Transparent,
                    Padding = new Thickness(10, 5),
                    Child = cell,
                };
                Grid.SetRow(border, r);
                Grid.SetColumn(border, c);
                grid.Children.Add(border);
            }
        }
        return new Border
        {
            BorderBrush = Ui.Brush(ThemeTokens.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = grid,
        };
    }

    // A table cell's words, formatted, with its links clickable.
    private TextBlock Cell(string content, bool header)
    {
        var tb = new TextBlock
        {
            FontSize = _size - 0.5,
            FontWeight = header ? FontWeight.SemiBold : FontWeight.Normal,
            Foreground = Ui.Brush(ThemeTokens.TextPrimary),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 320,
        };
        var map = new List<(int, MdRun)>();
        int at = 0;
        InlineCollection inlines = tb.Inlines ??= new InlineCollection();
        foreach (MdRun r in MdInline.Parse(content))
        {
            var run = new Run(r.Text);
            if (r.Style.HasFlag(MdStyle.Bold)) run.FontWeight = FontWeight.Bold;
            if (r.Style.HasFlag(MdStyle.Italic)) run.FontStyle = FontStyle.Italic;
            var decorations = new TextDecorationCollection();
            if (r.Style.HasFlag(MdStyle.Strike)) decorations.AddRange(TextDecorations.Strikethrough);
            if (r.Target is not null)
            {
                decorations.AddRange(TextDecorations.Underline);
                run.Foreground = Ui.Brush(ThemeTokens.Link);
            }
            if (decorations.Count > 0) run.TextDecorations = decorations;
            if (r.Style.HasFlag(MdStyle.Code))
            {
                run.FontFamily = RichLine.Mono;
                run.FontSize = _size - 1.5;
                run.Background = Ui.Brush(ThemeTokens.SurfaceSunken);
            }
            inlines.Add(run);
            map.Add((at, r));
            at += r.Text.Length;
        }
        if (map.Count == 0) tb.Text = " ";
        tb.Tag = new InlineMap(map);
        tb.PointerMoved += (_, e) =>
        {
            string? target = CellLink(tb, e.GetPosition(tb));
            tb.Cursor = new Cursor(target is null ? StandardCursorType.Ibeam : StandardCursorType.Hand);
            ToolTip.SetTip(tb, target is null ? null : LinkTip(target, editable: false));
        };
        return tb;
    }

    private static string? CellLink(TextBlock tb, Point p)
    {
        if (tb.Tag is not InlineMap map) return null;
        TextHitTestResult hit = tb.TextLayout.HitTestPoint(p);
        if (!hit.IsInside) return null;
        int position = hit.CharacterHit.FirstCharacterIndex;
        foreach ((int at, MdRun run) in map.Runs)
            if (position >= at && position < at + run.Text.Length) return run.Target;
        return null;
    }

    // A click on a code block or table edits its text, at the line clicked. A link in a cell opens on Ctrl+click (a
    // middle-click: in a new window) and offers its menu on right-click; a plain click edits the table, link and all.
    private void OnBlockPressed(Row row, PointerPressedEventArgs e)
    {
        if (_sourceMode) return;
        PointerPointProperties props = e.GetCurrentPoint(row).Properties;
        TextBlock? tb = (e.Source as Visual)?.FindAncestorOfType<TextBlock>(includeSelf: true);
        if (tb is not null && CellLink(tb, e.GetPosition(tb)) is { } target)
        {
            bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            if (props.IsRightButtonPressed) { e.Handled = true; LinkMenu(tb, target); return; }
            if (props.IsMiddleButtonPressed) { e.Handled = true; Open(target, reveal: false, newWindow: true); return; }
            if (props.IsLeftButtonPressed && ctrl) { e.Handled = true; Open(target, reveal: false); return; }
        }
        if (!props.IsLeftButtonPressed) return;
        e.Handled = true;
        MdBlock b = row.Block;
        if (tb?.Tag is CodeMap code)
        {
            string text = tb.Text ?? "";
            int pos = Math.Clamp(tb.TextLayout.HitTestPoint(e.GetPosition(tb)).TextPosition, 0, text.Length);
            int newlines = text[..pos].Count(c => c == '\n');
            int lineStart = pos == 0 ? 0 : text.LastIndexOf('\n', pos - 1) + 1;
            ActivateRaw(b, code.FirstLine + newlines, pos - lineStart);
            return;
        }
        ActivateRaw(b, b.FirstLine, 0);
    }

    // ── Focus ─────────────────────────────────────────────────────────────────────────────────────────────

    private IInputElement? Focused() => TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();

    private (Row Row, RichLine Line)? FocusedLine() =>
        Focused() is RichLine line && line.FindAncestorOfType<Row>() is { } row && row.Parent == _rows ? (row, line) : null;

    /// <summary>Puts the keyboard on <paramref name="line"/>, at <paramref name="col"/> in its markdown (past the end
    /// means the end).</summary>
    private void FocusLine(int line, int col)
    {
        if (_sourceMode) return;
        line = Math.Clamp(line, 0, _lines.Count - 1);
        if (RowAt(line) is not { } row) return;
        if (row.Line is { } rich)
        {
            int content = Math.Clamp(col - row.Prefix.Length, 0, rich.Source.Length);
            FocusSoon(rich);
            rich.SetCaret(rich.Line.ToDisplay(content));
        }
        else ActivateRaw(row.Block, line, col);
    }

    // Focus now if it's in a window, else as soon as it is (the editor may not be shown yet).
    private static void FocusSoon(InputElement target)
    {
        if (TopLevel.GetTopLevel(target) is not null) target.Focus();
        else Dispatcher.UIThread.Post(() => target.Focus(), DispatcherPriority.Loaded);
    }

    private void StopIfFocusLeft()
    {
        if (_rebuilding) return;
        if (_rawLine >= 0 && Focused() != _raw)
        {
            _rawLine = -1;
            Rebuild();
        }
        if (!IsEditing)
        {
            ClearCross();
            EditEnded?.Invoke();
        }
    }

    // ── Typing in a line ──────────────────────────────────────────────────────────────────────────────────

    private void OnLineEdited(Row row)
    {
        RichLine rich = row.Line!;
        int index = row.Block.FirstLine;
        string line = row.Prefix + rich.Source;
        int fromEnd = rich.Source.Length - rich.SourceCaret;
        BeginChange(typing: true);
        if (MdEdit.InputRule(line) is { } ruled) line = ruled; // "[ ] " makes a box to tick
        _lines[index] = line;
        MdBlock now = MdBlocks.ParseLine(line) with { FirstLine = index };
        if (Reshaped(row.Block, now))
        {
            // "### " made a heading, "- " a bullet, "1. " a numbered item: draw the line again in its new shape, the caret
            // where it was in the words.
            Rebuild((index, line.Length - fromEnd));
        }
        else
        {
            row.Block = now;
            row.Tag = null; // its words changed: don't reuse it for its old ones
            rich.Placeholder = EmptyNote ? _placeholder : null;
        }
        EndChange(immediate: false);
    }

    // Does the line need drawing again? Typing words doesn't; a new marker does.
    private static bool Reshaped(MdBlock was, MdBlock now)
    {
        static MdKind Plain(MdKind k) => k == MdKind.Blank ? MdKind.Paragraph : k;
        if (Plain(was.Kind) != Plain(now.Kind)) return true;
        if (now.Kind is MdKind.Paragraph or MdKind.Blank or MdKind.Rule) return false;
        return was.Level != now.Level || was.Indent != now.Indent || was.Marker != now.Marker || was.Checked != now.Checked || was.ContentStart != now.ContentStart;
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (InPopover(e.Source)) return;
        if (CrossActive) { OnCrossKey(e); return; }
        if (e.Source is RichLine line && line.FindAncestorOfType<Row>() is { } row && row.Parent == _rows) OnLineKey(row, line, e);
        else if (e.Source == _raw && _rawLine >= 0) OnRawKey(e);
    }

    private void OnLineKey(Row row, RichLine line, KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        switch (e.Key)
        {
            case Key.Enter when !ctrl && !alt:
                e.Handled = true;
                Split(row, line, plain: shift);
                break;
            case Key.Back when !line.HasSelection && line.Caret == 0:
                e.Handled = true; // Ctrl or not: the marker goes, then the line joins the one above
                BackspaceAtStart(row, line);
                break;
            case Key.Delete when !line.HasSelection && line.Caret == line.Text.Length:
                e.Handled = true;
                DeleteAtEnd(row);
                break;
            case Key.Up when shift && !alt && line.OnFirstLine:
            case Key.Left when shift && !ctrl && line.Caret == 0:
                if (RowIndex(row) is var up && up > 0)
                {
                    e.Handled = true;
                    SetCross(new Pos(up, line.Anchor), new Pos(up - 1, e.Key == Key.Left ? Length(up - 1) : Math.Min(line.Caret, Length(up - 1))));
                }
                break;
            case Key.Down when shift && !alt && line.OnLastLine:
            case Key.Right when shift && !ctrl && line.Caret == line.Text.Length:
                if (RowIndex(row) is var down && down >= 0 && down < _rows.Children.Count - 1)
                {
                    e.Handled = true;
                    SetCross(new Pos(down, line.Anchor), new Pos(down + 1, e.Key == Key.Right ? 0 : Math.Min(line.Caret, Length(down + 1))));
                }
                break;
            case Key.Home when ctrl && shift:
            case Key.End when ctrl && shift:
                if (_rows.Children.Count > 1)
                {
                    e.Handled = true;
                    int last = _rows.Children.Count - 1;
                    SetCross(new Pos(RowIndex(row), line.Anchor), e.Key == Key.Home ? new Pos(0, 0) : new Pos(last, Length(last)));
                }
                break;
            case Key.A when ctrl && !shift:
                if (_rows.Children.Count > 1) { e.Handled = true; SelectAll(); }
                break;
            case Key.C when ctrl && !shift && line.HasSelection:
            case Key.Insert when ctrl && line.HasSelection:
                e.Handled = true;
                Copy(LineSelectionMarkdown(row, line));
                break;
            case Key.X when ctrl && !shift && line.HasSelection:
                e.Handled = true;
                Copy(LineSelectionMarkdown(row, line));
                line.ReplaceSelection("");
                break;
            case Key.Up when !alt && !shift && line.OnFirstLine:
                e.Handled = true;
                MoveTo(row, line, -1);
                break;
            case Key.Down when !alt && !shift && line.OnLastLine:
                e.Handled = true;
                MoveTo(row, line, +1);
                break;
            case Key.Left when !shift && !ctrl && !line.HasSelection && line.Caret == 0 && row.Block.FirstLine > 0:
                e.Handled = true;
                FocusLine(row.Block.FirstLine - 1, int.MaxValue / 2);
                break;
            case Key.Right when !shift && !ctrl && !line.HasSelection && line.Caret == line.Text.Length && row.Block.EndLine < _lines.Count:
                e.Handled = true;
                FocusLine(row.Block.EndLine, RowAt(row.Block.EndLine)?.Prefix.Length ?? 0);
                break;
            case Key.Tab when !ctrl && !alt && row.Block.IsListItem:
                e.Handled = true;
                Nest(row, line, outdent: shift);
                break;
            case Key.B when ctrl && !shift:
                e.Handled = true;
                ToggleStyle(row, line, MdStyle.Bold);
                break;
            case Key.I when ctrl && !shift:
                e.Handled = true;
                ToggleStyle(row, line, MdStyle.Italic);
                break;
            case Key.Z when ctrl && !shift:
                e.Handled = true;
                Undo();
                break;
            case Key.Y when ctrl:
            case Key.Z when ctrl && shift:
                e.Handled = true;
                Redo();
                break;
        }
    }

    private static int Col(Row row, RichLine line) => row.Prefix.Length + line.SourceCaret;

    private void Split(Row row, RichLine rich, bool plain)
    {
        int index = row.Block.FirstLine;
        string content = rich.Source;
        int caret = rich.Caret;
        if (rich.HasSelection)
        {
            content = rich.Line.Delete(rich.SelectionStart, rich.SelectionEnd);
            caret = rich.SelectionStart;
        }
        var words = new MdLine(content);
        string line = row.Prefix + content;
        bool listy = row.Block.IsListItem || row.Block.Kind == MdKind.Quote;
        (int, int) focus;
        BeginChange(typing: false);
        if (!plain && listy && words.Text.Trim().Length == 0)
        {
            // Enter on an empty item: out a level, then out of the list.
            _lines[index] = MdEdit.EndItem(line);
            focus = (index, _lines[index].Length);
        }
        else if (caret == 0 && words.Text.Length > 0)
        {
            // Enter at the start: an empty line (or item) above, the words staying put.
            string above = plain || !listy ? "" : MdEdit.Continuation(line);
            _lines[index] = line;
            _lines.Insert(index, above);
            focus = (index + 1, row.Prefix.Length);
        }
        else
        {
            (string before, string after) = words.SplitAt(caret);
            string next = plain ? "" : MdEdit.Continuation(line);
            _lines[index] = row.Prefix + before;
            _lines.Insert(index + 1, next + after);
            focus = (index + 1, next.Length);
            // "```" then Enter opens a code block, and closes it below so the rest of the note stays as it is.
            if (row.Prefix.Length == 0 && MdBlocks.MissingClose(_lines, index) is { } fence) _lines.Insert(index + 2, fence);
        }
        Rebuild(focus);
        EndChange(immediate: false);
    }

    private void BackspaceAtStart(Row row, RichLine rich)
    {
        int index = row.Block.FirstLine;
        MdBlock b = row.Block;
        if (row.Prefix.Length > 0)
        {
            // An item's marker goes first (a nested one steps out a level); a heading or quote becomes a plain line.
            string line = _lines[index];
            string changed = b.IsListItem && b.Indent > 0 ? MdEdit.Outdent(line) : line[b.ContentStart..];
            BeginChange(typing: false);
            _lines[index] = changed;
            Rebuild((index, changed.Length - rich.Source.Length));
            EndChange(immediate: false);
            return;
        }
        if (index == 0) return;
        if (RowAt(index - 1) is not { } prev) return;
        if (prev.Block.IsMultiLine)
        {
            if (rich.Source.Length > 0) { FocusLine(index - 1, int.MaxValue / 2); return; }
            BeginChange(typing: false);
            _lines.RemoveAt(index);
            Rebuild(keepFocus: false);
            ActivateRaw(prev.Block, prev.Block.EndLine - 1, int.MaxValue / 2);
            EndChange(immediate: false);
            return;
        }
        BeginChange(typing: false);
        (int, int) focus;
        if (prev.Block.Kind is MdKind.Blank or MdKind.Rule)
        {
            _lines.RemoveAt(index - 1); // a blank line or a rule above just goes
            focus = (index - 1, 0);
        }
        else
        {
            string above = _lines[index - 1];
            _lines[index - 1] = above + rich.Source;
            _lines.RemoveAt(index);
            focus = (index - 1, above.Length);
        }
        Rebuild(focus);
        EndChange(immediate: false);
    }

    private void DeleteAtEnd(Row row)
    {
        int index = row.Block.FirstLine;
        if (index + 1 >= _lines.Count || RowAt(index + 1) is not { } next || next.Block.IsMultiLine) return;
        BeginChange(typing: false);
        string line = _lines[index];
        if (next.Block.Kind is MdKind.Blank or MdKind.Rule) _lines.RemoveAt(index + 1);
        else
        {
            string below = _lines[index + 1];
            _lines[index] = line + (next.Prefix.Length > 0 ? below[next.Block.ContentStart..] : below);
            _lines.RemoveAt(index + 1);
        }
        Rebuild((index, line.Length));
        EndChange(immediate: false);
    }

    private void Nest(Row row, RichLine rich, bool outdent)
    {
        int index = row.Block.FirstLine;
        string line = _lines[index];
        string changed = outdent ? MdEdit.Outdent(line) : MdEdit.Indent(line);
        if (changed == line) return;
        int col = Col(row, rich);
        BeginChange(typing: false);
        _lines[index] = changed;
        Rebuild((index, col + changed.Length - line.Length));
        EndChange(immediate: false);
    }

    private void ToggleStyle(Row row, RichLine rich, MdStyle style)
    {
        int start = rich.SelectionStart, end = rich.SelectionEnd;
        if (start == end) (start, end) = rich.Line.WordAt(rich.Caret);
        if (start == end) return;
        string source = rich.Line.ToggleStyle(start, end, style);
        BeginChange(typing: false);
        rich.SetSource(source);
        rich.SetCaret(end, start);
        _lines[row.Block.FirstLine] = row.Prefix + source;
        row.Tag = null;
        EndChange(immediate: false);
    }

    private void Tick(Row row, bool ticked)
    {
        int index = row.Block.FirstLine;
        if (row.Block.Checked == ticked) return;
        BeginChange(typing: false);
        _lines[index] = MdEdit.ToggleTask(_lines[index]);
        MdBlock now = MdBlocks.ParseLine(_lines[index]) with { FirstLine = index };
        row.Block = now;
        row.Prefix = _lines[index][..now.ContentStart];
        row.Tag = null;
        if (row.Line is { } line) line.Struck = now.Checked;
        EndChange(immediate: true);
    }

    // Up or Down off the edge of a line: into the next one, keeping the caret's place across.
    private void MoveTo(Row row, RichLine rich, int direction)
    {
        var rows = Rows.ToList();
        int i = rows.IndexOf(row) + direction;
        if (i < 0) { rich.SetCaret(0); return; }
        if (i >= rows.Count)
        {
            if (_lines[^1].Trim().Length == 0) { rich.SetCaret(rich.Text.Length); return; }
            BeginChange(typing: false);
            _lines.Add("");
            Rebuild((_lines.Count - 1, 0));
            EndChange(immediate: false);
            return;
        }
        Row target = rows[i];
        if (target.Line is { } next)
        {
            double x = rich.TranslatePoint(new Point(rich.CaretX, 0), this)?.X ?? 0;
            double left = next.TranslatePoint(new Point(0, 0), this)?.X ?? 0;
            next.Focus();
            next.PlaceAtX(x - left, lastLine: direction < 0);
        }
        else ActivateRaw(target.Block, direction < 0 ? target.Block.EndLine - 1 : target.Block.FirstLine, 0);
    }

    // ── Selecting across lines ────────────────────────────────────────────────────────────────────────────

    private bool CrossActive => _crossAnchor is { } a && _crossFocus is { } f && a.Row != f.Row;

    private int RowIndex(Row row) => _rows.Children.IndexOf(row);

    private Row RowOf(int index) => (Row)_rows.Children[index];

    // How long a row is, as a selection counts it: its words, or 1 for a block taken whole.
    private int Length(int index) => RowOf(index).Line?.Text.Length ?? 1;

    private (Pos Start, Pos End) Ordered =>
        _crossAnchor!.Value.CompareTo(_crossFocus!.Value) <= 0 ? (_crossAnchor.Value, _crossFocus.Value) : (_crossFocus.Value, _crossAnchor.Value);

    // Selects from anchor to focus. Within one line it's that line's own selection; across lines it's the note's, drawn
    // on every line it touches.
    private void SetCross(Pos anchor, Pos focus)
    {
        int count = _rows.Children.Count;
        anchor = new Pos(Math.Clamp(anchor.Row, 0, count - 1), anchor.Offset);
        focus = new Pos(Math.Clamp(focus.Row, 0, count - 1), focus.Offset);
        if (anchor.Row == focus.Row)
        {
            ClearCross();
            if (RowOf(focus.Row).Line is { } line)
            {
                line.Focus();
                line.SetCaret(focus.Offset, anchor.Offset);
            }
            return;
        }
        _crossAnchor = anchor;
        _crossFocus = focus;
        // The keyboard stays in the note (on a line the selection touches) so the keys still come here.
        if (FocusedLine() is null && RowOf(anchor.Row).Line is { } keys) keys.Focus();
        PaintCross();
    }

    private void SelectAll()
    {
        int last = _rows.Children.Count - 1;
        if (last == 0)
        {
            if (RowOf(0).Line is { } only) { only.Focus(); only.SetCaret(only.Text.Length, 0); }
            return;
        }
        SetCross(new Pos(0, 0), new Pos(last, Length(last)));
    }

    private void PaintCross()
    {
        (Pos start, Pos end) = Ordered;
        for (int i = 0; i < _rows.Children.Count; i++)
        {
            Row row = RowOf(i);
            bool inside = i >= start.Row && i <= end.Row;
            if (row.Line is { } line && row.Block.Kind != MdKind.Rule)
            {
                if (!inside) { line.Highlight = null; continue; }
                int from = i == start.Row ? start.Offset : 0;
                int to = i == end.Row ? end.Offset : line.Text.Length;
                line.SetCaret(line.Caret); // its own selection gives way to the note's
                line.Highlight = (from, to, i < end.Row);
            }
            else
            {
                // A code block, table or rule is selected whole or not at all.
                bool whole = inside && (i > start.Row || start.Offset == 0) && (i < end.Row || end.Offset >= Length(i));
                row.Background = whole ? Ui.Brush(ThemeTokens.AccentMuted) : Brushes.Transparent;
            }
        }
    }

    private void ClearCross()
    {
        if (_crossAnchor is null && _crossFocus is null) return;
        _crossAnchor = _crossFocus = null;
        foreach (Row row in Rows)
        {
            if (row.Line is { } line) line.Highlight = null;
            row.Background = Brushes.Transparent;
        }
    }

    // Esc or a plain arrow: the selection goes, the caret at its start or end.
    private void CollapseCross(bool toEnd)
    {
        (Pos start, Pos end) = Ordered;
        Pos at = toEnd ? end : start;
        ClearCross();
        Row row = RowOf(at.Row);
        if (row.Line is { } line) { line.Focus(); line.SetCaret(at.Offset); }
        else FocusLine(at.Offset >= 1 ? row.Block.EndLine - 1 : row.Block.FirstLine, at.Offset >= 1 ? int.MaxValue / 2 : 0);
    }

    /// <summary>The markdown under a selection across lines: a line taken from its start keeps its marker, and a code
    /// block or table comes whole.</summary>
    private string CrossMarkdown()
    {
        (Pos start, Pos end) = Ordered;
        var parts = new List<string>();
        for (int i = start.Row; i <= end.Row; i++)
        {
            Row row = RowOf(i);
            if (row.Line is { } line)
            {
                int from = i == start.Row ? start.Offset : 0;
                int to = i == end.Row ? end.Offset : line.Text.Length;
                string words = from == 0 && to >= line.Text.Length ? line.Source : line.Line.SourceOf(from, to);
                parts.Add((from == 0 ? row.Prefix : "") + words);
            }
            else if (!(i == start.Row && start.Offset >= 1) && !(i == end.Row && end.Offset <= 0))
                parts.AddRange(_lines.GetRange(row.Block.FirstLine, row.Block.LineCount));
        }
        return string.Join("\n", parts);
    }

    /// <summary>The markdown under a selection within one line: the whole line takes its marker with it.</summary>
    private static string LineSelectionMarkdown(Row row, RichLine line) =>
        line.SelectionStart == 0 && line.SelectionEnd >= line.Text.Length
            ? row.Prefix + line.Source
            : line.Line.SourceOf(line.SelectionStart, line.SelectionEnd);

    // Deletes everything selected across lines: the first line keeps what's before the selection (and its marker, unless
    // the selection took whole lines), joined to what's after it in the last.
    private void DeleteCross(bool immediate = false)
    {
        (Pos s, Pos e) = Ordered;
        // A block at an end counts only if the selection takes it: "after" a block at the start means from the next row.
        if (RowOf(s.Row).Line is null && s.Offset >= 1) s = new Pos(s.Row + 1, 0);
        if (RowOf(e.Row).Line is null && e.Offset <= 0) e = new Pos(e.Row - 1, Length(e.Row - 1));
        if (s.CompareTo(e) >= 0) { ClearCross(); return; }
        Row first = RowOf(s.Row), last = RowOf(e.Row);
        string before = first.Line is { } a ? a.Line.SplitAt(s.Offset).Before : "";
        string after = last.Line is { } b ? b.Line.SplitAt(e.Offset).After : "";
        bool wholeLines = s.Offset == 0 && e.Offset >= Length(e.Row);
        string prefix = first.Line is not null && !wholeLines ? first.Prefix : "";
        int from = first.Block.FirstLine, to = last.Block.EndLine;
        ClearCross();
        BeginChange(typing: false);
        _lines.RemoveRange(from, to - from);
        _lines.Insert(from, prefix + before + after);
        Rebuild((from, prefix.Length + before.Length));
        EndChange(immediate);
    }

    private void OnCrossKey(KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (e.Key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt) return;
        Pos f = _crossFocus!.Value;
        int last = _rows.Children.Count - 1;
        string Words(int row) => RowOf(row).Line?.Text ?? " ";
        switch (e.Key)
        {
            case Key.Left when shift:
                SetCross(_crossAnchor!.Value, f.Offset > 0 ? new Pos(f.Row, ctrl ? MdEdit.TokenLeft(Words(f.Row), f.Offset) : f.Offset - 1)
                    : f.Row > 0 ? new Pos(f.Row - 1, Length(f.Row - 1)) : f);
                break;
            case Key.Right when shift:
                SetCross(_crossAnchor!.Value, f.Offset < Length(f.Row) ? new Pos(f.Row, ctrl ? MdEdit.TokenRight(Words(f.Row), f.Offset) : f.Offset + 1)
                    : f.Row < last ? new Pos(f.Row + 1, 0) : f);
                break;
            case Key.Up when shift:
                SetCross(_crossAnchor!.Value, f.Row > 0 ? new Pos(f.Row - 1, Math.Min(f.Offset, Length(f.Row - 1))) : new Pos(0, 0));
                break;
            case Key.Down when shift:
                SetCross(_crossAnchor!.Value, f.Row < last ? new Pos(f.Row + 1, Math.Min(f.Offset, Length(f.Row + 1))) : new Pos(last, Length(last)));
                break;
            case Key.Home when shift:
                SetCross(_crossAnchor!.Value, ctrl ? new Pos(0, 0) : new Pos(f.Row, 0));
                break;
            case Key.End when shift:
                SetCross(_crossAnchor!.Value, ctrl ? new Pos(last, Length(last)) : new Pos(f.Row, Length(f.Row)));
                break;
            case Key.Left or Key.Up or Key.Home or Key.PageUp:
                CollapseCross(toEnd: false);
                break;
            case Key.Right or Key.Down or Key.End or Key.PageDown:
                CollapseCross(toEnd: true);
                break;
            case Key.Back or Key.Delete:
                DeleteCross();
                break;
            case Key.Enter:
                DeleteCross();
                if (FocusedLine() is { } at) Split(at.Row, at.Line, plain: shift);
                break;
            case Key.Tab when !ctrl:
                NestSelected(outdent: shift);
                break;
            case Key.A when ctrl:
                SelectAll();
                break;
            case Key.C when ctrl:
            case Key.Insert when ctrl:
                Copy(CrossMarkdown());
                break;
            case Key.X when ctrl:
                Copy(CrossMarkdown());
                DeleteCross();
                break;
            case Key.V when ctrl:
            case Key.Insert when shift:
                DeleteCross();
                if (FocusedLine() is { } paste) Paste(paste.Row);
                break;
            case Key.Z when ctrl && !shift:
                Undo();
                break;
            case Key.Y when ctrl:
            case Key.Z when ctrl && shift:
                Redo();
                break;
            default:
                return; // anything else (a letter) arrives as text: see OnTextInputTunnel
        }
        e.Handled = true;
    }

    // Typing over a selection across lines replaces all of it.
    // The link popover's boxes and buttons are the popover's: none of the note's keys, typing or presses apply there.
    private static bool InPopover(object? source) => (source as Visual)?.FindAncestorOfType<LinkPopover>(includeSelf: true) is not null;

    private void OnTextInputTunnel(object? sender, TextInputEventArgs e)
    {
        if (InPopover(e.Source)) return;
        if (!CrossActive || string.IsNullOrEmpty(e.Text) || e.Text.All(char.IsControl)) return;
        e.Handled = true;
        string text = new(e.Text.Where(c => !char.IsControl(c)).ToArray());
        DeleteCross();
        FocusedLine()?.Line.ReplaceSelection(text);
    }

    // Tab with lines selected nests every list item among them, keeping the selection.
    private void NestSelected(bool outdent)
    {
        (Pos start, Pos end) = Ordered;
        (Pos anchor, Pos focus) = (_crossAnchor!.Value, _crossFocus!.Value);
        var changes = new List<(int Line, string Text)>();
        for (int i = start.Row; i <= end.Row; i++)
        {
            Row row = RowOf(i);
            if (!row.Block.IsListItem) continue;
            string line = _lines[row.Block.FirstLine];
            string changed = outdent ? MdEdit.Outdent(line) : MdEdit.Indent(line);
            if (changed != line) changes.Add((row.Block.FirstLine, changed));
        }
        if (changes.Count == 0) return;
        BeginChange(typing: false);
        foreach ((int line, string text) in changes) _lines[line] = text;
        Rebuild(keepFocus: false);
        SetCross(anchor, focus);
        EndChange(immediate: false);
    }

    // A click with Shift extends the selection to where it lands; any other click drops a selection across lines.
    private void OnPressTunnel(object? sender, PointerPressedEventArgs e)
    {
        if (_sourceMode || InPopover(e.Source)) return;
        PointerPointProperties props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed && CrossActive)
        {
            e.Handled = true;
            CrossMenu(e.Source as Control ?? this);
            return;
        }
        if (!props.IsLeftButtonPressed) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (shift && (CrossActive || FocusedLine() is not null) && PosAt(e.GetPosition(_rows)) is { } hit)
        {
            Pos anchor = _crossAnchor ?? (FocusedLine() is { } f ? new Pos(RowIndex(f.Row), f.Line.Anchor) : hit);
            if (anchor.Row != hit.Row)
            {
                e.Handled = true;
                SetCross(anchor, hit);
                return;
            }
        }
        if (CrossActive) ClearCross();

        // A press off the words (a line's margin, a list item's gutter, the space below the note) puts the caret at the
        // nearest place and starts a drag from there, as a press on the words does. The words, a checkbox, a link and a
        // code block or table handle their own presses.
        if (shift || e.ClickCount > 1 || e.Source is not Visual source) return;
        if (source.FindAncestorOfType<RichLine>(includeSelf: true) is not null || source.FindAncestorOfType<TickBox>(includeSelf: true) is not null) return;
        if (source.FindAncestorOfType<Row>(includeSelf: true) is { Line: null }) return;
        if (PosAt(e.GetPosition(_rows)) is not { } at || RowOf(at.Row).Line is not { } line) return;
        e.Handled = true;
        line.Focus();
        line.SetCaret(at.Offset);
        _dragFrom = at;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragFrom is not { } from || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (PosAt(e.GetPosition(_rows)) is { } at) SetCross(from, at);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragFrom is null) return;
        _dragFrom = null;
        e.Pointer.Capture(null);
    }

    // A drag that leaves the line it started in selects across lines; back inside it, it's that line's own again.
    private void OnDragMoved(Row row, RichLine line, PointerEventArgs e)
    {
        if (PosAt(e.GetPosition(_rows)) is not { } hit) return;
        int origin = RowIndex(row);
        if (hit.Row == origin)
        {
            if (CrossActive)
            {
                int anchor = _crossAnchor!.Value.Offset; // back in the line it started in: its own selection again
                ClearCross();
                line.SetCaret(hit.Offset, anchor);
            }
            return;
        }
        SetCross(_crossAnchor is { } a && a.Row == origin ? a : new Pos(origin, line.Anchor), hit);
    }

    // The place in the note under a point (in the rows' coordinates): above the first line is its start, below the last
    // its end, a code block or table its start or end by which half.
    private Pos? PosAt(Point p)
    {
        int count = _rows.Children.Count;
        if (count == 0) return null;
        for (int i = 0; i < count; i++)
        {
            Row row = RowOf(i);
            Rect b = row.Bounds;
            if (i == 0 && p.Y < b.Top) return new Pos(0, 0);
            if (p.Y < b.Bottom || i == count - 1)
            {
                if (i == count - 1 && p.Y >= b.Bottom) return new Pos(i, Length(i));
                if (row.Line is { } line && _rows.TranslatePoint(p, line) is { } inLine)
                    return new Pos(i, line.PositionAt(new Point(inLine.X, Math.Clamp(inLine.Y, 0, Math.Max(0, line.Bounds.Height - 1)))));
                return new Pos(i, p.Y < b.Top + b.Height / 2 ? 0 : 1);
            }
        }
        return null;
    }

    private void CrossMenu(Control at)
    {
        MenuItem Item(string header, Action act)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => act();
            return item;
        }
        var menu = new MenuFlyout
        {
            Placement = PlacementMode.Pointer,
            Items =
            {
                Item("Cut", () => { Copy(CrossMarkdown()); DeleteCross(); }),
                Item("Copy", () => Copy(CrossMarkdown())),
                Item("Paste", () => { DeleteCross(); if (FocusedLine() is { } f) Paste(f.Row); }),
            },
        };
        menu.ShowAt(at, showAtPointer: true);
    }

    // ── Code blocks and tables: their text, while they're edited ─────────────────────────────────────────

    private void ActivateRaw(MdBlock block, int line, int col)
    {
        if (_sourceMode) return;
        _rawLine = block.FirstLine;
        Rebuild(keepFocus: false);
        (int first, int count) = _rawRange;
        string text = _raw.Text ?? "";
        int offset;
        if (line < first) offset = 0;
        else if (line >= first + count) offset = text.Length;
        else
        {
            offset = 0;
            for (int i = first; i < line; i++) offset += _lines[i].Length + 1;
            offset += Math.Min(col, _lines[line].Length);
        }
        FocusSoon(_raw);
        _raw.CaretIndex = Math.Clamp(offset, 0, text.Length);
    }

    private void OnRawTyped()
    {
        if (_settingRaw || _rawLine < 0) return;
        string[] now = (_raw.Text ?? "").Replace("\r\n", "\n").Split('\n');
        (int first, int count) = _rawRange;
        if (_lines.GetRange(first, count).SequenceEqual(now)) return;
        BeginChange(typing: true);
        _lines.RemoveRange(first, count);
        _lines.InsertRange(first, now);
        int delta = now.Length - count;
        _rawRange = (first, now.Length);
        if (delta != 0)
        {
            bool after = false;
            foreach (Row r in Rows)
            {
                if (r.Block.FirstLine == _rawLine) { r.Block = r.Block with { LineCount = r.Block.LineCount + delta }; after = true; continue; }
                if (after) r.Block = r.Block with { FirstLine = r.Block.FirstLine + delta };
            }
        }
        EndChange(immediate: false);
    }

    private void OnRawKey(KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        string text = _raw.Text ?? "";
        int caret = Math.Clamp(_raw.CaretIndex, 0, text.Length);
        bool selected = _raw.SelectionStart != _raw.SelectionEnd;
        if (RowAt(_rawLine) is not { } row) return;
        bool code = row.Block.Kind == MdKind.Code;
        switch (e.Key)
        {
            case Key.Enter when ctrl:
                e.Handled = true;
                LeaveRawBelow(row, trimEmptyLast: false);
                break;
            case Key.Enter when code && !shift && caret == text.Length && text.EndsWith('\n'):
                e.Handled = true; // Enter on an empty last line leaves the code block
                LeaveRawBelow(row, trimEmptyLast: true);
                break;
            case Key.Up when !shift && !text[..caret].Contains('\n'):
                e.Handled = true;
                LeaveRaw(row, -1);
                break;
            case Key.Down when !shift && !text[caret..].Contains('\n'):
                e.Handled = true;
                LeaveRaw(row, +1);
                break;
            case Key.Back when !selected && caret == 0:
                e.Handled = true;
                if (code && text.Length == 0)
                {
                    // Backspace in an empty code block: it becomes a plain line.
                    int first = row.Block.FirstLine;
                    BeginChange(typing: false);
                    _lines.RemoveRange(first, row.Block.LineCount);
                    _lines.Insert(first, "");
                    _rawLine = -1;
                    Rebuild((first, 0));
                    EndChange(immediate: false);
                }
                else LeaveRaw(row, -1);
                break;
            case Key.Tab when code && !shift && !ctrl:
                e.Handled = true;
                _raw.SelectedText = "    ";
                break;
            case Key.Z when ctrl && !shift:
                e.Handled = true;
                Undo();
                break;
            case Key.Y when ctrl:
            case Key.Z when ctrl && shift:
                e.Handled = true;
                Redo();
                break;
        }
    }

    private void LeaveRaw(Row row, int direction)
    {
        int line = direction < 0 ? row.Block.FirstLine - 1 : row.Block.EndLine;
        if (line < 0) return;
        if (line >= _lines.Count) { LeaveRawBelow(row, trimEmptyLast: false); return; }
        _rawLine = -1;
        Rebuild(keepFocus: false);
        FocusLine(line, direction < 0 ? int.MaxValue / 2 : 0);
    }

    private void LeaveRawBelow(Row row, bool trimEmptyLast)
    {
        BeginChange(typing: false);
        int end = row.Block.EndLine;
        if (trimEmptyLast && _rawRange.Count > 0 && _lines[_rawRange.First + _rawRange.Count - 1].Length == 0)
        {
            _lines.RemoveAt(_rawRange.First + _rawRange.Count - 1);
            end--;
        }
        if (end >= _lines.Count || _lines[end].Trim().Length > 0) _lines.Insert(end, "");
        _rawLine = -1;
        Rebuild((end, 0));
        EndChange(immediate: false);
    }

    // ── Pasting and dropping ──────────────────────────────────────────────────────────────────────────────

    private async void Paste(Row row)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard || row.Line is not { } line) return;
        string? text = null;
        try { text = FileLinks(await clipboard.TryGetFilesAsync()) ?? await clipboard.TryGetTextAsync(); }
        catch (Exception ex) { Diagnostics.Swallowed(ex, "MarkdownEditor.Paste"); }
        if (string.IsNullOrEmpty(text) || row.Parent != _rows) return;
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (!text.Contains('\n'))
        {
            _typingRun = false; // a paste is a step of its own to undo
            string selected = line.Text[line.SelectionStart..line.SelectionEnd];
            line.ReplaceSelection(MdEdit.LinkSelection(selected, text) ?? text);
            _typingRun = false;
            return;
        }
        InsertLines(row, line, text, immediate: false);
    }

    // Lines pasted or dropped at the caret: the first joins the words before it, the last the words after.
    private void InsertLines(Row row, RichLine line, string text, bool immediate)
    {
        int index = row.Block.FirstLine;
        string content = line.HasSelection ? line.Line.Delete(line.SelectionStart, line.SelectionEnd) : line.Source;
        int caret = line.HasSelection ? line.SelectionStart : line.Caret;
        (string before, string after) = new MdLine(content).SplitAt(caret);
        string[] parts = text.Split('\n');
        BeginChange(typing: false);
        _lines[index] = row.Prefix + before + parts[0];
        for (int i = 1; i < parts.Length; i++) _lines.Insert(index + i, parts[i]);
        int last = index + parts.Length - 1;
        int col = _lines[last].Length;
        _lines[last] += after;
        Rebuild((last, col));
        EndChange(immediate);
    }

    private void AppendLines(string text)
    {
        BeginChange(typing: false);
        if (_lines[^1].Trim().Length == 0) _lines.RemoveAt(_lines.Count - 1);
        _lines.AddRange(text.Split('\n'));
        Rebuild();
        EndChange(immediate: true);
    }

    private static string? FileLinks(IEnumerable<IStorageItem>? items)
    {
        List<string> links = (items ?? []).Select(i => i.TryGetLocalPath()).OfType<string>().Select(LinkTargets.FileLink).ToList();
        return links.Count == 0 ? null : string.Join("\n", links);
    }

    // ── Links ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A link's tooltip: where it goes, and what a click does. <paramref name="editable"/>: a click edits the
    /// link (a line's), rather than the table it's in.</summary>
    public static string LinkTip(string target, bool editable)
    {
        (LinkKind kind, string resolved) = LinkTargets.Resolve(target);
        string click = editable ? "Click to edit" : "Click to edit the table";
        return kind switch
        {
            LinkKind.Web => $"{resolved}\n{click} · Ctrl+click to open · middle-click for a new window",
            LinkKind.Path => $"{resolved}\n{click} · Ctrl+click to open · right-click to show it in its folder",
            _ => $"{target}\n{click} · not a web address or a full path, so there's nothing to open",
        };
    }

    // A click on a link in a line: a card under it to change its words and where it goes. What's saved is checked against
    // the line as it was when the card opened, so a note changed meanwhile (another window) isn't written over.
    private void EditLink(Row row, RichLine line, MdLink link)
    {
        if (_sourceMode || row.Parent != _rows) return;
        ClearCross();
        int index = row.Block.FirstLine, position = link.TextStart;
        string source = line.Source;
        var card = new LinkPopover(link,
            save: (text, target) => SaveLink(index, source, position, text, target),
            open: target => Open(target, reveal: false),
            reveal: target => Open(target, reveal: true),
            copy: target => Copy(LinkTargets.Resolve(target) is { Kind: not LinkKind.None, Target: var resolved } ? resolved : target),
            cancel: () => CloseLinkPopover(refocus: true));
        _linkPopup.IsOpen = false;
        _linkAt = (line, link.TextEnd);
        _linkPopup.PlacementTarget = line;
        _linkPopup.PlacementRect = line.RangeBounds(link.TextStart, link.TextEnd);
        _linkPopup.Child = card;
        _linkPopup.IsOpen = true;
        card.FocusFirst();
    }

    // Esc or Cancel: nothing changes. The caret goes back to the end of the link when asked (a click elsewhere puts it
    // where it clicked instead).
    private void CloseLinkPopover(bool refocus)
    {
        if (!_linkPopup.IsOpen) return;
        _linkPopup.IsOpen = false;
        if (refocus && _linkAt is ({ } line, int end) && line.FindAncestorOfType<Row>() is { } row && row.Parent == _rows)
        {
            line.Focus();
            line.SetCaret(end);
        }
    }

    private void SaveLink(int index, string source, int position, string text, string target)
    {
        _linkPopup.IsOpen = false;
        if (RowAt(index) is not { Line: { } line } row || row.Block.FirstLine != index || line.Source != source) return;
        (string written, int caret) = line.Line.EditLink(position, text, target);
        if (written == source)
        {
            FocusLine(index, row.Prefix.Length + caret);
            return;
        }
        BeginChange(typing: false);
        _lines[index] = row.Prefix + written;
        Rebuild((index, row.Prefix.Length + caret));
        EndChange(immediate: true);
    }

    private void LinkMenu(Control at, string target, Action? edit = null)
    {
        (LinkKind kind, string resolved) = LinkTargets.Resolve(target);
        var menu = new MenuFlyout { Placement = PlacementMode.Pointer };
        MenuItem Item(string header, string icon, Action act)
        {
            var item = new MenuItem { Header = header, Icon = Ui.Icon(icon, 14, ThemeTokens.TextMuted) };
            item.Click += (_, _) => act();
            return item;
        }
        if (edit is not null) menu.Items.Add(Item("Edit link", Icons.Edit, edit));
        if (kind != LinkKind.None) menu.Items.Add(Item(kind == LinkKind.Web ? "Open in browser" : "Open", Icons.OpenWindow, () => Open(target, reveal: false)));
        if (kind == LinkKind.Web) menu.Items.Add(Item("Open in a new window", Icons.OpenWindow, () => Open(target, reveal: false, newWindow: true)));
        if (kind == LinkKind.Path) menu.Items.Add(Item("Show in folder", Icons.Folder, () => Open(target, reveal: true)));
        menu.Items.Add(Item("Copy link", Icons.Link, () => Copy(kind == LinkKind.None ? target : resolved)));
        menu.ShowAt(at, showAtPointer: true);
    }

    private async void Copy(string text)
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
        }
        catch (Exception ex) { Diagnostics.Swallowed(ex, "MarkdownEditor.Copy"); }
    }

    // Opening a path can stall on a network share that's gone, so it's done off the UI thread.
    private async void Open(string target, bool reveal, bool newWindow = false)
    {
        OpenOutcome outcome;
        try { outcome = await Task.Run(() => reveal ? _links.Reveal(target) : newWindow ? _links.OpenInNewWindow(target) : _links.Open(target)); }
        catch (Exception ex)
        {
            Diagnostics.Swallowed(ex, "MarkdownEditor.Open");
            outcome = OpenOutcome.Failed;
        }
        string shown = LinkTargets.Resolve(target).Target is { Length: > 0 } t ? t : target;
        switch (outcome)
        {
            case OpenOutcome.Missing: ShowStatus($"Can't find {shown}", ThemeTokens.Warning); break;
            case OpenOutcome.Failed: ShowStatus($"Windows couldn't open {shown}", ThemeTokens.Danger); break;
            case OpenOutcome.NotALink: ShowStatus($"“{target}” isn't a web address or a full path, so there's nothing to open.", ThemeTokens.TextMuted); break;
            case OpenOutcome.Revealed when !reveal: ShowStatus("Shown in its folder: a program or script is never run from a note.", ThemeTokens.TextMuted); break;
        }
    }

    private void ShowStatus(string text, string token)
    {
        _status.Text = text;
        _status.Foreground = Ui.Brush(token);
        _status.IsVisible = true;
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    // ── Undo ──────────────────────────────────────────────────────────────────────────────────────────────

    private (int Line, int Col)? CaretNow()
    {
        if (FocusedLine() is { } f) return (f.Row.Block.FirstLine, Col(f.Row, f.Line));
        if (_rawLine >= 0 && Focused() == _raw)
        {
            string text = _raw.Text ?? "";
            int caret = Math.Clamp(_raw.CaretIndex, 0, text.Length);
            int line = _rawRange.First, start = 0;
            for (int i = 0; i < caret; i++)
                if (text[i] == '\n') { line++; start = i + 1; }
            return (line, caret - start);
        }
        return null;
    }

    private Snapshot Capture() => new([.. _lines], CaretNow());

    // Before a change: the state it changes from goes on the undo stack. A run of typing is one step.
    private void BeginChange(bool typing)
    {
        if (!typing || !_typingRun)
        {
            _undo.Add(_shadow with { At = _shadow.At ?? CaretNow() });
            if (_undo.Count > UndoDepth) _undo.RemoveAt(0);
        }
        _redo.Clear();
        _typingRun = typing;
        _typingTimer.Stop();
        if (typing) _typingTimer.Start();
    }

    private void EndChange(bool immediate)
    {
        _shadow = Capture();
        Edited?.Invoke(immediate);
    }

    private void Undo() => Step(_undo, _redo);

    private void Redo() => Step(_redo, _undo);

    private void Step(List<Snapshot> from, List<Snapshot> to)
    {
        if (from.Count == 0) return;
        to.Add(Capture());
        Snapshot s = from[^1];
        from.RemoveAt(from.Count - 1);
        _lines = [.. s.Lines];
        _typingRun = false;
        _rawLine = -1;
        (int Line, int Col) at = s.At is { } a && a.Line < _lines.Count ? a : (Math.Min(CaretNow()?.Line ?? 0, _lines.Count - 1), 0);
        Rebuild(at);
        _shadow = Capture();
        Edited?.Invoke(false);
    }

    // ── The markdown itself ───────────────────────────────────────────────────────────────────────────────

    private void ToggleSourceMode()
    {
        if (!_sourceMode)
        {
            _rawLine = -1;
            _sourceMode = true;
            _sink.Focus();
            Rebuild(keepFocus: false);
            SetSource(Text);
            _rows.IsVisible = false;
            _source.IsVisible = true;
        }
        else
        {
            _sourceMode = false;
            _lines = MdBlocks.Lines(_source.Text);
            _source.IsVisible = false;
            _rows.IsVisible = true;
            _shadow = Capture();
            Rebuild(keepFocus: false);
            EditEnded?.Invoke();
        }
        PaintModeButton();
    }

    private void SetSource(string text)
    {
        _settingSource = true;
        _source.Text = text;
        _settingSource = false;
    }

    private void OnSourceTyped()
    {
        if (_settingSource || !_sourceMode) return;
        List<string> lines = MdBlocks.Lines(_source.Text);
        if (lines.SequenceEqual(_lines)) return;
        _lines = lines;
        _undo.Clear(); // the box has its own undo while it's up
        _redo.Clear();
        _shadow = Capture();
        Edited?.Invoke(false);
    }

    private void PaintModeButton()
    {
        _modeButton.Content = Ui.Icon(_sourceMode ? Icons.Preview : Icons.Code, 15, _sourceMode ? ThemeTokens.Accent : ThemeTokens.TextMuted);
        ToolTip.SetTip(_modeButton, _sourceMode ? "Show it formatted" : "Show the markdown");
    }
}
