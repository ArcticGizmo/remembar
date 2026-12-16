using System.Globalization;
using Remembar.Reminders;
using Remembar.Todos;

namespace Remembar.Tests;

/// <summary>Actions are tasks with an owner and a follow-up: whose they are, where they stand, and their reminders.</summary>
public sealed class ActionTests : IDisposable
{
    private static readonly DateOnly Day = new(2026, 12, 15);
    private static readonly TimeOnly Nine = new(9, 0);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "remembar-tests-" + Guid.NewGuid().ToString("n"));
    private string FilePath => Path.Combine(_dir, "todos.json");

    public ActionTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best-effort cleanup */ }
    }

    [Theory]
    [InlineData(" Priya ", "Priya")]
    [InlineData("me", null)]
    [InlineData("Me", null)]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void An_owner_is_a_name_or_no_one_for_yours(string? typed, string? stored)
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        Assert.Equal(stored, store.Add("x", owner: typed).Owner);
    }

    [Fact]
    public void Owner_and_follow_up_round_trip_and_are_audited()
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        TodoItem t = store.Add("Check the numbers", Day, owner: "Priya", meetingId: "m1", followUpDate: Day.AddDays(-1), followUpTime: Nine);
        store.Update(t.Id, x => { x.Owner = "Sam"; x.FollowUpDate = Day; x.FollowUpTime = null; });
        store.Update(t.Id, x => { x.Owner = null; x.FollowUpDate = null; });

        TodoItem back = TodoStore.LoadFrom(FilePath).Get(t.Id)!;
        Assert.Null(back.Owner);
        Assert.Equal("m1", back.MeetingId);
        Assert.Null(back.FollowUpDate);
        string[] said = back.History.Skip(1).Select(e => TaskHistory.Describe(e, Day, CultureInfo.GetCultureInfo("en-AU"))).ToArray();
        Assert.Equal(["Now Sam's (was Priya's)", "Follow up today (was yesterday 9:00 am)", "Now yours (was Sam's)", "Follow-up removed (was today)"], said);
    }

    [Fact]
    public void Your_list_leaves_out_other_people_s_tasks_unless_asked()
    {
        var mine = new TodoItem { Title = "mine" };
        var theirs = new TodoItem { Title = "theirs", Owner = "Priya" };
        var fromMeeting = new TodoItem { Title = "from a meeting", MeetingId = "m1" };
        Assert.Equal(["mine", "from a meeting"], TaskViews.Visible([mine, theirs, fromMeeting], everyone: false).Select(t => t.Title));
        Assert.Equal(3, TaskViews.Visible([mine, theirs, fromMeeting], everyone: true).Count());
        Assert.False(TaskViews.IsAction(mine));
        Assert.True(TaskViews.IsAction(theirs));
        Assert.True(TaskViews.IsAction(fromMeeting));
        Assert.Equal(["Lee", "Priya"], TaskViews.Owners([theirs, new TodoItem { Owner = "Lee" }, new TodoItem { Owner = "priya" }, mine]));
    }

    [Fact]
    public void An_action_is_overdue_after_its_due_and_due_a_nudge_from_its_follow_up()
    {
        var now = new DateTime(2026, 12, 15, 10, 0, 0);
        ActionState State(TodoItem t) => TaskViews.State(t, now, Nine);

        Assert.Equal(ActionState.Open, State(new TodoItem { DueDate = Day }));                                     // due today, all day: not yet
        Assert.Equal(ActionState.Overdue, State(new TodoItem { DueDate = Day.AddDays(-1) }));
        Assert.Equal(ActionState.Overdue, State(new TodoItem { DueDate = Day, DueTime = new TimeOnly(9, 30) }));
        Assert.Equal(ActionState.Nudge, State(new TodoItem { FollowUpDate = Day }));                               // from the day's start
        Assert.Equal(ActionState.Open, State(new TodoItem { FollowUpDate = Day, FollowUpTime = new TimeOnly(14, 0) }));
        Assert.Equal(ActionState.Nudge, State(new TodoItem { Flags = [new TaskFlag { RevisitDate = Day }] }));     // a flag's revisit counts
        Assert.Equal(ActionState.Overdue, State(new TodoItem { DueDate = Day.AddDays(-1), FollowUpDate = Day }));  // overdue wins
        Assert.Equal(ActionState.Done, State(new TodoItem { DueDate = Day.AddDays(-1), Completed = true }));

        TodoItem[] all =
        [
            new() { Title = "open, later", DueDate = Day.AddDays(5) },
            new() { Title = "done", Completed = true },
            new() { Title = "nudge", FollowUpDate = Day },
            new() { Title = "open, undated" },
            new() { Title = "overdue", DueDate = Day.AddDays(-2) },
            new() { Title = "open, soon", DueDate = Day.AddDays(1) },
        ];
        Assert.Equal(["overdue", "nudge", "open, soon", "open, later", "open, undated", "done"],
            TaskViews.ActionOrder(all, now, Nine).Select(t => t.Title));
    }

    [Fact]
    public void A_follow_up_reminds_once_and_again_when_moved()
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        TodoItem t = store.Add("Check the numbers", owner: "Priya", followUpDate: Day, followUpTime: new TimeOnly(11, 0));
        var ten = new DateTime(2026, 12, 15, 10, 0, 0);

        Assert.Empty(ReminderPlanner.Due(store.All, ten, ten.ToUniversalTime(), [], Nine).Show);
        Assert.Equal(new DateTime(2026, 12, 15, 11, 0, 0), ReminderPlanner.NextDeadline(store.All, ten, [], Nine));

        ReminderPass pass = ReminderPlanner.Due(store.All, ten.AddHours(2), ten.ToUniversalTime(), [], Nine);
        Assert.Equal(ReminderKind.FollowUp, Assert.Single(pass.Show).Kind);
        store.MarkFired(pass.Record);
        Assert.Empty(ReminderPlanner.Due(store.All, ten.AddHours(2), ten.ToUniversalTime(), [], Nine).Show);

        store.Update(t.Id, x => x.FollowUpDate = Day.AddDays(1)); // moved: it fires again then
        Assert.Single(ReminderPlanner.Due(store.All, ten.AddDays(1).AddHours(2), ten.ToUniversalTime(), [], Nine).Show);

        store.SetCompleted(t.Id, true); // done: nothing more to chase
        Assert.Empty(ReminderPlanner.Due(store.All, ten.AddDays(3), ten.ToUniversalTime(), [], Nine).Show);
    }
}
