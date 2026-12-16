using System.Globalization;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Remembar.App.Services;
using Remembar.Markdown;
using Remembar.Parsing;
using Remembar.Settings;
using Remembar.Reminders;
using Remembar.Todos;

namespace Remembar.App.Views;

/// <summary>
/// One task, full view: a back link to its tab and, across from it, its status, "Flag" and a ⋯ menu (Delete). Then the
/// title, the due date (one <see cref="DueField"/>) with a reminder chip beside it counting down to the next alert
/// (click it for every reminder, in a modal), the task's flags, and notes (markdown, edited as it reads: see
/// <see cref="MarkdownEditor"/>). Opened from the list, the board, a reminder, or "New task" (a <b>draft</b>: nothing is
/// saved until Create).
/// </summary>
/// <remarks>
/// An existing task saves as it's edited: pickers at once, the title on ✓ or Enter, and the notes as you type (a moment
/// after you stop, at once for a ticked box, and whenever you leave them), so typing never fights a list repaint. The editor is built once per task and isn't rebuilt on store changes, so the box
/// you're typing in keeps its focus and caret while a toast's Done or another window changes the list; the parts that
/// can change under it (the chip, the flags) repaint on <see cref="Refresh"/>.
/// </remarks>
internal sealed class ItemEditor : Border
{
    private readonly IAppShell _shell;
    private readonly TodoItem _item;
    private readonly bool _draft;
    private readonly Action<string?> _back;
    private readonly string _backLabel;
    private readonly TextBox _title;
    private readonly ModalHost _modal;
    // As wide as the status it shows (it opens wider, to fit them all).
    private readonly ComboBox _status = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly MarkdownEditor _notes;
    private readonly DispatcherTimer _notesTimer;
    private bool _notesDirty;
    private readonly StackPanel _titleActions;
    private readonly StackPanel _activity = new() { Spacing = 2 };
    private bool _showAllActivity;
    private string _committedTitle;
    private readonly Button _chip;
    private readonly PathIcon _chipIcon = Ui.Icon(Icons.Bell, 14);
    private readonly TextBlock _chipText = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _flags = new() { Spacing = 6 };
    private readonly ContentControl _snooze = new();
    private readonly SessionsPanel? _sessions;

    /// <summary>Edits <paramref name="item"/>, or (null) a new task that's created when you press Create.</summary>
    /// <param name="back">Returns to the tab; given the new task's id when a draft was created, else null.</param>
    /// <param name="backLabel">The tab the back link names ("Tasks", "Kanban").</param>
    /// <param name="draftDue">A new task's due date and time to start from (a double-click on a calendar day).</param>
    /// <param name="openMeeting">Opens a meeting: an action from one links back to it.</param>
    public ItemEditor(IAppShell shell, TodoItem? item, Action<string?> back, string backLabel = "Tasks",
        (DateOnly Date, TimeOnly? Time)? draftDue = null, Action<string>? openMeeting = null)
    {
        _shell = shell;
        _draft = item is null;
        _item = item ?? new TodoItem { DueDate = draftDue?.Date, DueTime = draftDue?.Time };
        _back = back;
        _backLabel = backLabel;

        _title = new TextBox
        {
            Text = _item.Title,
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            PlaceholderText = _draft ? "What needs doing?" : "Title",
        };
        _committedTitle = _item.Title;
        // The title saves only when you say so (✓ or Enter), not on every keystroke or focus change, so one edit is one
        // change in the history. Leaving with it unsaved asks first.
        _title.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (_draft) Create(); else CommitTitle();
        };
        _titleActions = CommitButtons(CommitTitle, () => _title.Text = _committedTitle);
        _title.TextChanged += (_, _) => _titleActions.IsVisible = !_draft && (_title.Text ?? "") != _committedTitle;

