namespace Remembar.Todos;

/// <summary>
/// A Claude Code session linked to a task, so the task is one click from the work it's about (see
/// <c>docs/claude-sessions-plan.md</c>). Change links through <see cref="TodoStore.LinkSession"/>,
/// <see cref="TodoStore.UnlinkSession"/> and <see cref="TodoStore.RebindSession"/>, which keep the history.
/// </summary>
public sealed class SessionLink
{
    /// <summary>Claude Code's session id (a UUID): the key everything else hangs off.</summary>
    public string SessionId { get; set; } = "";

    /// <summary>The folder it runs in. A resume runs there, and it's how its transcript is found.</summary>
    public string Cwd { get; set; } = "";

    /// <summary>The config dir (account) it ran under, or null for the primary or when it couldn't be told. Snapshotted
    /// when linked and re-checked before each launch.</summary>
    public string? ConfigDir { get; set; }

    /// <summary>Its name when linked (a <c>/rename</c>, else Claude's own), for when it can't be read live.</summary>
    public string? Title { get; set; }

    public DateTime LinkedUtc { get; set; }

    /// <summary>The process it was last seen running in, and when that process started (Unix ms, as Claude records it).
    /// <c>/clear</c> keeps the process and gives it a new session id, so a running session in this same process under
    /// another id is the one this became (see <see cref="Claude.ClaudeSessionReader.Find"/>).</summary>
    public int? Pid { get; set; }

    public long? StartedAtMs { get; set; }

    /// <summary>Ids this link had before a <c>/clear</c> moved it on, oldest first.</summary>
    public List<string> FormerIds { get; set; } = [];

    /// <summary>What to call it: its title, else its folder's name.</summary>
    public string DisplayName => !string.IsNullOrWhiteSpace(Title) ? Title!
        : Path.GetFileName(Cwd.TrimEnd('\\', '/')) is { Length: > 0 } folder ? folder
        : SessionId.Length > 8 ? SessionId[..8] : SessionId;

    public SessionLink Clone() => new()
    {
        SessionId = SessionId,
        Cwd = Cwd,
        ConfigDir = ConfigDir,
        Title = Title,
        LinkedUtc = LinkedUtc,
        Pid = Pid,
        StartedAtMs = StartedAtMs,
        FormerIds = [.. FormerIds],
    };
}
