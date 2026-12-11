using Remembar.Reminders;
using Remembar.Todos;

namespace Remembar.Tests;

/// <summary>Stages, flags and their revisits, the board's columns, and search. "Now" is Wed 9 Dec 2026, 10:30.</summary>
public sealed class TaskViewsTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 9, 10, 30, 0);
    private static readonly DateTime NowUtc = Now.ToUniversalTime();
    private static readonly DateOnly Today = DateOnly.FromDateTime(Now);
    private static readonly int[] OneDay = [1440];
    private static readonly TimeOnly NineAm = new(9, 0);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "remembar-tests-" + Guid.NewGuid().ToString("n"));
    private string FilePath => Path.Combine(_dir, "todos.json");

    public TaskViewsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best-effort */ }
    }

    // ── Stage ⇔ done ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Moving_to_done_completes_and_moving_out_reopens()
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        TodoItem t = store.Add("x");
        store.SetStage(t.Id, TaskStage.Doing);
        Assert.False(t.Completed);
        store.SetStage(t.Id, TaskStage.Done);
        Assert.True(t.Completed);
        Assert.NotNull(t.CompletedUtc);
        store.SetStage(t.Id, TaskStage.Doing);
        Assert.False(t.Completed);
        Assert.Null(t.CompletedUtc);
        store.SetCompleted(t.Id, true);
        Assert.Equal(TaskStage.Done, t.Stage);
        store.SetCompleted(t.Id, false);
        Assert.Equal(TaskStage.Todo, t.Stage);
    }

    [Fact]
    public void Done_clears_the_flags()
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        TodoItem t = store.Add("x");
        store.AddFlag(t.Id, FlagKind.WaitingOn, "Sam", Today.AddDays(2));
        store.AddFlag(t.Id, FlagKind.Blocker, "no key");
        store.SetStage(t.Id, TaskStage.Done);
        Assert.Empty(t.Flags);
    }

    [Fact]
    public void A_file_from_before_stages_reads_completed_as_done()
    {
        File.WriteAllText(FilePath, """{ "version": 1, "todos": [ { "id": "a", "title": "old", "completed": true }, { "id": "b", "title": "open" } ] }""");
        TodoStore store = TodoStore.LoadFrom(FilePath);
        Assert.Equal(TaskStage.Done, store.Get("a")!.Stage);
        Assert.Equal(TaskStage.Todo, store.Get("b")!.Stage);
    }

    [Fact]
    public void Stage_and_flags_round_trip()
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        TodoItem t = store.Add("x");
        store.SetStage(t.Id, TaskStage.Doing);
        TaskFlag waiting = store.AddFlag(t.Id, FlagKind.WaitingOn, "  Sam  ", Today.AddDays(2), new TimeOnly(14, 0))!;
        store.AddFlag(t.Id, FlagKind.Question, "which colour?");
        TodoItem back = TodoStore.LoadFrom(FilePath).Get(t.Id)!;
        Assert.Equal(TaskStage.Doing, back.Stage);
        Assert.Equal([FlagKind.WaitingOn, FlagKind.Question], back.Flags.Select(fl => fl.Kind));
        Assert.Equal("Sam", back.Flags[0].Reason);
        Assert.Equal(waiting.Id, back.Flags[0].Id);
        Assert.Equal(Today.AddDays(2), back.Flags[0].RevisitDate);
        Assert.Equal(new TimeOnly(14, 0), back.Flags[0].RevisitTime);
        Assert.Null(back.Flags[1].RevisitDate);
        Assert.Contains("\"doing\"", File.ReadAllText(FilePath), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"waiting\"", File.ReadAllText(FilePath));
    }

    [Fact]
    public void A_file_from_before_flags_turns_waiting_into_a_flag()
    {
        File.WriteAllText(FilePath, """
            { "version": 1, "todos": [ { "id": "a", "title": "chase quote",
              "waiting": { "on": "Dave", "sinceUtc": "2026-12-01T00:00:00Z", "followUpDate": "2026-12-10", "followUpTime": "14:00:00" } } ] }
            """);
        TodoItem t = TodoStore.LoadFrom(FilePath).Get("a")!;
        Assert.Null(t.Waiting);
        TaskFlag flag = Assert.Single(t.Flags);
        Assert.Equal((FlagKind.WaitingOn, "Dave", new DateOnly(2026, 12, 10), new TimeOnly(14, 0)),
            (flag.Kind, flag.Reason, flag.RevisitDate, flag.RevisitTime));
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), flag.SinceUtc);
    }

    [Fact]
    public void Flags_are_edited_and_removed_one_at_a_time()
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        TodoItem t = store.Add("x");
        TaskFlag a = store.AddFlag(t.Id, FlagKind.Blocker, "no key", Today)!;
        TaskFlag b = store.AddFlag(t.Id, FlagKind.WaitingOn, "Sam")!;
        Assert.True(store.RevisitLater(t.Id, a.Id, Today, 3));
        Assert.Equal(Today.AddDays(3), t.Flags[0].RevisitDate);
        Assert.True(store.UpdateFlag(t.Id, b.Id, fl => fl.RevisitDate = null));
        Assert.True(store.RemoveFlag(t.Id, a.Id));
        Assert.Equal([b.Id], t.Flags.Select(fl => fl.Id));
        Assert.False(store.RemoveFlag(t.Id, "nope"));
        Assert.False(store.UpdateFlag(t.Id, "nope", _ => { }));
    }

    // ── Revisits ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Each_flag_revisit_fires_alongside_a_due_reminder_and_only_once()
    {
        var waiting = new TaskFlag { Kind = FlagKind.WaitingOn, Reason = "Sam", RevisitDate = Today };
        var blocker = new TaskFlag { Kind = FlagKind.Blocker, Reason = "no key", RevisitDate = Today, RevisitTime = new TimeOnly(8, 0) };
        var later = new TaskFlag { Kind = FlagKind.Question, RevisitDate = Today.AddDays(1) };
        var t = new TodoItem { Title = "x", DueDate = Today.AddDays(1), Flags = [waiting, blocker, later] };
        ReminderPass pass = ReminderPlanner.Due([t], Now, NowUtc, OneDay, NineAm);
        Assert.Equal([ReminderKind.Due, ReminderKind.Revisit, ReminderKind.Revisit], pass.Show.Select(r => r.Kind));
        Assert.Equal([waiting, blocker], pass.Show.Where(r => r.Kind == ReminderKind.Revisit).Select(r => r.Flag));
        Assert.Contains((t.Id, ReminderPlanner.RevisitKey(waiting, new DateTime(2026, 12, 9, 9, 0, 0))), pass.Record);

        foreach ((_, string key) in pass.Record) t.FiredReminders.Add(key);
        Assert.True(ReminderPlanner.Due([t], Now, NowUtc, OneDay, NineAm).IsEmpty);
        Assert.Equal(new DateTime(2026, 12, 10, 9, 0, 0), ReminderPlanner.NextDeadline([t], Now, [], NineAm)); // the question

        // "Revisit later" moves a revisit, which re-arms it.
        waiting.RevisitDate = Today.AddDays(2);
        later.RevisitDate = null;
        Assert.Equal(new DateTime(2026, 12, 11, 9, 0, 0), ReminderPlanner.NextDeadline([t], Now, [], NineAm));
    }

    [Fact]
    public void The_digest_lists_flags_due_a_revisit()
    {
        var due = new TodoItem { Title = "chase invoice", Flags = [new TaskFlag { Kind = FlagKind.WaitingOn, Reason = "Acme", RevisitDate = Today }] };
        var later = new TodoItem { Title = "chase quote", Flags = [new TaskFlag { Kind = FlagKind.WaitingOn, Reason = "Bob", RevisitDate = Today.AddDays(3) }] };
        var blocked = new TodoItem { Title = "ship it", Flags = [new TaskFlag { Kind = FlagKind.Blocker, Reason = "no key", RevisitDate = Today.AddDays(-1) }] };
        Digest digest = Digest.Build([due, later, blocked], Now, OneDay, NineAm);
        Assert.Equal("2 to revisit", digest.Headline);
        Assert.Equal(["Revisit: chase invoice (Waiting on Acme)", "Revisit: ship it (Blocker: no key)"],
            digest.Lines(Now, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(FlagKind.WaitingOn, "Sam", "Waiting on Sam")]
    [InlineData(FlagKind.Blocker, "no API key", "Blocker: no API key")]
    [InlineData(FlagKind.Question, "  ", "Question")]
    [InlineData(FlagKind.Other, "check legal", "Flag: check legal")]
    public void Flags_describe_themselves(FlagKind kind, string reason, string text) =>
        Assert.Equal(text, FlagText.Describe(new TaskFlag { Kind = kind, Reason = reason }));

    [Theory]
    [InlineData("With seng until tomorrow 9am", "2026-12-10 09:00")]
    [InlineData("blocked on review friday", "2026-12-11 09:00")] // a date alone lands at the day start
    [InlineData("Sam says in 2 hours", "2026-12-09 12:30")]
    public void A_flag_reason_can_name_its_revisit(string reason, string expected)
    {
        var at = FlagText.RevisitIn(reason, Now, System.Globalization.CultureInfo.InvariantCulture, NineAm);
        Assert.NotNull(at);
        Assert.Equal(expected, at.Value.Date.ToDateTime(at.Value.Time).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void A_reason_without_a_date_names_no_revisit() =>
        Assert.Null(FlagText.RevisitIn("waiting on Sam", Now, System.Globalization.CultureInfo.InvariantCulture, NineAm));

    // ── The editor's reminder chip ────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_next_reminder_is_the_soonest_still_to_come()
    {
        // Due tomorrow 15:00; reminders 1 day and 1 hour before: 1 day before is today 15:00.
        var t = new TodoItem { Title = "x", DueDate = Today.AddDays(1), DueTime = new TimeOnly(15, 0), ReminderMinutes = [1440, 60] };
        Assert.Equal(new DateTime(2026, 12, 9, 15, 0, 0), ReminderPlanner.NextFor(t, Now, OneDay, NineAm));
        t.FiredReminders.Add(ReminderPlanner.Key(new DateTime(2026, 12, 10, 15, 0, 0), 1440));
        Assert.Equal(new DateTime(2026, 12, 10, 14, 0, 0), ReminderPlanner.NextFor(t, Now, OneDay, NineAm));
        t.SnoozedUntilUtc = Now.AddMinutes(20).ToUniversalTime(); // a snooze sooner than that wins
        Assert.Equal(Now.AddMinutes(20), ReminderPlanner.NextFor(t, Now, OneDay, NineAm));
    }

    [Fact]
    public void No_next_reminder_without_a_due_date_or_with_reminders_off()
    {
        Assert.Null(ReminderPlanner.NextFor(new TodoItem { Title = "x" }, Now, OneDay, NineAm));
        Assert.Null(ReminderPlanner.NextFor(new TodoItem { Title = "x", DueDate = Today.AddDays(3), ReminderMinutes = [] }, Now, OneDay, NineAm));
        Assert.Null(ReminderPlanner.NextFor(new TodoItem { Title = "x", DueDate = Today.AddDays(-3) }, Now, OneDay, NineAm)); // all past
    }

    [Theory]
    [InlineData(-5, "now")]
    [InlineData(0.5, "in <1m")]
    [InlineData(45, "in 45m")]
    [InlineData(59.2, "in 60m")]
    [InlineData(60, "in 1h")]
    [InlineData(135, "in 2h 15m")]
    [InlineData(14 * 60 + 20, "in 14h")]
    [InlineData(3 * 1440 + 100, "in 3d")]
    public void The_countdown_reads_short(double minutes, string text) =>
        Assert.Equal(text, Remembar.Parsing.DueFormat.Until(TimeSpan.FromMinutes(minutes)));

    // ── List groups and board columns ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void Doing_comes_first_then_the_buckets()
    {
        var overdue = new TodoItem { Title = "late", DueDate = Today.AddDays(-1) };
        var doing = new TodoItem { Title = "doing", Stage = TaskStage.Doing, DueDate = Today.AddDays(5) };
        var later = new TodoItem { Title = "later" };
        var grouped = TaskViews.Grouped([later, overdue, doing], Now, OneDay, NineAm);
        Assert.Equal(["doing", "late", "later"], grouped.Select(g => g.Item.Title));
        Assert.Equal([TaskGroup.Doing, TaskGroup.Overdue, TaskGroup.Later], grouped.Select(g => g.Group));
    }

    [Fact]
    public void Done_shows_on_the_board_for_two_days_newest_first()
    {
        var recent = new TodoItem { Title = "recent", Completed = true, Stage = TaskStage.Done, CompletedUtc = NowUtc.AddHours(-3) };
        var older = new TodoItem { Title = "older", Completed = true, Stage = TaskStage.Done, CompletedUtc = NowUtc.AddHours(-40) };
        var stale = new TodoItem { Title = "stale", Completed = true, Stage = TaskStage.Done, CompletedUtc = NowUtc.AddDays(-3) };
        var open = new TodoItem { Title = "open" };
        var done = TaskViews.Column(TaskStage.Done, [stale, older, recent, open], Now, NowUtc, OneDay, NineAm);
        Assert.Equal(["recent", "older"], done.Select(d => d.Item.Title));
        Assert.Equal(["open"], TaskViews.Column(TaskStage.Todo, [stale, recent, open], Now, NowUtc, OneDay, NineAm).Select(d => d.Item.Title));
    }

    [Theory]
    [InlineData("invoice", true)]
    [InlineData("INVOICE acme", true)]
    [InlineData("sam", true)]      // a flag's reason
    [InlineData("quarterly", true)] // in the notes
    [InlineData("invoice bob", false)]
    [InlineData("", true)]
    public void Search_matches_every_word(string query, bool match)
    {
        var t = new TodoItem { Title = "Send invoice to Acme", Notes = "the quarterly one", Flags = [new TaskFlag { Kind = FlagKind.WaitingOn, Reason = "Sam" }] };
        Assert.Equal(match, TaskViews.Matches(t, query));
    }
}
