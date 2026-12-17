using System.Globalization;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Remembar.App.Services;
using Remembar.Parsing;
using Remembar.Todos;

namespace Remembar.App.Views;

/// <summary>
/// The Kanban tab: Todo, In progress and Done. Drag a card between columns (or right-click it) to move it; Done is the same
/// as done everywhere else, so dropping a card there completes it and dragging it back reopens it. Done shows the last
/// <see cref="TaskViews.DoneVisibleFor"/> of work, newest first, so it never grows without end; search (the title bar)
/// finds older done tasks. Cards show the due date, the waiting badge, and notes/custom-reminder marks.
/// </summary>
/// <remarks>
/// The drag is done by hand rather than with OS drag-and-drop: the card's pointer is captured, a ghost copy follows it
/// on an overlay canvas, and the column under the pointer lights up. On release the column decides the new stage. A
/// press that never moves past a few pixels is a click, which opens the task.
/// </remarks>
internal sealed class KanbanView : Grid
{
    private const double DragThreshold = 5;

    private static readonly (TaskStage Stage, string Label, string Icon, string Token)[] Columns =
    [
        (TaskStage.Todo, Ui.StageLabel(TaskStage.Todo), Icons.Later, ThemeTokens.TextMuted),
        (TaskStage.Doing, Ui.StageLabel(TaskStage.Doing), Icons.Doing, ThemeTokens.Info),
        (TaskStage.Done, Ui.StageLabel(TaskStage.Done), Icons.Done, ThemeTokens.Success),
    ];

    private readonly IAppShell _shell;
    private readonly Action<string> _open;
    private readonly Dictionary<TaskStage, (Border Frame, StackPanel Cards, TextBlock Count)> _columns = [];
    private readonly Canvas _overlay = new() { IsHitTestVisible = false };
    private string _query = "";
    private string _who = TaskViews.Mine; // as the list's chips say (yours or everyone's from the settings)

    // The drag in progress, if any.
    private TodoItem? _dragItem;
    private Border? _dragCard;
    private Point _pressAt;
    private Point _grabOffset;
    private Border? _ghost;
    private TaskStage? _hover;

