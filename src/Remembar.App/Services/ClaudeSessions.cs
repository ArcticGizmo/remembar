using Remembar.Claude;
using Remembar.Platform;
using Remembar.Todos;

namespace Remembar.App.Services;

/// <summary>A task's linked session and what it is now: null when it isn't on this PC any more.</summary>
internal sealed record LinkedSession(SessionLink Link, ClaudeSessionInfo? Now);

/// <summary>
/// Claude Code sessions as the windows see them: the list "Link a session" offers, and each linked session's state.
/// Behind an interface so the headless renderer can pose them without reading a real <c>~/.claude</c>.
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

    /// <summary>One lookup, on the calling thread (the CLI's <c>link</c>, which runs on the UI thread and is quick).</summary>
    SessionLookup Find(SessionLink link);
}

/// <summary>The real <see cref="IClaudeSessions"/>: a fresh <see cref="ClaudeSessionReader"/> per call (the config dirs
/// can change in Settings at any time), reading on the thread pool; store writes come back to the UI thread.</summary>
internal sealed class ClaudeSessionsService(IAppShell shell, IProcessProbe probe) : IClaudeSessions
{
    private ClaudeSessionReader Reader() => new(shell.ClaudeConfigs(), probe, shell.Perch()?.Accounts);

    public bool SeveralAccounts => shell.ClaudeConfigs().All.Count > 1;

    public SessionLookup Find(SessionLink link) => Reader().Find(link);

    public Task<IReadOnlyList<ClaudeSessionInfo>> ListAsync()
    {
        ClaudeSessionReader reader = Reader();
        return Task.Run(() => reader.List());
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
}
