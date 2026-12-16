using System.Globalization;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Remembar.App.Services;
using Remembar.Meetings;
using Remembar.Parsing;
using Remembar.Todos;

namespace Remembar.App.Views;

/// <summary>
/// The Calendar tab: a month of tasks on their due dates, and meetings on their days (a chip with the meeting icon;
/// clicking one opens it on the Meetings tab). Each day holds as many tasks as fit, as chips (a timed one
/// leads with its time), edged in its bucket's colour; when there are more, "+N more" beside the day's number lists
/// them all. Clicking a task opens it
/// over the calendar; double-clicking a day starts a new task due that day at 9am. The month moves with the arrows (or Page Up / Page Down) and "Today" comes back. Done tasks stay
/// on their day, struck through, after the open ones; tasks with no due date have nowhere to go and stay in the list.
/// Today's square is tinted, so the eye finds it first. The title bar's search filters it.
/// </summary>
/// <remarks>The month grid's sums (which days, which tasks on each) are Core's <see cref="CalendarMonth"/>. Weeks start
/// on the culture's first day.</remarks>
internal sealed class CalendarView : DockPanel
{
    private const double DayHeader = 24;   // the day number's line (which also holds "+N more")
    private const double ChipHeight = 20;  // a chip and the gap under it
    private const double CellPadding = 4;

    private readonly IAppShell _shell;
    private readonly Action<string> _open;
    private readonly Action<DateOnly> _newOn;
    private readonly Action<string> _openMeeting;
    private readonly TextBlock _monthLabel;
    private readonly Button _today;
    private readonly Grid _weekdays = new();
    private readonly Grid _grid = new();
    private DateOnly _month;           // the 1st of the month showing
    private string _query = "";
    private int _fit = 3;              // chips a day has room for, from the grid's height

