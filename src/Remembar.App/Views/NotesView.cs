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
/// The Notes tab: things that came to mind, apart from the tasks. The notes run down the left, the most recently written
/// first, each as its first line and a glimpse of the rest; the one picked is open on the right to write in, as markdown
/// shown as it reads (<see cref="MarkdownEditor"/>: boxes to tick, links to pages and files). A note saves
/// as you type (a moment after you stop, and whenever you leave it), so there's nothing to commit. A new note (the title
/// bar's "New note", Ctrl+N, or the strip's note button) is a draft until something is typed in it, and a note left blank
/// goes away on its own. Deleting one with words in it asks first. The title bar's search filters the list.
/// </summary>
internal sealed class NotesView : Panel
{
    private static readonly TimeSpan SaveAfter = TimeSpan.FromMilliseconds(600);

    private readonly IAppShell _shell;
    private readonly ModalHost _modal;
    private readonly StackPanel _list = new() { Margin = new Thickness(6, 0, 6, 12) };
    private readonly TextBlock _count;
    private readonly Panel _right = new();
    private readonly Control _editorPane;
    private readonly Control _emptyPane;
    private readonly MarkdownEditor _editor;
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
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(16, 14, 16, 8),
            Children = { Ui.Icon(Icons.NoteEdit, 14, ThemeTokens.Accent), Ui.Caption("Notes", new Thickness(0)), _count },
        };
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
        _editor = new MarkdownEditor(shell.Links, "Write whatever comes to mind. The first line is its title.", scrolls: true);
        _editor.Edited += _ => OnTyped();
        _editor.EditEnded += Flush;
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
        editorPane.Children.Add(bar);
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

        _selectedId = _shell.Notes.Newest.FirstOrDefault()?.Id;
        _shell.Notes.Changed += OnStoreChanged;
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
            && _shell.Notes.Newest.FirstOrDefault(n => NoteText.Matches(n, _query)) is { } first)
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
            _selectedId = _shell.Notes.Newest.FirstOrDefault()?.Id;
            ShowSelected(focus: false);
            RebuildList();
        }
    }

    /// <summary>Esc: closes the delete prompt if it's up, else stops editing a line. True when either did.</summary>
    public bool HandleEscape() => _modal.Close() || _editor.HandleEscape();

    /// <summary>Headless render only: types into the open note and saves it, as a pause in typing would.</summary>
    internal void PoseTyping(string text)
    {
        _editor.SetText(text);
        _dirty = true;
        Flush();
    }

    /// <summary>Headless render only: what a copy of the selection would put on the clipboard.</summary>
    internal string PoseSelection() => _editor.PoseSelection();

    /// <summary>Headless render only: edits a line of the open note.</summary>
    internal void PoseEdit(int line, int col) => _editor.PoseEdit(line, col);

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
        if (!_draft && _selectedId is { } id && _shell.Notes.Get(id) is { } note && string.IsNullOrWhiteSpace(note.Text))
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
        UpdateStamp(note);
        if (open && focus) Dispatcher.UIThread.Post(_editor.FocusEnd, DispatcherPriority.Loaded);
    }

    private void SetEditorText(string text)
    {
        _loading = true;
        _editor.SetText(text);
        _loading = false;
        _dirty = false;
        _saveTimer.Stop();
    }

    private void UpdateStamp(Note? note) =>
        _stamp.Text = note is null ? "New note" : $"Edited {ItemEditor.Stamp(note.UpdatedUtc)}";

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
        if (_draft)
        {
            if (string.IsNullOrWhiteSpace(text)) return; // still nothing to keep
            _draft = false;
            Note added = _shell.Notes.Add(text);
            _selectedId = added.Id;
            UpdateStamp(added);
            RebuildList(); // the draft's row becomes the note's
        }
        else if (_selectedId is { } id) _shell.Notes.Update(id, text);
    }

    private void OnStoreChanged()
    {
        Note? note = _selectedId is null ? null : _shell.Notes.Get(_selectedId);
        if (_selectedId is not null && note is null && !_draft)
        {
            // Deleted (here, or in another window): open the newest that's left.
            _selectedId = _shell.Notes.Newest.FirstOrDefault()?.Id;
            ShowSelected(focus: false);
        }
        else if (note is not null)
        {
            // Changed in another window while this one isn't mid-edit: show what it says now.
            if (!_dirty && !_editor.IsEditing && Remembar.Markdown.MdBlocks.Join(Remembar.Markdown.MdBlocks.Lines(note.Text)) != _editor.Text)
                SetEditorText(note.Text);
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
        if (string.IsNullOrWhiteSpace(note.Text)) { Delete(id); return; }
        string title = NoteText.Title(note.Text);
        _modal.Open("Delete this note?", Ui.Muted($"“{title}” will be gone for good."),
        [
            Ui.TextButton("Cancel", () => _modal.Close()),
            Ui.TextButton("Delete", () => { _modal.Close(); Delete(id); }, danger: true),
        ]);
    }

    private void Delete(string id)
    {
        _selectedId = null;
        _shell.Notes.Delete(id);
        _selectedId = _shell.Notes.Newest.FirstOrDefault()?.Id; // the newest that's left
        ShowSelected(focus: false);
        RebuildList();
    }

    // ── The list ──

    private void RebuildList()
    {
        List<Note> notes = _shell.Notes.Newest.Where(n => NoteText.Matches(n, _query)).ToList();
        int total = _shell.Notes.All.Count;
        _count.Text = total == 0 ? "" : total.ToString(CultureInfo.CurrentCulture);
        _list.Children.Clear();
        if (_draft) _list.Children.Add(Row(null, "New note", "", "", selected: true));
        foreach (Note n in notes)
        {
            string title = NoteText.Title(n.Text);
            _list.Children.Add(Row(n.Id, title.Length > 0 ? title : "Empty note", NoteText.Preview(n.Text), ListStamp(n.UpdatedUtc),
                selected: !_draft && n.Id == _selectedId));
        }
        if (notes.Count == 0 && !_draft)
        {
            TextBlock empty = Ui.Muted(_query.Length > 0 ? $"No note matches “{_query}”." : "No notes yet.", 12);
            empty.Margin = new Thickness(10, 6);
            _list.Children.Add(empty);
        }
    }

    private Border Row(string? id, string title, string preview, string stamp, bool selected)
    {
        var titleText = new TextBlock
        {
            Text = title,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Ui.Brush(id is null ? ThemeTokens.TextMuted : ThemeTokens.TextPrimary),
            FontStyle = id is null ? FontStyle.Italic : FontStyle.Normal,
        };
        var when = new TextBlock { Text = stamp, FontSize = 11.5, Foreground = Ui.Brush(ThemeTokens.TextFaint), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { titleText, when } };
        Grid.SetColumn(when, 1);
        var body = new StackPanel { Spacing = 2, Children = { top } };
        if (preview.Length > 0)
            body.Children.Add(new TextBlock { Text = preview, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.Brush(ThemeTokens.TextMuted) });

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
