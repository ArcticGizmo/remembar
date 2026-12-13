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
}
