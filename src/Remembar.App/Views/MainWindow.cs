using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Remembar.App.Services;
using Remembar.Navigation;
using Remembar.Todos;

namespace Remembar.App.Views;

/// <summary>
/// The Remembar window: a slim title bar (back and forward, the Tasks, Kanban, Calendar, Meetings, Actions and Notes tabs, then
/// search, "+ New task" (or "+ New meeting" on Meetings, "+ New note" on Notes) and the gear for Settings at the right, ochre's layout) over the active view.
/// A task opens full view over whichever tab you were on. Back and forward walk the places you've been, as a browser does, and pages slide to show which way you
/// went. One window per virtual desktop (see <see cref="MainWindowHost"/>), every instance sharing the one store.
/// </summary>
/// <remarks>Keys: Ctrl+N new task (a new meeting on Meetings, a new note on Notes), Ctrl+F search, Ctrl+, settings, Alt+Left / Alt+Right (and the mouse's back and
/// forward buttons) back and forward, Esc from a task back to its tab (or clears search).</remarks>
internal sealed class MainWindow : Window
{
    /// <summary>Page transitions on; the headless renderer turns them off so a capture never lands mid-slide.</summary>
    internal static bool Animate { get; set; } = true;

    /// <summary>Somewhere the window can be: a tab, or a task over a tab. A draft (New task) is never a place: back from
    /// one simply leaves it, and once created it becomes its task's place.</summary>
    private sealed record Place(MainPage Page, string? ItemId = null);

    private readonly IAppShell _shell;
    private readonly TransitioningContentControl _view = new();
    private readonly TasksView _tasks;
    private readonly KanbanView _board;
    private readonly CalendarView _calendar;
    private readonly MeetingsView _meetings;
    private readonly ActionsView _actions;
    private readonly TextBlock _actionCount;
    private readonly NotesView _notes;
    private readonly TextBlock _newLabel;
    private readonly Button _newButton;
    private readonly Dictionary<MainPage, Border> _tabs = [];
    private readonly TextBlock _taskCount;
    private readonly TextBox _search;
    private readonly PathIcon _searchIcon;
    private readonly Button _clearSearch;
    private readonly Button _gear;
    private readonly Button _backButton;
    private readonly Button _forwardButton;
    private readonly History<Place> _history = new();
    private MainPage _current = (MainPage)(-1);
    private ItemEditor? _editor;
    private bool _closeConfirmed;