    public CalendarView(IAppShell shell, Action<string> open, Action<DateOnly> newOn, Action<string> openMeeting)
    {
        _shell = shell;
        _open = open;
        _newOn = newOn;
        _openMeeting = openMeeting;
        Margin = new Thickness(16, 10, 16, 12);
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        _month = new DateOnly(today.Year, today.Month, 1);

        Button prev = Ui.IconButton(Icons.ChevronLeft, "Previous month (Page Up)", () => Move(-1), 18);
        Button next = Ui.IconButton(Icons.ChevronRight, "Next month (Page Down)", () => Move(1), 18);
        _monthLabel = new TextBlock
        {
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            Foreground = Ui.Brush(ThemeTokens.TextTitle),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        _today = Ui.TextButton("Today", GoToday);
        _today.VerticalAlignment = VerticalAlignment.Center;

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { prev, next, _monthLabel } };
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { _today } };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 8), Children = { left, right } };
        Grid.SetColumn(right, 1);
        SetDock(top, Dock.Top);
        Children.Add(top);

        _weekdays.ColumnDefinitions = new ColumnDefinitions("*,*,*,*,*,*,*");
        DayOfWeek first = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        for (int i = 0; i < 7; i++)
        {
            var day = (DayOfWeek)(((int)first + i) % 7);
            var label = new TextBlock
            {
                Text = CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedDayName(day),
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = Ui.Brush(ThemeTokens.TextMuted),
                Margin = new Thickness(8, 0, 0, 4),
            };
            Grid.SetColumn(label, i);
            _weekdays.Children.Add(label);
        }
        SetDock(_weekdays, Dock.Top);
        Children.Add(_weekdays);

        _grid.ColumnDefinitions = new ColumnDefinitions("*,*,*,*,*,*,*");
        Children.Add(new Border
        {
            BorderBrush = Ui.Brush(ThemeTokens.Separator),
            BorderThickness = new Thickness(1, 1, 0, 0),
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            Child = _grid,
        });
        // How many chips fit follows the window's height; rebuild only when that number changes.
        _grid.SizeChanged += (_, _) =>
        {
            int rows = Math.Max(1, _grid.RowDefinitions.Count);
            int fit = FitFor(_grid.Bounds.Height / rows);
            if (fit != _fit) { _fit = fit; Rebuild(); }
        };

        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.PageUp) { Move(-1); e.Handled = true; }
            else if (e.Key == Key.PageDown) { Move(1); e.Handled = true; }
        });

        _shell.Store.Changed += Rebuild;
        _shell.Meetings.Changed += Rebuild;
        _shell.SettingsChanged += Rebuild;
        Rebuild();
    }

    public void Detach()
    {
        _shell.Store.Changed -= Rebuild;
        _shell.Meetings.Changed -= Rebuild;
        _shell.SettingsChanged -= Rebuild;
    }

    /// <summary>Shows only the tasks matching every word (title, notes, flag reasons), and the meetings (title, people,
    /// minutes).</summary>
    public void SetQuery(string query)
    {
        _query = query.Trim();
        Rebuild();
    }

    /// <summary>The reminder tick: today, and each task's bucket colour, move with the clock.</summary>
    public void Refresh() => Rebuild();

    /// <summary>Headless render only: shows the month <paramref name="months"/> away from this one.</summary>
    internal void PoseMonth(int months)
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        _month = new DateOnly(today.Year, today.Month, 1).AddMonths(months);
        Rebuild();
    }

    /// <summary>Headless render only: double-clicks <paramref name="day"/>.</summary>
    internal void PoseNewOn(DateOnly day) => _newOn(day);

    private void Move(int months)
    {
        _month = _month.AddMonths(months);
        Rebuild();
    }

    private void GoToday()
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        _month = new DateOnly(today.Year, today.Month, 1);
        Rebuild();
    }

    private static int FitFor(double cellHeight) =>
        Math.Clamp((int)((cellHeight - DayHeader - CellPadding) / ChipHeight), 0, 12);

    private void Rebuild()
    {
        var s = _shell.Settings;
        CultureInfo culture = CultureInfo.CurrentCulture;
        DateTime now = DateTime.Now;
        DateOnly today = DateOnly.FromDateTime(now);
        _monthLabel.Text = _month.ToDateTime(TimeOnly.MinValue).ToString("Y", culture);
        bool thisMonth = _month.Year == today.Year && _month.Month == today.Month;
        _today.IsEnabled = !thisMonth;

        IReadOnlyList<DateOnly> days = CalendarMonth.GridDays(_month.Year, _month.Month, culture.DateTimeFormat.FirstDayOfWeek);
        Dictionary<DateOnly, List<CalendarEntry>> byDay = CalendarMonth.Entries(
            _shell.Store.All.Where(t => TaskViews.Matches(t, _query)), _shell.Meetings.All.Where(m => MeetingText.Matches(m, _query)),
            days[0], days[^1], includeDone: true);

        int weeks = days.Count / 7;
        _grid.Children.Clear();
        _grid.RowDefinitions.Clear();
        for (int r = 0; r < weeks; r++) _grid.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        if (_grid.Bounds.Height > 0) _fit = FitFor(_grid.Bounds.Height / weeks);

        for (int i = 0; i < days.Count; i++)
        {
            DateOnly day = days[i];
            List<CalendarEntry> tasks = byDay.TryGetValue(day, out var list) ? list : [];
            Border cell = Cell(day, tasks, today, now, inMonth: day.Month == _month.Month, s.DefaultReminderMinutes, s.AllDayReminderTime);
            Grid.SetRow(cell, i / 7);
            Grid.SetColumn(cell, i % 7);
            _grid.Children.Add(cell);
        }
    }

    private Border Cell(DateOnly day, List<CalendarEntry> tasks, DateOnly today, DateTime now, bool inMonth,
        IReadOnlyList<int> defaultReminders, TimeOnly allDayTime)
    {
        bool isToday = day == today;
        var number = new TextBlock
        {
            Text = day.Day == 1 && !inMonth
                ? $"{day.Day} {CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedMonthName(day.Month).TrimEnd('.')}"
                : day.Day.ToString(CultureInfo.CurrentCulture),
            FontSize = 12,
            FontWeight = isToday ? FontWeight.Bold : FontWeight.SemiBold,
            Foreground = Ui.Brush(isToday ? ThemeTokens.OnAccent : inMonth ? ThemeTokens.TextPrimary : ThemeTokens.TextFaint),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        // Today's number sits in an accent pill, so it's found at a glance.
        var badge = new Border
        {
            MinWidth = 22,
            Height = 20,
            Padding = new Thickness(5, 0),
            CornerRadius = new CornerRadius(10),
            Background = isToday ? Ui.Brush(ThemeTokens.Accent) : Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(3, 2, 0, 2),
            Child = number,
        };

        var header = new DockPanel { Height = DayHeader, Children = { badge } };
        int shown = Math.Min(tasks.Count, _fit);
        if (tasks.Count > shown)
        {
            Control more = More(day, tasks, today, now, defaultReminders, allDayTime, tasks.Count - shown);
            DockPanel.SetDock(more, Dock.Right);
            header.Children.Insert(0, more);
        }
        var stack = new StackPanel { Spacing = 2, Children = { header } };
        foreach (CalendarEntry t in tasks.Take(shown)) stack.Children.Add(Chip(t, today, now, defaultReminders, allDayTime));

        var cell = new Border
        {
            BorderBrush = Ui.Brush(ThemeTokens.Separator),
            BorderThickness = new Thickness(0, 0, 1, 1),
            Background = Ui.Brush(inMonth ? ThemeTokens.Surface : ThemeTokens.SurfaceSunken),
            ClipToBounds = true,
        };
        var content = new Border { Padding = new Thickness(3, 1, 3, CellPadding - 1), Child = stack };
        // Today: a faint wash of the accent under the day, enough to catch the eye and no more. A layer at reduced
        // opacity, because the token's brush is shared and mustn't be dimmed itself.
        cell.Child = isToday
            ? new Panel { Children = { new Border { Background = Ui.Brush(ThemeTokens.AccentMuted), Opacity = 0.55 }, content } }
            : content;
        // A double-click on the day (not on a task in it) starts a task due then.
        cell.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            _newOn(day);
        };
        return cell;
    }

    private Border Chip(CalendarEntry entry, DateOnly today, DateTime now, IReadOnlyList<int> defaultReminders, TimeOnly allDayTime) =>
        entry.Task is { } task ? Chip(task, today, now, defaultReminders, allDayTime) : MeetingChip(entry.Meeting!, today);

    // A meeting: the accent's wash with the meeting icon, so it reads as something you go to rather than something to do.
    private Border MeetingChip(Meeting meeting, DateOnly today)
    {
        var text = new TextBlock
        {
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Ui.Brush(ThemeTokens.TextPrimary),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (meeting.Time is { } time)
            text.Inlines!.Add(new Avalonia.Controls.Documents.Run(DueFormat.CompactTime(time, CultureInfo.CurrentCulture) + " ")
            {
                Foreground = Ui.Brush(ThemeTokens.TextMuted),
            });
        text.Inlines!.Add(new Avalonia.Controls.Documents.Run(MeetingText.Title(meeting)));
        PathIcon icon = Ui.Icon(Icons.Meeting, 12, ThemeTokens.Accent);
        icon.Margin = new Thickness(0, 0, 5, 0);
        var content = new DockPanel { Children = { icon, text } };
        DockPanel.SetDock(icon, Dock.Left);

        var chip = new Border
        {
            Height = ChipHeight - 2,
            Padding = new Thickness(5, 0, 4, 0),
            CornerRadius = new CornerRadius(4),
            Background = Ui.Brush(ThemeTokens.AccentMuted),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = content,
        };
        string tip = $"{MeetingText.Title(meeting)}\n{DueFormat.Due(meeting.Date, meeting.Time, today, CultureInfo.CurrentCulture)}";
        if (MeetingText.People(meeting.Attendees) is { Length: > 0 } people) tip += "\nWith " + people;
        ToolTip.SetTip(chip, tip);
        chip.PointerEntered += (_, _) => chip.Opacity = 0.85;
        chip.PointerExited += (_, _) => chip.Opacity = 1;
        chip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(chip).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            _openMeeting(meeting.Id);
        };
        chip.DoubleTapped += (_, e) => e.Handled = true; // a meeting, not its day
        return chip;
    }

    private Border Chip(TodoItem item, DateOnly today, DateTime now, IReadOnlyList<int> defaultReminders, TimeOnly allDayTime)
    {
        bool done = item.Completed;
        string token = done ? ThemeTokens.TextFaint : Ui.Bucket(TodoBuckets.Classify(item, now, defaultReminders, allDayTime)).Token;
        if (!done && item.Stage == TaskStage.Doing) token = ThemeTokens.Info; // in progress reads as in progress
        var text = new TextBlock
        {
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Ui.Brush(done ? ThemeTokens.TextMuted : ThemeTokens.TextPrimary),
            TextDecorations = done ? TextDecorations.Strikethrough : null,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (item.DueTime is { } time)
            text.Inlines!.Add(new Avalonia.Controls.Documents.Run(DueFormat.CompactTime(time, CultureInfo.CurrentCulture) + " ")
            {
                Foreground = Ui.Brush(ThemeTokens.TextMuted),
            });
        if (!TaskViews.IsMine(item)) // someone else's: whose, before what
            text.Inlines!.Add(new Avalonia.Controls.Documents.Run(TaskViews.OwnersText(item.Owners) + ": ") { Foreground = Ui.Brush(ThemeTokens.TextMuted) });
        text.Inlines!.Add(new Avalonia.Controls.Documents.Run(item.Title));

        var chip = new Border
        {
            Height = ChipHeight - 2,
            Padding = new Thickness(6, 0, 4, 0),
            CornerRadius = new CornerRadius(4),
            Background = Ui.Brush(ThemeTokens.SurfaceRaised),
            BorderBrush = Ui.Brush(token),
            BorderThickness = new Thickness(3, 0, 0, 0),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = text,
        };
        string tip = $"{item.Title}\n{DueFormat.Due(item, today, CultureInfo.CurrentCulture)}";
        if (!string.IsNullOrWhiteSpace(item.Notes)) tip += "\n\n" + item.Notes.Trim();
        ToolTip.SetTip(chip, tip);
        chip.PointerEntered += (_, _) => chip.Background = Ui.Brush(ThemeTokens.SurfaceRaisedHover);
        chip.PointerExited += (_, _) => chip.Background = Ui.Brush(ThemeTokens.SurfaceRaised);
        chip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(chip).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            _open(item.Id);
        };
        chip.DoubleTapped += (_, e) => e.Handled = true; // a task, not its day
        return chip;
    }

    // "+3 more": the whole day in a flyout, each task as clickable as on the grid.
    private Control More(DateOnly day, List<CalendarEntry> tasks, DateOnly today, DateTime now,
        IReadOnlyList<int> defaultReminders, TimeOnly allDayTime, int hidden)
    {
        var more = new TextBlock
        {
            Text = $"+{hidden} more",
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Ui.Brush(ThemeTokens.Link),
            Margin = new Thickness(6, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        more.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(more).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            var list = new StackPanel { Spacing = 2, Width = 240 };
            list.Children.Add(new TextBlock
            {
                Text = DueFormat.Day(day, today, CultureInfo.CurrentCulture),
                FontWeight = FontWeight.SemiBold,
                Foreground = Ui.Brush(ThemeTokens.TextTitle),
                Margin = new Thickness(2, 0, 0, 6),
            });
            var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
            foreach (CalendarEntry t in tasks)
            {
                Border chip = Chip(t, today, now, defaultReminders, allDayTime);
                // Tunnel, so the flyout is gone before the chip opens its task.
                chip.AddHandler(PointerPressedEvent, (_, _) => flyout.Hide(), Avalonia.Interactivity.RoutingStrategies.Tunnel);
                list.Children.Add(chip);
            }
            flyout.Content = new ScrollViewer { MaxHeight = 360, Content = list };
            flyout.ShowAt(more);
        };
        more.DoubleTapped += (_, e) => e.Handled = true; // the list, not a new task
        return more;
    }
}
