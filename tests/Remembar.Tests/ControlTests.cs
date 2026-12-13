using System.Globalization;
using System.Text.Json;
using Remembar.Ipc;
using Remembar.Reminders;
using Remembar.Settings;
using Remembar.Todos;

namespace Remembar.Tests;

/// <summary>A clock stopped at one instant, in UTC (so local and UTC agree).</summary>
internal sealed class FixedClock(DateTime utc) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}

public sealed class SnoozeParseTests
{
    // Friday 11 December 2026, 10:00.
    private static readonly DateTime Now = new(2026, 12, 11, 10, 0, 0);
    private static readonly TimeOnly AllDay = new(9, 0);

    [Theory]
    [InlineData("", "2026-12-11 11:00")]
    [InlineData(null, "2026-12-11 11:00")]
    [InlineData("10m", "2026-12-11 10:10")]
    [InlineData("90 minutes", "2026-12-11 11:30")]
    [InlineData("2h", "2026-12-11 12:00")]
    [InlineData("2 hrs", "2026-12-11 12:00")]
    [InlineData("3 days", "2026-12-14 10:00")]
    [InlineData("1d", "2026-12-12 10:00")]
    [InlineData("tomorrow", "2026-12-12 09:00")]
    [InlineData("Tomorrow", "2026-12-12 09:00")]
    [InlineData("tomorrow 3pm", "2026-12-12 15:00")]
    [InlineData("monday", "2026-12-14 09:00")]
    [InlineData("in 2 hours", "2026-12-11 12:00")]
    [InlineData("4pm", "2026-12-11 16:00")]
    public void Reads_a_snooze(string? text, string expected)
    {
        Assert.True(SnoozeChoices.TryParse(text, Now, AllDay, CultureInfo.InvariantCulture, out DateTime until));
        Assert.Equal(DateTime.ParseExact(expected, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), until);
    }

    [Theory]
    [InlineData("soon")]
    [InlineData("0m")]
    [InlineData("call Bob friday")] // names a date, but isn't one
    [InlineData("today")] // all day today is 09:00, already gone
    public void Refuses_what_isnt_a_later_time(string text) =>
        Assert.False(SnoozeChoices.TryParse(text, Now, AllDay, CultureInfo.InvariantCulture, out _));
}

public sealed class TaskTargetTests
{
    private static TodoItem Item(string id, string title, bool done = false) => new() { Id = id, Title = title, Completed = done };

    private static readonly TodoItem[] Items =
    [
        Item("aaaa1111", "Call Bob"),
        Item("aaaa2222", "Call Bob about the invoice"),
        Item("bbbb3333", "Renew rego"),
        Item("cccc4444", "Water plants", done: true),
        Item("dead5555", "Feed the cat"),
    ];

    [Theory]
    [InlineData("bbbb3333", "bbbb3333")] // a whole id
    [InlineData("BBBB3333", "bbbb3333")]
    [InlineData("bbbb", "bbbb3333")] // a unique prefix
    [InlineData("aaaa1", "aaaa1111")]
    [InlineData("rego", "bbbb3333")] // words
    [InlineData("call bob", "aaaa1111")] // two match; one title is exactly this
    [InlineData("invoice bob", "aaaa2222")] // every word, any order
    [InlineData("cccc4444", "cccc4444")] // an id finds a done task too
    [InlineData("feed", "dead5555")]
    public void Finds_the_task(string target, string id) =>
        Assert.Equal(id, TaskTarget.Resolve(Items, target).Item?.Id);

    [Fact]
    public void A_shared_prefix_is_ambiguous()
    {
        TargetResult r = TaskTarget.Resolve(Items, "aaaa");
        Assert.True(r.Ambiguous);
        Assert.Equal(2, r.Matches.Count);
    }

    [Fact]
    public void Words_matching_several_without_an_exact_title_are_ambiguous()
    {
        TargetResult r = TaskTarget.Resolve(Items, "call");
        Assert.True(r.Ambiguous);
        Assert.Equal(["aaaa1111", "aaaa2222"], r.Matches.Select(m => m.Id));
    }

    [Fact]
    public void Words_skip_done_tasks_unless_asked()
    {
        Assert.False(TaskTarget.Resolve(Items, "water").Found);
        Assert.Equal("cccc4444", TaskTarget.Resolve(Items, "water", includeDone: true).Item?.Id);
    }

