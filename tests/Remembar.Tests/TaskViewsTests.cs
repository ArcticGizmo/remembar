using Remembar.Reminders;
using Remembar.Todos;

namespace Remembar.Tests;

/// <summary>Stages, the waiting flag and follow-ups, the board's columns, and search. "Now" is Wed 9 Dec 2026, 10:30.</summary>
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
    public void Done_clears_the_waiting_flag()
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        TodoItem t = store.Add("x");
        store.SetWaiting(t.Id, "Sam", Today.AddDays(2));
        store.SetStage(t.Id, TaskStage.Done);
        Assert.Null(t.Waiting);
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
    public void Stage_and_waiting_round_trip()
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        TodoItem t = store.Add("x");
        store.SetStage(t.Id, TaskStage.Doing);
        store.SetWaiting(t.Id, "  Sam  ", Today.AddDays(2), new TimeOnly(14, 0));
        TodoItem back = TodoStore.LoadFrom(FilePath).Get(t.Id)!;
        Assert.Equal(TaskStage.Doing, back.Stage);
        Assert.Equal("Sam", back.Waiting!.On);
        Assert.Equal(Today.AddDays(2), back.Waiting.FollowUpDate);
        Assert.Equal(new TimeOnly(14, 0), back.Waiting.FollowUpTime);
        Assert.Contains("\"doing\"", File.ReadAllText(FilePath), StringComparison.OrdinalIgnoreCase);
    }

    // ── Follow-ups ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_follow_up_fires_alongside_a_due_reminder_and_only_once()
    {
        var t = new TodoItem { Title = "x", DueDate = Today.AddDays(1), Waiting = new WaitingInfo { On = "Sam", FollowUpDate = Today } };
        ReminderPass pass = ReminderPlanner.Due([t], Now, NowUtc, OneDay, NineAm);
        Assert.Equal([ReminderKind.Due, ReminderKind.FollowUp], pass.Show.Select(r => r.Kind));
        Assert.Contains((t.Id, ReminderPlanner.FollowUpKey(new DateTime(2026, 12, 9, 9, 0, 0))), pass.Record);

        foreach ((_, string key) in pass.Record) t.FiredReminders.Add(key);
        Assert.True(ReminderPlanner.Due([t], Now, NowUtc, OneDay, NineAm).IsEmpty);

        // A nudge moves the follow-up, which re-arms it.
        t.Waiting.FollowUpDate = Today.AddDays(2);
        Assert.Equal(new DateTime(2026, 12, 11, 9, 0, 0), ReminderPlanner.NextDeadline([t], Now, [], NineAm));
    }

    [Fact]
    public void The_digest_counts_follow_ups_that_have_arrived()
    {
        var due = new TodoItem { Title = "chase invoice", Waiting = new WaitingInfo { On = "Acme", FollowUpDate = Today } };
        var later = new TodoItem { Title = "chase quote", Waiting = new WaitingInfo { On = "Bob", FollowUpDate = Today.AddDays(3) } };
        Digest digest = Digest.Build([due, later], Now, OneDay, NineAm);
        Assert.Equal("1 to follow up", digest.Headline);
        Assert.Equal(["Follow up: chase invoice (Acme)"], digest.Lines(Now, System.Globalization.CultureInfo.InvariantCulture));
    }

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
    [InlineData("sam", true)]      // who it's waiting on
    [InlineData("quarterly", true)] // in the notes
    [InlineData("invoice bob", false)]
    [InlineData("", true)]
    public void Search_matches_every_word(string query, bool match)
    {
        var t = new TodoItem { Title = "Send invoice to Acme", Notes = "the quarterly one", Waiting = new WaitingInfo { On = "Sam" } };
        Assert.Equal(match, TaskViews.Matches(t, query));
    }
}
