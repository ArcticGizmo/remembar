using System.Globalization;
using Remembar.Parsing;
using Remembar.Reminders;
using Remembar.Todos;

namespace Remembar.Tests;

/// <summary>Buckets, the reminder planner, the digest and snooze. "Now" is Wednesday 9 Dec 2026, 10:30 local.</summary>
public class ReminderTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 10, 30, 0);
    private static readonly DateTime NowUtc = Now.ToUniversalTime();
    private static readonly int[] OneDay = [1440];
    private static readonly TimeOnly NineAm = new(9, 0);
    private static readonly DateOnly Today = DateOnly.FromDateTime(Now);

    private static TodoItem Item(DateOnly? date, TimeOnly? time = null, List<int>? reminders = null) =>
        new() { Title = "x", DueDate = date, DueTime = time, ReminderMinutes = reminders };

    // ── Buckets ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void An_all_day_item_due_today_is_upcoming_not_overdue()
        => Assert.Equal(TodoBucket.Upcoming, TodoBuckets.Classify(Item(Today), Now, OneDay, NineAm));

    [Fact]
    public void An_all_day_item_from_yesterday_is_overdue()
        => Assert.Equal(TodoBucket.Overdue, TodoBuckets.Classify(Item(Today.AddDays(-1)), Now, OneDay, NineAm));

    [Fact]
    public void A_timed_item_past_its_time_is_overdue()
        => Assert.Equal(TodoBucket.Overdue, TodoBuckets.Classify(Item(Today, new TimeOnly(10, 0)), Now, OneDay, NineAm));

    [Fact]
    public void Upcoming_follows_the_reminder_lead()
    {
        // Tomorrow 09:00 all-day point is 22.5 h away: inside the 24 h lead.
        Assert.Equal(TodoBucket.Upcoming, TodoBuckets.Classify(Item(Today.AddDays(1)), Now, OneDay, NineAm));
        // Two days out: outside it.
        Assert.Equal(TodoBucket.Other, TodoBuckets.Classify(Item(Today.AddDays(2)), Now, OneDay, NineAm));
        // A per-item 3-day lead pulls it in.
        Assert.Equal(TodoBucket.Upcoming, TodoBuckets.Classify(Item(Today.AddDays(2), reminders: [3 * 1440]), Now, OneDay, NineAm));
    }

    [Fact]
    public void Undated_items_are_other()
        => Assert.Equal(TodoBucket.Other, TodoBuckets.Classify(Item(null), Now, OneDay, NineAm));

    [Fact]
    public void Counts_skip_completed_items()
    {
        var items = new[] { Item(Today.AddDays(-1)), Item(Today), Item(null), new TodoItem { Completed = true, DueDate = Today } };
        Assert.Equal(new BucketCounts(1, 1, 1), TodoBuckets.Count(items, Now, OneDay, NineAm));
    }

    // ── Planner ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void An_all_day_reminder_fires_the_day_before_at_the_all_day_time()
    {
        TodoItem item = Item(Today.AddDays(1)); // due Thursday → reminder Wednesday 09:00, already passed at 10:30
        ReminderPass pass = ReminderPlanner.Due([item], Now, NowUtc, OneDay, NineAm);
        Assert.Single(pass.Show);
        Assert.Equal(new DateTime(2026, 12, 9, 9, 0, 0), pass.Show[0].FireAtLocal);
        Assert.Equal([(item.Id, "2026-12-10T09:00|1440")], pass.Record);
    }

    [Fact]
    public void A_fired_reminder_does_not_fire_again()
    {
        TodoItem item = Item(Today.AddDays(1));
        item.FiredReminders.Add(ReminderPlanner.Key(new DateTime(2026, 12, 10, 9, 0, 0), 1440));
        Assert.True(ReminderPlanner.Due([item], Now, NowUtc, OneDay, NineAm).IsEmpty);
    }

    [Fact]
    public void Moving_the_due_date_rearms_the_reminder()
    {
        TodoItem item = Item(Today.AddDays(1));
        item.FiredReminders.Add(ReminderPlanner.Key(new DateTime(2026, 12, 10, 9, 0, 0), 1440));
        item.DueTime = new TimeOnly(10, 0); // now due Thursday 10:00 → reminder Wednesday 10:00, a new key
        Assert.Single(ReminderPlanner.Due([item], Now, NowUtc, OneDay, NineAm).Show);
    }

    [Fact]
    public void Several_missed_reminders_show_once_and_all_get_recorded()
    {
        TodoItem item = Item(Today, new TimeOnly(10, 15), [1440, 60, 0]); // all three have passed
        ReminderPass pass = ReminderPlanner.Due([item], Now, NowUtc, OneDay, NineAm);
        Assert.Single(pass.Show);
        Assert.Equal(new DateTime(2026, 12, 9, 10, 15, 0), pass.Show[0].FireAtLocal); // the latest
        Assert.Equal(3, pass.Record.Count);
    }

    [Fact]
    public void An_empty_reminder_list_never_reminds()
    {
        TodoItem item = Item(Today, new TimeOnly(10, 0), []);
        Assert.True(ReminderPlanner.Due([item], Now, NowUtc, OneDay, NineAm).IsEmpty);
        Assert.Null(ReminderPlanner.NextDeadline([item], Now, OneDay, NineAm));
    }

    [Fact]
    public void A_snooze_comes_back_and_is_recorded_under_the_snooze_key()
    {
        TodoItem item = Item(null);
        item.SnoozedUntilUtc = NowUtc.AddMinutes(-1);
        ReminderPass pass = ReminderPlanner.Due([item], Now, NowUtc, OneDay, NineAm);
        Assert.True(pass.Show.Single().IsSnooze);
        Assert.Equal([(item.Id, ReminderPlanner.SnoozeKey)], pass.Record);
    }

    [Fact]
    public void Next_deadline_is_the_soonest_unfired_reminder()
    {
        TodoItem soon = Item(Today, new TimeOnly(15, 0), [60]);         // 14:00
        TodoItem later = Item(Today.AddDays(3));                         // day before at 09:00
        TodoItem snoozed = Item(null);
        snoozed.SnoozedUntilUtc = new DateTime(2026, 12, 9, 13, 0, 0, DateTimeKind.Local).ToUniversalTime();
        Assert.Equal(new DateTime(2026, 12, 9, 13, 0, 0),
                     ReminderPlanner.NextDeadline([soon, later, snoozed], Now, OneDay, NineAm));
    }

    [Fact]
    public void Completed_items_never_remind()
    {
        TodoItem item = Item(Today, new TimeOnly(10, 0));
        item.Completed = true;
        Assert.True(ReminderPlanner.Due([item], Now, NowUtc, OneDay, NineAm).IsEmpty);
    }

    // ── Digest ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Digest_groups_overdue_today_and_coming_up()
    {
        var items = new[]
        {
            new TodoItem { Title = "late", DueDate = Today.AddDays(-2) },
            new TodoItem { Title = "today", DueDate = Today },
            new TodoItem { Title = "soon", DueDate = Today.AddDays(1) },
            new TodoItem { Title = "far", DueDate = Today.AddDays(10) },
            new TodoItem { Title = "someday" },
        };
        Digest digest = Digest.Build(items, Now, OneDay, NineAm);
        Assert.Equal("1 overdue · 1 due today · 1 coming up", digest.Headline);
        IReadOnlyList<string> lines = digest.Lines(Now, CultureInfo.GetCultureInfo("en-NZ"), max: 2);
        Assert.Equal(["late (Mon 7 Dec)", "today (Today)  +1 more"], lines);
    }

    [Fact]
    public void An_empty_digest_says_so()
        => Assert.True(Digest.Build([new TodoItem { Title = "someday" }], Now, OneDay, NineAm).IsEmpty);

    // ── Snooze & formatting ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Snooze_choices_resolve()
    {
        Assert.Equal(Now.AddMinutes(10), SnoozeChoices.Resolve(SnoozeChoices.TenMinutes, Now, NineAm));
        Assert.Equal(Now.AddHours(1), SnoozeChoices.Resolve(SnoozeChoices.OneHour, Now, NineAm));
        Assert.Equal(new DateTime(2026, 12, 10, 9, 0, 0), SnoozeChoices.Resolve(SnoozeChoices.Tomorrow, Now, NineAm));
        Assert.Equal(Now.AddHours(1), SnoozeChoices.Resolve("nonsense", Now, NineAm));
    }

    [Theory]
    [InlineData("2026-12-10", null, "Due tomorrow")]
    [InlineData("2026-12-09", "15:00", "Due today at 3:00 pm")]
    [InlineData("2026-12-09", "11:00", "Due in 30 minutes")]
    [InlineData("2026-12-08", null, "Overdue: was due yesterday")]
    [InlineData("2026-12-11", null, "Due Friday")]
    public void Reminder_body_reads_naturally(string date, string? time, string expected)
    {
        var item = new TodoItem
        {
            DueDate = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            DueTime = time is null ? null : TimeOnly.ParseExact(time, "HH:mm", CultureInfo.InvariantCulture),
        };
        Assert.Equal(expected, DueFormat.ReminderBody(item, Now, CultureInfo.GetCultureInfo("en-NZ")));
    }
}
