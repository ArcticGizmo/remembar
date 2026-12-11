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
/// The Tasks tab: the list (a quick-add box, then Overdue / Coming up / Later, and, with "Show completed" on, the
/// completed tasks underneath), or one task open in the <see cref="ItemEditor"/>, which takes the whole view.
/// </summary>
internal sealed class TasksView : Panel
{
    private readonly IAppShell _shell;
    private readonly Control _listView;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 4, 0, 16) };
    private readonly ContentControl _detail = new() { IsVisible = false };
    private readonly TextBox _add;
    private readonly TextBlock _addHint;
    private readonly CheckBox _showCompleted;
    private ItemEditor? _editor;
    private string? _highlight;

    public TasksView(IAppShell shell)
    {
        _shell = shell;

        _add = new TextBox { PlaceholderText = "Add a task: “send invoice friday”, “call Bob tomorrow 3pm”" };
        _add.TextChanged += (_, _) => UpdateHint();
        _add.KeyDown += (_, e) => { if (e.Key == Key.Enter) { AddFromBox(); e.Handled = true; } };
        _addHint = Ui.Muted("", 11.5);
        _addHint.Margin = new Thickness(2, 4, 0, 0);

        // Completed tasks live in the same list, hidden by default.
        _showCompleted = new CheckBox { Content = "Show completed", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        _showCompleted.IsCheckedChanged += (_, _) => Rebuild();

        var addRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { _add, _showCompleted } };
        Grid.SetColumn(_showCompleted, 1);
        var top = new StackPanel { Margin = new Thickness(0, 16, 0, 4), Children = { addRow, _addHint } };

        var column = new DockPanel { MaxWidth = 820, Margin = new Thickness(24, 0) };
        DockPanel.SetDock(top, Dock.Top);
        column.Children.Add(top);
        column.Children.Add(new ScrollViewer
        {
            Content = _list,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        });
        _listView = column;

        Children.Add(_listView);
        Children.Add(_detail);

        _shell.Store.Changed += OnStoreChanged;
        _shell.SettingsChanged += Rebuild;
        Rebuild();
    }

    public void Detach()
    {
        _shell.Store.Changed -= OnStoreChanged;
        _shell.SettingsChanged -= Rebuild;
    }

    /// <summary>True while a task (or a new one) is open in the editor.</summary>
    public bool IsEditing => _detail.IsVisible;

    /// <summary>Opens <paramref name="id"/> in the editor, full view.</summary>
    public void Open(string id)
    {
        if (_shell.Store.Get(id) is not { } item) { ShowList(); return; }
        ShowEditor(new ItemEditor(_shell, item, () => ShowList(id)));
    }

    /// <summary>Opens a blank task in the editor; it's created on "Create task".</summary>
    public void NewTask() => ShowEditor(new ItemEditor(_shell, null, () => ShowList()));

    /// <summary>Back to the list, optionally highlighting the task you came from.</summary>
    public void ShowList(string? highlight = null)
    {
        _editor = null;
        _detail.Content = null;
        _detail.IsVisible = false;
        _listView.IsVisible = true;
        _highlight = highlight;
        Rebuild();
    }

    /// <summary>Esc: from the editor back to the list.</summary>
    public bool Back()
    {
        if (_editor is null) return false;
        _editor.Leave();
        return true;
    }

    public void Refresh() { if (!IsEditing) Rebuild(); }

    /// <summary>Headless render only: flips "Show completed".</summary>
    internal void PoseShowCompleted(bool show) => _showCompleted.IsChecked = show;

    public void FocusAdd() { if (!IsEditing) _add.Focus(); }

    private void ShowEditor(ItemEditor editor)
    {
        _editor = editor;
        _detail.Content = editor;
        _listView.IsVisible = false;
        _detail.IsVisible = true;
    }

    private void OnStoreChanged()
    {
        // The open task was deleted elsewhere (another window, quick add, the CLI): nothing left to edit.
        if (_editor?.ItemId is { } id && _shell.Store.Get(id) is null) { ShowList(); return; }
        if (!IsEditing) Rebuild();
    }

    // ── The list ──────────────────────────────────────────────────────────────────────────────────────────

    private void Rebuild()
    {
        var s = _shell.Settings;
        DateTime now = DateTime.Now;
        DateOnly today = DateOnly.FromDateTime(now);
        var rows = TodoBuckets.Ordered(_shell.Store.All, now, s.DefaultReminderMinutes, s.AllDayReminderTime);
        List<TodoItem> done = _showCompleted.IsChecked == true
            ? _shell.Store.All.Where(t => t.Completed).OrderByDescending(t => t.CompletedUtc).ToList()
            : [];

        _list.Children.Clear();
        if (rows.Count == 0)
        {
            TextBlock empty = Ui.Muted(done.Count > 0 ? "Nothing outstanding." : "Nothing outstanding. Add a task above, or press + New task.");
            empty.Margin = new Thickness(4, 12);
            _list.Children.Add(empty);
        }

        TodoBucket? group = null;
        foreach ((TodoItem item, TodoBucket bucket) in rows)
        {
            if (bucket != group)
            {
                group = bucket;
                _list.Children.Add(Ui.BucketCaption(bucket, new Thickness(4, 14, 4, 4)));
            }
            _list.Children.Add(Row(item, bucket, today));
        }

        if (done.Count > 0)
        {
            _list.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Margin = new Thickness(4, 18, 4, 4),
                Children = { Ui.Icon(Icons.Done, 12, ThemeTokens.Success), Ui.Caption("Completed", new Thickness(0)) },
            });
            foreach (TodoItem item in done) _list.Children.Add(CompletedRow(item));
        }
    }

    private Border Row(TodoItem item, TodoBucket bucket, DateOnly today)
    {
        Border check = Ui.CheckCircle(() => { _shell.Store.SetCompleted(item.Id, true); _shell.ItemGone(item.Id); });
        var title = new TextBlock
        {
            Text = item.Title,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Ui.Brush(ThemeTokens.TextPrimary),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0),
        };
        var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (!string.IsNullOrWhiteSpace(item.Notes)) trailing.Children.Add(Ui.Icon(Icons.Notes, 13, ThemeTokens.TextFaint));
        if (item.ReminderMinutes is not null) trailing.Children.Add(Ui.Icon(Icons.Bell, 13, ThemeTokens.TextFaint));
        trailing.Children.Add(new TextBlock
        {
            Text = DueFormat.Due(item, today, CultureInfo.CurrentCulture),
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Ui.Brush(Ui.Bucket(bucket).Token),
        });
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { check, title, trailing } };
        Grid.SetColumn(title, 1);
        Grid.SetColumn(trailing, 2);
        return Clickable(grid, () => Open(item.Id), item.Id == _highlight);
    }

    private Border CompletedRow(TodoItem item)
    {
        Button reopen = Ui.IconButton(Icons.Undo, "Reopen", () => _shell.Store.SetCompleted(item.Id, false), 14);
        Button delete = Ui.IconButton(Icons.Delete, "Delete", () => _shell.Store.Delete(item.Id), 14);
        var title = new TextBlock
        {
            Text = item.Title,
            TextDecorations = TextDecorations.Strikethrough,
            Foreground = Ui.Brush(ThemeTokens.TextMuted),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0),
        };
        var stamp = new TextBlock
        {
            Text = item.CompletedUtc is { } c ? ItemEditor.Stamp(c) : "",
            FontSize = 12,
            Foreground = Ui.Brush(ThemeTokens.TextFaint),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"),
            Children = { Ui.Icon(Icons.Done, 16, ThemeTokens.Success), title, stamp, reopen, delete },
        };
        Grid.SetColumn(title, 1);
        Grid.SetColumn(stamp, 2);
        Grid.SetColumn(reopen, 3);
        Grid.SetColumn(delete, 4);
        return Clickable(grid, () => Open(item.Id), false);
    }

    private static Border Clickable(Control content, Action open, bool highlighted)
    {
        var row = new Border
        {
            Padding = new Thickness(12, 9),
            CornerRadius = new CornerRadius(6),
            Background = highlighted ? Ui.Brush(ThemeTokens.AccentMuted) : Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = content,
        };
        row.PointerEntered += (_, _) => { if (!highlighted) row.Background = Ui.Brush(ThemeTokens.SurfaceRaisedHover); };
        row.PointerExited += (_, _) => { if (!highlighted) row.Background = Brushes.Transparent; };
        row.PointerPressed += (_, e) => { if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) open(); };
        return row;
    }

    // ── Quick add ─────────────────────────────────────────────────────────────────────────────────────────

    private void UpdateHint()
    {
        string text = _add.Text ?? "";
        DueParse? parse = string.IsNullOrWhiteSpace(text) ? null : DueParser.Parse(text, DateTime.Now, CultureInfo.CurrentCulture);
        _addHint.Text = parse?.Due is { } due
            ? "Due " + DueFormat.Due(due.Date, due.Time, DateOnly.FromDateTime(DateTime.Now), CultureInfo.CurrentCulture)
              + (due.Time is null ? " · all day" : "") + "   ·   Enter to add"
            : string.IsNullOrWhiteSpace(text) ? "" : "No due date   ·   Enter to add";
    }

    private void AddFromBox()
    {
        string text = (_add.Text ?? "").Trim();
        if (text.Length == 0) return;
        DueParse parse = DueParser.Parse(text, DateTime.Now, CultureInfo.CurrentCulture);
        (string title, ParsedDue? due) = parse.Title.Length == 0 ? (text, null) : (parse.Title, parse.Due);
        TodoItem item = _shell.Store.Add(title, due?.Date, due?.Time);
        _add.Text = "";
        _highlight = item.Id; // the store change rebuilds the list with it highlighted
        Rebuild();
        _add.Focus(); // ready for the next one
    }
}