    public MainWindow(IAppShell shell)
    {
        _shell = shell;
        Title = DevChrome.Active ? "Remembar (dev)" : "Remembar";
        Icon = DevChrome.AppWindowIcon();
        Width = 1040;
        Height = 700;
        MinWidth = 640;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ui.Brush(ThemeTokens.Surface);
        Styles.AddRange(Ui.MainWindowStyles());
        _view.PageTransition = Animate ? new SlideFade() : null;
        _view.ClipToBounds = true; // a sliding page stays inside the window

        _tasks = new TasksView(shell, OpenTask);
        _board = new KanbanView(shell, OpenTask);
        _calendar = new CalendarView(shell, OpenTask, day => NewTask((day, CalendarNewTaskTime)), OpenMeeting);
        _meetings = new MeetingsView(shell, OpenTask);
        _actions = new ActionsView(shell, OpenTask, OpenMeeting);
        // The Actions tab counts what needs you: overdue, or due a nudge.
        _actionCount = new TextBlock { FontSize = 12, Foreground = Ui.Brush(ThemeTokens.Warning), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        ToolTip.SetTip(_actionCount, "Overdue, or due a nudge");
        _notes = new NotesView(shell);
        _taskCount = new TextBlock { FontSize = 12, Foreground = Ui.Brush(ThemeTokens.TextMuted), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };

        // The window's own title bar already carries the name and mark, so this bar starts with navigation.
        _backButton = Ui.IconButton(Icons.Back, "Back (Alt+Left)", GoBack, 16);
        _forwardButton = Ui.IconButton(Icons.Forward, "Forward (Alt+Right)", GoForward, 16);
        _backButton.Classes.Add(Ui.FlatClass);
        _forwardButton.Classes.Add(Ui.FlatClass);
        var nav = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _backButton, _forwardButton },
        };
        var tabs = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { Tab(MainPage.Tasks, "Tasks", _taskCount), Tab(MainPage.Kanban, "Kanban"), Tab(MainPage.Calendar, "Calendar"), Tab(MainPage.Meetings, "Meetings"), Tab(MainPage.Actions, "Actions", _actionCount), Tab(MainPage.Notes, "Notes") },
        };

        _searchIcon = Ui.Icon(Icons.Search, 14);
        _clearSearch = Ui.IconButton(Icons.Close, "Clear search (Esc)", () => _search!.Text = "", 12);
        _clearSearch.Padding = new Thickness(6, 4);
        _clearSearch.IsVisible = false;
        _search = new TextBox
        {
            PlaceholderText = "Search tasks (Ctrl+F)",
            Width = 220,
            VerticalAlignment = VerticalAlignment.Center,
            InnerLeftContent = new Border { Margin = new Thickness(8, 0, 0, 0), Child = _searchIcon },
            InnerRightContent = _clearSearch,
            Padding = new Thickness(6, 5),
        };
        _search.TextChanged += (_, _) => ApplySearch();

        _newLabel = new TextBlock { Text = "New task", FontWeight = FontWeight.SemiBold };
        var newTask = _newButton = new Button
        {
            Padding = new Thickness(10, 5),
            Margin = new Thickness(8, 0, 0, 0),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { Ui.Icon(Icons.Add, 14, ThemeTokens.OnAccent), _newLabel },
            },
        };
        newTask.Classes.Add(Ui.AccentClass);
        ToolTip.SetTip(newTask, "New task (Ctrl+N)");
        newTask.Click += (_, _) => NewItem();

        _gear = Ui.IconButton(Icons.Settings, "Settings (Ctrl+,)", () => Navigate(_current == MainPage.Settings ? MainPage.Tasks : MainPage.Settings), 17);
        _gear.Margin = new Thickness(6, 0, 0, 0);

        var bar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto,Auto"),
            Children = { nav, tabs, _search, newTask, _gear },
        };
        Grid.SetColumn(tabs, 1);
        Grid.SetColumn(_search, 3);
        Grid.SetColumn(newTask, 4);
        Grid.SetColumn(_gear, 5);
        var titleBar = new Border
        {
            Padding = new Thickness(8, 8, 10, 8),
            BorderBrush = Ui.Brush(ThemeTokens.Separator),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Background = Ui.Brush(ThemeTokens.NavBackground),
            Child = bar,
        };

        var root = new DockPanel();
        DockPanel.SetDock(titleBar, Dock.Top);
        root.Children.Add(titleBar);
        root.Children.Add(_view);
        Content = root;

        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        // The mouse's own back and forward buttons, wherever the pointer is.
        AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        _shell.Store.Changed += OnStoreChanged;
        // Closing the window saves the notes, and with an unsaved title asks first, like any other way out.
        Closing += (_, e) =>
        {
            _editor?.FlushNotes();
            if (_closeConfirmed || _editor is not { HasPendingEdits: true } editor) return;
            e.Cancel = true;
            editor.ConfirmLeave(() => { _closeConfirmed = true; Close(); });
        };
        Closed += (_, _) =>
        {
            _notes.Leave(); // saves what's typed
            _meetings.Leave();
            _shell.Store.Changed -= OnStoreChanged;
            _tasks.Detach();
            _board.Detach();
            _calendar.Detach();
            _meetings.Detach();
            _actions.Detach();
            _notes.Detach();
        };
        UpdateCount();
        Navigate(MainPage.Tasks);
    }

    // ── Navigation ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Shows <paramref name="page"/>; with <paramref name="itemId"/>, opens that task over it. A new place in
    /// the history.</summary>
    public void Navigate(MainPage page, string? itemId = null) => Guard(() =>
    {
        if (page == MainPage.Settings) itemId = null;
        Visit(new Place(page, itemId));
    });

    /// <summary>Opens a task full view over the current tab.</summary>
    public void OpenTask(string id) => Guard(() =>
    {
        if (_shell.Store.Get(id) is null) return;
        Visit(new Place(TabFor(_current), id));
    });

    /// <summary>The time a task added by double-clicking a calendar day is due at.</summary>
    private static readonly TimeOnly CalendarNewTaskTime = new(9, 0);

    /// <summary>Opens a blank task over the current tab, due at <paramref name="due"/> if given. Not a place in the
    /// history until it's created.</summary>
    public void NewTask((DateOnly Date, TimeOnly? Time)? due = null) => Guard(() =>
    {
        // Back (or Cancel) from the draft returns to wherever you were, which is still the history's current place.
        MainPage tab = TabFor(_current);
        var editor = new ItemEditor(_shell, null, created => FromDraft(tab, created), Label(tab), due);
        Show(tab, editor, forward: true);
    });

    /// <summary>Opens Notes with a new note, the cursor in it.</summary>
    public void NewNote() => Guard(() =>
    {
        Visit(new Place(MainPage.Notes));
        _notes.NewNote();
    });

    /// <summary>Opens Meetings with a new meeting, starting now, the cursor in its title.</summary>
    public void NewMeeting() => Guard(() =>
    {
        Visit(new Place(MainPage.Meetings));
        _meetings.NewMeeting();
    });

    /// <summary>Opens Meetings at <paramref name="id"/> (a meeting on the calendar, or a task's link to its meeting).</summary>
    public void OpenMeeting(string id) => Guard(() =>
    {
        if (_shell.Meetings.Get(id) is null) return;
        Visit(new Place(MainPage.Meetings));
        _meetings.Open(id);
    });

    // The title bar's accent button and Ctrl+N: a meeting on Meetings and Actions, a note on Notes, a task anywhere else.
    private void NewItem()
    {
        if (_current == MainPage.Notes && _editor is null) NewNote();
        else if (_current is MainPage.Meetings or MainPage.Actions && _editor is null) NewMeeting();
        else NewTask();
    }

    // Every way out of an open task goes through here: the notes are saved, and an unsaved title asks first (Save,
    // Discard, or stay).
    private void Guard(Action go)
    {
        if (_editor is { } editor) editor.ConfirmLeave(go);
        else go();
    }

    private void FromDraft(MainPage tab, string? created)
    {
        if (created is not null)
        {
            // The draft became a task: it joins the trail as a place you've been, so back from the list reaches it.
            _history.Visit(new Place(tab, created));
            Visit(new Place(tab), forward: false);
            if (tab == MainPage.Tasks) _tasks.Highlight(created);
        }
        else ShowPlace(_history.Current ?? new Place(tab), forward: false);
    }

    private void GoBack() => Guard(() =>
    {
        // Back from a draft leaves it, landing where it was opened from.
        if (_editor is { IsDraft: true })
        {
            ShowPlace(_history.Current ?? new Place(_current), forward: false);
            return;
        }
        if (_history.Back(Exists) is { } place) ShowPlace(place, forward: false);
    });

    private void GoForward() => Guard(() =>
    {
        if (_history.Forward(Exists) is { } place) ShowPlace(place, forward: true);
    });

    private void Visit(Place place, bool? forward = null)
    {
        Place? from = _editor is { IsDraft: true } ? null : _history.Current;
        bool sameAsShown = from == place && _editor is not { IsDraft: true };
        _history.Visit(place);
        if (sameAsShown && place.Page != MainPage.Settings) { UpdateNavButtons(); return; }
        ShowPlace(place, forward ?? IsForward(from, place));
    }

    // Deeper (a task over a tab) is forward, and so is a tab to the right; the way back is the reverse.
    private static bool IsForward(Place? from, Place to)
    {
        if (from is null) return true;
        int depth(Place p) => p.ItemId is null ? 0 : 1;
        if (depth(to) != depth(from)) return depth(to) > depth(from);
        return (int)to.Page >= (int)from.Page;
    }

    private void ShowPlace(Place place, bool forward)
    {
        string? leaving = _editor?.ItemId;
        if (place.ItemId is { } id && _shell.Store.Get(id) is { } item)
        {
            var editor = new ItemEditor(_shell, item, _ => Visit(new Place(place.Page), forward: false), Label(place.Page), openMeeting: OpenMeeting);
            Show(place.Page, editor, forward);
            return;
        }
        Show(place.Page, place.Page switch
        {
            MainPage.Kanban => _board,
            MainPage.Calendar => _calendar,
            MainPage.Meetings => _meetings,
            MainPage.Actions => _actions,
            MainPage.Notes => _notes,
            // Settings is rebuilt on each visit, so it shows the current settings (another window may have changed them).
            MainPage.Settings => new SettingsPage(_shell),
            _ => _tasks,
        }, forward);
        if (place.Page == MainPage.Tasks && leaving is not null) _tasks.Highlight(leaving); // the task you came back from
    }

    private void Show(MainPage tab, Control content, bool forward)
    {
        _editor = content as ItemEditor;
        if (_view.Content == _notes && content != _notes) _notes.Leave(); // saves the open note, lets a blank one go
        if (_view.Content == _meetings && content != _meetings) _meetings.Leave(); // likewise the open meeting
        if (tab != _current)
        {
            _current = tab;
            foreach ((MainPage p, Border t) in _tabs) PaintTab(t, p == tab);
            _gear.Background = tab == MainPage.Settings ? Ui.Brush(ThemeTokens.NavItemActiveBg) : Brushes.Transparent;
            // Actions are added in a meeting, so the Actions tab's button starts one.
            string kind = tab switch { MainPage.Notes => "note", MainPage.Meetings or MainPage.Actions => "meeting", _ => "task" };
            _search.PlaceholderText = $"Search {(tab == MainPage.Actions ? "action" : kind)}s (Ctrl+F)";
            _newLabel.Text = $"New {kind}";
            ToolTip.SetTip(_newButton, $"New {kind} (Ctrl+N)");
        }
        _view.IsTransitionReversed = !forward;
        _view.Content = content;
        UpdateNavButtons();
    }

    private bool Exists(Place p) => p.ItemId is null || _shell.Store.Get(p.ItemId) is not null;

    private static MainPage TabFor(MainPage page) => page == MainPage.Settings ? MainPage.Tasks : page;

    private static string Label(MainPage page) => page switch
    {
        MainPage.Kanban => "Kanban",
        MainPage.Calendar => "Calendar",
        MainPage.Meetings => "Meetings",
        MainPage.Actions => "Actions",
        MainPage.Notes => "Notes",
        _ => "Tasks",
    };

    private void UpdateNavButtons()
    {
        bool back = _editor is { IsDraft: true } || _history.CanGoBack(Exists);
        bool forward = _history.CanGoForward(Exists);
        _backButton.IsEnabled = back;
        _backButton.Opacity = back ? 1 : 0.35;
        _forwardButton.IsEnabled = forward;
        _forwardButton.Opacity = forward ? 1 : 0.35;
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        PointerUpdateKind kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (kind == PointerUpdateKind.XButton1Pressed) { GoBack(); e.Handled = true; }
        else if (kind == PointerUpdateKind.XButton2Pressed) { GoForward(); e.Handled = true; }
    }

    /// <summary>The reminder tick: buckets, due labels and the board's two-day Done window depend on the clock.</summary>
    public void Refresh()
    {
        UpdateCount();
        if (_editor is not null) { _editor.Refresh(); return; } // the reminder countdown, revisits coming due
        if (_current == MainPage.Tasks) _tasks.Refresh();
        else if (_current == MainPage.Kanban) _board.Refresh();
        else if (_current == MainPage.Calendar) _calendar.Refresh();
        else if (_current == MainPage.Actions) _actions.Refresh();
    }

    /// <summary>Closes without asking about unsaved edits (the app is exiting).</summary>
    public void CloseNow()
    {
        _closeConfirmed = true;
        Close();
    }

    /// <summary>Headless render only.</summary>
    internal TasksView Tasks => _tasks;

    /// <summary>Headless render only.</summary>
    internal CalendarView Calendar => _calendar;

    /// <summary>Headless render only.</summary>
    internal NotesView Notes => _notes;

    /// <summary>Headless render only.</summary>
    internal MeetingsView Meetings => _meetings;

    /// <summary>Headless render only.</summary>
    internal ActionsView Actions => _actions;

    /// <summary>Headless render only: the open task, if any.</summary>
    internal ItemEditor? Editor => _editor;

    /// <summary>Headless render only: types into the search box, and lets the search run before the next pose (its
    /// change arrives through the dispatcher, and would otherwise land after a pose that opens a task).</summary>
    internal void PoseSearch(string text)
    {
        _search.Text = text;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Headless render only: steps back, as the back button does.</summary>
    internal void PoseBack() => GoBack();

    private void ApplySearch()
    {
        string q = _search.Text ?? "";
        bool filtering = q.Trim().Length > 0;
        _search.Classes.Set(Ui.FilteringClass, filtering);
        _searchIcon.Foreground = Ui.Brush(filtering ? ThemeTokens.OnAccent : ThemeTokens.TextMuted);
        if (_clearSearch.Content is PathIcon x) x.Foreground = Ui.Brush(filtering ? ThemeTokens.OnAccent : ThemeTokens.TextMuted);
        _clearSearch.IsVisible = q.Length > 0;
        _tasks.SetQuery(q);
        _board.SetQuery(q);
        _calendar.SetQuery(q);
        _meetings.SetQuery(q);
        _actions.SetQuery(q);
        _notes.SetQuery(q);
        // Searching from inside a task returns to its tab to show results, unless that would drop an unsaved edit.
        if (_editor is { HasPendingEdits: false }) Visit(new Place(_current));
    }

    private void OnStoreChanged()
    {
        UpdateCount();
        // The open task was deleted elsewhere (another window, quick add): nothing left to edit.
        if (_editor?.ItemId is { } id && _shell.Store.Get(id) is null) Visit(new Place(_current)); // nothing left to save into
        else
        {
            _editor?.Refresh(); // a toast's "Clear flag", a snooze, a reminder going off
            UpdateNavButtons(); // a deleted task drops out of the trail
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (ctrl && e.Key == Key.N) { NewItem(); e.Handled = true; }
        else if (ctrl && e.Key == Key.F) { _search.Focus(); _search.SelectAll(); e.Handled = true; }
        else if (ctrl && e.Key == Key.OemComma) { Navigate(MainPage.Settings); e.Handled = true; }
        else if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Left) { GoBack(); e.Handled = true; }
        else if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Right) { GoForward(); e.Handled = true; }
        else if (e.Key == Key.Escape)
        {
            if (_editor is not null) { _editor.HandleEscape(); e.Handled = true; }
            else if (_current == MainPage.Notes && _notes.HandleEscape()) e.Handled = true;
            else if (_current == MainPage.Meetings && _meetings.HandleEscape()) e.Handled = true;
            else if (!string.IsNullOrEmpty(_search.Text)) { _search.Text = ""; e.Handled = true; }
        }
    }

    private void UpdateCount()
    {
        int outstanding = _shell.Store.All.Count(t => !t.Completed && TaskViews.IsMine(t));
        _taskCount.Text = outstanding == 0 ? "" : outstanding.ToString();
        int pressing = ActionsView.Pressing(_shell, DateTime.Now);
        _actionCount.Text = pressing == 0 ? "" : pressing.ToString();
    }

    private Border Tab(MainPage page, string label, Control? trailing = null)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center } } };
        if (trailing is not null) content.Children.Add(trailing);
        var tab = new Border
        {
            Padding = new Thickness(12, 5),
            CornerRadius = new CornerRadius(6),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = content,
        };
        tab.PointerEntered += (_, _) => { if (page != _current) tab.Background = Ui.Brush(ThemeTokens.SurfaceRaisedHover); };
        tab.PointerExited += (_, _) => PaintTab(tab, page == _current);
        tab.PointerPressed += (_, _) => Navigate(page);
        _tabs[page] = tab;
        PaintTab(tab, false);
        return tab;
    }

    private static void PaintTab(Border tab, bool on)
    {
        tab.Background = on ? Ui.Brush(ThemeTokens.NavItemActiveBg) : Brushes.Transparent;
        if (tab.Child is StackPanel { Children: [TextBlock label, ..] })
        {
            label.Foreground = Ui.Brush(on ? ThemeTokens.NavItemActiveText : ThemeTokens.TextMuted);
            label.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
        }
    }
}
