using System.Globalization;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Remembar.App.Services;
using Remembar.Notes;

namespace Remembar.App.Views;

/// <summary>
/// The Notes tab: things that came to mind, apart from the tasks. The notes run down the left in the order picked above
/// them (newest made first, unless you choose otherwise; kept in the settings), each as its name, a glimpse of what it
/// says, and when it was made and last edited; the one picked is open on the right, its name above and its
/// words below, as markdown shown as it reads (<see cref="MarkdownEditor"/>: boxes to tick, links to pages and files).
/// The name and the words save as you type (a moment after you stop, and whenever you leave the note), so there's
/// nothing to commit; a name is never blanked (cleared, it goes back to what it was). A new note (the title bar's "New
/// note", Ctrl+N, or the strip's note button) is a draft until something is typed in it, with the cursor in its name; one
/// saved without a name is "Unnamed (n)". A note left with no words and no name of yours goes away on its own. Deleting
/// one that has either asks first. The title bar's search filters the list, by name and words.
/// </summary>
internal sealed class NotesView : Panel
{
    private static readonly TimeSpan SaveAfter = TimeSpan.FromMilliseconds(600);

    private readonly IAppShell _shell;
    private readonly ModalHost _modal;
    private readonly StackPanel _list = new() { Margin = new Thickness(6, 0, 6, 12) };
    private readonly TextBlock _count;
    private readonly Button _sortButton;
    private readonly TextBlock _sortLabel;
    private readonly Panel _right = new();
    private readonly Control _editorPane;
    private readonly Control _emptyPane;
    private readonly MarkdownEditor _editor;
    private readonly TextBox _name;
    private readonly TextBlock _stamp;
    private readonly DispatcherTimer _saveTimer;
    private string? _selectedId;
    private bool _draft;
    private bool _dirty;
    private bool _loading; // setting the editor's text ourselves, not the user typing
    private string _query = "";

