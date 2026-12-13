using System.Globalization;
using Remembar.Claude;
using Remembar.Ipc;
using Remembar.Settings;
using Remembar.Todos;

namespace Remembar.Tests;

/// <summary>How sessions read, the picker's filter, the link a session becomes, and <c>link</c>/<c>unlink</c> in the
/// tray's handler.</summary>
public sealed class SessionTextTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 13, 10, 0, 0, DateTimeKind.Utc);
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private const string IdA = "aaaaaaaa-1111-4111-8111-111111111111";

    private static readonly ClaudeConfigDir Primary = new(@"C:\me\.claude", @"C:\me\.claude", true);
    private static readonly ClaudeConfigDir Work = new(@"C:\me\.claude-work", @"C:\me\.claude-work", false, "Work");

    private static ClaudeSessionInfo Info(bool running = false, ClaudeConfigDir? dir = null, string? title = "Strip fix", TimeSpan? ago = null) =>
        new(IdA, @"C:\work\remembar", title, dir, running, running ? 4100 : null, running ? 1_765_000_000_000 : null, Now - (ago ?? TimeSpan.Zero), null);

    [Theory]
    [InlineData(0, "just now")]
    [InlineData(5, "5 min ago")]
    [InlineData(59, "59 min ago")]
    [InlineData(60, "1 h ago")]
    [InlineData(23 * 60, "23 h ago")]
    [InlineData(30 * 60, "yesterday")]
    [InlineData(4 * 24 * 60, "4 days ago")]
    public void When_says_how_long_ago(int minutes, string expected) =>
        Assert.Equal(expected, SessionText.When(false, Now.AddMinutes(-minutes), Now, Culture));

    [Fact]
    public void When_says_running_now_for_a_live_session_and_a_date_for_an_old_one()
    {
        Assert.Equal("running now", SessionText.When(true, Now.AddDays(-30), Now, Culture));
        Assert.Matches(@"^\d{1,2} \w{3}$", SessionText.When(false, Now.AddDays(-30), Now, Culture));
        Assert.Matches(@"^\d{1,2} \w{3} 2025$", SessionText.When(false, Now.AddDays(-400), Now, Culture));
    }

    [Fact]
    public void Detail_is_folder_account_and_when()
    {
        Assert.Equal("remembar · Work · running now", SessionText.Detail(Info(running: true, dir: Work), true, Now, Culture));
        Assert.Equal("remembar · account unknown · 3 h ago", SessionText.Detail(Info(ago: TimeSpan.FromHours(3)), true, Now, Culture));
        Assert.Equal("remembar · 3 h ago", SessionText.Detail(Info(ago: TimeSpan.FromHours(3)), false, Now, Culture));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("  ", true)]
    [InlineData("strip", true)]
    [InlineData("STRIP remembar", true)]
    [InlineData("work", true)] // the account's name
    [InlineData("aaaaaaaa", true)]
    [InlineData("strip perch", false)]
    public void The_picker_filter_needs_every_word(string? query, bool matches) =>
        Assert.Equal(matches, SessionText.Matches(Info(dir: Work), query));

    [Fact]
    public void A_link_keeps_the_account_unless_its_the_primary_and_the_process_only_while_running()
    {
        SessionLink running = Info(running: true, dir: Work).ToLink();
        Assert.Equal((IdA, @"C:\work\remembar", @"C:\me\.claude-work", "Strip fix", 4100, 1_765_000_000_000L),
            (running.SessionId, running.Cwd, running.ConfigDir, running.Title, running.Pid!.Value, running.StartedAtMs!.Value));
        SessionLink past = Info(dir: Primary).ToLink();
        Assert.Null(past.ConfigDir);
        Assert.Null(past.Pid);
    }

    // ── link / unlink in the handler ─────────────────────────────────────────────────────────────────────

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "remembar-tests-" + Guid.NewGuid().ToString("n"));
    private TodoStore? _store;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { /* best-effort cleanup */ }
    }

    private (TodoStore Store, ControlHandler Handler) Tray(bool canFind = true)
    {
        Directory.CreateDirectory(_dir);
        var clock = new FixedClock(Now);
        _store = TodoStore.LoadFrom(Path.Combine(_dir, "todos.json"), clock);
        var handler = new ControlHandler(_store, () => new AppSettings(), clock, () => Culture, "9.9.9");
        if (canFind) handler.FindSession = l => new SessionLookup(l.SessionId == IdA ? Info(running: true, dir: Work) : null);
        return (_store, handler);
    }

    private static ControlResponse Send(ControlHandler h, string command, string? task, string? session) =>
        h.Handle(new ControlRequest { Command = command, Text = task, Session = session });

    [Fact]
    public void Link_snapshots_the_session_onto_the_task()
    {
        var (store, h) = Tray();
        TodoItem task = store.Add("Strip bug");
        ControlResponse r = Send(h, ControlRequest.Link, "strip", IdA);
        Assert.True(r.Ok, r.Error);
        Assert.Equal("Linked \"Strip fix\".", r.Note);
        SessionLink link = Assert.Single(store.Get(task.Id)!.Sessions);
        Assert.Equal((@"C:\me\.claude-work", 4100), (link.ConfigDir, link.Pid!.Value));
        Assert.Equal("Already linked.", Send(h, ControlRequest.Link, "strip", IdA).Note);
    }

    [Fact]
    public void Link_refuses_a_bad_id_an_unknown_session_or_no_way_to_look()
    {
        var (store, h) = Tray();
        store.Add("Strip bug");
        Assert.Equal(ExitCode.BadUsage, Send(h, ControlRequest.Link, "strip", "x; rm").Code);
        Assert.Equal(ExitCode.BadUsage, Send(h, ControlRequest.Link, "strip", null).Code);
        Assert.Equal(ExitCode.UnknownTarget, Send(h, ControlRequest.Link, "strip", "bbbbbbbb-2222").Code);
        Assert.Equal(ExitCode.UnknownTarget, Send(h, ControlRequest.Link, "no such task", IdA).Code);

        var (_, blind) = Tray(canFind: false);
        Assert.Equal(ExitCode.Failed, Send(blind, ControlRequest.Link, "strip", IdA).Code);
    }

    [Fact]
    public void Unlink_takes_the_start_of_an_id_among_the_tasks_own_links()
    {
        var (store, h) = Tray();
        TodoItem task = store.Add("Strip bug");
        store.LinkSession(task.Id, new SessionLink { SessionId = IdA, Title = "Strip fix" });
        store.LinkSession(task.Id, new SessionLink { SessionId = "aaaaaaaa-9999-4999-8999-999999999999" });

        Assert.Equal(ExitCode.UnknownTarget, Send(h, ControlRequest.Unlink, "strip", "aaaaaaaa").Code); // starts both
        Assert.Equal(ExitCode.UnknownTarget, Send(h, ControlRequest.Unlink, "strip", "ffff").Code);
        ControlResponse r = Send(h, ControlRequest.Unlink, "strip", "aaaaaaaa-1111");
        Assert.True(r.Ok, r.Error);
        Assert.Equal("Unlinked \"Strip fix\".", r.Note);
        Assert.Single(store.Get(task.Id)!.Sessions);
    }
}
