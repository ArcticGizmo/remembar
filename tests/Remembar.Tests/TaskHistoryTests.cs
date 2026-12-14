using System.Globalization;
using Remembar.Todos;

namespace Remembar.Tests;

/// <summary>The audit trail: what the store records, and how an entry reads. "Today" is Wed 9 Dec 2026 (UTC = local).</summary>
public sealed class TaskHistoryTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 9, 10, 30, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = DateOnly.FromDateTime(Now);
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "remembar-tests-" + Guid.NewGuid().ToString("n"));
    private readonly TodoStore _store;

    public TaskHistoryTests()
    {
        Directory.CreateDirectory(_dir);
        _store = TodoStore.LoadFrom(Path.Combine(_dir, "todos.json"), new FixedClock(Now));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best-effort cleanup */ }
    }

    private static string[] Read(TodoItem t) => t.History.Select(e => TaskHistory.Describe(e, Today, Inv, TimeZoneInfo.Utc)).ToArray();

    [Fact]
    public void Every_kind_of_edit_is_recorded_by_the_store()
    {
        TodoItem t = _store.Add("draft slides", Today.AddDays(1), new TimeOnly(15, 0));
        _store.Update(t.Id, x => x.Title = "Draft the slides");
        _store.Update(t.Id, x => x.Notes = "for the review");
        _store.Update(t.Id, x => x.DueTime = null);
        _store.SetStage(t.Id, TaskStage.Doing);
        _store.Update(t.Id, x => x.ReminderMinutes = [60]);
        _store.Update(t.Id, x => x.ReminderMinutes = null);
        TaskFlag flag = _store.AddFlag(t.Id, FlagKind.WaitingOn, "Sam", Today.AddDays(2), new TimeOnly(9, 0))!;
        _store.UpdateFlag(t.Id, flag.Id, f => f.Reason = "Sam and Ali");
        _store.RevisitLater(t.Id, flag.Id, Today, 3);
        _store.RemoveFlag(t.Id, flag.Id);
        _store.Update(t.Id, x => x.DueDate = null);

        Assert.Equal(
        [
            "Created",
            "Renamed from “draft slides”",
            "Notes edited",
            "Due tomorrow (was tomorrow 15:00)",
            "Status: Todo → In progress",
            "Reminders: 1 hour before",
            "Reminders back to your defaults",
            "Flagged: Waiting on Sam, revisit Friday 09:00",
            "Flag changed from “Waiting on Sam”",
            "Revisit for Waiting on Sam and Ali moved to Saturday 09:00",
            "Flag cleared: Waiting on Sam and Ali",
            "Due date removed (was tomorrow)",
        ], Read(t));
        Assert.All(t.History, e => Assert.Equal(Now, e.AtUtc));
    }

    [Fact]
    public void Bookkeeping_is_not_an_edit()
    {
        TodoItem t = _store.Add("x", Today);
        _store.MarkFired([(t.Id, "some-key")]);
        _store.Update(t.Id, _ => { }); // touched, nothing changed
        Assert.Equal(["Created"], Read(t));
    }

    [Fact]
    public void Done_records_the_status_and_the_flags_it_cleared_but_not_the_snooze()
    {
        TodoItem t = _store.Add("x");
        _store.AddFlag(t.Id, FlagKind.Blocker, "no key");
        _store.Snooze(t.Id, Now.AddHours(1));
        _store.SetCompleted(t.Id, true);
        Assert.Equal(["Created", "Flagged: Blocker: no key", "Snoozed until today 11:30", "Status: Todo → Done", "Flag cleared: Blocker: no key"], Read(t));
    }

    [Fact]
    public void History_survives_a_reload_and_is_capped()
    {
        TodoItem t = _store.Add("x");
        for (int i = 0; i < TaskHistory.Limit + 20; i++) _store.Update(t.Id, x => x.Title = $"title {i}");
        TodoItem back = TodoStore.LoadFrom(Path.Combine(_dir, "todos.json")).Get(t.Id)!;
        Assert.Equal(TaskHistory.Limit, back.History.Count);
        Assert.Equal("Renamed from “title 218”", TaskHistory.Describe(back.History[^1], Today, Inv));
    }

    [Fact]
    public void A_file_from_before_history_loads_with_none()
    {
        string path = Path.Combine(_dir, "todos.json");
        File.WriteAllText(path, """{ "version": 1, "todos": [ { "id": "a", "title": "old" } ] }""");
        TodoItem t = TodoStore.LoadFrom(path).Get("a")!;
        Assert.Empty(t.History);
    }
    [Fact]
    public void Ticking_a_box_in_the_notes_says_which()
    {
        TodoItem t = _store.Add("Plan the launch");
        _store.Update(t.Id, x => x.Notes = "- [ ] book **venue**\n- [ ] invites");
        _store.Update(t.Id, x => x.Notes = "- [x] book **venue**\n- [ ] invites");
        _store.Update(t.Id, x => x.Notes = "- [ ] book **venue**\n- [ ] invites");
        Assert.Equal(["Created", "Notes edited", "Ticked “book venue”", "Unticked “book venue”"], Read(t));
    }

    [Fact]
    public void Notes_saved_as_they_are_typed_make_one_entry_a_run()
    {
        var item = new TodoItem();
        DateTime t0 = Now;
        TaskHistory.Append(item, [new TaskEvent { AtUtc = t0, Kind = TaskHistory.Notes }]);
        TaskHistory.Append(item, [new TaskEvent { AtUtc = t0.AddMinutes(4), Kind = TaskHistory.Notes }]);
        TaskHistory.Append(item, [new TaskEvent { AtUtc = t0.AddMinutes(9), Kind = TaskHistory.Notes }]);
        Assert.Single(item.History);
        Assert.Equal(t0.AddMinutes(9), item.History[0].AtUtc);

        // A pause, or anything else happening in between, starts a new entry.
        TaskHistory.Append(item, [new TaskEvent { AtUtc = t0.AddMinutes(30), Kind = TaskHistory.Notes }]);
        TaskHistory.Append(item, [new TaskEvent { AtUtc = t0.AddMinutes(31), Kind = TaskHistory.Title, From = "a", To = "b" }]);
        TaskHistory.Append(item, [new TaskEvent { AtUtc = t0.AddMinutes(32), Kind = TaskHistory.Notes }]);
        Assert.Equal([TaskHistory.Notes, TaskHistory.Notes, TaskHistory.Title, TaskHistory.Notes], item.History.Select(e => e.Kind));
    }
}
