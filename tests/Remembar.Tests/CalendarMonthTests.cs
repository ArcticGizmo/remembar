using System.Globalization;
using Remembar.Parsing;
using Remembar.Todos;

namespace Remembar.Tests;

public sealed class CalendarMonthTests
{
    [Fact]
    public void A_month_grid_runs_whole_weeks_from_the_first_week_to_the_last()
    {
        // December 2026: the 1st is a Tuesday, the 31st a Thursday.
        IReadOnlyList<DateOnly> days = CalendarMonth.GridDays(2026, 12, DayOfWeek.Monday);
        Assert.Equal(new DateOnly(2026, 11, 30), days[0]);
        Assert.Equal(new DateOnly(2027, 1, 3), days[^1]);
        Assert.Equal(35, days.Count);
        Assert.All(days.Chunk(7), week => Assert.Equal(DayOfWeek.Monday, week[0].DayOfWeek));
    }

    [Fact]
    public void Weeks_start_on_the_day_asked_for()
    {
        IReadOnlyList<DateOnly> days = CalendarMonth.GridDays(2026, 12, DayOfWeek.Sunday);
        Assert.Equal(new DateOnly(2026, 11, 29), days[0]);
        Assert.Equal(new DateOnly(2027, 1, 2), days[^1]);
        Assert.Equal(DayOfWeek.Saturday, days[^1].DayOfWeek);
    }

    [Theory]
    [InlineData(2027, 2, DayOfWeek.Monday, 28)] // Feb 2027 starts on a Monday and is exactly four weeks
    [InlineData(2026, 8, DayOfWeek.Monday, 42)] // Aug 2026 starts on a Saturday and spills into a sixth week
    [InlineData(2026, 3, DayOfWeek.Sunday, 35)] // Mar 2026 starts on a Sunday
    public void A_grid_has_as_many_weeks_as_the_month_touches(int year, int month, DayOfWeek first, int count) =>
        Assert.Equal(count, CalendarMonth.GridDays(year, month, first).Count);

    [Fact]
    public void Tasks_fall_on_their_due_day_in_order()
    {
        var day = new DateOnly(2026, 12, 14);
        TodoItem timedLate = new() { Title = "late", DueDate = day, DueTime = new TimeOnly(16, 0) };
        TodoItem timedEarly = new() { Title = "early", DueDate = day, DueTime = new TimeOnly(9, 0) };
        TodoItem allDayB = new() { Title = "b all day", DueDate = day };
        TodoItem allDayA = new() { Title = "A all day", DueDate = day };
        TodoItem done = new() { Title = "done", DueDate = day, Completed = true, Stage = TaskStage.Done };
        TodoItem undated = new() { Title = "someday" };
        TodoItem outside = new() { Title = "outside", DueDate = day.AddDays(40) };
        TodoItem other = new() { Title = "other day", DueDate = day.AddDays(1) };
        TodoItem[] items = [timedLate, done, undated, timedEarly, allDayB, outside, allDayA, other];

        Dictionary<DateOnly, List<TodoItem>> byDay = CalendarMonth.ByDay(items, day.AddDays(-14), day.AddDays(14), includeDone: false);
        Assert.Equal(["A all day", "b all day", "early", "late"], byDay[day].Select(t => t.Title));
        Assert.Equal(["other day"], byDay[day.AddDays(1)].Select(t => t.Title));
        Assert.Equal(2, byDay.Count);

        Dictionary<DateOnly, List<TodoItem>> withDone = CalendarMonth.ByDay(items, day, day, includeDone: true);
        Assert.Equal("done", withDone[day][^1].Title);
    }

    [Theory]
    [InlineData("en-AU", 15, 0, "3pm")]
    [InlineData("en-AU", 10, 30, "10:30am")]
    [InlineData("en-AU", 0, 0, "12am")]
    [InlineData("en-AU", 12, 5, "12:05pm")]
    [InlineData("en-US", 9, 0, "9am")]
    [InlineData("en-GB", 15, 0, "15:00")]
    public void A_chip_says_its_time_as_briefly_as_it_can(string culture, int hour, int minute, string expected) =>
        Assert.Equal(expected, DueFormat.CompactTime(new TimeOnly(hour, minute), CultureInfo.GetCultureInfo(culture)));
}