    [Fact]
    public void Nothing_found_is_neither_found_nor_ambiguous()
    {
        TargetResult r = TaskTarget.Resolve(Items, "dentist");
        Assert.False(r.Found);
        Assert.False(r.Ambiguous);
        Assert.False(TaskTarget.Resolve(Items, "   ").Found);
    }

    [Fact]
    public void A_hex_word_that_is_no_id_falls_back_to_words()
    {
        TodoItem[] items = [Item("1234abcd", "x"), Item("5678abcd", "bead the necklace")];
        Assert.Equal("5678abcd", TaskTarget.Resolve(items, "bead").Item?.Id);
    }
}

public sealed class ControlHandlerTests : IDisposable
{
    // Friday 11 December 2026, 10:00 (UTC is local here).
    private static readonly DateTime Now = new(2026, 12, 11, 10, 0, 0);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "remembar-tests-" + Guid.NewGuid().ToString("n"));
    internal readonly TodoStore Store;
    internal readonly ControlHandler Handler;

    public ControlHandlerTests()
    {
        Directory.CreateDirectory(_dir);
        var clock = new FixedClock(Now);
        Store = TodoStore.LoadFrom(Path.Combine(_dir, "todos.json"), clock);
        Handler = new ControlHandler(Store, () => new AppSettings(), clock, () => CultureInfo.InvariantCulture, "9.9.9");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best-effort cleanup */ }
    }

    private ControlResponse Send(string command, string? text = null, string? when = null, bool all = false, string? query = null) =>
        Handler.Handle(new ControlRequest { Command = command, Text = text, When = when, All = all, Query = query });

    [Fact]
    public void Add_reads_the_date_like_quick_add()
    {
        ControlResponse r = Send(ControlRequest.Add, "call Bob tomorrow at 3pm");
        Assert.True(r.Ok);
        Assert.Equal("call Bob", r.Task!.Title);
        Assert.Equal(new DateOnly(2026, 12, 12), r.Task.Due);
        Assert.Equal(new TimeOnly(15, 0), r.Task.Time);
        Assert.Equal("Tomorrow 15:00", r.Task.DueText);
        Assert.Equal(TaskWords.Later, r.Task.Bucket); // not yet inside the default day-before reminder
        Assert.Single(Store.All);
    }

    [Fact]
    public void Add_keeps_a_bare_date_as_the_title()
    {
        ControlResponse r = Send(ControlRequest.Add, "friday");
        Assert.Equal("friday", r.Task!.Title);
        Assert.Null(r.Task.Due);
    }

    [Fact]
    public void Add_refuses_nothing() => Assert.Equal(ExitCode.BadUsage, Send(ControlRequest.Add, "  ").Code);

    [Fact]
    public void Done_by_words_completes_it_and_withdraws_its_toast()
    {
        string? gone = null;
        Handler.ItemGone = id => gone = id;
        TodoItem item = Store.Add("Renew rego");
        ControlResponse r = Send(ControlRequest.Done, "rego");
        Assert.True(r.Ok);
        Assert.Equal(TaskWords.Done, r.Task!.Stage);
        Assert.True(Store.Get(item.Id)!.Completed);
        Assert.Equal(item.Id, gone);
    }

    [Fact]
    public void Done_twice_by_id_says_so()
    {
        TodoItem item = Store.Add("x");
        Send(ControlRequest.Done, item.Id);
        ControlResponse r = Send(ControlRequest.Done, item.Id);
        Assert.True(r.Ok);
        Assert.Equal("Already done.", r.Note);
    }

    [Fact]
    public void Ambiguous_words_list_the_candidates()
    {
        Store.Add("Call Bob");
        Store.Add("Call Sam");
        ControlResponse r = Send(ControlRequest.Done, "call");
        Assert.False(r.Ok);
        Assert.Equal(ExitCode.UnknownTarget, r.Code);
        Assert.Equal(["Call Bob", "Call Sam"], r.Matches!.Select(m => m.Title));
        Assert.All(Store.All, t => Assert.False(t.Completed));
    }

    [Fact]
    public void An_unknown_task_is_exit_code_2() =>
        Assert.Equal(ExitCode.UnknownTarget, Send(ControlRequest.Done, "dentist").Code);

    [Fact]
    public void Snooze_sets_a_one_off_reminder_and_says_until_when()
    {
        TodoItem item = Store.Add("Call Bob");
        ControlResponse r = Send(ControlRequest.Snooze, "bob", "tomorrow");
        Assert.True(r.Ok);
        Assert.Equal(new DateTime(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc), Store.Get(item.Id)!.SnoozedUntilUtc);
        Assert.Equal("until tomorrow 09:00", r.Note);
    }

    [Fact]
    public void Snooze_refuses_a_time_it_cant_read()
    {
        Store.Add("Call Bob");
        ControlResponse r = Send(ControlRequest.Snooze, "bob", "whenever");
        Assert.Equal(ExitCode.BadUsage, r.Code);
    }

    [Fact]
    public void List_groups_and_counts_like_the_window()
    {
        TodoItem late = Store.Add("late", new DateOnly(2026, 12, 10));
        TodoItem doing = Store.Add("doing");
        Store.SetStage(doing.Id, TaskStage.Doing);
        Store.Add("someday");
        TodoItem waiting = Store.Add("chase quote");
        Store.AddFlag(waiting.Id, FlagKind.WaitingOn, "Sam", new DateOnly(2026, 12, 11));
        TodoItem done = Store.Add("done one");
        Store.SetCompleted(done.Id, true);

        TaskSnapshot s = Send(ControlRequest.List).Snapshot!;
        Assert.Equal(["doing", "late", "someday", "chase quote"], s.Tasks.Select(t => t.Title));
        Assert.Equal([TaskWords.Doing, TaskWords.Overdue, TaskWords.Later, TaskWords.Later], s.Tasks.Select(t => t.Group));
        Assert.Equal(1, s.Counts.Overdue);
        Assert.Equal(3, s.Counts.Later);
        Assert.Equal(1, s.Counts.Doing);
        Assert.Equal(1, s.Counts.Flagged);
        Assert.Equal(1, s.Counts.RevisitsDue);
        FlagLine flag = Assert.Single(s.Tasks[3].Flags!);
        Assert.Equal(("waitingOn", "Waiting on Sam", true), (flag.Kind, flag.Text, flag.RevisitDue));

        TaskSnapshot all = Send(ControlRequest.List, all: true).Snapshot!;
        Assert.Equal("done one", all.Tasks[^1].Title);
        Assert.Equal(TaskWords.Done, all.Tasks[^1].Group);
        Assert.Null(all.Tasks[^1].Bucket);

        Assert.Equal(["chase quote"], Send(ControlRequest.List, query: "sam").Snapshot!.Tasks.Select(t => t.Title));
    }

    [Fact]
    public void Open_needs_a_window_to_open()
    {
        Assert.Equal(ExitCode.Failed, Send(ControlRequest.Open).Code);
        string? opened = "unset";
        Handler.OpenWindow = id => opened = id;
        Assert.True(Send(ControlRequest.Open).Ok);
        Assert.Null(opened);
        TodoItem item = Store.Add("Renew rego");
        Assert.True(Send(ControlRequest.Open, "rego").Ok);
        Assert.Equal(item.Id, opened);
    }

    [Fact]
    public void Quick_add_and_note_open_their_windows()
    {
        Assert.Equal(ExitCode.Failed, Send(ControlRequest.QuickAdd).Code);
        Assert.Equal(ExitCode.Failed, Send(ControlRequest.Note).Code);
        int palettes = 0, notes = 0;
        Handler.ShowQuickAdd = () => palettes++;
        Handler.NewNote = () => notes++;
        Assert.True(Send(ControlRequest.QuickAdd).Ok);
        Assert.True(Send(ControlRequest.Note).Ok);
        Assert.Equal((1, 1), (palettes, notes));
    }

    [Fact]
    public void Ping_answers_with_the_version() => Assert.Equal("9.9.9", Send(ControlRequest.Ping).Version);

    [Fact]
    public void The_snapshot_wire_format_is_stable()
    {
        TodoItem item = Store.Add("call Bob", new DateOnly(2026, 12, 12), new TimeOnly(15, 0));
        string json = JsonSerializer.Serialize(Handler.Snapshot(), IpcJson.Snapshot);
        Assert.StartsWith("""{"type":"snapshot","schema":1,"counts":{"overdue":0,"upcoming":0,"later":1,"doing":0,"flagged":0,"revisitsDue":0},"tasks":[{""", json);
        Assert.Contains($$"""
            "id":"{{item.Id}}","title":"call Bob","stage":"todo","group":"later","bucket":"later","due":"2026-12-12","time":"15:00:00","dueText":"Tomorrow 15:00"
            """, json);
        Assert.DoesNotContain("\n", json);
    }
}
