using System.Globalization;
using Remembar.Reminders;
using Remembar.Todos;

namespace Remembar.Tests;

/// <summary>Tasks with owners and a follow-up (a meeting's actions, mostly): who they're for, how they're typed, where
/// they stand, and their reminders.</summary>
public sealed class ActionTests : IDisposable
{
    private static readonly DateOnly Day = new(2026, 12, 15);
    private static readonly TimeOnly Nine = new(9, 0);
    private static readonly CultureInfo AU = CultureInfo.GetCultureInfo("en-AU");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "remembar-tests-" + Guid.NewGuid().ToString("n"));
    private string FilePath => Path.Combine(_dir, "todos.json");

    public ActionTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best-effort cleanup */ }
    }

    [Theory]
    [InlineData(new[] { " Priya " }, new[] { "Priya" })]
    [InlineData(new[] { "me" }, new string[0])]                          // just you is no one
    [InlineData(new[] { "  ", "" }, new string[0])]
    [InlineData(new[] { "Priya", "priya", "ME", "Sam" }, new[] { "Priya", "Me", "Sam" })] // shared with you: you're kept
    public void Owners_are_names_each_once_and_just_you_is_none(string[] typed, string[] stored)
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        Assert.Equal(stored, store.Add("x", owners: typed).Owners);
    }

    [Fact]
    public void A_single_owner_from_an_older_file_becomes_the_list()
    {
        File.WriteAllText(FilePath, """{ "version": 1, "todos": [ { "id": "a", "title": "x", "owner": "Priya" } ] }""");
        TodoItem t = TodoStore.LoadFrom(FilePath).Get("a")!;
        Assert.Equal(["Priya"], t.Owners);
        Assert.Null(t.Owner);
    }

    [Fact]
    public void Owners_and_follow_up_round_trip_and_are_audited()
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        TodoItem t = store.Add("Check the numbers", Day, owners: ["Priya"], meetingId: "m1", followUpDate: Day.AddDays(-1), followUpTime: Nine);
        store.Update(t.Id, x => { x.Owners = ["Me", "Sam"]; x.FollowUpDate = Day; x.FollowUpTime = null; });
        store.Update(t.Id, x => { x.Owners = []; x.FollowUpDate = null; });

        TodoItem back = TodoStore.LoadFrom(FilePath).Get(t.Id)!;
        Assert.Empty(back.Owners);
        Assert.Equal("m1", back.MeetingId);
        Assert.Null(back.FollowUpDate);
        string[] said = back.History.Skip(1).Select(e => TaskHistory.Describe(e, Day, AU)).ToArray();
        Assert.Equal(["Assigned to you and Sam (was Priya)", "Follow up today (was yesterday 9:00 am)", "Assigned to you (was you and Sam)",
            "Follow-up removed (was today)"], said);
    }

    [Fact]
    public void The_whose_filter_picks_yours_everyone_s_or_one_person_s()
    {
        var mine = new TodoItem { Title = "mine" };
        var theirs = new TodoItem { Title = "theirs", Owners = ["Priya"] };
        var shared = new TodoItem { Title = "shared", Owners = ["Me", "Sam"] };
        var both = new TodoItem { Title = "both", Owners = ["Priya", "Sam"] };
        TodoItem[] all = [mine, theirs, shared, both];

        string Titles(string who) => string.Join(",", TaskViews.Visible(all, who).Select(t => t.Title));
        Assert.Equal("mine,shared", Titles(TaskViews.Mine));
        Assert.Equal("mine,theirs,shared,both", Titles(TaskViews.Everyone));
        Assert.Equal("theirs,both", Titles("priya"));
        Assert.Equal("shared,both", Titles("Sam"));
        Assert.Equal(["Priya", "Sam"], TaskViews.People(all));
    }

    [Theory]
    [InlineData(new string[0], "you")]
    [InlineData(new[] { "Priya" }, "Priya")]
    [InlineData(new[] { "Me", "Priya" }, "you and Priya")]
    [InlineData(new[] { "Priya", "Sam", "Lee" }, "Priya, Sam and Lee")]
    public void Owners_read_as_words(string[] owners, string expected) => Assert.Equal(expected, TaskViews.OwnersText(owners));

    [Theory]
    [InlineData("Priya", "P")]
    [InlineData("mary jane", "MJ")]
    [InlineData("Jean-Luc Picard Esq", "JP")]
    [InlineData("  sam  ", "S")]
    public void A_chat_head_shows_up_to_two_initials(string name, string initials) => Assert.Equal(initials, TaskViews.Initials(name));

    [Theory]
    [InlineData("Send the deck", "", "Send the deck", false)]
    [InlineData("Priya: check the numbers", "Priya", "Check the numbers", false)]
    [InlineData("priya: check the numbers", "Priya", "Check the numbers", false)]          // a known person's own spelling
    [InlineData("Priya and Sam: check the numbers", "Priya,Sam", "Check the numbers", false)]
    [InlineData("me, Sam: pair on it", "Me,Sam", "Pair on it", false)]                        // shared with you
    [InlineData("Note: the room is booked", "", "Note: the room is booked", false)]          // not someone known: words
    [InlineData("Priya and Bob: lunch", "", "Priya and Bob: lunch", false)]                  // one unknown: all words
    [InlineData("@sam send the deck friday", "Sam", "Send the deck", true)]
    [InlineData("@sam @priya send the deck", "Sam,Priya", "Send the deck", false)]
    [InlineData("@Mary Jane book the room", "Mary Jane", "Book the room", false)]           // a name with a space
    [InlineData("@bob: chase the invoice", "bob", "Chase the invoice", false)]              // anyone, after an @
    [InlineData("@me write it up tomorrow", "", "Write it up", true)]                         // just you
    [InlineData("me: write it up", "", "Write it up", false)]
    public void An_entry_reads_whose_it_is_and_when(string typed, string owners, string title, bool dated)
    {
        ParsedEntry p = TaskEntry.Parse(typed, ["Sam", "Priya", "Mary Jane"], new DateTime(2026, 12, 15, 10, 0, 0), AU);
        Assert.Equal(owners, string.Join(",", p.Owners));
        Assert.Equal(title, p.Title);
        Assert.Equal(dated, p.Due is not null);
    }

    [Theory]
    [InlineData("Priya: check the numbers friday nudge wed", "Check the numbers", "2026-12-18", "2026-12-16")]
    [InlineData("send the deck, follow up mon", "send the deck", null, "2026-12-21")]
    [InlineData("send the deck follow-up on 20 dec", "send the deck", null, "2026-12-20")]
    [InlineData("Nudge Priya about the budget", "Nudge Priya about the budget", null, null)] // words, not a date
    [InlineData("follow up on the invoice", "follow up on the invoice", null, null)]
    [InlineData("check numbers fri nudge in 2 days", "check numbers", "2026-12-18", "2026-12-17")]
    [InlineData("check numbers by fri", "check numbers", "2026-12-18", null)]
    public void An_entry_can_say_when_to_follow_it_up(string typed, string title, string? due, string? followUp)
    {
        ParsedEntry p = TaskEntry.Parse(typed, ["Priya"], new DateTime(2026, 12, 15, 10, 0, 0), AU);
        Assert.Equal(title, p.Title);
        Assert.Equal(due, p.Due?.Date.ToString("yyyy-MM-dd"));
        Assert.Equal(followUp, p.FollowUp?.Date.ToString("yyyy-MM-dd"));
    }

    [Fact]
    public void A_task_is_overdue_after_its_due_and_due_a_nudge_from_its_follow_up()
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
    }

    [Fact]
    public void A_follow_up_reminds_once_and_again_when_moved()
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        TodoItem t = store.Add("Check the numbers", owners: ["Priya"], followUpDate: Day, followUpTime: new TimeOnly(11, 0));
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
