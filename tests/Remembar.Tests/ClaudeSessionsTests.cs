using System.Globalization;
using System.Text.Json;
using Remembar.Claude;
using Remembar.Platform;
using Remembar.Todos;

namespace Remembar.Tests;

/// <summary>
/// The Claude Code session reader against fixture trees: config dirs on disk, registry files, transcripts and markers.
/// A folder linked into several accounts is faked with a link resolver (real junctions need rights CI doesn't have).
/// </summary>
public sealed class ClaudeSessionsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "remembar-claude-" + Guid.NewGuid().ToString("n"));
    private readonly FakeProbe _probe = new();
    private readonly Dictionary<string, string> _links = new(StringComparer.OrdinalIgnoreCase);

    private const string IdA = "aaaaaaaa-1111-4111-8111-111111111111";
    private const string IdB = "bbbbbbbb-2222-4222-8222-222222222222";
    private const string IdC = "cccccccc-3333-4333-8333-333333333333";
    private const string Cwd = @"C:\work\remembar";
    private const long Started = 1_765_000_000_000;

    public ClaudeSessionsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { /* best-effort cleanup */ }
    }

    private string Home => Path.Combine(_root, "home");
    private string Primary => Path.Combine(Home, ".claude");
    private string Work => Path.Combine(_root, "work-account");

    private string Resolve(string path)
    {
        foreach ((string from, string to) in _links)
            if (path.StartsWith(from, StringComparison.OrdinalIgnoreCase)) return to + path[from.Length..];
        return path;
    }

    private ClaudeConfigSet Set(params string[] declared) => ClaudeConfigSet.Build(null, Home, declared, Resolve);

    private ClaudeSessionReader Reader(ClaudeConfigSet set) => new(set, _probe);

    private void Registry(string configRoot, int pid, string id, string cwd = Cwd, long started = Started, string? name = null, long? updated = null)
    {
        string dir = Path.Combine(configRoot, "sessions");
        Directory.CreateDirectory(dir);
        var o = new Dictionary<string, object?> { ["pid"] = pid, ["sessionId"] = id, ["cwd"] = cwd, ["startedAt"] = started, ["kind"] = "interactive" };
        if (name is not null) o["name"] = name;
        if (updated is not null) o["updatedAt"] = updated;
        File.WriteAllText(Path.Combine(dir, pid + ".json"), JsonSerializer.Serialize(o));
    }

    private string Transcript(string configRoot, string id, string cwd = Cwd, string? title = null, DateTime? written = null, string? slug = null)
    {
        string dir = Path.Combine(configRoot, "projects", slug ?? ClaudeSessionReader.EncodeProjectDir(cwd));
        Directory.CreateDirectory(dir);
        var lines = new List<string>
        {
            JsonSerializer.Serialize(new { type = "permission-mode", permissionMode = "default", sessionId = id }),
            JsonSerializer.Serialize(new { type = "user", cwd, sessionId = id, message = new { role = "user", content = "hello" } }),
            JsonSerializer.Serialize(new { type = "ai-title", aiTitle = "Automatic name" }),
        };
        if (title is not null) lines.Add(JsonSerializer.Serialize(new { type = "custom-title", customTitle = title, sessionId = id }));
        string path = Path.Combine(dir, id + ".jsonl");
        File.WriteAllLines(path, lines);
        if (written is { } at) File.SetLastWriteTimeUtc(path, at);
        return path;
    }

    private void Marker(string configRoot, string id, string namesRoot)
    {
        string dir = Path.Combine(configRoot, "sessions");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, id + ".configdir"), namesRoot + Environment.NewLine);
    }

    private sealed class FakeProbe : IProcessProbe
    {
        // pid -> when the live process started (UTC); absent = no such process
        public Dictionary<int, DateTime> Live { get; } = [];

        public bool IsAlive(int pid, DateTime? startedUtc) =>
            Live.TryGetValue(pid, out DateTime real) && (startedUtc is not { } s || real - s <= TimeSpan.FromMinutes(2));
    }

    private void Alive(int pid, long started = Started) => _probe.Live[pid] = DateTimeOffset.FromUnixTimeMilliseconds(started).UtcDateTime;

    // ── The config set ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_primary_is_dot_claude_then_the_declared_dirs_in_order()
    {
        ClaudeConfigSet set = Set(Work, Path.Combine(_root, "third"));
        Assert.Equal([Primary, Work, Path.Combine(_root, "third")], set.All.Select(d => d.Root));
        Assert.True(set.All[0].IsPrimary);
        Assert.False(set.IsPinned);
    }

    [Fact]
    public void CLAUDE_CONFIG_DIR_pins_the_set_to_that_dir_alone()
    {
        ClaudeConfigSet set = ClaudeConfigSet.Build(Work, Home, [Path.Combine(_root, "other")], Resolve);
        Assert.Equal([Work], set.All.Select(d => d.Root));
        Assert.True(set.IsPinned);
    }

    [Fact]
    public void A_declared_dir_that_is_the_primary_by_another_path_is_listed_once()
    {
        string alias = Path.Combine(_root, "alias");
        _links[alias] = Primary;
        ClaudeConfigSet set = Set(alias, Primary + "\\", Work);
        Assert.Equal([Primary, Work], set.All.Select(d => d.Root));
    }

    [Fact]
    public void ForRoot_matches_by_real_path_and_never_falls_back_to_the_primary()
    {
        ClaudeConfigSet set = Set(Work);
        Assert.Equal(Work, set.ForRoot(Work + "\\")?.Root);
        Assert.Null(set.ForRoot(Path.Combine(_root, "unknown")));
        Assert.Null(set.ForRoot(null));
    }

    // ── Running sessions ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_live_registry_entry_is_running_under_its_account_with_its_rename()
    {
        Registry(Work, 4100, IdA, name: "auto name");
        Transcript(Work, IdA, title: "Fix the strip");
        Alive(4100);

        ClaudeSessionInfo s = Assert.Single(Reader(Set(Work)).Running());
        Assert.Equal(IdA, s.SessionId);
        Assert.Equal(Cwd, s.Cwd);
        Assert.Equal("Fix the strip", s.Title); // the /rename beats the registry's name
        Assert.Equal(Work, s.ConfigDir?.Root);
        Assert.True(s.Running);
        Assert.Equal(4100, s.Pid);
        Assert.Equal(Started, s.StartedAtMs);
        Assert.NotNull(s.TranscriptPath);
    }

    [Fact]
    public void Without_a_rename_a_running_session_takes_the_registry_name_and_never_the_ai_title()
    {
        Registry(Primary, 4100, IdA, name: "remembar-sessions");
        Transcript(Primary, IdA);
        Alive(4100);
        Assert.Equal("remembar-sessions", Assert.Single(Reader(Set()).Running()).Title);

        Registry(Primary, 4100, IdA);
        Assert.Null(Assert.Single(Reader(Set()).Running()).Title); // "Automatic name" is Claude's guess, not the user's
    }

    [Fact]
    public void A_dead_or_recycled_pid_is_not_running()
    {
        Registry(Primary, 4100, IdA);
        Registry(Primary, 4200, IdB);
        Alive(4200, started: Started + (long)TimeSpan.FromHours(3).TotalMilliseconds); // a later process got the pid
        Assert.Empty(Reader(Set()).Running());
    }

    [Fact]
    public void A_registry_file_caught_mid_rewrite_or_without_an_id_is_skipped()
    {
        Directory.CreateDirectory(Path.Combine(Primary, "sessions"));
        File.WriteAllText(Path.Combine(Primary, "sessions", "4100.json"), "{\"pid\":4100,\"sessionId\":\"aaaa");
        File.WriteAllText(Path.Combine(Primary, "sessions", "4200.json"), "{\"pid\":4200}");
        File.WriteAllText(Path.Combine(Primary, "sessions", "4300.json"), "{\"pid\":4300,\"sessionId\":\"x; rm -rf\"}");
        Registry(Primary, 4400, IdC);
        Alive(4100); Alive(4200); Alive(4300); Alive(4400);
        Assert.Equal([IdC], Reader(Set()).Running().Select(s => s.SessionId));
    }

    [Fact]
    public void A_shared_sessions_folder_is_read_once_and_the_marker_says_whose_session_it_is()
    {
        _links[Path.Combine(Work, "sessions")] = Path.Combine(Primary, "sessions");
        Registry(Primary, 4100, IdA);
        Registry(Primary, 4200, IdB);
        Marker(Primary, IdA, Work);
        Alive(4100); Alive(4200);

        IReadOnlyList<ClaudeSessionInfo> running = Reader(Set(Work)).Running();
        Assert.Equal(2, running.Count); // not once per account
        Assert.Equal(Work, running.Single(s => s.SessionId == IdA).ConfigDir?.Root);
        Assert.Null(running.Single(s => s.SessionId == IdB).ConfigDir); // shared and unmarked: unknown, not "the primary"
    }

    // ── Transcripts and the list ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void List_puts_running_sessions_first_then_the_rest_newest_first_up_to_the_cap()
    {
        DateTime t0 = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
        Transcript(Primary, IdA, written: t0);
        Transcript(Work, IdB, cwd: @"C:\work\perch", title: "Perch sidebar", written: t0.AddDays(1));
        Transcript(Primary, IdC, written: t0.AddDays(-1));
        Registry(Primary, 4100, IdC);
        Alive(4100);

        ClaudeSessionReader reader = Reader(Set(Work));
        IReadOnlyList<ClaudeSessionInfo> all = reader.List();
        Assert.Equal([IdC, IdB, IdA], all.Select(s => s.SessionId));
        Assert.True(all[0].Running);
        Assert.Equal(@"C:\work\perch", all[1].Cwd); // read from the transcript's head
        Assert.Equal("Perch sidebar", all[1].DisplayName);
        Assert.Equal("remembar", all[2].DisplayName); // no title: the folder's name
        Assert.Equal(Work, all[1].ConfigDir?.Root);

        Assert.Equal([IdC, IdB], reader.List(recent: 1).Select(s => s.SessionId));
    }

    [Fact]
    public void A_shared_projects_folder_lists_each_transcript_once_and_the_marker_settles_its_account()
    {
        _links[Path.Combine(Work, "projects")] = Path.Combine(Primary, "projects");
        Transcript(Primary, IdA);
        Transcript(Primary, IdB);
        Marker(Work, IdA, Work); // the hook wrote it to the account it ran under

        IReadOnlyList<ClaudeSessionInfo> all = Reader(Set(Work)).List();
        Assert.Equal(2, all.Count);
        Assert.Equal(Work, all.Single(s => s.SessionId == IdA).ConfigDir?.Root);
        Assert.Null(all.Single(s => s.SessionId == IdB).ConfigDir);
    }

    [Fact]
    public void The_latest_rename_wins()
    {
        string path = Transcript(Primary, IdA, title: "First name");
        File.AppendAllLines(path, [JsonSerializer.Serialize(new { type = "custom-title", customTitle = "Second name" })]);
        Assert.Equal("Second name", ClaudeSessionReader.ReadTitle(path));
    }

    [Fact]
    public void A_rename_in_the_tail_of_a_long_transcript_is_found()
    {
        string path = Transcript(Primary, IdA);
        string filler = JsonSerializer.Serialize(new { type = "assistant", text = new string('x', 2000) });
        File.AppendAllLines(path, Enumerable.Repeat(filler, 200)); // ~400 KB, past the tail window
        File.AppendAllLines(path, [JsonSerializer.Serialize(new { type = "custom-title", customTitle = "Late name" })]);
        Assert.Equal("Late name", ClaudeSessionReader.ReadTitle(path));
        Assert.Equal(Cwd, ClaudeSessionReader.ReadCwd(path));
    }

    [Fact]
    public void Missing_folders_give_an_empty_list()
    {
        Assert.Empty(Reader(Set(Path.Combine(_root, "nowhere"))).List());
    }

    [Fact]
    public void Perchs_record_of_where_a_session_ran_settles_a_shared_projects_folder()
    {
        _links[Path.Combine(Work, "projects")] = Path.Combine(Primary, "projects");
        Transcript(Primary, IdA);
        Transcript(Primary, IdB);
        var known = new Dictionary<string, string> { [IdA] = Work, [IdB] = Path.Combine(_root, "not-in-the-set") };

        IReadOnlyList<ClaudeSessionInfo> all = new ClaudeSessionReader(Set(Work), _probe, known).List();
        Assert.Equal(Work, all.Single(s => s.SessionId == IdA).ConfigDir?.Root);
        Assert.Null(all.Single(s => s.SessionId == IdB).ConfigDir); // a dir that isn't in the set settles nothing
    }

    [Fact]
    public void A_live_marker_beats_perchs_record()
    {
        _links[Path.Combine(Work, "sessions")] = Path.Combine(Primary, "sessions");
        Registry(Primary, 4100, IdA);
        Marker(Primary, IdA, Work);
        Alive(4100);
        var known = new Dictionary<string, string> { [IdA] = Primary };
        Assert.Equal(Work, Assert.Single(new ClaudeSessionReader(Set(Work), _probe, known).Running()).ConfigDir?.Root);
    }

    // ── Names and perch ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_dir_is_called_by_its_label_else_Primary_or_its_folder()
    {
        ClaudeConfigSet set = ClaudeConfigSet.Build(null, Home, [Work, Path.Combine(_root, "personal")], Resolve,
            [new ConfigDirLabel { Path = Work + "\\", Label = " Work " }]);
        Assert.Equal(["Primary", "Work", "personal"], set.All.Select(d => d.DisplayName));
    }

    [Fact]
    public void Perchs_settings_give_its_config_dirs_and_labels()
    {
        (List<string> dirs, List<ConfigDirLabel> labels) = PerchClaudeConfig.ParseSettings("""
            { "Theme": "x", "DeclaredConfigDirs": [ "C:\\a", " ", 7 ],
              "ConfigDirLabels": [ { "Path": "C:\\a", "Label": "Client" }, { "Path": "C:\\b" } ] }
            """);
        Assert.Equal([@"C:\a"], dirs);
        Assert.Equal((@"C:\a", "Client"), (Assert.Single(labels).Path, labels[0].Label));
        Assert.Empty(PerchClaudeConfig.ParseSettings("{ not json").Dirs);
        Assert.Empty(PerchClaudeConfig.ParseSettings(null).Labels);
    }

    [Fact]
    public void Perchs_session_accounts_map_ids_to_roots_and_skip_the_rest()
    {
        Dictionary<string, string> map = PerchClaudeConfig.ParseAccounts($$"""
            { "{{IdA}}": { "Root": "C:\\work", "SeenUtc": "2026-12-01T00:00:00Z" },
              "bad id!": { "Root": "C:\\x" }, "{{IdB}}": { "SeenUtc": "2026-12-01T00:00:00Z" } }
            """);
        Assert.Equal(@"C:\work", Assert.Single(map).Value);
        Assert.Equal(IdA, map.Keys.Single());
    }

    [Fact]
    public void Load_reads_perchs_folder_and_is_null_without_one()
    {
        Assert.Null(PerchClaudeConfig.Load(Path.Combine(_root, "no-perch")));
        string perch = Path.Combine(_root, "Perch");
        Directory.CreateDirectory(perch);
        File.WriteAllText(Path.Combine(perch, "settings.json"), JsonSerializer.Serialize(new { DeclaredConfigDirs = new[] { Work } }));
        Assert.Equal([Work], PerchClaudeConfig.Load(perch)!.ConfigDirs);
    }

    [Fact]
    public void Importing_from_perch_adds_only_what_is_new_and_keeps_your_own_names()
    {
        string client = Path.Combine(_root, "client");
        var dirs = new List<string> { Work };
        var labels = new List<ConfigDirLabel> { new() { Path = Work, Label = "Mine" } };
        var perch = new PerchClaudeConfig
        {
            ConfigDirs = [Work + "\\", client, Primary],
            Labels = [new() { Path = Work, Label = "Perch's name" }, new() { Path = client, Label = "Client" }],
        };

        Assert.Equal((1, 1), ConfigDirImport.Merge(dirs, labels, perch, Primary, Resolve));
        Assert.Equal([Work, client], dirs);
        Assert.Equal(["Mine", "Client"], labels.Select(l => l.Label));
        Assert.Equal((0, 0), ConfigDirImport.Merge(dirs, labels, perch, Primary, Resolve)); // twice is once
    }

    // ── Finding a link ───────────────────────────────────────────────────────────────────────────────────

    private static SessionLink Link(string id, string cwd = Cwd, int? pid = null, long? started = null) =>
        new() { SessionId = id, Cwd = cwd, Pid = pid, StartedAtMs = started };

    [Fact]
    public void Find_returns_the_running_session()
    {
        Registry(Primary, 4100, IdA);
        Alive(4100);
        SessionLookup found = Reader(Set()).Find(Link(IdA));
        Assert.True(found.Session?.Running);
        Assert.Null(found.ReboundFrom);
    }

    [Fact]
    public void Find_follows_a_clear_to_the_new_id_in_the_same_process()
    {
        Registry(Primary, 4100, IdB); // the process that ran IdA now runs IdB
        Alive(4100);
        SessionLookup found = Reader(Set()).Find(Link(IdA, pid: 4100, started: Started));
        Assert.Equal(IdB, found.Session?.SessionId);
        Assert.Equal(IdA, found.ReboundFrom);
    }

    [Fact]
    public void A_new_process_on_the_same_pid_is_not_a_clear()
    {
        long later = Started + (long)TimeSpan.FromHours(1).TotalMilliseconds;
        Registry(Primary, 4100, IdB, started: later);
        Alive(4100, later);
        Transcript(Primary, IdA);
        SessionLookup found = Reader(Set()).Find(Link(IdA, pid: 4100, started: Started));
        Assert.Equal(IdA, found.Session?.SessionId);
        Assert.False(found.Session?.Running);
        Assert.Null(found.ReboundFrom);
    }

    [Fact]
    public void Find_reads_the_transcript_of_a_session_that_isnt_running_even_when_it_moved_folder()
    {
        Transcript(Work, IdA, slug: "C--somewhere-else");
        SessionLookup found = Reader(Set(Work)).Find(Link(IdA));
        Assert.Equal(IdA, found.Session?.SessionId);
        Assert.False(found.Session?.Running);
        Assert.Equal(Work, found.Session?.ConfigDir?.Root);
    }

    [Fact]
    public void Find_is_null_for_a_session_that_has_gone_or_an_unsafe_id()
    {
        Assert.Null(Reader(Set()).Find(Link(IdA)).Session);
        Assert.Null(Reader(Set()).Find(Link("..\\..\\x")).Session);
    }

    [Theory]
    [InlineData(IdA, true)]
    [InlineData("abc_DEF-1", true)]
    [InlineData("short", false)]
    [InlineData("has space here", false)]
    [InlineData("quote\"inject", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_safe_ids_get_near_a_command_line(string? id, bool valid) =>
        Assert.Equal(valid, ClaudeSessionReader.IsValidId(id));

    [Theory]
    [InlineData(@"C:\Users\me\git\remembar", "C--Users-me-git-remembar")]
    [InlineData(@"C:\a\b.c", "C--a-b-c")]
    [InlineData(@"D:\Spaces here\x_y", "D--Spaces-here-x-y")]
    public void Project_folders_encode_the_cwd_as_Claude_does(string cwd, string slug) =>
        Assert.Equal(slug, ClaudeSessionReader.EncodeProjectDir(cwd));
}

/// <summary>Session links on a task: linking and unlinking are in the history; a <c>/clear</c> moving one on isn't.</summary>
public sealed class SessionLinkStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "remembar-tests-" + Guid.NewGuid().ToString("n"));
    private readonly DateTime _now = new(2026, 12, 13, 2, 0, 0, DateTimeKind.Utc);
    private string FilePath => Path.Combine(_dir, "todos.json");

    private const string IdA = "aaaaaaaa-1111-4111-8111-111111111111";
    private const string IdB = "bbbbbbbb-2222-4222-8222-222222222222";

    public SessionLinkStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { /* best-effort cleanup */ }
    }

    private TodoStore Store() => TodoStore.LoadFrom(FilePath, new FixedClock(_now));

    private static SessionLink Link(string id = IdA) =>
        new() { SessionId = id, Cwd = @"C:\work\remembar", Title = "Fix the strip", ConfigDir = @"C:\Users\me\.claude-work" };

    [Fact]
    public void Linking_is_stamped_saved_and_in_the_history()
    {
        TodoStore store = Store();
        TodoItem task = store.Add("Strip bug");
        Assert.True(store.LinkSession(task.Id, Link()));

        SessionLink saved = Assert.Single(TodoStore.LoadFrom(FilePath).Get(task.Id)!.Sessions);
        Assert.Equal(IdA, saved.SessionId);
        Assert.Equal(@"C:\Users\me\.claude-work", saved.ConfigDir);
        Assert.Equal(_now, saved.LinkedUtc);
        TaskEvent e = store.Get(task.Id)!.History.Last();
        Assert.Equal(TaskHistory.SessionLinked, e.Kind);
        Assert.Equal("Claude session linked: Fix the strip", TaskHistory.Describe(e, DateOnly.FromDateTime(_now), CultureInfo.InvariantCulture));
    }

    [Fact]
    public void The_same_session_twice_on_one_task_is_refused_but_another_task_may_have_it()
    {
        TodoStore store = Store();
        TodoItem a = store.Add("a"), b = store.Add("b");
        Assert.True(store.LinkSession(a.Id, Link()));
        Assert.False(store.LinkSession(a.Id, Link()));
        Assert.True(store.LinkSession(b.Id, Link()));
        Assert.False(store.LinkSession("no-such-task", Link()));
    }

    [Fact]
    public void Unlinking_is_in_the_history()
    {
        TodoStore store = Store();
        TodoItem task = store.Add("Strip bug");
        store.LinkSession(task.Id, Link());
        Assert.True(store.UnlinkSession(task.Id, IdA));
        Assert.Empty(store.Get(task.Id)!.Sessions);
        TaskEvent e = store.Get(task.Id)!.History.Last();
        Assert.Equal("Claude session unlinked: Fix the strip", TaskHistory.Describe(e, DateOnly.FromDateTime(_now), CultureInfo.InvariantCulture));
        Assert.False(store.UnlinkSession(task.Id, IdA));
    }

    [Fact]
    public void A_clear_moves_the_link_on_quietly_and_remembers_the_old_id()
    {
        TodoStore store = Store();
        TodoItem task = store.Add("Strip bug");
        store.LinkSession(task.Id, Link());
        int before = store.Get(task.Id)!.History.Count;

        Assert.True(store.RebindSession(task.Id, IdA, IdB, pid: 4100, startedAtMs: 1_765_000_000_000));
        SessionLink link = Assert.Single(store.Get(task.Id)!.Sessions);
        Assert.Equal(IdB, link.SessionId);
        Assert.Equal([IdA], link.FormerIds);
        Assert.Equal(4100, link.Pid);
        Assert.Equal(before, store.Get(task.Id)!.History.Count); // the same session carrying on

        Assert.False(store.RebindSession(task.Id, IdA, IdB)); // the old id isn't linked any more
    }

    [Fact]
    public void Seeing_a_session_running_is_bookkeeping_not_history()
    {
        TodoStore store = Store();
        TodoItem task = store.Add("Strip bug");
        store.LinkSession(task.Id, Link());
        int before = store.Get(task.Id)!.History.Count;
        DateTime updated = store.Get(task.Id)!.UpdatedUtc;

        Assert.True(store.NoteSessionSeen(task.Id, IdA, 4100, 1_765_000_000_000, "Renamed in Claude"));
        Assert.False(store.NoteSessionSeen(task.Id, IdA, 4100, 1_765_000_000_000, "Renamed in Claude")); // nothing new
        SessionLink link = TodoStore.LoadFrom(FilePath).Get(task.Id)!.Sessions[0];
        Assert.Equal((4100, 1_765_000_000_000L, "Renamed in Claude"), (link.Pid!.Value, link.StartedAtMs!.Value, link.Title));
        Assert.Equal(before, store.Get(task.Id)!.History.Count);
        Assert.Equal(updated, store.Get(task.Id)!.UpdatedUtc);
    }

    [Fact]
    public void A_file_from_before_sessions_loads_with_none()
    {
        File.WriteAllText(FilePath, """{"version":1,"todos":[{"id":"0123456789abcdef0123456789abcdef","title":"old"}]}""");
        Assert.Empty(TodoStore.LoadFrom(FilePath).All[0].Sessions);
    }

    [Fact]
    public void A_link_with_no_title_is_named_by_its_folder()
    {
        Assert.Equal("remembar", new SessionLink { SessionId = IdA, Cwd = @"C:\work\remembar\" }.DisplayName);
        Assert.Equal("aaaaaaaa", new SessionLink { SessionId = IdA }.DisplayName);
    }
}