    public KanbanView(IAppShell shell, Action<string> open)
    {
        _shell = shell;
        _open = open;
        ColumnDefinitions = new ColumnDefinitions("*,*,*");
        Margin = new Thickness(16, 16, 16, 12);

        for (int i = 0; i < Columns.Length; i++)
        {
            (TaskStage stage, string label, string icon, string token) = Columns[i];
            var count = new TextBlock { FontSize = 12, Foreground = Ui.Brush(ThemeTokens.TextMuted), VerticalAlignment = VerticalAlignment.Center };
            var header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Margin = new Thickness(12, 10, 12, 6),
                Children =
                {
                    Ui.Icon(icon, 14, token),
                    new TextBlock { Text = label, FontWeight = FontWeight.SemiBold, Foreground = Ui.Brush(ThemeTokens.TextTitle), VerticalAlignment = VerticalAlignment.Center },
                    count,
                },
            };
            var cards = new StackPanel { Spacing = 8, Margin = new Thickness(8, 2, 8, 8) };
            var column = new DockPanel();
            DockPanel.SetDock(header, Dock.Top);
            column.Children.Add(header);
            if (stage == TaskStage.Done)
            {
                TextBlock note = Ui.Muted("Done in the last 2 days. Search finds older ones.", 11);
                note.Margin = new Thickness(12, 0, 12, 4);
                DockPanel.SetDock(note, Dock.Top);
                column.Children.Add(note);
            }
            else
            {
                Control add = InlineAdd(stage);
                DockPanel.SetDock(add, Dock.Bottom);
                column.Children.Add(add);
            }
            column.Children.Add(new ScrollViewer
            {
                Content = cards,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            });

            var frame = new Border
            {
                Margin = new Thickness(i == 0 ? 0 : 6, 0, i == Columns.Length - 1 ? 0 : 6, 0),
                CornerRadius = new CornerRadius(10),
                Background = Ui.Brush(ThemeTokens.SurfaceSunken),
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1.5),
                Child = column,
            };
            SetColumn(frame, i);
            Children.Add(frame);
            _columns[stage] = (frame, cards, count);
        }

        SetColumnSpan(_overlay, 3);
        Children.Add(_overlay);

        _shell.Store.Changed += Rebuild;
        _shell.SettingsChanged += Rebuild;
        Rebuild();
    }

    public void Detach()
    {
        _shell.Store.Changed -= Rebuild;
        _shell.SettingsChanged -= Rebuild;
    }

    /// <summary>Filters the cards; while searching, Done shows every matching done task, however old.</summary>
    public void SetQuery(string query)
    {
        _query = query.Trim();
        Rebuild();
    }

    public void Refresh() => Rebuild();

    /// <summary>Shows whose tasks the list does: yours, everyone's, or one person's.</summary>
    public void SetWho(string who)
    {
        _who = who;
        Rebuild();
    }

    private void Rebuild()
    {
        if (_dragItem is not null) return; // never pull the board out from under a drag; the drop rebuilds it
        var s = _shell.Settings;
        DateTime now = DateTime.Now;
        DateOnly today = DateOnly.FromDateTime(now);
        // Whose the list shows (yours by default); a search finds everyone's.
        if (_who is TaskViews.Mine or TaskViews.Everyone) _who = s.ShowEveryonesTasks ? TaskViews.Everyone : TaskViews.Mine;
        var items = TaskViews.Visible(_shell.Store.All, _query.Length > 0 ? TaskViews.Everyone : _who).Where(t => TaskViews.Matches(t, _query)).ToList();

        foreach ((TaskStage stage, _, _, _) in Columns)
        {
            (_, StackPanel cards, TextBlock count) = _columns[stage];
            List<(TodoItem Item, TodoBucket Bucket)> column = stage == TaskStage.Done && _query.Length > 0
                ? items.Where(t => t.Completed).OrderByDescending(t => t.CompletedUtc).Select(t => (t, TodoBucket.Other)).ToList()
                : TaskViews.Column(stage, items, now, DateTime.UtcNow, s.DefaultReminderMinutes, s.AllDayReminderTime);
            count.Text = column.Count.ToString(CultureInfo.CurrentCulture);
            cards.Children.Clear();
            foreach ((TodoItem item, TodoBucket bucket) in column) cards.Children.Add(Card(item, bucket, today));
            if (column.Count == 0)
            {
                TextBlock empty = Ui.Muted(stage switch
                {
                    TaskStage.Todo => "Nothing to do. Add one below.",
                    TaskStage.Doing => "Drag a task here when you start it.",
                    _ => "Nothing done recently.",
                }, 12);
                empty.Margin = new Thickness(6, 4);
                cards.Children.Add(empty);
            }
        }
    }

    // ── Cards ─────────────────────────────────────────────────────────────────────────────────────────────

    private Border Card(TodoItem item, TodoBucket bucket, DateOnly today)
    {
        bool done = item.Completed;
        var title = new TextBlock
        {
            Text = item.Title,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Ui.Brush(done ? ThemeTokens.TextMuted : ThemeTokens.TextPrimary),
            TextDecorations = done ? TextDecorations.Strikethrough : null,
        };

        var meta = new WrapPanel { ItemSpacing = 10, LineSpacing = 4, Margin = new Thickness(0, 6, 0, 0) };
        if (done && item.CompletedUtc is { } c)
            meta.Children.Add(new TextBlock { Text = $"Done {ItemEditor.Stamp(c)}", FontSize = 12, Foreground = Ui.Brush(ThemeTokens.TextFaint) });
        else if (item.DueDate is not null)
        {
            meta.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    Ui.Icon(Ui.Bucket(bucket).Icon, 12, Ui.Bucket(bucket).Token),
                    new TextBlock { Text = DueFormat.Due(item, today, CultureInfo.CurrentCulture), FontSize = 12, Foreground = Ui.Brush(Ui.Bucket(bucket).Token), VerticalAlignment = VerticalAlignment.Center },
                },
            });
        }
        if (Ui.NotesBadge(item, 12) is { } notes) meta.Children.Add(notes);
        if (item.ReminderMinutes is not null && !done) meta.Children.Add(Ui.Icon(Icons.Bell, 12, ThemeTokens.TextFaint));
        if (Ui.FollowUpBadge(item, DateTime.Now, _shell.Settings.AllDayReminderTime) is { } follow) meta.Children.Add(follow);

        // Whose it is, at the top right: chat heads (yours is the accent one).
        Control heads = Ui.ChatHeads(item.Owners, 18);
        heads.VerticalAlignment = VerticalAlignment.Top;
        heads.Margin = new Thickness(8, 0, 0, 0);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { title, heads } };
        Grid.SetColumn(heads, 1);
        var body = new StackPanel { Children = { head } };
        if (meta.Children.Count > 0) body.Children.Add(meta);
        // Flags on a line of their own, wrapping: a card is too narrow to run them beside the date.
        if (!done && Ui.FlagBadges(item, today, wrap: true) is { } flags)
        {
            flags.Margin = new Thickness(0, 4, 0, 0);
            body.Children.Add(flags);
        }

        var card = new Border
        {
            Padding = new Thickness(12, 10),
            CornerRadius = new CornerRadius(8),
            Background = Ui.Brush(ThemeTokens.SurfaceRaised),
            BorderBrush = Ui.Brush(ThemeTokens.Border),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = body,
        };
        card.PointerEntered += (_, _) => { if (_dragItem is null) card.BorderBrush = Ui.Brush(ThemeTokens.Accent); };
        card.PointerExited += (_, _) => card.BorderBrush = Ui.Brush(ThemeTokens.Border);
        card.PointerPressed += (_, e) => OnCardPressed(card, item, e);
        card.PointerMoved += (_, e) => OnCardMoved(e);
        card.PointerReleased += (_, e) => OnCardReleased(e);
        card.PointerCaptureLost += (_, _) => EndDrag(drop: null);
        return card;
    }

    private void ShowMenu(Control anchor, TodoItem item)
    {
        MenuItem Item(string header, Action onClick)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => onClick();
            return mi;
        }

        var menu = new ContextMenu();
        foreach ((TaskStage stage, string label, _, _) in Columns)
            if (stage != item.Stage) menu.Items.Add(Item($"Move to {label}", () => MoveTo(item, stage)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Edit…", () => _open(item.Id)));
        foreach (TaskFlag flag in item.Flags.ToList())
            menu.Items.Add(Item($"Clear flag: {FlagText.Describe(flag)}", () => _shell.Store.RemoveFlag(item.Id, flag.Id)));
        menu.Items.Add(Item("Delete", () => { _shell.Store.Delete(item.Id); _shell.ItemGone(item.Id); }));
        menu.Open(anchor);
    }

    private void MoveTo(TodoItem item, TaskStage stage)
    {
        if (item.Stage == stage) return;
        _shell.Store.SetStage(item.Id, stage);
        if (stage == TaskStage.Done) _shell.ItemGone(item.Id);
    }

    // ── Drag and drop ─────────────────────────────────────────────────────────────────────────────────────

    private void OnCardPressed(Border card, TodoItem item, PointerPressedEventArgs e)
    {
        PointerPointProperties props = e.GetCurrentPoint(card).Properties;
        if (props.IsRightButtonPressed) { e.Handled = true; ShowMenu(card, item); return; }
        if (!props.IsLeftButtonPressed) return;
        _dragItem = item;
        _dragCard = card;
        _pressAt = e.GetPosition(this);
        _grabOffset = e.GetPosition(card);
        e.Pointer.Capture(card);
        e.Handled = true;
    }

    private void OnCardMoved(PointerEventArgs e)
    {
        if (_dragItem is null || _dragCard is null) return;
        Point at = e.GetPosition(this);
        if (_ghost is null)
        {
            if (Math.Abs(at.X - _pressAt.X) + Math.Abs(at.Y - _pressAt.Y) < DragThreshold) return;
            _ghost = new Border
            {
                Width = _dragCard.Bounds.Width,
                Padding = new Thickness(12, 10),
                CornerRadius = new CornerRadius(8),
                Background = Ui.Brush(ThemeTokens.Overlay),
                BorderBrush = Ui.Brush(ThemeTokens.Accent),
                BorderThickness = new Thickness(1.5),
                BoxShadow = BoxShadows.Parse("0 8 20 0 #66000000"),
                Opacity = 0.95,
                Child = new TextBlock { Text = _dragItem.Title, TextWrapping = TextWrapping.Wrap, MaxLines = 3, Foreground = Ui.Brush(ThemeTokens.TextPrimary) },
            };
            _overlay.Children.Add(_ghost);
            _dragCard.Opacity = 0.35;
        }
        Canvas.SetLeft(_ghost, at.X - _grabOffset.X);
        Canvas.SetTop(_ghost, at.Y - _grabOffset.Y);
        SetHover(ColumnAt(at));
    }

    private void OnCardReleased(PointerReleasedEventArgs e)
    {
        if (_dragItem is null) return;
        TodoItem item = _dragItem;
        bool dragged = _ghost is not null;
        TaskStage? target = dragged ? ColumnAt(e.GetPosition(this)) : null;
        EndDrag(target);         // first, so the capture-lost below finds nothing left to cancel
        e.Pointer.Capture(null);
        if (!dragged) _open(item.Id);
        else if (target is { } stage) MoveTo(item, stage);
    }

    private void EndDrag(TaskStage? drop)
    {
        if (_dragItem is null) return;
        if (_ghost is not null) _overlay.Children.Remove(_ghost);
        if (_dragCard is not null) _dragCard.Opacity = 1;
        _ghost = null;
        _dragCard = null;
        _dragItem = null;
        SetHover(null);
        if (drop is null) Rebuild(); // a cancelled drag: settle anything that changed meanwhile
    }

    private TaskStage? ColumnAt(Point at)
    {
        foreach ((TaskStage stage, (Border frame, _, _)) in _columns)
        {
            if (frame.TranslatePoint(new Point(0, 0), this) is { } origin && new Rect(origin, frame.Bounds.Size).Contains(at))
                return stage;
        }
        return null;
    }

    private void SetHover(TaskStage? stage)
    {
        if (stage == _hover) return;
        _hover = stage;
        foreach ((TaskStage s, (Border frame, _, _)) in _columns)
        {
            bool lit = s == stage && _dragItem is not null && s != _dragItem.Stage;
            frame.BorderBrush = lit ? Ui.Brush(ThemeTokens.Accent) : Brushes.Transparent;
            frame.Background = Ui.Brush(lit ? ThemeTokens.AccentMuted : ThemeTokens.SurfaceSunken);
        }
    }

    // ── Inline add at the foot of Todo and In progress ─────────────────────────────────────────────────────────

    private Control InlineAdd(TaskStage stage)
    {
        var box = new TextBox
        {
            PlaceholderText = stage == TaskStage.Doing ? "+ Add something in progress" : "+ Add a task",
            Margin = new Thickness(8, 4, 8, 10),
            FontSize = 13,
        };
        ToolTip.SetTip(box, "Type a task, with a date if it has one (“call Bob friday”), then Enter");
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            string text = (box.Text ?? "").Trim();
            if (text.Length == 0) return;
            DueParse parse = DueParser.Parse(text, DateTime.Now, CultureInfo.CurrentCulture);
            (string title, ParsedDue? due) = parse.Title.Length == 0 ? (text, null) : (parse.Title, parse.Due);
            TodoItem added = _shell.Store.Add(title, due?.Date, due?.Time);
            if (stage != TaskStage.Todo) _shell.Store.SetStage(added.Id, stage);
            box.Text = "";
        };
        return box;
    }
}