        // Notes are markdown, saved as you type (the Activity folds a run of typing into one "Notes edited").
        _notes = new MarkdownEditor(shell.Links, "Notes. - [ ] makes a box to tick; paste a link or drop a file to link to it.", scrolls: false);
        _notes.SetText(_item.Notes);
        _notesTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _notesTimer.Tick += (_, _) => FlushNotes();
        _notes.Edited += immediate =>
        {
            if (_draft) { _item.Notes = _notes.Text; return; }
            _notesDirty = true;
            _notesTimer.Stop();
            if (immediate) FlushNotes();
            else _notesTimer.Start();
        };
        _notes.EditEnded += FlushNotes;
        DetachedFromVisualTree += (_, _) => FlushNotes();
        var notesField = new Border
        {
            BorderBrush = Ui.Brush(ThemeTokens.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(4, 6, 4, 0),
            MinHeight = 110,
            Child = _notes,
        };
        var notesHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        TextBlock notesCaption = Ui.Caption("Notes");
        notesCaption.VerticalAlignment = VerticalAlignment.Bottom;
        Button mode = _notes.ModeButton;
        mode.Margin = new Thickness(0, 4, 0, 0);
        Grid.SetColumn(mode, 1);
        notesHeader.Children.Add(notesCaption);
        notesHeader.Children.Add(mode);

        var due = new DueField(_item.DueDate, _item.DueTime, shell.Settings.AllDayReminderTime, (d, t) =>
        {
            Save(item => { item.DueDate = d; item.DueTime = t; });
            UpdateChip();
        });

        // The reminder chip: the next alert's countdown, beside the date it counts back from.
        _chip = new Button
        {
            Padding = new Thickness(9, 6),
            Margin = new Thickness(8, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Background = Brushes.Transparent,
            BorderBrush = Ui.Brush(ThemeTokens.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _chipIcon, _chipText } },
        };
        _chip.Click += (_, _) => OpenReminders();
        var dueRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { due, _chip } };

        // When to check on it: a reminder of its own (a nudge, for someone else's).
        var followUp = new DueField(_item.FollowUpDate, _item.FollowUpTime, shell.Settings.AllDayReminderTime,
            (d, t) => Save(item => { item.FollowUpDate = d; item.FollowUpTime = t; }),
            placeholder: "No follow-up. Type “in 3 days”, “next mon 10am”…");

