using System.Globalization;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Remembar.App.Services;
using Remembar.Meetings;
using Remembar.Todos;

namespace Remembar.App.Views;

/// <summary>
/// The Actions tab: who has what. Every action (a task from a meeting, or one that's someone else's) in one place,
/// grouped by whose it is (you first, then everyone else A to Z), or just one person's, picked from the chips at the top.
/// In each group the overdue come first (red), then the ones due a nudge (their follow-up has come: amber), then the
/// rest by due date; done ones only with "Show done". Each row names the meeting it came from (a link to it), and a click
/// opens the task. The title bar's search filters it, by words, person and meeting.
/// </summary>
internal sealed class ActionsView : DockPanel
{
    private const string Everyone = "";

    private readonly IAppShell _shell;
    private readonly Action<string> _openTask;
    private readonly Action<string> _openMeeting;
    private readonly WrapPanel _people = new() { ItemSpacing = 6, LineSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _showDone;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 4, 0, 16) };
    private string _who = Everyone; // Everyone, TaskViews.Me, or a name
    private string _query = "";

    public ActionsView(IAppShell shell, Action<string> openTask, Action<string> openMeeting)
    {
        _shell = shell;
        _openTask = openTask;
        _openMeeting = openMeeting;
        MaxWidth = 900;
        Margin = new Thickness(24, 0);

        _showDone = new CheckBox { Content = "Show done", VerticalAlignment = VerticalAlignment.Center };
        _showDone.IsCheckedChanged += (_, _) => Rebuild();
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 12, 0, 4), Children = { _people, _showDone } };
        Grid.SetColumn(_showDone, 1);
        SetDock(top, Dock.Top);
        Children.Add(top);
        Children.Add(new ScrollViewer
        {
            Content = _list,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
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

    /// <summary>Filters to actions matching every word: their words and notes, whose they are, or their meeting.</summary>
    public void SetQuery(string query)
    {
        _query = query.Trim();
        Rebuild();
    }

    /// <summary>The reminder tick: overdue and nudges move with the clock.</summary>
    public void Refresh() => Rebuild();

    /// <summary>The actions that need you now: overdue, or due a nudge (the tab's count).</summary>
    public static int Pressing(IAppShell shell, DateTime now) =>
        shell.Store.All.Count(t => TaskViews.IsAction(t) && TaskViews.State(t, now, shell.Settings.AllDayReminderTime) is ActionState.Overdue or ActionState.Nudge);

    /// <summary>Headless render only: picks whose actions to show (null for everyone's).</summary>
    internal void PoseWho(string? who)
    {
        _who = who ?? Everyone;
        Rebuild();
    }

    private bool Matches(TodoItem t)
    {
        if (_query.Length == 0) return true;
        string meeting = t.MeetingId is { } id && _shell.Meetings.Get(id) is { } m ? m.Title : "";
        return _query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            TaskViews.Matches(t, word)
            || (t.Owner ?? TaskViews.Me).Contains(word, StringComparison.OrdinalIgnoreCase)
            || meeting.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    private static bool Owns(string who, TodoItem t) =>
        who == TaskViews.Me ? t.Owner is null : string.Equals(t.Owner, who, StringComparison.OrdinalIgnoreCase);

    private void Rebuild()
    {
        DateTime now = DateTime.Now;
        TimeOnly allDay = _shell.Settings.AllDayReminderTime;
        List<TodoItem> actions = _shell.Store.All.Where(TaskViews.IsAction).ToList();
        List<string> owners = TaskViews.Owners(actions);
        if (_who != Everyone && _who != TaskViews.Me && !owners.Contains(_who, StringComparer.OrdinalIgnoreCase)) _who = Everyone; // their last one went
        PaintPeople(owners, actions, now, allDay);

        bool searching = _query.Length > 0;
        List<TodoItem> shown = actions.Where(t => (_showDone.IsChecked == true || searching || !t.Completed) && Matches(t)).ToList();
        if (_who != Everyone) shown = shown.Where(t => Owns(_who, t)).ToList();

        _list.Children.Clear();
        if (shown.Count == 0)
        {
            string message = actions.Count == 0 ? "No actions yet. Add them under a meeting's minutes: “Sam: send the deck friday nudge wed”."
                : searching ? $"No action matches “{_query}”."
                : _who == Everyone ? "Nothing outstanding. Everyone's done what they said they would. Probably."
                : _who == TaskViews.Me ? "Nothing of yours outstanding."
                : $"Nothing of {_who}'s outstanding.";
            TextBlock empty = Ui.Muted(message);
            empty.TextWrapping = TextWrapping.Wrap;
            empty.Margin = new Thickness(4, 12);
            _list.Children.Add(empty);
            return;
        }

        // Everyone's: a group per person, you first. One person's: just theirs.
        IEnumerable<string> groups = _who != Everyone ? [_who] : new[] { TaskViews.Me }.Concat(owners);
        foreach (string who in groups)
        {
            List<TodoItem> theirs = TaskViews.ActionOrder(shown.Where(t => Owns(who, t)), now, allDay).ToList();
            if (theirs.Count == 0) continue;
            if (_who == Everyone) _list.Children.Add(GroupHeader(who, theirs, now, allDay));
            IEnumerable<string> people = owners; // the owner chip offers everyone who has actions
            foreach (TodoItem t in theirs)
            {
                IEnumerable<string> attendees = t.MeetingId is { } id && _shell.Meetings.Get(id) is { } m ? m.Attendees : [];
                _list.Children.Add(ActionRows.Row(_shell, t, now, attendees.Concat(people), _openTask, _openMeeting));
            }
        }
    }

    // "Priya  3 open · 1 overdue".
    private static Control GroupHeader(string who, List<TodoItem> theirs, DateTime now, TimeOnly allDay)
    {
        int open = theirs.Count(t => !t.Completed);
        int overdue = theirs.Count(t => TaskViews.State(t, now, allDay) == ActionState.Overdue);
        int nudge = theirs.Count(t => TaskViews.State(t, now, allDay) == ActionState.Nudge);
        var counts = new List<string> { $"{open} open" };
        if (overdue > 0) counts.Add($"{overdue} overdue");
        if (nudge > 0) counts.Add($"{nudge} to nudge");
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(4, 16, 4, 4),
            Children =
            {
                Ui.Icon(Icons.Person, 13, who == TaskViews.Me ? ThemeTokens.Accent : ThemeTokens.TextMuted),
                new TextBlock { Text = who == TaskViews.Me ? "Mine" : who, FontWeight = FontWeight.SemiBold, Foreground = Ui.Brush(ThemeTokens.TextTitle), VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = string.Join(" · ", counts), FontSize = 12, Foreground = Ui.Brush(overdue > 0 ? ThemeTokens.Danger : ThemeTokens.TextMuted), VerticalAlignment = VerticalAlignment.Center },
            },
        };
    }

    // The chips: Everyone, Me, then each person with actions, each with how many are open.
    private void PaintPeople(List<string> owners, List<TodoItem> actions, DateTime now, TimeOnly allDay)
    {
        _people.Children.Clear();
        _people.Children.Add(Chip(Everyone, "Everyone", actions));
        _people.Children.Add(Chip(TaskViews.Me, TaskViews.Me, actions.Where(t => t.Owner is null)));
        foreach (string name in owners) _people.Children.Add(Chip(name, name, actions.Where(t => Owns(name, t))));

        Button Chip(string who, string label, IEnumerable<TodoItem> theirs)
        {
            int open = theirs.Count(t => !t.Completed);
            bool pressing = theirs.Any(t => TaskViews.State(t, now, allDay) is ActionState.Overdue);
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { text } };
            if (open > 0)
                content.Children.Add(new TextBlock
                {
                    Text = open.ToString(CultureInfo.CurrentCulture),
                    FontSize = 11.5,
                    Foreground = Ui.Brush(_who == who ? ThemeTokens.OnAccent : pressing ? ThemeTokens.Danger : ThemeTokens.TextMuted),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            var chip = new Button { Content = content, Padding = new Thickness(10, 4), CornerRadius = new CornerRadius(12), Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) };
            if (_who == who) chip.Classes.Add(Ui.AccentClass);
            ToolTip.SetTip(chip, who == Everyone ? "Everyone's actions" : who == TaskViews.Me ? "Your actions" : $"{who}'s actions");
            chip.Click += (_, _) => { _who = who; Rebuild(); };
            return chip;
        }
    }
}
