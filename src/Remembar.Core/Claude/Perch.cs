using System.Text.Json;
using System.Text.Json.Nodes;

namespace Remembar.Claude;

/// <summary>Where perch opens a session that isn't running (a running one is brought forward wherever it is).</summary>
public enum PerchTarget
{
    /// <summary>Perch's session window.</summary>
    Window,

    /// <summary>A new terminal, under perch's terminal choice and the account it remembers.</summary>
    Terminal,
}

/// <summary>What perch did with a request: its reply's <c>action</c>.</summary>
public enum PerchAction
{
    Focused,
    NoWindow,
    Opened,
    Terminal,
    Copied,
    Failed,

    /// <summary>Perch wasn't running: Remembar started it with the request on its command line, and gets no reply.</summary>
    Started,
}

/// <summary>Perch's answer, as Remembar reads it.</summary>
public sealed record PerchReply(bool Ok, string Message, PerchAction Action);

/// <summary>
/// The wire to perch's control pipe for "open this session" (perch's <c>docs/remembar-sessions-proposal.md</c>, built in
/// perch 0.6.27): the pipe's name, the request line, the reply, and finding <c>perch.exe</c> to start it when it isn't
/// running. Pure; the platform side connects and launches.
/// </summary>
public static class PerchProtocol
{
    /// <summary>The installed perch's pipe for this user, <c>perch-control-&lt;SID&gt;</c>, with the SID cut to the
    /// characters perch keeps. (A dev perch listens on its own name; Remembar talks to the installed one.)</summary>
    public static string PipeName(string userSid)
    {
        string clean = new(userSid.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(64).ToArray());
        return "perch-control-" + (clean.Length > 0 ? clean : "user");
    }

    /// <summary>The request line: resume <paramref name="sessionId"/> in <paramref name="cwd"/>, opening it at
    /// <paramref name="target"/> if it isn't running. No account: perch works that out itself.</summary>
    public static string Request(string cwd, string sessionId, PerchTarget target)
    {
        var o = new JsonObject { ["cwd"] = cwd, ["resume"] = sessionId };
        if (target == PerchTarget.Terminal) o["target"] = "terminal";
        return o.ToJsonString();
    }

    /// <summary>
    /// Reads perch's reply line. An <c>action</c> this build doesn't know, or none (a perch older than 0.6.27), reads as
    /// <see cref="PerchAction.Opened"/>, as perch asks; a line that isn't a reply at all is a failure.
    /// </summary>
    public static PerchReply ParseReply(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return new PerchReply(false, "Perch didn't answer.", PerchAction.Failed);
        try
        {
            if (JsonNode.Parse(line) is not JsonObject o) return new PerchReply(false, "Perch's answer wasn't readable.", PerchAction.Failed);
            bool ok = o["ok"] is JsonValue okv && okv.TryGetValue(out bool b) && b;
            string message = o["message"] is JsonValue mv && mv.TryGetValue(out string? m) ? m ?? "" : "";
            string? action = o["action"] is JsonValue av && av.TryGetValue(out string? a) ? a : null;
            PerchAction parsed = action switch
            {
                "focused" => PerchAction.Focused,
                "no-window" => PerchAction.NoWindow,
                "opened" => PerchAction.Opened,
                "terminal" => PerchAction.Terminal,
                "copied" => PerchAction.Copied,
                "failed" => PerchAction.Failed,
                _ => ok ? PerchAction.Opened : PerchAction.Failed,
            };
            return new PerchReply(ok, message, parsed);
        }
        catch (JsonException)
        {
            return new PerchReply(false, "Perch's answer wasn't readable.", PerchAction.Failed);
        }
    }

    /// <summary>The arguments that start perch on a request when it isn't running: <c>--resume &lt;id&gt; &lt;cwd&gt;</c>,
    /// plus <c>--terminal</c>. Each is its own argument (no shell), so the folder needs no quoting.</summary>
    public static IReadOnlyList<string> LaunchArgs(string cwd, string sessionId, PerchTarget target) =>
        target == PerchTarget.Terminal ? ["--resume", sessionId, "--terminal", cwd] : ["--resume", sessionId, cwd];

    /// <summary>
    /// <c>perch.exe</c>: the Velopack install under <paramref name="localAppData"/>, else <c>perch.exe</c> on PATH. Always
    /// the <c>.exe</c>, never a bare <c>perch</c>, which a shell resolves to perch's <c>perch.com</c> console shim.
    /// </summary>
    public static string? FindExe(string localAppData, string? pathVar, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        string installed = Path.Combine(localAppData, "Perch", "current", "perch.exe");
        if (exists(installed)) return installed;
        return ExecutableSearch.Find("perch.exe", pathVar, ".EXE", exists);
    }

    /// <summary>
    /// A short note for the session's row, or null for nothing to add: <see cref="PerchAction.NoWindow"/> is perch's to
    /// say (it shows its own notification), and a request perch refused because the folder is gone says so plainly.
    /// </summary>
    public static string? Note(PerchReply reply) => reply.Action switch
    {
        PerchAction.Focused => "Brought it forward.",
        PerchAction.NoWindow => null,
        PerchAction.Opened => "Opened in perch.",
        PerchAction.Terminal => "Perch is resuming it in a terminal.",
        PerchAction.Copied => "Perch couldn't open a terminal; the resume command is on your clipboard.",
        PerchAction.Started => "Asked perch to open it.",
        _ => string.IsNullOrWhiteSpace(reply.Message) ? "Perch couldn't open it." : reply.Message,
    };
}