        // Whose it is: empty is yours; names make it someone else's (off your list, still reminding you to chase it), and
        // "me" among them shares it with you.
        static string Shown(List<string> owners) => string.Join(", ", owners);
        var owner = new TextBox
        {
            Text = Shown(_item.Owners),
            PlaceholderText = "Yours. Type names, comma-separated, if it's someone else's (add “me” to share it)",
            Width = 420,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8, 6),
        };
        void CommitOwner()
        {
            List<string> names = TaskViews.NormaliseOwners((owner.Text ?? "").Split(','));
            if (!names.SequenceEqual(_item.Owners)) Save(item => item.Owners = names);
            owner.Text = Shown(_item.Owners);
        }
        owner.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; CommitOwner(); } };
        owner.LostFocus += (_, _) => CommitOwner();

        var body = new StackPanel
        {
            Spacing = 4,
            MaxWidth = 720,
            Margin = new Thickness(28, 16, 28, 28),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children =
            {
                Header(),
                _title,
                _titleActions,
                MeetingLink(openMeeting),
                Ui.Caption("Due"),
                dueRow,
                Ui.Caption("Follow up", new Thickness(0, 8, 0, 0)),
                followUp,
                Ui.Caption("Whose", new Thickness(0, 8, 0, 0)),
                owner,
                _snooze,
                _flags,
                notesHeader,
                notesField,
                Footnote(),
                _activity,
            },
        };
        _modal = new ModalHost(new ScrollViewer
        {
            Content = body,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        });
        Child = _modal;
        if (!_draft)
        {
            // Under the notes: the sessions doing the work. A draft gets them once it's created.
            _sessions = new SessionsPanel(shell, _item.Id, _modal) { Margin = new Thickness(0, 10, 0, 0) };
            body.Children.Insert(body.Children.IndexOf(notesField) + 1, _sessions);
        }
        PaintStatus();
        Refresh();
        AttachedToVisualTree += (_, _) => { if (_draft) _title.Focus(); };
    }

    /// <summary>Repaints what can change while it's open: the reminder countdown, the snooze, and the flags (a revisit
    /// coming due, a toast clearing one). The window calls it on every reminder tick and store change.</summary>
    public void Refresh()
    {
        UpdateChip();
        PaintSnooze();
        PaintFlags();
        PaintActivity();
        _sessions?.Refresh();
        // Notes changed elsewhere (another window, the CLI) while these aren't being written in: show them as they are.
        if (!_draft && !_notesDirty && !_notes.IsEditing && MdBlocks.Join(MdBlocks.Lines(_item.Notes)) != _notes.Text) _notes.SetText(_item.Notes);
    }

    // ── Title and notes: explicit save ────────────────────────────────────────────────────────────────────

    // ✓ and ✗ under a field, shown only while it holds an unsaved edit (Jira's pattern).
    private static StackPanel CommitButtons(Action commit, Action revert)
    {
        Button ok = Ui.IconButton(Icons.Check, "Save (Enter)", commit, 14);
        ok.Classes.Add(Ui.AccentClass);
        if (ok.Content is PathIcon tick) tick.Foreground = Ui.Brush(ThemeTokens.OnAccent);
        Button cancel = Ui.IconButton(Icons.Close, "Undo the edit (Esc)", revert, 14);
        cancel.Background = Ui.Brush(ThemeTokens.SurfaceRaised);
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 2, 0, 0),
            IsVisible = false,
            Children = { ok, cancel },
        };
    }

    /// <summary>The title holds an edit not yet saved (never for a draft, which saves on Create). Notes save as they're
    /// typed, so they never count.</summary>
    public bool HasPendingEdits => !_draft && (_title.Text ?? "") != _committedTitle;

    /// <summary>
    /// Before the window goes elsewhere: saves the notes, then with no unsaved title, <paramref name="proceed"/> at once;
    /// otherwise ask (Save, Discard, or keep editing, which doesn't proceed).
    /// </summary>
    public void ConfirmLeave(Action proceed)
    {
        FlushNotes();
        if (!HasPendingEdits) { proceed(); return; }
        _modal.Open("Unsaved changes", Ui.Muted("You've changed the title but haven't saved. Save before leaving?", 13),
        [
            Ui.TextButton("Discard", () => { _title.Text = _committedTitle; _modal.Close(); proceed(); }, danger: true),
            Ui.TextButton("Keep editing", () => _modal.Close()),
            Ui.TextButton("Save", () => { CommitTitle(); _modal.Close(); proceed(); }, accent: true),
        ]);
    }

    /// <summary>Saves notes typed but not yet saved (they save a moment after typing stops; this is for leaving).</summary>
    public void FlushNotes()
    {
        _notesTimer.Stop();
        if (_draft || !_notesDirty) return;
        _notesDirty = false;
        string text = _notes.Text;
        if (text != _item.Notes && _shell.Store.Get(_item.Id) is not null) Save(t => t.Notes = text);
        PaintActivity();
    }

    /// <summary>Esc: closes a modal, else stops editing a line of the notes, else undoes an unsaved title, else leaves
    /// (asking first if the title is unsaved).</summary>
    public void HandleEscape()
    {
        if (_modal.Close()) return;
        if (_notes.HandleEscape()) return;
        if (_title.IsFocused && (_title.Text ?? "") != _committedTitle) { _title.Text = _committedTitle; return; }
        Leave();
    }

    // ── Activity: the audit trail ─────────────────────────────────────────────────────────────────────────

    private const int ActivityShown = 5;

    private void PaintActivity()
    {
        _activity.Children.Clear();
        if (_draft || _item.History.Count == 0) return;
        _activity.Children.Add(Ui.Caption("Activity", new Thickness(0, 18, 0, 6)));
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        var newestFirst = Enumerable.Reverse(_item.History).ToList();
        foreach (TaskEvent e in _showAllActivity ? newestFirst : newestFirst.Take(ActivityShown))
        {
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var text = new TextBlock
            {
                Text = TaskHistory.Describe(e, today, CultureInfo.CurrentCulture),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Ui.Brush(ThemeTokens.TextPrimary),
            };
            var stamp = new TextBlock { Text = Stamp(e.AtUtc), FontSize = 11.5, Margin = new Thickness(16, 0, 0, 0), Foreground = Ui.Brush(ThemeTokens.TextFaint) };
            Grid.SetColumn(stamp, 1);
            line.Children.Add(text);
            line.Children.Add(stamp);
            _activity.Children.Add(line);
        }
        if (newestFirst.Count > ActivityShown)
        {
            var more = new Button
            {
                Content = _showAllActivity ? "Show less" : $"Show all {newestFirst.Count}",
                FontSize = 12,
                Padding = new Thickness(0, 4),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = Ui.Brush(ThemeTokens.Link),
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            more.Click += (_, _) => { _showAllActivity = !_showAllActivity; PaintActivity(); };
            _activity.Children.Add(more);
        }
    }

    // Tracking an action from a meeting: which, and a way back to it. Empty (and taking no room) for any other task.
    private Control MeetingLink(Action<string>? openMeeting)
    {
        if (_item.MeetingId is not { } id || openMeeting is null || _shell.Meetings.Get(id) is not { } meeting) return new Panel();
        string when = DueFormat.Day(meeting.Date, DateOnly.FromDateTime(DateTime.Now), CultureInfo.CurrentCulture);
        var link = new Button
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2, 2, 6, 2),
            Margin = new Thickness(0, 2, 0, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    Ui.Icon(Icons.Meeting, 14, ThemeTokens.Accent),
                    new TextBlock { Text = "An action from", FontSize = 12.5, Foreground = Ui.Brush(ThemeTokens.TextMuted), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = $"{Remembar.Meetings.MeetingText.Title(meeting)}, {when}", FontSize = 12.5, Foreground = Ui.Brush(ThemeTokens.Link), VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        ToolTip.SetTip(link, "Open the meeting");
        link.Click += (_, _) => openMeeting(id);
        return link;
    }

    // ── Header: back, then status, Flag and ⋯ ─────────────────────────────────────────────────────────────

    private Control Header()
    {
        var back = new Button
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4, 4, 8, 4),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    Ui.Icon(Icons.Back, 14, ThemeTokens.TextMuted),
                    new TextBlock { Text = _backLabel, Foreground = Ui.Brush(ThemeTokens.TextMuted), VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        ToolTip.SetTip(back, $"Back to {_backLabel} (Esc)");
        back.Click += (_, _) => Leave();

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _status } };
        if (_draft)
        {
            actions.Children.Add(Ui.TextButton("Cancel", () => _back(null)));
            actions.Children.Add(Ui.TextButton("Create task", Create, accent: true));
        }

        // ⋯: Flag, and (for a saved task) Delete.
        var flag = new MenuItem { Header = "Flag…", Icon = Ui.Icon(Icons.Flag, 14, ThemeTokens.TextMuted) };
        ToolTip.SetTip(flag, "Waiting on someone, blocked, a question… with a date to revisit");
        flag.Click += (_, _) => _ = OpenFlag(null);
        var menu = new MenuFlyout { Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedRight, Items = { flag } };
        if (!_draft)
        {
            var delete = new MenuItem
            {
                Header = "Delete task",
                Icon = Ui.Icon(Icons.Delete, 14, ThemeTokens.Danger),
                Foreground = Ui.Brush(ThemeTokens.Danger),
            };
            delete.Click += (_, _) => { _shell.Store.Delete(_item.Id); _shell.ItemGone(_item.Id); _back(null); };
            menu.Items.Add(new Separator());
            menu.Items.Add(delete);
        }
        Button more = Ui.IconButton(Icons.MoreVert, "More", () => { }, 18);
        more.Flyout = menu;
        actions.Children.Add(more);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 0, 0, 12), Children = { back, actions } };
        Grid.SetColumn(actions, 2);
        return grid;
    }

    /// <summary>The task being edited, or null for a draft.</summary>
    public string? ItemId => _draft ? null : _item.Id;

    /// <summary>A new task not yet created.</summary>
    public bool IsDraft => _draft;

    /// <summary>Headless render only: opens the flag prompt (for a new flag, or the first one), with a reason typed.</summary>
    internal void PoseFlagDialog(bool edit, string? reason = null)
    {
        TextBox box = OpenFlag(edit ? _item.Flags.FirstOrDefault() : null);
        if (reason is not null) box.Text = reason;
    }

    /// <summary>Headless render only: an unsaved title edit, as typed.</summary>
    internal void PosePendingTitle(string text) => _title.Text = text;

    /// <summary>Headless render only: edits a line of the notes, the cursor at <paramref name="col"/>.</summary>
    internal void PoseNotesEdit(int line, int col) => _notes.PoseEdit(line, col);

    /// <summary>Headless render only: where the checkbox on a line of the notes is, to click it.</summary>
    internal Point? PoseTickPoint(int line, Visual relativeTo) => _notes.PoseTickPoint(line, relativeTo);

    internal Point? PoseLinePoint(int line, int offset, Visual relativeTo) => _notes.PoseLinePoint(line, offset, relativeTo);
    internal string PoseAnySelection() => _notes.PoseAnySelection();
    internal void PoseNotesEscape() => _notes.HandleEscape();

    /// <summary>Headless render only: selects all the notes; what a copy would put on the clipboard.</summary>
    internal string PoseSelectAllNotes() => _notes.PoseSelectAll();

    /// <summary>Headless render only: shows the notes as markdown.</summary>
    internal void PoseNotesSource() => _notes.PoseSource();

    /// <summary>Headless render only: types into the notes' open link popover.</summary>
    internal void PoseLinkTyped(string? text, string? target) => _notes.PoseLinkTyped(text, target);

    /// <summary>Headless render only: opens the reminders dialog.</summary>
    internal void PoseReminders() => OpenReminders();

    /// <summary>For the headless renderer: the "Link a session" picker, filtered.</summary>
    internal void PoseLinkPicker(string? filter = null) => _ = _sessions?.OpenPickerAsync(filter);

    /// <summary>For the headless renderer: the "Start a session" dialog.</summary>
    internal void PoseStartSession() => _ = _sessions?.OpenStartAsync();

    /// <summary>For the headless renderer: the copy-the-command fallback.</summary>
    internal void PoseLaunchProblem() => _sessions?.PoseLaunchProblem();

    /// <summary>For the headless renderer: a jump through perch, and its note.</summary>
    internal void PoseJump() => _sessions?.PoseJump();

    /// <summary>The back link: return to the list, asking first if the title or notes hold an unsaved edit (a draft is
    /// simply dropped).</summary>
    public void Leave()
    {
        if (_modal.IsOpen) { _modal.Close(); return; }
        ConfirmLeave(() => _back(null));
    }

    // ── Status: Todo / In progress / Done ──────────────────────────────────────────────────────────────────────

    private static readonly (TaskStage Stage, string Icon, string Token)[] Stages =
    [
        (TaskStage.Todo, Icons.Later, ThemeTokens.TextMuted),
        (TaskStage.Doing, Icons.Doing, ThemeTokens.Info),
        (TaskStage.Done, Icons.Done, ThemeTokens.Success),
    ];

    private bool _paintingStatus;

    // The status is a dropdown: choosing Done is marking it done, so there's no separate button for that.
    private void PaintStatus()
    {
        _paintingStatus = true;
        _status.Items.Clear();
        foreach ((TaskStage stage, string icon, string token) in Stages)
        {
            _status.Items.Add(new ComboBoxItem
            {
                Tag = stage,
                IsEnabled = !(_draft && stage == TaskStage.Done), // a new task can't start out done
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 7,
                    Children = { Ui.Icon(icon, 13, token), new TextBlock { Text = Ui.StageLabel(stage), VerticalAlignment = VerticalAlignment.Center } },
                },
            });
        }
        _status.SelectedIndex = Array.FindIndex(Stages, s => s.Stage == _item.Stage);
        ToolTip.SetTip(_status, "Status");
        _status.SelectionChanged -= OnStatusChanged;
        _status.SelectionChanged += OnStatusChanged;
        _paintingStatus = false;
    }

    private void OnStatusChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_paintingStatus || _status.SelectedItem is not ComboBoxItem { Tag: TaskStage stage }) return;
        MoveTo(stage);
    }

    private void MoveTo(TaskStage stage)
    {
        if (stage == _item.Stage) return;
        if (_draft) _item.Stage = stage;
        else
        {
            _shell.Store.SetStage(_item.Id, stage);
            if (stage == TaskStage.Done) _shell.ItemGone(_item.Id);
        }
        Refresh(); // done clears the flags and the reminders stop
    }

    // ── Flags: why it's held up, and when to look again ───────────────────────────────────────────────────

    private void PaintFlags()
    {
        _flags.Children.Clear();
        _flags.IsVisible = _item.Flags.Count > 0;
        if (!_flags.IsVisible) return;
        _flags.Children.Add(Ui.Caption("Flags"));
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        foreach (TaskFlag flag in _item.Flags.ToList()) _flags.Children.Add(FlagRow(flag, today));
    }

    private Border FlagRow(TaskFlag flag, DateOnly today)
    {
        (string icon, string token) = Ui.FlagLook(flag.Kind);
        bool due = !_item.Completed && TaskViews.RevisitDue(flag, today);
        string since = Ui.RevisitDay(DateOnly.FromDateTime(flag.SinceUtc.ToLocalTime()), today);
        string detail = $"since {since}";
        if (flag.RevisitPoint(_shell.Settings.AllDayReminderTime) is { } at)
        {
            detail += due ? " · revisit now" : $" · revisit {Ui.RevisitDay(flag.RevisitDate!.Value, today)}";
            if (flag.RevisitTime is { } t) detail += $" {Remembar.Parsing.DueFormat.Time(t, CultureInfo.CurrentCulture)}";
        }

        var text = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0),
            Children =
            {
                new TextBlock
                {
                    Text = FlagText.Describe(flag),
                    Foreground = Ui.Brush(ThemeTokens.TextPrimary),
                    TextWrapping = TextWrapping.Wrap,
                },
                new TextBlock { Text = detail, FontSize = 11.5, Foreground = Ui.Brush(due ? ThemeTokens.Warning : ThemeTokens.TextMuted) },
            },
        };
        Button remove = Ui.IconButton(Icons.Close, "Clear this flag", () => RemoveFlag(flag), 12);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { Ui.Icon(icon, 16, token), text, remove } };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(remove, 2);
        var row = new Border
        {
            Padding = new Thickness(12, 8, 6, 8),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Ui.Brush(due ? ThemeTokens.Warning : ThemeTokens.Border),
            Background = Ui.Brush(ThemeTokens.SurfaceSunken),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = grid,
        };
        ToolTip.SetTip(row, "Edit this flag");
        row.PointerPressed += (_, e) => { if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) _ = OpenFlag(flag); };
        return row;
    }

    private void RemoveFlag(TaskFlag flag)
    {
        if (_draft) _item.Flags.Remove(flag);
        else _shell.Store.RemoveFlag(_item.Id, flag.Id);
        PaintFlags();
    }

    // The flag prompt: what kind, why, and when to revisit (read like the due date: "friday", "in 3 days").
    private TextBox OpenFlag(TaskFlag? existing)
    {
        FlagKind kind = existing?.Kind ?? FlagKind.WaitingOn;
        TimeOnly dayStart = _shell.Settings.AllDayReminderTime;
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        // A new flag starts a few days out (the "Revisit later" interval), at the start of the day: a reminder always has
        // a time, so there's no all-day revisit.
        DateOnly? initialDate = existing is null ? today.AddDays(Math.Max(1, _shell.Settings.FollowUpDays)) : existing.RevisitDate;
        TimeOnly? initialTime = initialDate is null ? null : existing?.RevisitTime ?? dayStart;
        DateOnly? revisit = initialDate;
        TimeOnly? revisitTime = initialTime;
        bool chosen = false; // set once you pick a revisit yourself: then the reason stops steering it

        var reason = new TextBox { Text = existing?.Reason ?? "", PlaceholderText = FlagText.ReasonPrompt(kind) };
        var kinds = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        void PaintKinds()
        {
            kinds.Children.Clear();
            foreach (FlagKind k in FlagText.Kinds)
            {
                bool on = k == kind;
                (string icon, string token) = Ui.FlagLook(k);
                var b = new Button
                {
                    Padding = new Thickness(10, 5),
                    Background = on ? Ui.Brush(ThemeTokens.AccentMuted) : Brushes.Transparent,
                    BorderThickness = new Thickness(1),
                    BorderBrush = Ui.Brush(on ? ThemeTokens.Accent : ThemeTokens.Border),
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        Children = { Ui.Icon(icon, 13, token), new TextBlock { Text = FlagText.Label(k), VerticalAlignment = VerticalAlignment.Center } },
                    },
                };
                FlagKind pick = k;
                b.Click += (_, _) => { kind = pick; reason.PlaceholderText = FlagText.ReasonPrompt(pick); PaintKinds(); };
                kinds.Children.Add(b);
            }
        }
        PaintKinds();

        var when = new DueField(revisit, revisitTime, dayStart, (d, t) => { revisit = d; revisitTime = t; chosen = true; },
            "No revisit. Type “friday”, “in 3 days”, “tomorrow 2pm”…", timed: true);

        // "With seng until tomorrow 9am": a date in the reason sets the revisit, as a date in quick add sets the due date.
        reason.TextChanged += (_, _) =>
        {
            if (chosen) return;
            var named = FlagText.RevisitIn(reason.Text ?? "", DateTime.Now, CultureInfo.CurrentCulture, dayStart);
            (revisit, revisitTime) = named is { } n ? (n.Date, n.Time) : (initialDate, initialTime);
            when.SetQuietly(revisit, revisitTime);
        };

        Button Pick(string label, int days)
        {
            var b = new Button { Content = label, FontSize = 12, Padding = new Thickness(10, 3), Cursor = new Cursor(StandardCursorType.Hand) };
            b.Click += (_, _) =>
            {
                (DateOnly d, TimeOnly t) = FlagText.RevisitAfter(days, today, dayStart);
                (revisit, revisitTime, chosen) = (d, t, true);
                when.SetQuietly(d, t);
            };
            return b;
        }
        var picks = new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { Pick("+1 day", 1), Pick("+2 days", 2), Pick("+3 days", 3), Pick("+1 week", 7) } };

        void Commit()
        {
            string why = (reason.Text ?? "").Trim();
            if (existing is null)
            {
                if (_draft) _item.Flags.Add(new TaskFlag { Kind = kind, Reason = why, RevisitDate = revisit, RevisitTime = revisit is null ? null : revisitTime });
                else _shell.Store.AddFlag(_item.Id, kind, why, revisit, revisitTime);
            }
            else
            {
                void Edit(TaskFlag fl) { fl.Kind = kind; fl.Reason = why; fl.RevisitDate = revisit; fl.RevisitTime = revisit is null ? null : revisitTime; }
                if (_draft) Edit(existing);
                else _shell.Store.UpdateFlag(_item.Id, existing.Id, Edit);
            }
            _modal.Close();
        }
        reason.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Commit(); } };

        var body = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                kinds,
                Ui.Caption("Why"),
                reason,
                Ui.Caption("Revisit"),
                when,
                picks,
                Ui.Muted("A reminder fires then, with “Revisit later” and “Clear flag”. A date in the reason sets it; a day on its own means the start of your day. Leave it empty for no reminder.", 11.5),
            },
        };
        var buttons = new List<Control>();
        if (existing is not null) buttons.Add(Ui.TextButton("Clear flag", () => { _modal.Close(); RemoveFlag(existing); }, danger: true));
        buttons.Add(Ui.TextButton("Cancel", () => _modal.Close()));
        buttons.Add(Ui.TextButton(existing is null ? "Add flag" : "Save", Commit, accent: true));
        _modal.Open(existing is null ? "Flag this task" : "Edit flag", body, buttons, PaintFlags);
        Dispatcher.UIThread.Post(() => reason.Focus(), DispatcherPriority.Background);
        return reason;
    }

    // ── Reminders: the list in force, always ──────────────────────────────────────────────────────────────

    // The chip: how long until the next alert, or why there won't be one.
    private void UpdateChip()
    {
        AppSettings s = _shell.Settings;
        IReadOnlyList<int> list = _item.ReminderMinutes ?? s.DefaultReminderMinutes;
        string icon = Icons.Bell, token = ThemeTokens.Accent, text, tip;
        if (list.Count == 0)
        {
            (icon, token, text, tip) = (Icons.BellOff, ThemeTokens.TextFaint, "Off", "No reminders for this task. Click to add some.");
        }
        else if (_item.DueDate is null && _item.SnoozedUntilUtc is null)
        {
            (token, text, tip) = (ThemeTokens.TextFaint, ReminderOffsets.Summary(list), "Reminders count back from the due date, so they start once it has one.");
        }
        else if (ReminderPlanner.NextFor(_item, DateTime.Now, s.DefaultReminderMinutes, s.AllDayReminderTime) is { } next)
        {
            text = DueFormat.Until(next - DateTime.Now);
            tip = $"Next reminder {DueFormat.Due(DateOnly.FromDateTime(next), TimeOnly.FromDateTime(next), DateOnly.FromDateTime(DateTime.Now), CultureInfo.CurrentCulture)}"
                  + $"\n{ReminderOffsets.Summary(list)}{(_item.ReminderMinutes is null ? " (your defaults)" : "")}. Click to change.";
        }
        else
        {
            (token, text, tip) = (ThemeTokens.TextFaint, "None left", "Every reminder for this due date has gone off. Click to change them.");
        }
        _chipIcon.Data = StreamGeometry.Parse(icon);
        _chipIcon.Foreground = Ui.Brush(token);
        _chipText.Text = text;
        _chipText.Foreground = Ui.Brush(token == ThemeTokens.Accent ? ThemeTokens.TextPrimary : ThemeTokens.TextMuted);
        ToolTip.SetTip(_chip, tip);
    }

    private void OpenReminders()
    {
        _modal.Open("Reminders", Reminders(), [Ui.TextButton("Done", () => _modal.Close(), accent: true)], UpdateChip);
    }

    private Control Reminders()
    {
        var note = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var host = new ContentControl();

        void Build()
        {
            host.Content = new ReminderListEditor(_item.ReminderMinutes ?? _shell.Settings.DefaultReminderMinutes, list =>
            {
                Save(t => t.ReminderMinutes = list); // any edit makes the list this task's own
                UpdateNote();
            });
            UpdateNote();
        }

        void UpdateNote()
        {
            note.Children.Clear();
            if (_item.ReminderMinutes is null)
            {
                note.Children.Add(Ui.Muted("Your default reminders. Change them here for this task, or for every task in Settings.", 11.5));
            }
            else
            {
                note.Children.Add(Ui.Muted("Set for this task.", 11.5));
                var reset = new Button
                {
                    Content = "Reset to my defaults",
                    FontSize = 11.5,
                    Padding = new Thickness(0),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Foreground = Ui.Brush(ThemeTokens.Link),
                    Cursor = new Cursor(StandardCursorType.Hand),
                };
                reset.Click += (_, _) => { Save(t => t.ReminderMinutes = null); Build(); };
                note.Children.Add(reset);
            }
        }

        Build();
        var panel = new StackPanel { Spacing = 6, Children = { host, note } };
        if (_item.DueDate is null)
            panel.Children.Add(Ui.Muted("Reminders count back from the due date, so they start once the task has one.", 11.5));
        return panel;
    }

    private void PaintSnooze()
    {
        if (_item.SnoozedUntilUtc is not { } until || _item.Completed) { _snooze.Content = null; return; }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        row.Children.Add(Ui.Icon(Icons.Bell, 14, ThemeTokens.Warning));
        row.Children.Add(new TextBlock
        {
            Text = $"Snoozed until {Stamp(until)}",
            Foreground = Ui.Brush(ThemeTokens.Warning),
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(Ui.IconButton(Icons.Close, "Cancel the snooze", () => { Save(t => t.SnoozedUntilUtc = null); Refresh(); }, 12));
        _snooze.Content = row;
    }

    private Control Footnote()
    {
        if (_draft) return new Panel();
        string text = $"Added {Stamp(_item.CreatedUtc)}";
        if (_item.CompletedUtc is { } done) text += $" · done {Stamp(done)}";
        TextBlock line = Ui.Muted(text, 11.5);
        line.Margin = new Thickness(0, 16, 0, 0);
        return line;
    }

    // ── Saving ────────────────────────────────────────────────────────────────────────────────────────────

    private void CommitTitle()
    {
        string text = (_title.Text ?? "").Trim();
        if (text.Length == 0) { _title.Text = _committedTitle; return; } // never blank a title
        if (text != _item.Title) Save(t => t.Title = text);
        _committedTitle = text;
        _title.Text = text; // trimmed
        _titleActions.IsVisible = false;
        if (!_draft) PaintActivity();
    }

    // A draft collects edits on its own copy until Create; a saved task writes through the store.
    private void Save(Action<TodoItem> edit)
    {
        if (_draft) edit(_item);
        else _shell.Store.Update(_item.Id, edit);
    }

    private void Create()
    {
        string title = (_title.Text ?? "").Trim();
        if (title.Length == 0) { _title.Focus(); return; }
        TodoItem created = _shell.Store.Add(title, _item.DueDate, _item.DueTime, _item.Notes, _item.Owners, _item.MeetingId,
            _item.FollowUpDate, _item.FollowUpTime);
        _shell.Store.Update(created.Id, t =>
        {
            t.ReminderMinutes = _item.ReminderMinutes;
            t.Stage = _item.Stage;
            t.Flags = _item.Flags.Select(fl => fl.Clone()).ToList();
        });
        _back(created.Id);
    }

    /// <summary>"Fri 11 Dec, 3:05 PM": a UTC instant in local time, with the culture's short time.</summary>
    internal static string Stamp(DateTime utc)
    {
        DateTime local = utc.ToLocalTime();
        CultureInfo c = CultureInfo.CurrentCulture;
        string day = Remembar.Parsing.DueFormat.DayFirst(c) ? local.ToString("ddd d MMM", c) : local.ToString("ddd MMM d", c);
        if (local.Year != DateTime.Now.Year) day += local.ToString(" yyyy", c);
        return $"{day}, {local.ToString(c.DateTimeFormat.ShortTimePattern, c)}";
    }
}
