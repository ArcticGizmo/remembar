namespace Remembar.Todos;

/// <summary>The Calendar tab's month grid, worked out without a window: which days it shows, and which tasks fall on
/// each. Pure, so it's tested against fixed dates.</summary>
public static class CalendarMonth
{
    /// <summary>
    /// The days a month grid shows: whole weeks, from the one holding the 1st to the one holding the last day, each
    /// week starting on <paramref name="firstDayOfWeek"/> (the culture's). Always a multiple of seven, 28 to 42 days.
    /// </summary>
    public static IReadOnlyList<DateOnly> GridDays(int year, int month, DayOfWeek firstDayOfWeek)
    {
        var first = new DateOnly(year, month, 1);
        DateOnly last = first.AddMonths(1).AddDays(-1);
        DateOnly start = first.AddDays(-(((int)first.DayOfWeek - (int)firstDayOfWeek + 7) % 7));
        DateOnly end = last.AddDays((((int)firstDayOfWeek + 6 - (int)last.DayOfWeek) % 7 + 7) % 7);
        var days = new List<DateOnly>();
        for (DateOnly d = start; d <= end; d = d.AddDays(1)) days.Add(d);
        return days;
    }

    /// <summary>
    /// The tasks due on each day from <paramref name="from"/> to <paramref name="to"/>, keyed by date. Within a day,
    /// outstanding before done, then all-day before timed, then by time, then by title. Done tasks only with
    /// <paramref name="includeDone"/>; tasks with no due date never appear.
    /// </summary>
    public static Dictionary<DateOnly, List<TodoItem>> ByDay(IEnumerable<TodoItem> items, DateOnly from, DateOnly to, bool includeDone)
        => items.Where(t => t.DueDate is { } d && d >= from && d <= to && (includeDone || !t.Completed))
                .GroupBy(t => t.DueDate!.Value)
                .ToDictionary(g => g.Key, g => g
                    .OrderBy(t => t.Completed)
                    .ThenBy(t => t.DueTime is not null)
                    .ThenBy(t => t.DueTime ?? TimeOnly.MinValue)
                    .ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase)
                    .ToList());

    /// <summary>
    /// The tasks and meetings on each day from <paramref name="from"/> to <paramref name="to"/>, keyed by date. Within a
    /// day, done tasks go last; the rest run untimed first, then by time, a meeting before a task at the same time (it's
    /// what you'll be in), then by title. Done tasks only with
    /// <paramref name="includeDone"/>; tasks with no due date never appear.
    /// </summary>
    public static Dictionary<DateOnly, List<CalendarEntry>> Entries(IEnumerable<TodoItem> tasks, IEnumerable<Meetings.Meeting> meetings,
        DateOnly from, DateOnly to, bool includeDone)
    {
        IEnumerable<CalendarEntry> all =
            tasks.Where(t => t.DueDate is { } d && d >= from && d <= to && (includeDone || !t.Completed))
                 .Select(t => new CalendarEntry(t.DueDate!.Value, t, null))
                 .Concat(meetings.Where(m => m.Date >= from && m.Date <= to).Select(m => new CalendarEntry(m.Date, null, m)));
        return all.GroupBy(e => e.Date).ToDictionary(g => g.Key, g => g
            .OrderBy(e => e.Task?.Completed == true)
            .ThenBy(e => e.Time is not null)
            .ThenBy(e => e.Time ?? TimeOnly.MinValue)
            .ThenBy(e => e.Meeting is null)
            .ThenBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList());
    }
}

/// <summary>One thing on a calendar day: a task due then, or a meeting held then (exactly one of the two).</summary>
public sealed record CalendarEntry(DateOnly Date, TodoItem? Task, Meetings.Meeting? Meeting)
{
    public TimeOnly? Time => Task is not null ? Task.DueTime : Meeting!.Time;

    public string Title => Task is not null ? Task.Title : Meetings.MeetingText.Title(Meeting!);
}
