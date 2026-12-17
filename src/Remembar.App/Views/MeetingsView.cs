using System.Globalization;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Remembar.App.Services;
using Remembar.Meetings;
using Remembar.Parsing;
using Remembar.Todos;

namespace Remembar.App.Views;

/// <summary>
/// The Meetings tab: minutes of meetings. The meetings run down the left, the latest first, each as its title, when it
/// was and who came; the one picked is open on the right: its title, when it was (typed as you'd say it, like a due
/// date), who came (names as chips; ones from earlier meetings are offered as you type), the minutes (markdown, the
/// notes' editor), and its <b>actions</b>.
/// </summary>
/// <remarks>
/// <para>Actions are tasks (<see cref="TodoItem.MeetingId"/> points here), most of them someone else's
/// (<see cref="TodoItem.Owners"/>), which keeps them off your own list while still reminding you. Each is typed in the
/// box under them and read by <see cref="TaskEntry.Parse"/>: "Priya: check the numbers friday nudge wed" is Priya's,
/// due Friday, with a follow-up on Wednesday ("Priya and Sam: …", "@name" for anyone, no name is yours). Its chat heads
/// change who's on it; a click opens the task, for its dates and notes. The Tasks list's chips show them by person.</para>
/// <para>The title and minutes save as you type (a moment after you stop, and whenever you leave); the date and people at
/// once. A new meeting (the title bar's "New meeting" or Ctrl+N) starts now, with the cursor in its title; one left with
/// nothing in it goes away on its own. Deleting one asks first; its actions stay, as tasks. The title bar's search
/// filters the list by title, people and minutes. Meetings show on the Calendar too.</para>
/// </remarks>
internal sealed class MeetingsView : Panel
{
    private static readonly TimeSpan SaveAfter = TimeSpan.FromMilliseconds(600);

    private readonly IAppShell _shell;
    private readonly Action<string> _openTask;
    private readonly ModalHost _modal;
    private readonly StackPanel _list = new() { Margin = new Thickness(6, 0, 6, 12) };
    private readonly TextBlock _count;
    private readonly Control _pane;
    private readonly Control _emptyPane;
    private readonly ScrollViewer _scroller;
    private readonly TextBlock _stamp;
    private readonly TextBox _title;
    private readonly DueField _when;
    private readonly WrapPanel _people = new() { ItemSpacing = 6, LineSpacing = 6 };
    private readonly TextBox _personBox;
    private readonly WrapPanel _suggestions = new() { ItemSpacing = 6, LineSpacing = 6, IsVisible = false };
    private readonly MarkdownEditor _minutes;
    private readonly StackPanel _actions = new() { Spacing = 2 };
    private readonly TextBox _actionBox;
    private readonly TextBlock _actionHint;
    private readonly DispatcherTimer _saveTimer;
    private string? _selectedId;
    private bool _dirty;
    private bool _loading; // setting the fields ourselves, not the user typing
    private string _query = "";

    public MeetingsView(IAppShell shell, Action<string> openTask)
    {
        _shell = shell;
        _openTask = openTask;
        _saveTimer = new DispatcherTimer { Interval = SaveAfter };
        _saveTimer.Tick += (_, _) => Flush();

        // ── The list ──
        _count = new TextBlock { FontSize = 12, Foreground = Ui.Brush(ThemeTokens.TextMuted), VerticalAlignment = VerticalAlignment.Center };
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(16, 14, 16, 8),
            Children = { Ui.Icon(Icons.Meeting, 14, ThemeTokens.Accent), Ui.Caption("Meetings", new Thickness(0)), _count },
        };
        var left = new DockPanel { Background = Ui.Brush(ThemeTokens.SurfaceSunken) };
        DockPanel.SetDock(header, Dock.Top);
        left.Children.Add(header);
        left.Children.Add(new ScrollViewer
        {
            Content = _list,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        });

