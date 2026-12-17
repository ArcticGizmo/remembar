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
/// An action (a task, usually a meeting's) as a row, for the Meetings and Actions tabs: done, its words (and on the
/// Actions tab, the meeting it came from), when it's due (red once overdue), when to follow it up (amber once it's time
/// for a nudge), and whose it is (a chip offering you and the people from its meeting). A click opens the task.
/// </summary>
internal static class ActionRows
{
    /// <param name="people">Who the owner chip offers besides you: the meeting's attendees, and whoever else owns actions.</param>
    /// <param name="openMeeting">Shows the meeting it came from under its words, as a link (the Actions tab); null to leave
    /// it out (inside the meeting itself).</param>
    /// <param name="beforeOpen">Runs before the task or meeting opens (the meeting saves what's typed).</param>
    public static Border Row(IAppShell shell, TodoItem t, DateTime now, IEnumerable<string> people, Action<string> openTask,
        Action<string>? openMeeting = null, Action? beforeOpen = null)
    {
        TimeOnly allDayTime = shell.Settings.AllDayReminderTime;
        DateOnly today = DateOnly.FromDateTime(now);
        ActionState state = TaskViews.State(t, now, allDayTime);
        bool done = state == ActionState.Done;

        Control check;
        if (done)
        {
            PathIcon tick = Ui.Icon(Icons.Done, 16, ThemeTokens.Success);
            tick.Cursor = new Cursor(StandardCursorType.Hand);
            ToolTip.SetTip(tick, "Done. Click to reopen");
            tick.PointerPressed += (_, e) => { e.Handled = true; shell.Store.SetCompleted(t.Id, false); };
            check = tick;
        }
        else check = Ui.CheckCircle(() => { shell.Store.SetCompleted(t.Id, true); shell.ItemGone(t.Id); });
        check.VerticalAlignment = VerticalAlignment.Center;

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        words.Children.Add(new TextBlock
        {
            Text = t.Title,
            FontSize = 13.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Ui.Brush(done ? ThemeTokens.TextMuted : ThemeTokens.TextPrimary),
            TextDecorations = done ? TextDecorations.Strikethrough : null,
        });
        if (openMeeting is not null && t.MeetingId is { } meetingId && shell.Meetings.Get(meetingId) is { } meeting)
        {
            var from = new TextBlock
            {
                Text = $"{MeetingText.Title(meeting)} · {DueFormat.Day(meeting.Date, today, CultureInfo.CurrentCulture)}",
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = Ui.Brush(ThemeTokens.Link),
                Cursor = new Cursor(StandardCursorType.Hand),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            ToolTip.SetTip(from, "Open the meeting");
            from.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(from).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                beforeOpen?.Invoke();
                openMeeting(meetingId);
            };
            words.Children.Add(from);
        }

        var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        if (t.DueDate is not null)
            trailing.Children.Add(Label(Icons.ComingUp, DueFormat.Due(t, today, CultureInfo.CurrentCulture),
                state == ActionState.Overdue ? ThemeTokens.Danger : ThemeTokens.TextMuted, state == ActionState.Overdue ? "Overdue" : "Due"));
        if (!done && t.FollowUpDate is { } follow)
        {
            bool nudge = t.FollowUpPoint(allDayTime) <= now;
            trailing.Children.Add(Label(Icons.Waiting, DueFormat.Due(follow, t.FollowUpTime, today, CultureInfo.CurrentCulture),
                nudge ? ThemeTokens.Warning : ThemeTokens.TextMuted, nudge ? "Time to follow up" : "Follow up"));
        }
        trailing.Children.Add(OwnerChip(shell, t, people));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { check, words, trailing } };
        Grid.SetColumn(words, 1);
        Grid.SetColumn(trailing, 2);
        var row = new Border
        {
            Padding = new Thickness(8, 5, 6, 5),
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = grid,
        };
        ToolTip.SetTip(row, "Open it: due date, follow-up, notes");
        row.PointerEntered += (_, _) => row.Background = Ui.Brush(ThemeTokens.SurfaceRaisedHover);
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        row.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            beforeOpen?.Invoke();
            openTask(t.Id);
        };
        return row;
    }

    // A date with its icon, coloured by how pressing it is.
    private static Control Label(string icon, string text, string token, string tip)
    {
        var label = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Ui.Icon(icon, 12, token),
                new TextBlock { Text = text, FontSize = 12, Foreground = Ui.Brush(token), VerticalAlignment = VerticalAlignment.Center },
            },
        };
        ToolTip.SetTip(label, tip);
        return label;
    }

    // Whose it is: chat heads; a click offers you and the people about, each ticked when they're on it (a click toggles).
    private static Button OwnerChip(IAppShell shell, TodoItem t, IEnumerable<string> people)
    {
        var chip = new Button
        {
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(12),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Content = Ui.ChatHeads(t.Owners),
        };
        ToolTip.SetTip(chip, $"{(t.Owners.Count == 0 ? "Yours" : $"Assigned to {TaskViews.OwnersText(t.Owners)}")}. Click to change");
        chip.Click += (_, _) =>
        {
            // Who's on it now: just you when no one's named.
            List<string> on = t.Owners.Count == 0 ? [TaskViews.Me] : [.. t.Owners];
            var menu = new MenuFlyout { Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedRight };
            void Item(string name)
            {
                bool ticked = on.Contains(name, StringComparer.OrdinalIgnoreCase);
                var item = new MenuItem { Header = name, Icon = ticked ? Ui.Icon(Icons.Check, 14, ThemeTokens.Accent) : null };
                item.Click += (_, _) =>
                {
                    List<string> next = ticked ? on.Where(o => !string.Equals(o, name, StringComparison.OrdinalIgnoreCase)).ToList() : [.. on, name];
                    shell.Store.Update(t.Id, x => x.Owners = next.Count == 0 ? [] : next); // no one left: yours
                };
                menu.Items.Add(item);
            }
            Item(TaskViews.Me);
            var names = people.Concat(t.Owners).Where(n => n != TaskViews.Me).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (names.Count > 0) menu.Items.Add(new Separator());
            foreach (string name in names) Item(name);
            menu.ShowAt(chip);
        };
        return chip;
    }
}
