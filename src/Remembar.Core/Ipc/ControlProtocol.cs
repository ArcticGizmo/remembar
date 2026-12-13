namespace Remembar.Ipc;

/// <summary>
/// Where the running tray listens, and the vocabulary spoken there: the one definition the tray (server) and
/// <c>remembar.com</c> (client) share, so the two can't drift apart (hypertree's <c>ControlProtocol</c>).
/// </summary>
/// <remarks>
/// <para><b>Why a pipe.</b> Remembar is the single writer of <c>todos.json</c>: the CLI and perch never touch the file,
/// they ask the tray, which parses, saves, re-arms reminders and repaints in one place. A pipe carries a payload and a
/// reply, so "did it work?" becomes an exit code, and no pipe to connect to is itself the "no tray" answer.</para>
/// <para><b>Framing.</b> One line of JSON each way, in byte mode. A <c>watch</c> request keeps the connection and
/// receives one line per change instead of a single reply.</para>
/// </remarks>
public static class ControlProtocol
{
#if DEBUG
    // A Debug build has its own pipe and single-instance names, so a dev CLI talks to the dev tray beside an installed one.
    internal const string Suffix = ".Dev";
#else
    internal const string Suffix = "";
#endif

    /// <summary>The tray's single-instance mutex (<c>Local\</c>, so per logon session). The CLI checks for it first, so
    /// "no tray" is answered at once rather than after a connect timeout.</summary>
    public const string TrayMutexName = @"Local\Remembar.SingleInstance" + Suffix;

    /// <summary>The event a second launch sets to make the running tray open its palette.</summary>
    public const string ActivateEventName = @"Local\Remembar.Activate" + Suffix;

    /// <summary>How long the client waits to connect once the tray is known to be running (it may be busy on its UI thread
    /// or still starting).</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);

    /// <summary>How long the client waits for a reply once connected. Anything longer means a wedged tray, and saying so
    /// beats hanging a shell.</summary>
    public static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The longest line either end will buffer before giving up on the connection.</summary>
    internal const int MaxLine = 256 * 1024;
}

/// <summary>An address for the control pipe: its name, and the mutex whose absence means nothing will answer.</summary>
/// <param name="PipeName">The pipe's name (no <c>\\.\pipe\</c> prefix).</param>
/// <param name="TrayMutex">Checked before connecting; null skips the check (tests, which have no tray).</param>
public sealed record ControlEndpoint(string PipeName, string? TrayMutex)
{
    /// <summary>
    /// This session's tray. Named pipes have no <c>Local\</c> namespace (they're machine-wide), so the logon session id
    /// goes in the name by hand: two signed-in users can't collide, and a CLI can't reach another session's tray.
    /// </summary>
    public static ControlEndpoint Default
    {
        get
        {
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            return new ControlEndpoint($"Remembar.Control{ControlProtocol.Suffix}.{self.SessionId}", ControlProtocol.TrayMutexName);
        }
    }
}

/// <summary>Process exit codes for <c>remembar.com</c>. A stable contract: scripts and perch branch on them.</summary>
public static class ExitCode
{
    public const int Ok = 0;
    /// <summary>No Remembar tray is running in this session.</summary>
    public const int NoTray = 1;
    /// <summary>No task matched, or more than one did.</summary>
    public const int UnknownTarget = 2;
    /// <summary>The command line didn't parse.</summary>
    public const int BadUsage = 3;
    /// <summary>The tray was reached but couldn't do it.</summary>
    public const int Failed = 4;
}

/// <summary>One request. One per connection; the pipe isn't kept open (except by <c>watch</c>).</summary>
public sealed class ControlRequest
{
    public const string Ping = "ping";
    public const string Add = "add";
    public const string List = "list";
    public const string Done = "done";
    public const string Snooze = "snooze";
    public const string Open = "open";
    public const string Watch = "watch";
    public const string Link = "link";
    public const string Unlink = "unlink";

    /// <summary>Opens the quick-add palette, as the strip's + does. No CLI verb: it's for perch's copy of the strip.</summary>
    public const string QuickAdd = "quick-add";

    /// <summary>Opens Notes with a new note, as the strip's note button does. No CLI verb, like <see cref="QuickAdd"/>.</summary>
    public const string Note = "note";

    public string Command { get; set; } = "";

    /// <summary><c>add</c>: what was typed, read like quick add. <c>done</c>, <c>snooze</c>, <c>open</c>: the task, by id,
    /// id prefix or words of its title.</summary>
    public string? Text { get; set; }

    /// <summary><c>snooze</c>: until when ("10m", "2h", "tomorrow", "friday 3pm"). Null means an hour.</summary>
    public string? When { get; set; }

    /// <summary><c>list</c>: include done tasks.</summary>
    public bool All { get; set; }

    /// <summary><c>list</c>: only tasks matching these words (as the window's search does).</summary>
    public string? Query { get; set; }

    /// <summary><c>link</c>, <c>unlink</c>: the Claude Code session id (<c>unlink</c> takes the start of one too).</summary>
    public string? Session { get; set; }
}

public sealed class ControlResponse
{
    public bool Ok { get; set; }

    /// <summary>The <see cref="ExitCode"/> the client should exit with.</summary>
    public int Code { get; set; }

    /// <summary>What went wrong, for a person. Null on success.</summary>
    public string? Error { get; set; }

    /// <summary>A short note on a success that changed nothing ("already done").</summary>
    public string? Note { get; set; }

    /// <summary>The task a command acted on, as it is afterwards.</summary>
    public TaskLine? Task { get; set; }

    /// <summary><c>list</c>: the tasks.</summary>
    public TaskSnapshot? Snapshot { get; set; }

    /// <summary>When a description matched more than one task: the candidates.</summary>
    public List<TaskLine>? Matches { get; set; }

    /// <summary><c>ping</c>: the tray's version.</summary>
    public string? Version { get; set; }

    public static ControlResponse Success(TaskLine? task = null, string? note = null) =>
        new() { Ok = true, Code = ExitCode.Ok, Task = task, Note = note };

    public static ControlResponse Failure(int code, string error, List<TaskLine>? matches = null) =>
        new() { Ok = false, Code = code, Error = error, Matches = matches };
}
