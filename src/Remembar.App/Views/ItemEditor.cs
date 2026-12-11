using System.Globalization;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Remembar.App.Services;
using Remembar.Reminders;
using Remembar.Todos;

namespace Remembar.App.Views;

/// <summary>
/// The right-hand panel of the To-dos page: everything about one item (title, notes, due date and time, its own
/// reminders), plus Mark done and Delete. Edits save as they're made: pickers immediately, text when you leave the
/// box or press Enter, so typing never fights a list repaint.
/// </summary>
/// <remarks>
/// Built once per selected item. The page rebuilds it only when the selection changes, never on a store change,
/// so the box you're typing in keeps its focus and caret while other windows (or a toast's Done) change the list.
/// </remarks>
internal sealed class ItemEditor : ScrollViewer
{
    private readonly IAppShell _shell;
    private readonly TodoItem _item;

    public ItemEditor(IAppShell shell, TodoItem item)
    {
        _shell = shell;
        _item = item;
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;

        var title = new TextBox
        {
            Text = item.Title,
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            PlaceholderText = "Title",
        };
        title.LostFocus += (_, _) => CommitTitle(title);
        title.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitTitle(title); e.Handled = true; } };

        var notes = new TextBox
        {
            Text = item.Notes,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 90,
            PlaceholderText = "Notes",
        };
        notes.LostFocus += (_, _) => Save(t => t.Notes = notes.Text ?? "");

        var body = new StackPanel
        {
            Margin = new Thickness(24, 20, 24, 24),
            Spacing = 4,
            Children =
            {
                title,
                Ui.Caption("Notes"),
                notes,
                Ui.Caption("Due"),
                BuildDue(),
                Ui.Caption("Reminders"),
                BuildReminders(),
                BuildSnoozeLine(),
                BuildActions(),
                Ui.Muted($"Added {Stamp(item.CreatedUtc)}", 11.5),
            },
        };
        Content = body;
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

    private void CommitTitle(TextBox box)
    {
        string text = (box.Text ?? "").Trim();
        if (text.Length == 0) { box.Text = _item.Title; return; } // never blank a title
        if (text != _item.Title) Save(t => t.Title = text);
    }

    private void Save(Action<TodoItem> edit) => _shell.Store.Update(_item.Id, edit);

    // ── Due ───────────────────────────────────────────────────────────────────────────────────────────────

    private Control BuildDue()
    {
        var date = new CalendarDatePicker
        {
            SelectedDate = _item.DueDate?.ToDateTime(TimeOnly.MinValue),
            Width = 180,
            IsTodayHighlighted = true,
        };
        var allDay = new CheckBox { Content = "All day", IsChecked = _item.DueTime is null, VerticalAlignment = VerticalAlignment.Center };
        var time = new TimePicker
        {
            SelectedTime = (_item.DueTime ?? _shell.Settings.AllDayReminderTime).ToTimeSpan(),
            MinuteIncrement = 5,
            ClockIdentifier = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H') ? "24HourClock" : "12HourClock",
        };
        Button clear = Ui.IconButton(Icons.Close, "No due date", () => date.SelectedDate = null, 14);

        void Sync()
        {
            bool dated = date.SelectedDate is not null;
            allDay.IsEnabled = dated;
            time.IsEnabled = dated && allDay.IsChecked != true;
            clear.IsVisible = dated;
        }

        void Apply()
        {
            Sync();
            DateOnly? d = date.SelectedDate is { } sd ? DateOnly.FromDateTime(sd) : null;
            TimeOnly? t = d is not null && allDay.IsChecked != true && time.SelectedTime is { } ts ? TimeOnly.FromTimeSpan(ts) : null;
            if (d == _item.DueDate && t == _item.DueTime) return;
            Save(item => { item.DueDate = d; item.DueTime = t; });
        }

        date.SelectedDateChanged += (_, _) => Apply();
        allDay.IsCheckedChanged += (_, _) => Apply();
        time.SelectedTimeChanged += (_, _) => Apply();
        Sync();

        return new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 10,
            LineSpacing = 6,
            Children = { date, clear, allDay, time },
        };
    }

    // ── Reminders ─────────────────────────────────────────────────────────────────────────────────────────

    private Control BuildReminders()
    {
        var useDefault = new CheckBox
        {
            Content = $"Use my default ({ReminderOffsets.Summary(_shell.Settings.DefaultReminderMinutes).ToLowerInvariant()})",
            IsChecked = _item.ReminderMinutes is null,
        };
        var host = new ContentControl();
        var panel = new StackPanel { Spacing = 8, Children = { useDefault, host } };

        void Show()
        {
            host.Content = useDefault.IsChecked == true
                ? null
                : new ReminderListEditor(_item.ReminderMinutes ?? _shell.Settings.DefaultReminderMinutes,
                                         list => Save(t => t.ReminderMinutes = list));
        }

        useDefault.IsCheckedChanged += (_, _) =>
        {
            // Unticking starts the item's own list as a copy of the defaults, to edit from there.
            Save(t => t.ReminderMinutes = useDefault.IsChecked == true ? null : [.. _shell.Settings.DefaultReminderMinutes]);
            Show();
        };
        Show();

        if (_item.DueDate is null)
            panel.Children.Add(Ui.Muted("Reminders count back from the due date, so they start once it has one.", 11.5));
        else if (_item.DueTime is null)
            panel.Children.Add(Ui.Muted($"For an all-day item they count back from {Remembar.Parsing.DueFormat.Time(_shell.Settings.AllDayReminderTime, CultureInfo.CurrentCulture)} on the day.", 11.5));
        return panel;
    }

    private Control BuildSnoozeLine()
    {
        if (_item.SnoozedUntilUtc is not { } until) return new Panel();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        row.Children.Add(Ui.Icon(Icons.Bell, 14, ThemeTokens.Warning));
        row.Children.Add(new TextBlock
        {
            Text = $"Snoozed until {Stamp(until)}",
            Foreground = Ui.Brush(ThemeTokens.Warning),
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(Ui.IconButton(Icons.Close, "Cancel the snooze", () => { Save(t => t.SnoozedUntilUtc = null); row.IsVisible = false; }, 12));
        return row;
    }

    private Control BuildActions()
    {
        var done = Ui.TextButton("Mark done", () => { _shell.Store.SetCompleted(_item.Id, true); _shell.ItemGone(_item.Id); }, accent: true);
        var delete = Ui.TextButton("Delete", () => { _shell.Store.Delete(_item.Id); _shell.ItemGone(_item.Id); }, danger: true);
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 20, 0, 10),
            Children = { done, delete },
        };
    }
}
