using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Remembar.Cli;
using Remembar.Ipc;
using Remembar.Settings;
using Remembar.Todos;

namespace Remembar.Tests;

/// <summary>
/// The control pipe end to end: a real <see cref="ControlServer"/> on a pipe of its own, a real client, and the CLI's
/// commands, so the tray's side is proven without starting the tray.
/// </summary>
public sealed class ControlPipeTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 11, 10, 0, 0);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "remembar-tests-" + Guid.NewGuid().ToString("n"));
    private readonly ControlEndpoint _endpoint = new("remembar-test-" + Guid.NewGuid().ToString("n"), TrayMutex: null);
    private readonly object _uiThread = new();
    private readonly TodoStore _store;
    private readonly ControlServer _server;

    public ControlPipeTests()
    {
        Directory.CreateDirectory(_dir);
        var clock = new FixedClock(Now);
        _store = TodoStore.LoadFrom(Path.Combine(_dir, "todos.json"), clock);
        var handler = new ControlHandler(_store, () => new AppSettings(), clock, () => CultureInfo.InvariantCulture, "9.9.9")
        {
            FindSession = link => new Remembar.Claude.SessionLookup(link.SessionId == Session
                ? new Remembar.Claude.ClaudeSessionInfo(Session, @"C:\work\remembar", "Strip fix", null, true, 4100, 1_765_000_000_000, Now, null)
                : null),
        };
        // Stands in for the UI dispatcher: one thing at a time, like the tray's UI thread.
        _server = new ControlServer(_endpoint, handler, a =>
        {
            lock (_uiThread) a();
            return Task.CompletedTask;
        });
        _store.Changed += _server.Publish;
        _server.Start();
    }

    public void Dispose()
    {
        _server.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch { /* best-effort cleanup */ }
    }

    private ControlResponse Send(ControlRequest r) => ControlClient.Send(_endpoint, r);

    [Fact]
    public void A_request_gets_its_reply()
    {
        ControlResponse added = Send(new ControlRequest { Command = ControlRequest.Add, Text = "call Bob tomorrow at 3pm" });
        Assert.True(added.Ok, added.Error);
        Assert.Equal("call Bob", added.Task!.Title);

        ControlResponse list = Send(new ControlRequest { Command = ControlRequest.List });
        Assert.Equal(["call Bob"], list.Snapshot!.Tasks.Select(t => t.Title));
        Assert.Equal("9.9.9", Send(new ControlRequest { Command = ControlRequest.Ping }).Version);
    }

    [Fact]
    public void Many_clients_at_once_are_all_served()
    {
        var results = Enumerable.Range(0, 8).AsParallel()
            .Select(i => Send(new ControlRequest { Command = ControlRequest.Add, Text = $"task {i}" }))
            .ToList();
        Assert.All(results, r => Assert.True(r.Ok, r.Error));
        Assert.Equal(8, _store.All.Count);
    }

    [Fact]
    public void Nothing_listening_is_no_tray()
    {
        // With a mutex that doesn't exist, the answer comes at once rather than after the connect timeout.
        var nowhere = new ControlEndpoint("remembar-test-none-" + Guid.NewGuid().ToString("n"), @"Local\remembar-test-none-" + Guid.NewGuid().ToString("n"));
        Assert.Equal(ExitCode.NoTray, ControlClient.Send(nowhere, new ControlRequest { Command = ControlRequest.Ping }).Code);
    }

    [Fact]
    public async Task Watch_sends_a_snapshot_then_one_per_change()
    {
        var lines = new BlockingCollection<string>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Task<WatchEnd> watching = ControlClient.WatchAsync(_endpoint, lines.Add, cts.Token);

        Assert.Empty(Snapshot(lines.Take(cts.Token)).Tasks);

        _store.Add("call Bob");
        Assert.Equal(["call Bob"], Snapshot(lines.Take(cts.Token)).Tasks.Select(t => t.Title));

        // Nothing a watcher would see changed: no line.
        _server.Publish();
        _store.Add("renew rego");
        Assert.Equal(["call Bob", "renew rego"], Snapshot(lines.Take(cts.Token)).Tasks.Select(t => t.Title));

        cts.Cancel();
        Assert.Equal(WatchEnd.Cancelled, await watching);
    }

    [Fact]
    public async Task Watch_ends_as_dropped_when_the_tray_goes()
    {
        var lines = new BlockingCollection<string>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Task<WatchEnd> watching = ControlClient.WatchAsync(_endpoint, lines.Add, cts.Token);
        lines.Take(cts.Token);
        _server.Dispose();
        Assert.Equal(WatchEnd.Dropped, await watching.WaitAsync(cts.Token));
    }

    private static TaskSnapshot Snapshot(string line) => JsonSerializer.Deserialize(line, IpcJson.Snapshot)!;

    // ── The CLI ────────────────────────────────────────────────────────────────────────────────────────────

    private (int Code, string Out, string Err) Cli(params string[] argv)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = Program.Run(argv, new Output(stdout, stderr, colour: false), _endpoint);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private const string Session = "aaaaaaaa-1111-4111-8111-111111111111";

    [Fact]
    public void Cli_links_and_unlinks_a_session()
    {
        Cli("add", "strip bug");
        var (code, output, err) = Cli("link", "strip", "--session", Session);
        Assert.True(code == ExitCode.Ok, err);
        Assert.Contains("Linked", output);
        Assert.Contains("Strip fix", output);
        Assert.Equal(4100, Assert.Single(_store.All[0].Sessions).Pid);

        Assert.Contains("Already linked", Cli("link", "strip", $"--session={Session}").Out);
        Assert.Equal(ExitCode.UnknownTarget, Cli("link", "strip", "--session", "bbbbbbbb-0000").Code);
        Assert.Equal(ExitCode.BadUsage, Cli("link", "strip").Code);

        (code, output, _) = Cli("unlink", "strip", "--session", "aaaaaaaa", "--json");
        Assert.Equal(ExitCode.Ok, code);
        Assert.Contains("\"ok\":true", output);
        Assert.Empty(_store.All[0].Sessions);
    }

    [Fact]
    public void Cli_add_then_list()
    {
        var (code, output, _) = Cli("add", "call", "Bob", "tomorrow", "at", "3pm");
        Assert.Equal(ExitCode.Ok, code);
        string id = TaskTarget.ShortId(_store.All[0].Id);
        Assert.Equal($"Added  {id}  call Bob  Tomorrow 15:00", output.TrimEnd());

        _store.Add("someday");
        (code, output, _) = Cli("list");
        Assert.Equal(ExitCode.Ok, code);
        string[] rows = output.TrimEnd().Split(Environment.NewLine);
        Assert.Equal("Later", rows[0]);
        Assert.Equal($"  {id}  call Bob  Tomorrow 15:00", rows[1]);
        Assert.Equal($"  {TaskTarget.ShortId(_store.All[1].Id)}  someday", rows[2]);
    }

    [Fact]
    public void Cli_list_json_is_a_snapshot_line()
    {
        _store.Add("call Bob");
        var (code, output, _) = Cli("list", "--json");
        Assert.Equal(ExitCode.Ok, code);
        TaskSnapshot s = Snapshot(output.Trim());
        Assert.Equal("snapshot", s.Type);
        Assert.Equal("call Bob", s.Tasks.Single().Title);
    }

    [Fact]
    public void Cli_done_with_ambiguous_words_lists_candidates_and_exits_2()
    {
        _store.Add("Call Bob");
        _store.Add("Call Sam");
        var (code, output, err) = Cli("done", "call");
        Assert.Equal(ExitCode.UnknownTarget, code);
        Assert.Equal("", output);
        Assert.Contains("matches 2 tasks", err);
        Assert.Contains("Call Bob", err);
        Assert.Contains("Call Sam", err);
    }

    [Fact]
    public void Cli_json_failures_go_to_stdout_with_the_exit_code()
    {
        var (code, output, _) = Cli("done", "dentist", "--json");
        Assert.Equal(ExitCode.UnknownTarget, code);
        ControlResponse r = JsonSerializer.Deserialize(output.Trim(), IpcJson.Response)!;
        Assert.False(r.Ok);
        Assert.Equal(ExitCode.UnknownTarget, r.Code);
    }

    [Fact]
    public void Cli_snooze_wants_quotes_around_several_words()
    {
        Assert.Equal(ExitCode.BadUsage, Cli("snooze", "call", "bob", "2h").Code);
        _store.Add("call bob");
        var (code, output, _) = Cli("snooze", "call bob", "2h");
        Assert.Equal(ExitCode.Ok, code);
        Assert.EndsWith("call bob  until today 12:00", output.TrimEnd());
    }

    [Theory]
    [InlineData("list", "--jsonn")]
    [InlineData("frobnicate")]
    [InlineData("add")]
    public void Cli_bad_usage_is_exit_code_3(params string[] argv) => Assert.Equal(ExitCode.BadUsage, Cli(argv).Code);

    [Fact]
    public void Cli_watch_json_says_once_that_the_tray_is_away()
    {
        var stdout = new StringWriter();
        var commands = new Commands(new ControlEndpoint("remembar-test-none-" + Guid.NewGuid().ToString("n"), @"Local\remembar-test-none"),
            new Output(stdout, TextWriter.Null, colour: false)) { WatchRetry = TimeSpan.FromMilliseconds(20) };
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        Assert.Equal(ExitCode.Ok, commands.Watch(Args.Parse(["watch", "--json"]), cts.Token));
        Assert.Equal("""{"type":"tray","running":false}""", stdout.ToString().Trim());
    }
}
