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
/// The To-dos page: a quick-add box and the outstanding list (grouped Overdue / Coming up / Later) on the left, and
/// the <see cref="ItemEditor"/> for the selected item on the right.
/// </summary>
internal sealed class TodosPage : Grid
{
    private readonly IAppShell _shell;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 12) };
    private readonly ContentControl _editorHost = new();
    private readonly TextBox _add;
    private readonly TextBlock _addHint;
    private readonly List<(string Id, Border View)> _rowViews = [];
    private string? _selectedId;

    public TodosPage(IAppShell shell)
    {
        _shell = shell;
        ColumnDefinitions = new ColumnDefinitions("380,*");

        _add = new TextBox { PlaceholderText = "Add a to-do: “send invoice friday”" };
        _addHint = Ui.Muted("", 11.5);
        _addHint.Margin = new Thickness(2, 4, 0, 0);
        _add.TextChanged += (_, _) => UpdateHint();
        _add.KeyDown += (_, e) => { if (e.Key == Key.Enter) { AddFromBox(); e.Handled = true; } };

        var top = new StackPanel { Margin = new Thickness(20, 18, 20, 6), Children = { Ui.Heading("To-dos"), Spacer(10), _add, _addHint } };
        var scroll = new ScrollViewer
        {
            Content = _list,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        var left = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        left.Children.Add(top);
        left.Children.Add(scroll);

        var right = new Border
        {
            BorderBrush = Ui.Brush(ThemeTokens.Separator),
            BorderThickness = new Thickness(1, 0, 0, 0),
            Background = Ui.Brush(ThemeTokens.SurfaceRaised),
            Child = _editorHost,
        };
        Grid.SetColumn(right, 1);
        Children.Add(left);
        Children.Add(right);

        _shell.Store.Changed += OnStoreChanged;
        _shell.SettingsChanged += OnStoreChanged;
        Rebuild();
        ShowEditor();
    }

    /// <summary>Unhooks from the shared store when the window closes.</summary>
    public void Detach()
    {
        _shell.Store.Changed -= OnStoreChanged;
        _shell.SettingsChanged -= OnStoreChanged;
    }

    /// <summary>Selects an item (from a toast click, the palette's Ctrl+E) and shows it in the editor.</summary>
    public void Select(string? id)
    {
        if (id is not null && _shell.Store.Get(id) is { Completed: false }) _selectedId = id;
        PaintSelection();
        ShowEditor();
    }

    /// <summary>Re-reads the clock-dependent parts (buckets and due labels) on the reminder tick.</summary>
    public void Refresh() => Rebuild();

    private void OnStoreChanged()
    {
        bool selectionGone = _selectedId is not null && _shell.Store.Get(_selectedId) is not { Completed: false };
        Rebuild();
        if (selectionGone) { _selectedId = null; ShowEditor(); }
    }

    private void Rebuild()
    {
        var s = _shell.Settings;
        DateTime now = DateTime.Now;
        DateOnly today = DateOnly.FromDateTime(now);
        var rows = TodoBuckets.Ordered(_shell.Store.All, now, s.DefaultReminderMinutes, s.AllDayReminderTime);

        _list.Children.Clear();
        _rowViews.Clear();
        if (rows.Count == 0)
        {
            var empty = Ui.Muted("Nothing outstanding.");
            empty.Margin = new Thickness(20, 12);
            _list.Children.Add(empty);
        }

        TodoBucket? group = null;
        foreach ((TodoItem item, TodoBucket bucket) in rows)
        {
            if (bucket != group)
            {
                group = bucket;
                _list.Children.Add(Ui.Caption(bucket switch
                {
                    TodoBucket.Overdue => "Overdue",
                    TodoBucket.Upcoming => "Coming up",
                    _ => "Later",
                }, new Thickness(20, 12, 20, 4)));
            }
            Border row = BuildRow(item, bucket, today);
            _rowViews.Add((item.Id, row));
            _list.Children.Add(row);
        }
        PaintSelection();
    }

    private Border BuildRow(TodoItem item, TodoBucket bucket, DateOnly today)
    {
        Border check = Ui.CheckCircle(() => { _shell.Store.SetCompleted(item.Id, true); _shell.ItemGone(item.Id); });
        var title = new TextBlock
        {
            Text = item.Title,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Ui.Brush(ThemeTokens.TextPrimary),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0),
        };
        var due = new TextBlock
        {
            Text = DueFormat.Due(item, today, CultureInfo.CurrentCulture),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Ui.Brush(bucket switch
            {
                TodoBucket.Overdue => ThemeTokens.Danger,
                TodoBucket.Upcoming => ThemeTokens.Warning,
                _ => ThemeTokens.TextMuted,
            }),
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { check, title, due } };
        Grid.SetColumn(title, 1);
        Grid.SetColumn(due, 2);

        var row = new Border
        {
            Padding = new Thickness(14, 8),
            Margin = new Thickness(8, 0),
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = grid,
        };
        row.PointerPressed += (_, _) => { _selectedId = item.Id; PaintSelection(); ShowEditor(); };
        return row;
    }

    private void PaintSelection()
    {
        foreach ((string id, Border view) in _rowViews)
            view.Background = id == _selectedId ? Ui.Brush(ThemeTokens.AccentMuted) : Brushes.Transparent;
    }

    private string? _editorFor;

    private void ShowEditor()
    {
        if (_selectedId is not null && _selectedId == _editorFor) return; // keep focus/caret in the open editor
        _editorFor = _selectedId;
        if (_selectedId is not null && _shell.Store.Get(_selectedId) is { } item)
        {
            _editorHost.Content = new ItemEditor(_shell, item);
            return;
        }
        var hint = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 8,
            Children =
            {
                Ui.Icon(Icons.List, 32),
                Ui.Muted("Select a to-do to edit its date, notes and reminders."),
            },
        };
        _editorHost.Content = hint;
    }

    // ── Quick add ─────────────────────────────────────────────────────────────────────────────────────────

    private void UpdateHint()
    {
        string text = _add.Text ?? "";
        DueParse? parse = string.IsNullOrWhiteSpace(text) ? null : DueParser.Parse(text, DateTime.Now, CultureInfo.CurrentCulture);
        _addHint.Text = parse?.Due is { } due
            ? "Due " + DueFormat.Due(due.Date, due.Time, DateOnly.FromDateTime(DateTime.Now), CultureInfo.CurrentCulture)
              + (due.Time is null ? " · all day" : "") + "   ·   Enter to add"
            : string.IsNullOrWhiteSpace(text) ? "" : "No date   ·   Enter to add";
    }

    private void AddFromBox()
    {
        string text = (_add.Text ?? "").Trim();
        if (text.Length == 0) return;
        DueParse parse = DueParser.Parse(text, DateTime.Now, CultureInfo.CurrentCulture);
        (string title, ParsedDue? due) = parse.Title.Length == 0 ? (text, null) : (parse.Title, parse.Due);
        TodoItem item = _shell.Store.Add(title, due?.Date, due?.Time);
        _add.Text = "";
        _selectedId = item.Id;
        PaintSelection();
        ShowEditor();
        _add.Focus(); // ready for the next one; the new item is open on the right
    }

    private static Control Spacer(double height) => new Border { Height = height };
}
