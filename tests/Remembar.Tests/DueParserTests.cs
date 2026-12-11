using System.Globalization;
using Remembar.Parsing;

namespace Remembar.Tests;

/// <summary>
/// The natural-language due-date table. Every rule in <see cref="DueParser"/>'s remarks is pinned here.
/// "Now" is Wednesday 9 December 2026, 10:30, in a day-first culture (en-NZ) unless a test says otherwise.
/// </summary>
public class DueParserTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 10, 30, 0);
    private static readonly CultureInfo DayFirst = CultureInfo.GetCultureInfo("en-NZ");
    private static readonly CultureInfo MonthFirst = CultureInfo.GetCultureInfo("en-US");

    [Fact]
    public void Now_is_a_wednesday() => Assert.Equal(DayOfWeek.Wednesday, Now.DayOfWeek);

    [Theory]
    // Plain days
    [InlineData("pay rent today", "pay rent", "2026-12-09", null)]
    [InlineData("call Bob tomorrow", "call Bob", "2026-12-10", null)]
    [InlineData("call Bob tmrw", "call Bob", "2026-12-10", null)]
    [InlineData("dentist the day after tomorrow", "dentist", "2026-12-11", null)]
    [InlineData("take bins out tonight", "take bins out", "2026-12-09", "20:00")]
    // Weekdays: next occurrence, today included; "next X" is X in next week (weeks start Monday)
    [InlineData("send invoice friday", "send invoice", "2026-12-11", null)]
    [InlineData("send invoice on Friday", "send invoice", "2026-12-11", null)]
    [InlineData("standup notes wednesday", "standup notes", "2026-12-09", null)]
    [InlineData("review mon", "review", "2026-12-14", null)]
    [InlineData("review this friday", "review", "2026-12-11", null)]
    [InlineData("review next friday", "review", "2026-12-18", null)]
    [InlineData("review next monday", "review", "2026-12-14", null)]
    [InlineData("plan next week", "plan", "2026-12-14", null)]
    [InlineData("hike this weekend", "hike", "2026-12-12", null)]
    [InlineData("hike next weekend", "hike", "2026-12-19", null)]
    [InlineData("budget next month", "budget", "2027-01-01", null)]
    [InlineData("taxes next year", "taxes", "2027-01-01", null)]
    // End of …
    [InlineData("ship it eod", "ship it", "2026-12-09", "17:00")]
    [InlineData("ship it by end of day", "ship it", "2026-12-09", "17:00")]
    [InlineData("timesheet end of the week", "timesheet", "2026-12-11", null)]
    [InlineData("timesheet eow", "timesheet", "2026-12-11", null)]
    [InlineData("invoices end of month", "invoices", "2026-12-31", null)]
    // Relative
    [InlineData("check the build in 2 hours", "check the build", "2026-12-09", "12:30")]
    [InlineData("check the build in 2h", "check the build", "2026-12-09", "12:30")]
    [InlineData("tea in 30 minutes", "tea", "2026-12-09", "11:00")]
    [InlineData("tea in half an hour", "tea", "2026-12-09", "11:00")]
    [InlineData("stretch in an hour", "stretch", "2026-12-09", "11:30")]
    [InlineData("follow up in 3 days", "follow up", "2026-12-12", null)]
    [InlineData("follow up in a couple of days", "follow up", "2026-12-11", null)]
    [InlineData("follow up in two weeks", "follow up", "2026-12-23", null)]
    [InlineData("renew in 6 months", "renew", "2027-06-09", null)]
    [InlineData("renew 3 days from now", "renew", "2026-12-12", null)]
    [InlineData("deploy in 16 hours", "deploy", "2026-12-10", "02:30")]
    // Absolute
    [InlineData("party 2026-12-24", "party", "2026-12-24", null)]
    [InlineData("party on 24/12", "party", "2026-12-24", null)]
    [InlineData("party 24/12/2026", "party", "2026-12-24", null)]
    [InlineData("party 24/12/27", "party", "2027-12-24", null)]
    [InlineData("party dec 24", "party", "2026-12-24", null)]
    [InlineData("party December 24th", "party", "2026-12-24", null)]
    [InlineData("party 24 dec", "party", "2026-12-24", null)]
    [InlineData("party on the 24th of december", "party", "2026-12-24", null)]
    [InlineData("party dec 24, 2027", "party", "2027-12-24", null)]
    [InlineData("renew rego on the 14th", "renew rego", "2026-12-14", null)]
    [InlineData("renew rego on the 3rd", "renew rego", "2027-01-03", null)] // the 3rd has gone: next month's
    [InlineData("anniversary mar 3", "anniversary", "2027-03-03", null)]    // no year and in the past: next year
    [InlineData("tidy up 1/12", "tidy up", "2027-12-01", null)]
    // Times
    [InlineData("call mum at 3pm", "call mum", "2026-12-09", "15:00")]
    [InlineData("call mum 3pm", "call mum", "2026-12-09", "15:00")]
    [InlineData("call mum @ 3:30pm", "call mum", "2026-12-09", "15:30")]
    [InlineData("call mum @4pm", "call mum", "2026-12-09", "16:00")]
    [InlineData("call mum at 3 pm", "call mum", "2026-12-09", "15:00")]
    [InlineData("call mum at 15:00", "call mum", "2026-12-09", "15:00")]
    [InlineData("call mum at 3", "call mum", "2026-12-09", "15:00")]       // bare 1–7 → pm
    [InlineData("call mum at 9", "call mum", "2026-12-10", "09:00")]       // bare 8–11 → am; gone today → tomorrow
    [InlineData("call mum at 9am", "call mum", "2026-12-10", "09:00")]     // a time that has passed → tomorrow
    [InlineData("lunch with Sam at noon", "lunch with Sam", "2026-12-09", "12:00")]
    [InlineData("call mum in the morning", "call mum", "2026-12-10", "09:00")]
    [InlineData("call mum this afternoon", "call mum", "2026-12-09", "14:00")]
    // Date and time together, either order
    [InlineData("call Bob tomorrow at 3pm", "call Bob", "2026-12-10", "15:00")]
    [InlineData("call Bob tomorrow 3pm", "call Bob", "2026-12-10", "15:00")]
    [InlineData("call Bob at 3pm tomorrow", "call Bob", "2026-12-10", "15:00")]
    [InlineData("call Bob 3pm on friday", "call Bob", "2026-12-11", "15:00")]
    [InlineData("call Bob friday, 9am", "call Bob", "2026-12-11", "09:00")]
    [InlineData("call Bob tomorrow morning", "call Bob", "2026-12-10", "09:00")]
    [InlineData("call Bob friday evening", "call Bob", "2026-12-11", "18:00")]
    [InlineData("movie tonight at 8", "movie", "2026-12-09", "20:00")]     // evening context lifts a bare hour to pm
    [InlineData("party dec 24 at 7pm", "party", "2026-12-24", "19:00")]
    // "remind me to" goes, connectors go
    [InlineData("remind me to water plants tomorrow", "water plants", "2026-12-10", null)]
    [InlineData("report due monday", "report", "2026-12-14", null)]
    [InlineData("Tomorrow: buy milk", "buy milk", "2026-12-10", null)]
    // The latest of equal-length phrases wins
    [InlineData("move friday meeting to monday", "move friday meeting to", "2026-12-14", null)]
    public void Reads_a_due_date(string input, string title, string date, string? time)
    {
        DueParse r = DueParser.Parse(input, Now, DayFirst);
        Assert.NotNull(r.Due);
        Assert.Equal(title, r.Title);
        Assert.Equal(DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture), r.Due!.Date);
        Assert.Equal(time is null ? null : TimeOnly.ParseExact(time, "HH:mm", CultureInfo.InvariantCulture), r.Due.Time);
    }

    [Theory]
    [InlineData("buy 14 eggs")]
    [InlineData("talk about 3 things")]
    [InlineData("put on sun cream before going out")]
    [InlineData("read chapter 3.5")]
    [InlineData("I may need a hand")]
    [InlineData("put stuff in 2 boxes")]
    [InlineData("")]
    public void Leaves_text_without_a_date_alone(string input)
    {
        DueParse r = DueParser.Parse(input, Now, DayFirst);
        Assert.Null(r.Due);
        Assert.Equal(input, r.Title);
    }

    [Fact]
    public void Numeric_dates_follow_the_culture_order()
    {
        Assert.Equal(new DateOnly(2027, 2, 3), DueParser.Parse("x 3/2", Now, DayFirst).Due!.Date);
        Assert.Equal(new DateOnly(2027, 3, 2), DueParser.Parse("x 3/2", Now, MonthFirst).Due!.Date);
        Assert.Equal(new DateOnly(2026, 12, 24), DueParser.Parse("x 12/24", Now, MonthFirst).Due!.Date);
        Assert.Null(DueParser.Parse("x 12/24", Now, DayFirst).Due); // month 24 doesn't exist
    }

    [Fact]
    public void Reports_the_matched_text()
    {
        DueParse r = DueParser.Parse("call Bob tomorrow at 3pm.", Now, DayFirst);
        Assert.Equal("tomorrow at 3pm", r.Matched);
        Assert.Equal("call Bob", r.Title);
    }

    [Fact]
    public void A_bare_weekday_on_its_own_day_is_today()
    {
        DateTime friday = new(2026, 12, 11, 8, 0, 0);
        Assert.Equal(new DateOnly(2026, 12, 11), DueParser.Parse("x friday", friday, DayFirst).Due!.Date);
        Assert.Equal(new DateOnly(2026, 12, 18), DueParser.Parse("x next friday", friday, DayFirst).Due!.Date);
    }

    [Fact]
    public void End_of_week_at_the_weekend_is_next_friday()
    {
        DateTime saturday = new(2026, 12, 12, 8, 0, 0);
        Assert.Equal(new DateOnly(2026, 12, 18), DueParser.Parse("x eow", saturday, DayFirst).Due!.Date);
        Assert.Equal(new DateOnly(2026, 12, 12), DueParser.Parse("x this weekend", saturday, DayFirst).Due!.Date);
    }
}
