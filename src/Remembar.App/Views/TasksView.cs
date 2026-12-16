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
/// The Tasks tab: the outstanding tasks (In progress first, then Overdue / Coming up / Later), and, with "Show done" on or
/// while searching, the done ones underneath. Clicking a task opens it (the window shows the editor full view); new
/// tasks come from the title bar's "+ New task" or quick add (Alt+Shift+R).
/// </summary>
internal sealed class TasksView : DockPanel
{
    private readonly IAppShell _shell;
    private readonly Action<string> _open;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 4, 0, 16) };
    private readonly CheckBox _showDone;
    private readonly CheckBox _everyone;
    private string _query = "";
    private string? _highlight;

    public TasksView(IAppShell shell, Action<string> open)
    {
        _shell = shell;
        _open = open;
        MaxWidth = 820;
        Margin = new Thickness(24, 0);

        // Done tasks live in the same list, hidden by default (search finds them regardless).
        _showDone = new CheckBox { Content = "Show done", VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        _showDone.IsCheckedChanged += (_, _) => Rebuild();
        // Other people's tasks (meeting actions) are off your list unless asked for; the board follows the same choice.
        _everyone = new CheckBox { Content = "Everyone's", IsChecked = shell.Settings.ShowEveryonesTasks, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(_everyone, "Show tasks that are someone else's (actions from meetings) as well as yours");
        _everyone.IsCheckedChanged += (_, _) =>
        {
            if (_shell.Settings.ShowEveryonesTasks == (_everyone.IsChecked == true)) return;
            _shell.Settings.ShowEveryonesTasks = _everyone.IsChecked == true;
            _shell.SaveSettings(); // SettingsChanged rebuilds this and the board
        };
        var top = new Border
        {
            Margin = new Thickness(0, 10, 0, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, HorizontalAlignment = HorizontalAlignment.Right, Children = { _everyone, _showDone } },
        };
        SetDock(top, Dock.Top);
        Children.Add(top);
        Children.Add(new ScrollViewer
        {
            Content = _list,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        });

        _shell.Store.Changed += Rebuild;
        _shell.SettingsChanged += Rebuild;
        Rebuild();
    }

    public void Detach()
    {
        _shell.Store.Changed -= Rebuild;
        _shell.SettingsChanged -= Rebuild;
    }

    /// <summary>Filters the list to tasks matching every word (title, notes, who it's waiting on), done ones included.</summary>
    public void SetQuery(string query)
    {
        _query = query.Trim();
        Rebuild();
    }

    /// <summary>Highlights the task you just came back from (or added).</summary>
    public void Highlight(string? id)
    {
        _highlight = id;
        Rebuild();
    }

    public void Refresh() => Rebuild();

    /// <summary>Headless render only: flips "Everyone's".</summary>
    internal void PoseEveryone(bool show) => _everyone.IsChecked = show;

    /// <summary>Headless render only: flips "Show done".</summary>
    internal void PoseShowDone(bool show) => _showDone.IsChecked = show;

    private void Rebuild()
    {
        var s = _shell.Settings;
        DateTime now = DateTime.Now;
        DateOnly today = DateOnly.FromDateTime(now);
        bool searching = _query.Length > 0;
        if (_everyone.IsChecked != s.ShowEveryonesTasks) _everyone.IsChecked = s.ShowEveryonesTasks; // changed in another window
        // A search finds everyone's, as it finds done ones.
        List<TodoItem> visible = TaskViews.Visible(_shell.Store.All, s.ShowEveryonesTasks || searching).ToList();
        var rows = TaskViews.Grouped(visible.Where(t => TaskViews.Matches(t, _query)), now, s.DefaultReminderMinutes, s.AllDayReminderTime);
        List<TodoItem> done = _showDone.IsChecked == true || searching
            ? visible.Where(t => t.Completed && TaskViews.Matches(t, _query)).OrderByDescending(t => t.CompletedUtc).ToList()
            : [];

        _list.Children.Clear();
        if (rows.Count == 0)
        {
            string message = searching ? (done.Count > 0 ? "Nothing outstanding matches." : $"Nothing matches “{_query}”.")
                : done.Count > 0 ? "Nothing outstanding."
                : "Nothing outstanding. Press + New task (Ctrl+N), or Alt+Shift+R from anywhere.";
            TextBlock empty = Ui.Muted(message);
            empty.Margin = new Thickness(4, 12);
            _list.Children.Add(empty);
        }

        TaskGroup? group = null;
        foreach ((TodoItem item, TaskGroup g, TodoBucket bucket) in rows)
        {
            if (g != group)
            {
                group = g;
                _list.Children.Add(Ui.GroupCaption(g, new Thickness(4, 14, 4, 4)));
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
                Children = { Ui.Icon(Icons.Done, 12, ThemeTokens.Success), Ui.Caption("Done", new Thickness(0)) },
            });
            foreach (TodoItem item in done) _list.Children.Add(DoneRow(item));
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
        var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        if (Ui.OwnerBadge(item) is { } owner) trailing.Children.Add(owner);
        if (Ui.FlagBadges(item, today) is { } flags) trailing.Children.Add(flags);
        if (Ui.NotesBadge(item, 13) is { } notes) trailing.Children.Add(notes);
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
        return Clickable(grid, item.Id);
    }

    private Border DoneRow(TodoItem item)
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
        return Clickable(grid, item.Id);
    }

    private Border Clickable(Control content, string id)
    {
        bool highlighted = id == _highlight;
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
        row.PointerPressed += (_, e) => { if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) _open(id); };
        return row;
    }
}
