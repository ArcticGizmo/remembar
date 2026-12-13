using Remembar.Claude;
using Remembar.Platform;
using Remembar.Todos;

namespace Remembar.App.Services;

/// <summary>A task's linked session and what it is now: null when it isn't on this PC any more.</summary>
internal sealed record LinkedSession(SessionLink Link, ClaudeSessionInfo? Now);

/// <summary>How a resume or start went, and the command to run by hand when it didn't.</summary>
internal sealed record LaunchResult(LaunchOutcome Outcome, string CopyText);

/// <summary>
/// Claude Code sessions as the windows see them: the list "Link a session" offers, each linked session's state, and
/// resuming or starting one in a terminal. Behind an interface so the headless renderer can pose them without reading a
/// real <c>~/.claude</c> or opening a terminal.
/// </summary>
internal interface IClaudeSessions
{
    /// <summary>Running sessions, then up to 50 recent ones, across every config dir in Settings → Claude.</summary>
    Task<IReadOnlyList<ClaudeSessionInfo>> ListAsync();

    /// <summary>Each of the task's links as it stands now. Moves a link on after a <c>/clear</c>, and records the process
    /// a running one is in, through the store.</summary>
    Task<IReadOnlyList<LinkedSession>> ResolveAsync(string taskId);

    /// <summary>True when there's more than one account, so a session's account is worth showing.</summary>
    bool SeveralAccounts { get; }

    /// <summary>The accounts, primary first.</summary>
    ClaudeConfigSet Accounts();

    /// <summary>Folders a new session for the task could start in (that still exist), with the account last used in each.</summary>
    Task<IReadOnlyList<(string Folder, ClaudeConfigDir? Account)>> RecentFoldersAsync(string taskId);

    /// <summary>One lookup, on the calling thread (the CLI's <c>link</c>, which runs on the UI thread and is quick).</summary>
    SessionLookup Find(SessionLink link);

    /// <summary>Resumes a session that isn't running, in its folder, under its account.</summary>
    LaunchResult Resume(LinkedSession session);

    /// <summary>True when perch is installed, so its jump and open are offered.</summary>
    bool PerchInstalled { get; }

    /// <summary>Hands the session to perch: brought forward if it's running, else opened at <paramref name="target"/>.
    /// Returns a short note for the row, or null for none.</summary>
    Task<string?> OpenInPerchAsync(LinkedSession session, PerchTarget target);

    /// <summary>Starts a new session for the task: chooses its id, links it, then opens it, so it's linked before it
    /// runs and nothing has to be matched up afterwards. The link stays if the launch fails (the copied command uses the
    /// same id).</summary>
    LaunchResult Start(string taskId, string folder, ClaudeConfigDir? account, string? prompt);
}

/// <summary>The real <see cref="IClaudeSessions"/>: a fresh <see cref="ClaudeSessionReader"/> per call (the config dirs
/// can change in Settings at any time), reading on the thread pool; store writes come back to the UI thread.</summary>
internal sealed class ClaudeSessionsService(IAppShell shell, IProcessProbe probe, IClaudeLauncher launcher, IPerch perch) : IClaudeSessions
{
    public bool PerchInstalled => perch.IsInstalled;

    public async Task<string?> OpenInPerchAsync(LinkedSession session, PerchTarget target)
    {
        // The id as it is now (a /clear has already been followed by ResolveAsync), and a folder perch will accept.
        string id = session.Now?.SessionId ?? session.Link.SessionId;
        string cwd = session.Now is { Cwd.Length: > 0 } now ? now.Cwd : session.Link.Cwd;
        if (!ClaudeSessionReader.IsValidId(id)) return "That session's id can't be passed on.";
        if (string.IsNullOrWhiteSpace(cwd) || !Directory.Exists(cwd)) return "Its folder isn't there any more.";
        PerchReply reply = await Task.Run(() => perch.Open(cwd, id, target));
        return PerchProtocol.Note(reply);
    }

    private ClaudeSessionReader Reader() => new(shell.ClaudeConfigs(), probe, shell.Perch()?.Accounts);

    public bool SeveralAccounts => shell.ClaudeConfigs().All.Count > 1;

    public ClaudeConfigSet Accounts() => shell.ClaudeConfigs();

    public SessionLookup Find(SessionLink link) => Reader().Find(link);

    public Task<IReadOnlyList<ClaudeSessionInfo>> ListAsync()
    {
        ClaudeSessionReader reader = Reader();
        return Task.Run(() => reader.List());
    }

    public async Task<IReadOnlyList<(string Folder, ClaudeConfigDir? Account)>> RecentFoldersAsync(string taskId)
    {
        List<string> own = (shell.Store.Get(taskId)?.Sessions ?? []).Select(s => s.Cwd).ToList();
        ClaudeSessionReader reader = Reader();
        return await Task.Run(() => (IReadOnlyList<(string, ClaudeConfigDir?)>)SessionText
            .RecentFolders(reader.List(recent: 200), own)
            .Where(f => Directory.Exists(f.Folder))
            .ToList());
    }

    public async Task<IReadOnlyList<LinkedSession>> ResolveAsync(string taskId)
    {
        if (shell.Store.Get(taskId) is not { } task || task.Sessions.Count == 0) return [];
        List<SessionLink> links = task.Sessions.Select(s => s.Clone()).ToList();
        ClaudeSessionReader reader = Reader();
        List<SessionLookup> found = await Task.Run(() => links.Select(reader.Find).ToList());

        // Back on the UI thread, where the store lives.
        var result = new List<LinkedSession>();
        for (int i = 0; i < links.Count; i++)
        {
            SessionLink link = links[i];
            if (found[i] is { Session: { } now, ReboundFrom: { } old })
            {
                shell.Store.RebindSession(taskId, old, now.SessionId, now.Pid, now.StartedAtMs);
                link = shell.Store.Get(taskId)?.Sessions.Find(s => s.SessionId == now.SessionId) ?? link;
            }
            else if (found[i].Session is { Running: true } running)
            {
                shell.Store.NoteSessionSeen(taskId, link.SessionId, running.Pid, running.StartedAtMs, running.Title);
            }
            result.Add(new LinkedSession(link, found[i].Session));
        }
        return result;
    }

    public LaunchResult Resume(LinkedSession session)
    {
        string id = session.Now?.SessionId ?? session.Link.SessionId;
        string cwd = session.Now is { Cwd.Length: > 0 } now ? now.Cwd : session.Link.Cwd;
        // The account as found now, else as linked; the primary is inherited rather than pinned (pinning it would move
        // Claude's .claude.json lookup).
        string? configDir = session.Now?.ConfigDir is { } dir ? (dir.IsPrimary ? null : dir.Root) : session.Link.ConfigDir;
        if (ClaudeCommand.ResumeArgs(id) is not { } args) return new LaunchResult(LaunchOutcome.Unsafe, "");
        return new LaunchResult(launcher.Launch(cwd, args, configDir, null), ClaudeCommand.CopyText(cwd, args, configDir));
    }

    public LaunchResult Start(string taskId, string folder, ClaudeConfigDir? account, string? prompt)
    {
        string id = Guid.NewGuid().ToString();
        string args = ClaudeCommand.StartArgs(id)!;
        string? configDir = account is { IsPrimary: false } ? account.Root : null;
        string? safe = ClaudeCommand.SafePrompt(prompt);
        shell.Store.LinkSession(taskId, new SessionLink { SessionId = id, Cwd = folder, ConfigDir = configDir });
        return new LaunchResult(launcher.Launch(folder, args, configDir, safe), ClaudeCommand.CopyText(folder, args, configDir, safe));
    }
}
