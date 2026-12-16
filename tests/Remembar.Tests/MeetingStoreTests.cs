using Remembar.Meetings;
using Remembar.Todos;

namespace Remembar.Tests;

public sealed class MeetingStoreTests : IDisposable
{
    private static readonly DateOnly Day = new(2026, 12, 15);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "remembar-tests-" + Guid.NewGuid().ToString("n"));
    private string FilePath => Path.Combine(_dir, "meetings.json");

    public MeetingStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best-effort cleanup */ }
    }

    [Fact]
    public void Round_trips_meetings_through_the_file()
    {
        MeetingStore store = MeetingStore.LoadFrom(FilePath);
        Meeting m = store.Add(" Design review ", Day, new TimeOnly(10, 30));
        store.Update(m.Id, x => { x.Notes = "- Ship it"; x.Attendees.AddRange(["Sam", "Priya"]); });

        Meeting back = MeetingStore.LoadFrom(FilePath).Get(m.Id)!;
        Assert.Equal("Design review", back.Title);
        Assert.Equal(Day, back.Date);
        Assert.Equal(new TimeOnly(10, 30), back.Time);
        Assert.Equal(["Sam", "Priya"], back.Attendees);
        Assert.Equal("- Ship it", back.Notes);
    }

    [Fact]
    public void Attendees_are_trimmed_and_never_blank_or_repeated()
    {
        MeetingStore store = MeetingStore.LoadFrom(FilePath);
        Meeting m = store.Add("1:1", Day);
        store.AddAttendee(m.Id, " Sam ");
        store.AddAttendee(m.Id, "sam");
        store.AddAttendee(m.Id, "   ");
        store.AddAttendee(m.Id, "Priya");
        Assert.Equal(["Sam", "Priya"], m.Attendees);

        store.RemoveAttendee(m.Id, "SAM");
        Assert.Equal(["Priya"], m.Attendees);
    }

    [Fact]
    public void An_edit_that_changes_nothing_is_not_saved_or_stamped()
    {
        var clock = new SteppingClock(new DateTime(2026, 12, 15, 9, 0, 0));
        MeetingStore store = MeetingStore.LoadFrom(FilePath, clock);
        Meeting m = store.Add("Standup", Day);
        int changes = 0;
        store.Changed += () => changes++;
        clock.Advance(TimeSpan.FromMinutes(5));

        store.Update(m.Id, x => x.Title = "Standup ");
        store.AddAttendee(m.Id, "");
        Assert.Equal(0, changes);
        Assert.Equal(m.CreatedUtc, m.UpdatedUtc);

        store.Update(m.Id, x => x.Time = new TimeOnly(9, 15));
        Assert.Equal(1, changes);
        Assert.Equal(new DateTime(2026, 12, 15, 9, 5, 0), m.UpdatedUtc);
    }

    [Fact]
    public void Latest_puts_the_most_recent_meeting_first()
    {
        MeetingStore store = MeetingStore.LoadFrom(FilePath);
        store.Add("last week", Day.AddDays(-7), new TimeOnly(9, 0));
        store.Add("this morning", Day, new TimeOnly(9, 0));
        store.Add("this afternoon", Day, new TimeOnly(14, 0));
        store.Add("today, some time", Day);
        Assert.Equal(["this afternoon", "this morning", "today, some time", "last week"], store.Latest.Select(m => m.Title));
    }

    [Fact]
    public void Known_attendees_are_the_latest_spelling_most_recent_first_minus_the_meeting_s_own()
    {
        MeetingStore store = MeetingStore.LoadFrom(FilePath);
        Meeting old = store.Add("old", Day.AddDays(-2));
        store.Update(old.Id, x => x.Attendees.AddRange(["lee", "Ana"]));
        Meeting recent = store.Add("recent", Day.AddDays(-1));
        store.Update(recent.Id, x => x.Attendees.AddRange(["Lee", "Sam"]));
        Meeting now = store.Add("now", Day);
        store.AddAttendee(now.Id, "Sam");

        Assert.Equal(["Sam", "Lee", "Ana"], store.KnownAttendees()); // "now" first, then "recent" (its "Lee" over the older "lee")
        Assert.Equal(["Lee", "Ana"], store.KnownAttendees(now));
    }

    [Fact]
    public void A_file_that_will_not_parse_is_kept_aside()
    {
        File.WriteAllText(FilePath, "{ not json");
        MeetingStore store = MeetingStore.LoadFrom(FilePath);
        Assert.Empty(store.All);
        Assert.Equal("{ not json", File.ReadAllText(MeetingStore.UnreadableCopyPath(FilePath)));
    }

    [Theory]
    [InlineData(new string[0], "")]
    [InlineData(new[] { "Sam" }, "Sam")]
    [InlineData(new[] { "Sam", "Priya" }, "Sam and Priya")]
    [InlineData(new[] { "Sam", "Priya", "Lee" }, "Sam, Priya and Lee")]
    [InlineData(new[] { "Sam", "Priya", "Lee", "Ana", "Bo" }, "Sam, Priya and 3 others")]
    public void People_reads_as_a_sentence(string[] names, string expected) =>
        Assert.Equal(expected, MeetingText.People(names));

    [Fact]
    public void Search_looks_in_the_title_the_people_and_the_minutes()
    {
        var m = new Meeting { Title = "Roadmap", Attendees = ["Priya"], Notes = "budget for Q3" };
        Assert.True(MeetingText.Matches(m, "road priya"));
        Assert.True(MeetingText.Matches(m, "BUDGET"));
        Assert.False(MeetingText.Matches(m, "roadmap sam"));
    }

    [Theory]
    [InlineData("Send the deck", null, "Send the deck", false)]
    [InlineData("Priya: check the numbers", "Priya", "Check the numbers", false)]
    [InlineData("priya: check the numbers", "Priya", "Check the numbers", false)]    // an attendee's own spelling
    [InlineData("Note: the room is booked", null, "Note: the room is booked", false)] // not an attendee: just words
    [InlineData("@sam send the deck friday", "Sam", "Send the deck", true)]
    [InlineData("@Mary Jane book the room", "Mary Jane", "Book the room", false)]    // a name with a space
    [InlineData("@bob: chase the invoice", "bob", "Chase the invoice", false)]       // anyone, after an @
    [InlineData("@me write it up tomorrow", "Me", "Write it up", true)]
    [InlineData("me: write it up", "Me", "Write it up", false)]
    public void An_action_reads_whose_it_is_and_when(string typed, string? owner, string text, bool dated)
    {
        ParsedAction p = MeetingText.ParseAction(typed, ["Sam", "Priya", "Mary Jane"], new DateTime(2026, 12, 15, 10, 0, 0),
            System.Globalization.CultureInfo.GetCultureInfo("en-AU"));
        Assert.Equal(owner, p.Owner);
        Assert.Equal(text, p.Text);
        Assert.Equal(dated, p.Due is not null);
    }

    [Theory]
    [InlineData("Priya: check the numbers friday nudge wed", "Check the numbers", "2026-12-18", "2026-12-16")]
    [InlineData("send the deck, follow up mon", "send the deck", null, "2026-12-21")]
    [InlineData("send the deck follow-up on 20 dec", "send the deck", null, "2026-12-20")]
    [InlineData("Nudge Priya about the budget", "Nudge Priya about the budget", null, null)]      // words, not a date
    [InlineData("follow up on the invoice", "follow up on the invoice", null, null)]
    [InlineData("check numbers fri nudge in 2 days", "check numbers", "2026-12-18", "2026-12-17")]
    [InlineData("check numbers by fri", "check numbers", "2026-12-18", null)]
    public void An_action_can_say_when_to_follow_it_up(string typed, string text, string? due, string? followUp)
    {
        ParsedAction p = MeetingText.ParseAction(typed, ["Priya"], new DateTime(2026, 12, 15, 10, 0, 0),
            System.Globalization.CultureInfo.GetCultureInfo("en-AU"));
        Assert.Equal(text, p.Text);
        Assert.Equal(due, p.Due?.Date.ToString("yyyy-MM-dd"));
        Assert.Equal(followUp, p.FollowUp?.Date.ToString("yyyy-MM-dd"));
    }

    [Fact]
    public void A_meeting_is_blank_only_with_nothing_in_it_and_no_actions()
    {
        Assert.True(MeetingText.IsBlank(new Meeting(), hasActions: false));
        Assert.False(MeetingText.IsBlank(new Meeting(), hasActions: true));
        Assert.False(MeetingText.IsBlank(new Meeting { Attendees = ["Sam"] }, hasActions: false));
        Assert.Equal(MeetingText.Untitled, MeetingText.Title(new Meeting { Title = " " }));
    }

    [Fact]
    public void A_meeting_s_actions_are_its_tasks_open_first_then_by_due()
    {
        TodoStore tasks = TodoStore.LoadFrom(Path.Combine(_dir, "todos.json"));
        TodoItem undated = tasks.Add("undated", meetingId: "m1");
        TodoItem later = tasks.Add("later", Day.AddDays(3), meetingId: "m1", owner: "Priya");
        TodoItem soon = tasks.Add("soon", Day, new TimeOnly(9, 0), meetingId: "m1");
        TodoItem done = tasks.Add("done", Day, meetingId: "m1");
        tasks.SetCompleted(done.Id, true);
        tasks.Add("elsewhere", Day, meetingId: "m2");
        tasks.Add("no meeting", Day);

        Assert.Equal([soon.Id, later.Id, undated.Id, done.Id], MeetingText.Actions(tasks.All, "m1").Select(t => t.Id));
        TodoItem back = TodoStore.LoadFrom(Path.Combine(_dir, "todos.json")).Get(later.Id)!;
        Assert.Equal(("m1", "Priya"), (back.MeetingId, back.Owner));
    }

    [Fact]
    public void Meetings_share_the_calendar_day_with_tasks()
    {
        var meeting = new Meeting { Title = "Standup", Date = Day, Time = new TimeOnly(9, 0) };
        var allDayMeeting = new Meeting { Title = "Offsite", Date = Day };
        TodoItem allDay = new() { Title = "all day", DueDate = Day };
        TodoItem atNine = new() { Title = "at nine", DueDate = Day, DueTime = new TimeOnly(9, 0) };
        TodoItem early = new() { Title = "early", DueDate = Day, DueTime = new TimeOnly(8, 0) };
        TodoItem done = new() { Title = "done", DueDate = Day, Completed = true, Stage = TaskStage.Done };
        var otherDay = new Meeting { Title = "Out of range", Date = Day.AddDays(40) };

        Dictionary<DateOnly, List<CalendarEntry>> byDay = CalendarMonth.Entries(
            [atNine, done, early, allDay], [meeting, otherDay, allDayMeeting], Day.AddDays(-3), Day.AddDays(3), includeDone: true);

        Assert.Equal(["Offsite", "all day", "early", "Standup", "at nine", "done"], byDay[Day].Select(e => e.Title));
        Assert.Single(byDay);
    }

    private sealed class SteppingClock(DateTime utc) : TimeProvider
    {
        private DateTime _now = utc;
        public void Advance(TimeSpan by) => _now += by;
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(_now, DateTimeKind.Utc));
    }
}