    public NotesView(IAppShell shell)
    {
        _shell = shell;
        _saveTimer = new DispatcherTimer { Interval = SaveAfter };
        _saveTimer.Tick += (_, _) => Flush();

        // ── The list ──
        _count = new TextBlock { FontSize = 12, Foreground = Ui.Brush(ThemeTokens.TextMuted), VerticalAlignment = VerticalAlignment.Center };
        var title = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { Ui.Icon(Icons.NoteEdit, 14, ThemeTokens.Accent), Ui.Caption("Notes", new Thickness(0)), _count },
        };
        _sortLabel = new TextBlock { FontSize = 12, Foreground = Ui.Brush(ThemeTokens.TextMuted), VerticalAlignment = VerticalAlignment.Center };
        _sortButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children = { Ui.Icon(Icons.Sort, 14), _sortLabel },
            },
            Padding = new Thickness(6, 3),
            Background = Brushes.Transparent, // as Ui.IconButton: flat at rest, Fluent's hover over it
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(_sortButton, "Sort notes");
        _sortButton.Click += (_, _) => SortMenu().ShowAt(_sortButton);
        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(16, 10, 10, 6),
            Children = { title, _sortButton },
        };
        Grid.SetColumn(_sortButton, 1);
        var left = new DockPanel { Background = Ui.Brush(ThemeTokens.SurfaceSunken) };
        DockPanel.SetDock(header, Dock.Top);
        left.Children.Add(header);
        left.Children.Add(new ScrollViewer
        {
            Content = _list,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        });

        // ── The open note ──
        _stamp = new TextBlock { FontSize = 12, Foreground = Ui.Brush(ThemeTokens.TextFaint), VerticalAlignment = VerticalAlignment.Center };
        Button delete = Ui.IconButton(Icons.Delete, "Delete note", AskDelete, 16);
        _editor = new MarkdownEditor(shell.Links, "Write whatever comes to mind.", scrolls: true);
        _editor.Edited += _ => OnTyped();
        _editor.EditEnded += Flush;
        _name = new TextBox
        {
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            PlaceholderText = "Name this note",
            Margin = new Thickness(0, 0, 0, 8),
        };
        _name.Classes.Add(MarkdownEditor.LineClass);
        _name.TextChanged += (_, _) => OnTyped();
        _name.KeyDown += (_, e) =>
        {
            // Enter or Down: on to the words.
            if (e.Key is not (Key.Enter or Key.Down) || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            _editor.FocusStart();
        };
        _name.LostFocus += (_, _) => { Flush(); RestoreBlankName(); };
        Button mode = _editor.ModeButton;
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 0, 0, 6), Children = { _stamp, mode, delete } };
        Grid.SetColumn(mode, 1);
        Grid.SetColumn(delete, 2);
        var field = new Border
        {
            BorderBrush = Ui.Brush(ThemeTokens.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 10, 8, 0),
            Child = _editor,
        };
        var editorPane = new DockPanel { Margin = new Thickness(20, 12, 20, 16) };
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(_name, Dock.Top);
        editorPane.Children.Add(bar);
        editorPane.Children.Add(_name);
        editorPane.Children.Add(field);
        _editorPane = editorPane;

        Button start = Ui.TextButton("New note", NewNote, accent: true);
        ToolTip.SetTip(start, "New note (Ctrl+N)");
        start.HorizontalAlignment = HorizontalAlignment.Center;
        PathIcon big = Ui.Icon(Icons.NoteEdit, 40, ThemeTokens.TextFaint);
        big.HorizontalAlignment = HorizontalAlignment.Center;
        TextBlock hint = Ui.Muted("Jot down whatever comes to mind: no date, no deadline, nothing to tick off.", 13);
        hint.TextAlignment = TextAlignment.Center;
        hint.MaxWidth = 320;
        _emptyPane = new StackPanel
        {
            Spacing = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { big, hint, start },
        };
        _right.Children.Add(_editorPane);
        _right.Children.Add(_emptyPane);

        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("300,Auto,*") };
        var line = new Border { Width = 1, Background = Ui.Brush(ThemeTokens.Separator) };
        split.Children.Add(left);
        split.Children.Add(line);
        split.Children.Add(_right);
        Grid.SetColumn(line, 1);
        Grid.SetColumn(_right, 2);
        _modal = new ModalHost(split);
        Children.Add(_modal);

        _selectedId = Ordered().FirstOrDefault()?.Id;
        _shell.Notes.Changed += OnStoreChanged;
        UpdateSortLabel();
        ShowSelected(focus: false);
        RebuildList();
    }

    public void Detach()
    {
        _shell.Notes.Changed -= OnStoreChanged;
        _saveTimer.Stop();
    }

    /// <summary>Filters the list to notes holding every word.</summary>
    public void SetQuery(string query)
    {
        _query = query.Trim();
        // The open note follows the search to its first match, unless it matches itself (or is being written).
        if (!_draft && _query.Length > 0 && (_selectedId is null || _shell.Notes.Get(_selectedId) is not { } open || !NoteText.Matches(open, _query))
            && Ordered().FirstOrDefault(n => NoteText.Matches(n, _query)) is { } first)
        {
            LeaveCurrent();
            _selectedId = first.Id;
            ShowSelected(focus: false);
        }
        RebuildList();
    }

    /// <summary>Starts a new note and puts the cursor in it. It's saved once something is typed.</summary>
    public void NewNote()
    {
        _modal.Close();
        LeaveCurrent();
        _selectedId = null;
        _draft = true;
        ShowSelected(focus: true);
        RebuildList();
    }

    /// <summary>Leaving the tab (or closing the window): saves what's typed, and lets a blank note go.</summary>
    public void Leave()
    {
        _modal.Close();
        LeaveCurrent();
        if (_draft || _selectedId is null)
        {
            _draft = false;
            _selectedId = Ordered().FirstOrDefault()?.Id;
            ShowSelected(focus: false);
            RebuildList();
        }
    }

    /// <summary>Esc: closes the delete prompt if it's up, else stops editing the name or a line. True when any did.</summary>
    public bool HandleEscape()
    {
        if (_modal.Close()) return true;
        if (_name.IsFocused) { _editor.ParkFocus(); return true; } // its LostFocus saves it
        return _editor.HandleEscape();
    }

    /// <summary>Headless render only: names the open note and types into it, and saves, as a pause in typing would.</summary>
    internal void PoseTyping(string? name, string text)
    {
        if (name is not null) _name.Text = name;
        _editor.SetText(text);
        _dirty = true;
        Flush();
    }

    /// <summary>Headless render only: what a copy of the selection would put on the clipboard.</summary>
    internal string PoseSelection() => _editor.PoseSelection();

    /// <summary>Headless render only: edits a line of the open note.</summary>
    internal void PoseEdit(int line, int col) => _editor.PoseEdit(line, col);

    /// <summary>Headless render only: sorts the list as the menu would.</summary>
    internal void PoseSort(NoteSort sort) => SetSort(sort);

    /// <summary>Headless render only: opens the delete prompt.</summary>
    internal void PoseDelete() => AskDelete();

    // ── Selection ──

    private void Select(string id)
    {
        if (id == _selectedId && !_draft) { if (!_editor.IsEditing) _editor.FocusEnd(); return; }
        LeaveCurrent();
        _draft = false;
        _selectedId = _shell.Notes.Get(id) is null ? null : id;
        ShowSelected(focus: true);
        RebuildList();
    }

    // Saves the open note, and deletes it if it's been left blank.
    private void LeaveCurrent()
    {
        Flush();
        if (!_draft && _selectedId is { } id && _shell.Notes.Get(id) is { } note && Blank(note))
        {
            _selectedId = null;
            _shell.Notes.Delete(id);
        }
    }

    private void ShowSelected(bool focus)
    {
        Note? note = _selectedId is null ? null : _shell.Notes.Get(_selectedId);
        bool open = _draft || note is not null;
        _editorPane.IsVisible = open;
        _emptyPane.IsVisible = !open;
        SetEditorText(note?.Text ?? "");
        SetName(note?.Name ?? "");
        UpdateStamp(note);
        // A new note starts at its name; one picked from the list, at the end of its words.
        if (open && focus) Dispatcher.UIThread.Post(() => { if (_draft) _name.Focus(); else _editor.FocusEnd(); }, DispatcherPriority.Loaded);
    }

    private void SetName(string name)
    {
        if ((_name.Text ?? "") == name) return;
        _loading = true;
        _name.Text = name;
        _loading = false;
    }

    // A name cleared and left: it goes back to the one saved (a draft's stays empty, to be named later).
    private void RestoreBlankName()
    {
        if (!string.IsNullOrWhiteSpace(_name.Text)) return;
        if (!_draft && _selectedId is { } id && _shell.Notes.Get(id) is { } note) SetName(note.Name ?? "");
    }

    // Nothing worth keeping: no words, and no name but the one the store made up.
    private static bool Blank(Note note) => string.IsNullOrWhiteSpace(note.Text) && NoteText.IsUnnamed(note.Name);

    private void SetEditorText(string text)
    {
        _loading = true;
        _editor.SetText(text);
        _loading = false;
        _dirty = false;
        _saveTimer.Stop();
    }

    private void UpdateStamp(Note? note) =>
        _stamp.Text = note is null ? "New note"
            : NoteText.EditedSinceCreated(note) ? $"Created {ItemEditor.Stamp(note.CreatedUtc)}  ·  Edited {ItemEditor.Stamp(note.UpdatedUtc)}"
            : $"Created {ItemEditor.Stamp(note.CreatedUtc)}";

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
        string text = _editor.Text;
        string name = (_name.Text ?? "").Trim();
        if (_draft)
        {
            if (string.IsNullOrWhiteSpace(text) && name.Length == 0) return; // still nothing to keep
            _draft = false;
            Note added = _shell.Notes.Add(name, text);
            _selectedId = added.Id;
            if (!_name.IsFocused) SetName(added.Name ?? ""); // saved without one: show the "Unnamed (n)" it got
            UpdateStamp(added);
            RebuildList(); // the draft's row becomes the note's
        }
        else if (_selectedId is { } id)
        {
            _shell.Notes.Update(id, text);
            if (name.Length > 0) _shell.Notes.Rename(id, name); // blank is mid-edit; leaving puts the old name back
        }
    }

    private void OnStoreChanged()
    {
        Note? note = _selectedId is null ? null : _shell.Notes.Get(_selectedId);
        if (_selectedId is not null && note is null && !_draft)
        {
            // Deleted (here, or in another window): open the first that's left.
            _selectedId = Ordered().FirstOrDefault()?.Id;
            ShowSelected(focus: false);
        }
        else if (note is not null)
        {
            // Changed in another window while this one isn't mid-edit: show what it says now.
            if (!_dirty && !_editor.IsEditing && Remembar.Markdown.MdBlocks.Join(Remembar.Markdown.MdBlocks.Lines(note.Text)) != _editor.Text)
                SetEditorText(note.Text);
            if (!_dirty && !_name.IsFocused) SetName(note.Name ?? "");
            UpdateStamp(note);
        }
        RebuildList();
    }

    // ── Delete ──

    private void AskDelete()
    {
        Flush();
        if (_draft)
        {
            Leave();
            RebuildList();
            return;
        }
        if (_selectedId is not { } id || _shell.Notes.Get(id) is not { } note) return;
        if (Blank(note)) { Delete(id); return; }
        _modal.Open("Delete this note?", Ui.Muted($"“{note.Name}” will be gone for good."),
        [
            Ui.TextButton("Cancel", () => _modal.Close()),
            Ui.TextButton("Delete", () => { _modal.Close(); Delete(id); }, danger: true),
        ]);
    }

    private void Delete(string id)
    {
        _selectedId = null;
        _shell.Notes.Delete(id);
        _selectedId = Ordered().FirstOrDefault()?.Id; // the first that's left, in the list's order
        ShowSelected(focus: false);
        RebuildList();
    }

    // ── Sorting ──

    private IEnumerable<Note> Ordered() => _shell.Notes.Ordered(_shell.Settings.NoteSort);

    private static string SortName(NoteSort sort) => sort switch
    {
        NoteSort.CreatedOldest => "Oldest first",
        NoteSort.Edited => "Last edited",
        NoteSort.Name => "Name",
        _ => "Newest first",
    };

    private MenuFlyout SortMenu()
    {
        var menu = new MenuFlyout { Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedRight };
        foreach (NoteSort sort in (NoteSort[])[NoteSort.Created, NoteSort.CreatedOldest, NoteSort.Edited, NoteSort.Name])
        {
            bool current = sort == _shell.Settings.NoteSort;
            PathIcon tick = Ui.Icon(Icons.Check, 14, ThemeTokens.Accent);
            tick.Opacity = current ? 1 : 0;
            var item = new MenuItem { Header = SortName(sort), Icon = tick };
            item.Click += (_, _) => SetSort(sort);
            menu.Items.Add(item);
        }
        return menu;
    }

    private void SetSort(NoteSort sort)
    {
        if (_shell.Settings.NoteSort == sort) return;
        _shell.Settings.NoteSort = sort;
        _shell.SaveSettings();
        UpdateSortLabel();
        RebuildList();
    }

    private void UpdateSortLabel() => _sortLabel.Text = SortName(_shell.Settings.NoteSort);

    // ── The list ──

    private void RebuildList()
    {
        List<Note> notes = Ordered().Where(n => NoteText.Matches(n, _query)).ToList();
        int total = _shell.Notes.All.Count;
        _count.Text = total == 0 ? "" : total.ToString(CultureInfo.CurrentCulture);
        _list.Children.Clear();
        if (_draft) _list.Children.Add(Row(null, "New note", "", "", selected: true));
        foreach (Note n in notes)
            _list.Children.Add(Row(n.Id, n.Name ?? "", NoteText.Preview(n.Text), Stamps(n), selected: !_draft && n.Id == _selectedId));
        if (notes.Count == 0 && !_draft)
        {
            TextBlock empty = Ui.Muted(_query.Length > 0 ? $"No note matches “{_query}”." : "No notes yet.", 12);
            empty.Margin = new Thickness(10, 6);
            _list.Children.Add(empty);
        }
    }

    private Border Row(string? id, string title, string preview, string stamp, bool selected)
    {
        bool faint = id is null || NoteText.IsUnnamed(title); // a draft, or a name still to be chosen
        var titleText = new TextBlock
        {
            Text = title,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Ui.Brush(faint ? ThemeTokens.TextMuted : ThemeTokens.TextPrimary),
            FontStyle = faint ? FontStyle.Italic : FontStyle.Normal,
        };
        var body = new StackPanel { Spacing = 2, Children = { titleText } };
        if (preview.Length > 0)
            body.Children.Add(new TextBlock { Text = preview, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.Brush(ThemeTokens.TextMuted) });
        if (stamp.Length > 0)
            body.Children.Add(new TextBlock { Text = stamp, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.Brush(ThemeTokens.TextFaint), Margin = new Thickness(0, 1, 0, 0) });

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
            if (id is not null) Select(id);
        };
        return row;
    }

    // A card's dates: "Created 3 Dec · Edited 3:10 pm", or just when it was made if it hasn't been touched since.
    private static string Stamps(Note n) =>
        NoteText.EditedSinceCreated(n) ? $"Created {ListStamp(n.CreatedUtc)}  ·  Edited {ListStamp(n.UpdatedUtc)}" : $"Created {ListStamp(n.CreatedUtc)}";

    // "3:10 pm" today, "Yesterday", a weekday this week, else the date.
    private static string ListStamp(DateTime utc)
    {
        CultureInfo c = CultureInfo.CurrentCulture;
        DateTime local = utc.ToLocalTime();
        DateOnly day = DateOnly.FromDateTime(local), today = DateOnly.FromDateTime(DateTime.Now);
        if (day == today) return local.ToString(c.DateTimeFormat.ShortTimePattern, c);
        int ago = today.DayNumber - day.DayNumber;
        if (ago == 1) return "Yesterday";
        if (ago is > 1 and < 7) return c.DateTimeFormat.GetDayName(local.DayOfWeek);
        string month = c.DateTimeFormat.GetAbbreviatedMonthName(local.Month).TrimEnd('.');
        string dm = Remembar.Parsing.DueFormat.DayFirst(c) ? $"{local.Day} {month}" : $"{month} {local.Day}";
        return local.Year == today.Year ? dm : $"{dm} {local.Year}";
    }
}