        // ── The open meeting ──
        _stamp = new TextBlock { FontSize = 12, Foreground = Ui.Brush(ThemeTokens.TextFaint), VerticalAlignment = VerticalAlignment.Center };
        Button delete = Ui.IconButton(Icons.Delete, "Delete meeting", AskDelete, 16);
        _minutes = new MarkdownEditor(shell.Links, "What was said, what was decided.", scrolls: false);
        _minutes.Edited += _ => OnTyped();
        _minutes.EditEnded += Flush;
        Button mode = _minutes.ModeButton;
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 0, 0, 6), Children = { _stamp, mode, delete } };
        Grid.SetColumn(mode, 1);
        Grid.SetColumn(delete, 2);

        _title = new TextBox
        {
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            PlaceholderText = "What's the meeting?",
            Margin = new Thickness(0, 0, 0, 6),
        };
        _title.Classes.Add(MarkdownEditor.LineClass);
        _title.TextChanged += (_, _) => OnTyped();
        _title.KeyDown += (_, e) =>
        {
            // Enter: on to who came.
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            _personBox!.Focus();
        };
        _title.LostFocus += (_, _) => Flush();

        _when = new DueField(null, null, shell.Settings.AllDayReminderTime, SetWhen,
            placeholder: "When? “today 10am”, “mon 2pm”, “14 dec”…", required: true);

        _personBox = new TextBox
        {
            PlaceholderText = "Add someone",
            MinWidth = 140,
            Padding = new Thickness(8, 4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _personBox.TextChanged += (_, _) => PaintSuggestions();
        _personBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter || (e.Key == Key.OemComma && e.KeyModifiers == KeyModifiers.None))
            {
                e.Handled = true;
                if (string.IsNullOrWhiteSpace(_personBox.Text) && e.Key == Key.Enter) { _minutes.FocusEnd(); return; } // done adding
                AddPeople(_personBox.Text ?? "");
            }
            else if (e.Key == Key.Back && string.IsNullOrEmpty(_personBox.Text) && Selected() is { Attendees.Count: > 0 } m)
            {
                e.Handled = true; // Backspace in an empty box takes the last one off, as in an email's To line
                _shell.Meetings.RemoveAttendee(m.Id, m.Attendees[^1]);
            }
        };

        _actionBox = new TextBox
        {
            PlaceholderText = "Add an action: “Sam: send the deck friday nudge wed”",
            Padding = new Thickness(8, 6),
        };
        _actionHint = Ui.Muted("", 11.5);
        _actionHint.IsVisible = false;
        _actionBox.TextChanged += (_, _) => PreviewAction();
        _actionBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; AddAction(); }
            else if (e.Key == Key.Escape && !string.IsNullOrEmpty(_actionBox.Text)) { e.Handled = true; _actionBox.Text = ""; }
        };

        var minutesField = new Border
        {
            BorderBrush = Ui.Brush(ThemeTokens.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(4, 6, 4, 0),
            MinHeight = 160,
            Child = _minutes,
        };
        var body = new StackPanel
        {
            Spacing = 4,
            MaxWidth = 760,
            Margin = new Thickness(20, 12, 20, 24),
            Children =
            {
                bar,
                _title,
                Ui.Caption("When"),
                _when,
                Ui.Caption("Who", new Thickness(0, 10, 0, 4)),
                new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { _people, _personBox } },
                _suggestions,
                Ui.Caption("Minutes", new Thickness(0, 12, 0, 4)),
                minutesField,
                Ui.Caption("Actions", new Thickness(0, 14, 0, 4)),
                _actions,
                _actionBox,
                _actionHint,
            },
        };
        _scroller = new ScrollViewer
        {
            Content = body,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        _pane = _scroller;

        Button start = Ui.TextButton("New meeting", NewMeeting, accent: true);
        ToolTip.SetTip(start, "New meeting (Ctrl+N)");
        start.HorizontalAlignment = HorizontalAlignment.Center;
        PathIcon big = Ui.Icon(Icons.Meeting, 40, ThemeTokens.TextFaint);
        big.HorizontalAlignment = HorizontalAlignment.Center;
        TextBlock hint = Ui.Muted("Minutes of a meeting: who came, what was said, and the actions, which become tasks.", 13);
        hint.TextAlignment = TextAlignment.Center;
        hint.TextWrapping = TextWrapping.Wrap;
        hint.MaxWidth = 320;
        _emptyPane = new StackPanel
        {
            Spacing = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { big, hint, start },
        };
        var right = new Panel { Children = { _pane, _emptyPane } };

        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("300,Auto,*") };
        var line = new Border { Width = 1, Background = Ui.Brush(ThemeTokens.Separator) };
        split.Children.Add(left);
        split.Children.Add(line);
        split.Children.Add(right);
        Grid.SetColumn(line, 1);
        Grid.SetColumn(right, 2);
        _modal = new ModalHost(split);
        Children.Add(_modal);

        _selectedId = _shell.Meetings.Latest.FirstOrDefault()?.Id;
        _shell.Meetings.Changed += OnMeetingsChanged;
        _shell.Store.Changed += OnTasksChanged;
        ShowSelected(focus: false);
        RebuildList();
    }

    public void Detach()
    {
        _shell.Meetings.Changed -= OnMeetingsChanged;
        _shell.Store.Changed -= OnTasksChanged;
        _saveTimer.Stop();
    }

    /// <summary>Filters the list to meetings holding every word.</summary>
    public void SetQuery(string query)
    {
        _query = query.Trim();
        // The open meeting follows the search to its first match, unless it matches itself.
        if (_query.Length > 0 && (Selected() is not { } open || !MeetingText.Matches(open, _query))
            && _shell.Meetings.Latest.FirstOrDefault(m => MeetingText.Matches(m, _query)) is { } first)
        {
            LeaveCurrent();
            _selectedId = first.Id;
            ShowSelected(focus: false);
        }
        RebuildList();
    }

    /// <summary>Starts a meeting now (on the half hour just gone) and puts the cursor in its title.</summary>
    public void NewMeeting()
    {
        _modal.Close();
        LeaveCurrent();
        DateTime now = DateTime.Now;
        var started = new TimeOnly(now.Hour, now.Minute < 30 ? 0 : 30);
        _selectedId = _shell.Meetings.Add("", DateOnly.FromDateTime(now), started).Id;
        ShowSelected(focus: true);
        RebuildList();
    }

    /// <summary>Opens <paramref name="id"/> (from the calendar, or a task's link back to its meeting).</summary>
    public void Open(string id)
    {
        if (_shell.Meetings.Get(id) is null) return;
        if (id != _selectedId) LeaveCurrent();
        _selectedId = id;
        ShowSelected(focus: false);
        RebuildList();
    }

    /// <summary>Leaving the tab (or closing the window): saves what's typed, and lets an empty meeting go.</summary>
    public void Leave()
    {
        _modal.Close();
        LeaveCurrent();
        if (_selectedId is null || _shell.Meetings.Get(_selectedId) is null)
        {
            _selectedId = _shell.Meetings.Latest.FirstOrDefault()?.Id;
            ShowSelected(focus: false);
            RebuildList();
        }
    }

    /// <summary>Esc: closes the delete prompt if it's up, else stops editing the minutes. True when either did.</summary>
    public bool HandleEscape()
    {
        if (_modal.Close()) return true;
        if (_title.IsFocused || _personBox.IsFocused || _actionBox.IsFocused) { _minutes.ParkFocus(); return true; }
        return _minutes.HandleEscape();
    }

    /// <summary>Headless render only: fills in the open meeting as typing would, and saves.</summary>
    internal void PoseTyping(string title, string minutes, IEnumerable<string> people, IEnumerable<string> actions)
    {
        _title.Text = title;
        _minutes.SetText(minutes);
        _dirty = true;
        Flush();
        foreach (string p in people) AddPeople(p);
        foreach (string a in actions)
        {
            _actionBox.Text = a;
            AddAction();
        }
    }

    /// <summary>Headless render only: types into the "Add someone" box (showing who it suggests), or the action box.</summary>
    internal void PoseTypingPerson(string text) => _personBox.Text = text;

    internal void PoseTypingAction(string text) => _actionBox.Text = text;

    /// <summary>Headless render only: opens the delete prompt.</summary>
    internal void PoseDelete() => AskDelete();

    // ── Selection ──

    private Meeting? Selected() => _selectedId is null ? null : _shell.Meetings.Get(_selectedId);

    private void Select(string id)
    {
        if (id == _selectedId) return;
        LeaveCurrent();
        _selectedId = _shell.Meetings.Get(id) is null ? null : id;
        ShowSelected(focus: false);
        RebuildList();
    }

    // Saves the open meeting, and deletes it if it's been left empty.
    private void LeaveCurrent()
    {
        Flush();
        if (Selected() is { } m && MeetingText.IsBlank(m, HasActions(m.Id)))
        {
            _selectedId = null;
            _shell.Meetings.Delete(m.Id);
        }
    }

    private void ShowSelected(bool focus)
    {
        Meeting? m = Selected();
        _pane.IsVisible = m is not null;
        _emptyPane.IsVisible = m is null;
        _saveTimer.Stop();
        _dirty = false;
        _loading = true;
        _title.Text = m?.Title ?? "";
        _minutes.SetText(m?.Notes ?? "");
        _loading = false;
        _personBox.Text = "";
        _actionBox.Text = "";
        if (m is not null) _when.SetQuietly(m.Date, m.Time);
        _scroller.Offset = default;
        PaintMeta();
        PaintActions();
        if (m is not null && focus) Dispatcher.UIThread.Post(() => _title.Focus(), DispatcherPriority.Loaded);
    }

    // The parts that change at once (not typed): the stamp and the people.
    private void PaintMeta()
    {
        Meeting? m = Selected();
        _stamp.Text = m is null ? ""
            : m.UpdatedUtc - m.CreatedUtc > TimeSpan.FromMinutes(1)
                ? $"Written {ItemEditor.Stamp(m.CreatedUtc)}  ·  Edited {ItemEditor.Stamp(m.UpdatedUtc)}"
                : $"Written {ItemEditor.Stamp(m.CreatedUtc)}";
        _people.Children.Clear();
        foreach (string name in m?.Attendees ?? []) _people.Children.Add(PersonChip(name));
        _people.IsVisible = _people.Children.Count > 0; // empty, it would still push the box over by a gap
        PaintSuggestions();
    }

    private Border PersonChip(string name)
    {
        Button remove = Ui.IconButton(Icons.Close, $"Remove {name}", () => { if (_selectedId is { } id) _shell.Meetings.RemoveAttendee(id, name); }, 11);
        remove.Padding = new Thickness(3);
        return new Border
        {
            CornerRadius = new CornerRadius(13),
            Background = Ui.Brush(ThemeTokens.SurfaceRaised),
            BorderBrush = Ui.Brush(ThemeTokens.Border),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 2, 3, 2),
            Height = 28,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                Children = { new TextBlock { Text = name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center }, remove },
            },
        };
    }

    // ── Saving ──

    private void OnTyped()
    {
        if (_loading) return;
        _dirty = true;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void Flush()
    {
        _saveTimer.Stop();
        if (!_dirty) return;
        _dirty = false;
        string title = _title.Text ?? "", notes = _minutes.Text;
        if (_selectedId is { } id) _shell.Meetings.Update(id, m => { m.Title = title; m.Notes = notes; });
    }

    private void SetWhen(DateOnly? date, TimeOnly? time)
    {
        if (date is not { } d || _selectedId is not { } id) return; // required: never cleared
        _shell.Meetings.Update(id, m => { m.Date = d; m.Time = time; });
    }

    // Each comma-separated name, in the spelling it was last seen with if it's someone from before.
    private void AddPeople(string typed)
    {
        if (_selectedId is not { } id) return;
        IReadOnlyList<string> known = _shell.Meetings.KnownAttendees();
        foreach (string raw in typed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string name = known.FirstOrDefault(k => string.Equals(k, raw, StringComparison.OrdinalIgnoreCase)) ?? raw;
            _shell.Meetings.AddAttendee(id, name);
        }
        _personBox.Text = "";
    }

    private void PaintSuggestions()
    {
        _suggestions.Children.Clear();
        string typed = (_personBox.Text ?? "").Trim();
        if (typed.Length == 0 || Selected() is not { } m) { _suggestions.IsVisible = false; return; }
        foreach (string name in _shell.Meetings.KnownAttendees(m).Where(n => n.Contains(typed, StringComparison.OrdinalIgnoreCase)).Take(6))
        {
            var chip = new Button
            {
                Padding = new Thickness(8, 3),
                FontSize = 12.5,
                Cursor = new Cursor(StandardCursorType.Hand),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    Children = { Ui.Icon(Icons.Add, 12), new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center } },
                },
            };
            ToolTip.SetTip(chip, $"Add {name} (from an earlier meeting)");
            string pick = name;
            chip.Click += (_, _) => { AddPeople(pick); _personBox.Focus(); };
            _suggestions.Children.Add(chip);
        }
        _suggestions.IsVisible = _suggestions.Children.Count > 0;
    }

    private void OnMeetingsChanged()
    {
        Meeting? m = Selected();
        if (_selectedId is not null && m is null)
        {
            // Deleted (here, or in another window): open the latest that's left.
            _selectedId = _shell.Meetings.Latest.FirstOrDefault()?.Id;
            ShowSelected(focus: false);
        }
        else if (m is not null)
        {
            // Changed in another window while this one isn't mid-edit: show what it says now.
            if (!_dirty && !_title.IsFocused && (_title.Text ?? "") != m.Title)
            {
                _loading = true;
                _title.Text = m.Title;
                _loading = false;
            }
            if (!_dirty && !_minutes.IsEditing && Remembar.Markdown.MdBlocks.Join(Remembar.Markdown.MdBlocks.Lines(m.Notes)) != _minutes.Text)
            {
                _loading = true;
                _minutes.SetText(m.Notes);
                _loading = false;
            }
            if (!_when.IsKeyboardFocusWithin) _when.SetQuietly(m.Date, m.Time); // not under a date being typed
            PaintMeta();
            PaintActions();
        }
        RebuildList();
    }

    private void OnTasksChanged()
    {
        PaintActions();
        RebuildList(); // the open-action counts
    }

    // ── Actions ──

    private bool HasActions(string meetingId) => _shell.Store.All.Any(t => t.MeetingId == meetingId);

    // Who "Name:" can name: the meeting's people first, then everyone with a task.
    private List<string> Known(Meeting m) => [.. m.Attendees, .. TaskViews.People(_shell.Store.All)];

    private void PreviewAction()
    {
        string text = (_actionBox.Text ?? "").Trim();
        if (text.Length == 0 || Selected() is not { } m) { _actionHint.IsVisible = false; return; }
        ParsedEntry p = TaskEntry.Parse(text, Known(m), DateTime.Now, CultureInfo.CurrentCulture);
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        var parts = new List<string> { $"→ “{p.Title}”", p.Owners.Count == 0 ? "yours" : $"for {TaskViews.OwnersText(p.Owners)}" };
        if (p.Due is { } due) parts.Add("due " + DueFormat.Due(due.Date, due.Time, today, CultureInfo.CurrentCulture));
        if (p.FollowUp is { } follow) parts.Add("follow up " + DueFormat.Due(follow.Date, follow.Time, today, CultureInfo.CurrentCulture));
        _actionHint.Text = string.Join(", ", parts) + " · Enter to add";
        _actionHint.IsVisible = true;
        Dispatcher.UIThread.Post(() => _actionHint.BringIntoView(), DispatcherPriority.Loaded); // typing at the bottom: keep it in sight
    }

    private void AddAction()
    {
        string text = (_actionBox.Text ?? "").Trim();
        if (text.Length == 0 || Selected() is not { } m) return;
        Flush(); // a meeting with only an action in it is still a meeting worth keeping
        ParsedEntry p = TaskEntry.Parse(text, Known(m), DateTime.Now, CultureInfo.CurrentCulture);
        _shell.Store.Add(p.Title, p.Due?.Date, p.Due?.Time, owners: p.Owners, meetingId: m.Id,
            followUpDate: p.FollowUp?.Date, followUpTime: p.FollowUp?.Time);
        _actionBox.Text = "";
    }

    private void PaintActions()
    {
        _actions.Children.Clear();
        if (Selected() is not { } m) return;
        List<TodoItem> actions = MeetingText.Actions(_shell.Store.All, m.Id);
        if (actions.Count == 0)
        {
            TextBlock none = Ui.Muted("None yet. “Sam: send the deck friday nudge wed” is Sam's, due Friday, with a nudge on Wednesday. No name: it's yours.", 12);
            none.TextWrapping = TextWrapping.Wrap;
            none.Margin = new Thickness(2, 0, 0, 6);
            _actions.Children.Add(none);
            return;
        }
        DateTime now = DateTime.Now;
        IEnumerable<string> people = m.Attendees.Concat(TaskViews.People(_shell.Store.All));
        foreach (TodoItem t in actions) _actions.Children.Add(ActionRows.Row(_shell, t, now, people, _openTask, beforeOpen: Flush));
        _actions.Children.Add(new Border { Height = 4 });
    }

    // ── Delete ──

    private void AskDelete()
    {
        Flush();
        if (Selected() is not { } m) return;
        int actions = _shell.Store.All.Count(t => t.MeetingId == m.Id);
        if (MeetingText.IsBlank(m, actions > 0)) { Delete(m.Id); return; }
        string kept = actions switch
        {
            0 => "",
            1 => " Its action stays, as a task.",
            _ => $" Its {actions} actions stay, as tasks.",
        };
        _modal.Open("Delete this meeting?", Ui.Muted($"“{MeetingText.Title(m)}” and its minutes will be gone for good.{kept}"),
        [
            Ui.TextButton("Cancel", () => _modal.Close()),
            Ui.TextButton("Delete", () => { _modal.Close(); Delete(m.Id); }, danger: true),
        ]);
    }

    private void Delete(string id)
    {
        // Its actions carry on as tasks; there's no meeting left for them to point back to.
        foreach (TodoItem t in _shell.Store.All.Where(t => t.MeetingId == id).ToList()) _shell.Store.Update(t.Id, x => x.MeetingId = null);
        _selectedId = null;
        _shell.Meetings.Delete(id);
        _selectedId = _shell.Meetings.Latest.FirstOrDefault()?.Id;
        ShowSelected(focus: false);
        RebuildList();
    }

    // ── The list ──

    private void RebuildList()
    {
        List<Meeting> meetings = _shell.Meetings.Latest.Where(m => MeetingText.Matches(m, _query)).ToList();
        int total = _shell.Meetings.All.Count;
        _count.Text = total == 0 ? "" : total.ToString(CultureInfo.CurrentCulture);
        _list.Children.Clear();
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        foreach (Meeting m in meetings) _list.Children.Add(Row(m, today));
        if (meetings.Count == 0)
        {
            TextBlock empty = Ui.Muted(_query.Length > 0 ? $"No meeting matches “{_query}”." : "No meetings yet.", 12);
            empty.Margin = new Thickness(10, 6);
            _list.Children.Add(empty);
        }
    }

    private Border Row(Meeting m, DateOnly today)
    {
        bool selected = m.Id == _selectedId;
        bool untitled = string.IsNullOrWhiteSpace(m.Title);
        var title = new TextBlock
        {
            Text = MeetingText.Title(m),
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Ui.Brush(untitled ? ThemeTokens.TextMuted : ThemeTokens.TextPrimary),
            FontStyle = untitled ? FontStyle.Italic : FontStyle.Normal,
        };
        var body = new StackPanel { Spacing = 2, Children = { title } };
        body.Children.Add(new TextBlock
        {
            Text = DueFormat.Due(m.Date, m.Time, today, CultureInfo.CurrentCulture),
            FontSize = 12,
            Foreground = Ui.Brush(ThemeTokens.TextMuted),
        });
        string people = MeetingText.People(m.Attendees);
        int open = _shell.Store.All.Count(t => t.MeetingId == m.Id && !t.Completed);
        string actions = open switch { 0 => "", 1 => "1 open action", _ => $"{open} open actions" };
        string meta = string.Join("  ·  ", new[] { people, actions }.Where(s => s.Length > 0));
        if (meta.Length > 0)
            body.Children.Add(new TextBlock { Text = meta, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.Brush(ThemeTokens.TextFaint) });

        var row = new Border
        {
            Padding = new Thickness(10, 8),
            Margin = new Thickness(0, 0, 0, 2),
            CornerRadius = new CornerRadius(6),
            Background = selected ? Ui.Brush(ThemeTokens.AccentMuted) : Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = body,
        };
        row.PointerEntered += (_, _) => { if (!selected) row.Background = Ui.Brush(ThemeTokens.SurfaceRaisedHover); };
        row.PointerExited += (_, _) => { if (!selected) row.Background = Brushes.Transparent; };
        row.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            Select(m.Id);
        };
        return row;
    }
}
