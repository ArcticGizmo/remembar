using System.Text;

namespace Remembar.Claude;

/// <summary>
/// The command lines that resume or start a Claude Code session in a terminal, ported from perch's <c>ClaudeCli</c> (and
/// its security review, CP7 and CP13). Pure: the paths are parameters. Every piece that reaches a command line is either
/// a checked token (the session id), a path refused when it holds anything a shell would read into, or a prompt cut down
/// to characters nothing interprets.
/// </summary>
public static class ClaudeCommand
{
    /// <summary>The arguments that resume <paramref name="sessionId"/>; null for an id that isn't a plain token.</summary>
    public static string? ResumeArgs(string sessionId) =>
        ClaudeSessionReader.IsValidId(sessionId) ? $"--resume {sessionId}" : null;

    /// <summary>The arguments that start a session under an id chosen up front, so it can be linked before it runs.</summary>
    public static string? StartArgs(string sessionId) =>
        ClaudeSessionReader.IsValidId(sessionId) ? $"--session-id {sessionId}" : null;

    /// <summary>True for an opening prompt that can ride a cmd or Windows Terminal command line as one quoted argument:
    /// letters, digits, spaces and <c>. , - _ / \ : ( ) ' ? !</c>, not ending in <c>\</c> (it would escape the closing
    /// quote). No <c>"</c> or <c>%</c> (cmd reads both inside quotes) and no <c>;</c> (Windows Terminal splits on it).</summary>
    public static bool IsSafePrompt(string? s) =>
        s is { Length: > 0 } && !s.EndsWith('\\') && s.All(IsSafeChar);

    private static bool IsSafeChar(char c) =>
        char.IsLetterOrDigit(c) || c is ' ' or '.' or ',' or '-' or '_' or '/' or '\\' or ':' or '(' or ')' or '\'' or '?' or '!';

    /// <summary>The most a prompt carries; the task's title and the start of its notes, not an essay.</summary>
    public const int MaxPrompt = 600;

    /// <summary><paramref name="text"/> made <see cref="IsSafePrompt"/>: line breaks become full stops, any other character outside the safe set a space, runs of spaces one, and it's cut to <see cref="MaxPrompt"/>. Null
    /// when nothing is left.</summary>
    public static string? SafePrompt(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var sb = new StringBuilder(text.Length);
        foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            if (sb.Length > 0) sb.Append(sb[^1] is '.' or '?' or '!' or ':' ? " " : ". ");
            foreach (char c in trimmed) sb.Append(IsSafeChar(c) ? c : ' ');
        }
        string s = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (s.Length > MaxPrompt) s = s[..MaxPrompt].TrimEnd();
        s = s.TrimEnd('\\', ' ');
        return s.Length == 0 ? null : s;
    }

    /// <summary>The prompt a new session starts with: the task's title, then its notes.</summary>
    public static string? SeedPrompt(string title, string notes) =>
        string.IsNullOrWhiteSpace(notes) ? title.Trim() : $"{title.Trim()}\n{notes.Trim()}";

    /// <summary>
    /// The <c>cmd /k</c> line that runs <c>claude &lt;args&gt;</c>, under <paramref name="configDir"/> as
    /// <c>CLAUDE_CONFIG_DIR</c> when given, with <paramref name="prompt"/> as one quoted argument. The variable travels on
    /// the command line (a Windows Terminal tab takes the running terminal's environment, not ours) as
    /// <c>set VAR=value&amp;&amp;</c>, unquoted with no space before <c>&amp;&amp;</c>: Windows Terminal re-tokenises the line and
    /// would leave <c>set "VAR=value" &amp;&amp;</c> storing a trailing space. Null when the config dir holds a character cmd
    /// would read into or wt would split on, or the prompt isn't safe: better no launch than one under the wrong account.
    /// </summary>
    public static string? WindowsCmdLine(string claudePath, string args, string? configDir, string? prompt = null)
    {
        string run = $"{QuoteIfSpaced(claudePath)} {args}";
        if (prompt is not null)
        {
            if (!IsSafePrompt(prompt)) return null;
            // A quoted claude path and a quoted prompt on a line that starts with a quote: cmd /k strips the first and
            // last quote and mangles both. Rare (a space in the install path), so refuse.
            if (string.IsNullOrEmpty(configDir) && claudePath.Contains(' ')) return null;
            run += $" \"{prompt}\"";
        }
        if (string.IsNullOrEmpty(configDir)) return run;
        return configDir.IndexOfAny(['%', '"', ';', '&', '|', '<', '>', '^']) >= 0 ? null : $"set CLAUDE_CONFIG_DIR={configDir}&& {run}";
    }

    /// <summary>Windows Terminal's quoted <c>-d</c> value: a trailing backslash would escape the closing quote, so it
    /// gets a harmless <c>.</c>; wt splits at every <c>;</c>, even inside quotes, so each is escaped.</summary>
    public static string WindowsTerminalStartDir(string cwd)
    {
        string dir = cwd.EndsWith('\\') ? cwd + "." : cwd;
        return "\"" + dir.Replace(";", "\\;") + "\"";
    }

    /// <summary>What to paste into a terminal yourself when a launch can't be made: change to the folder, pick the
    /// account, run claude.</summary>
    public static string CopyText(string cwd, string args, string? configDir, string? prompt = null)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(cwd)) parts.Add($"cd /d \"{cwd}\"");
        if (!string.IsNullOrEmpty(configDir)) parts.Add($"set \"CLAUDE_CONFIG_DIR={configDir}\"");
        parts.Add(prompt is null ? $"claude {args}" : $"claude {args} \"{prompt}\"");
        return string.Join(" && ", parts);
    }

    private static string QuoteIfSpaced(string path) => path.Contains(' ') ? $"\"{path}\"" : path;
}

/// <summary>
/// Finds a command (<c>claude</c>, <c>wt</c>) on PATH as an absolute path, <b>never in the current directory</b>
/// (perch's <c>ExecutableResolver</c>, CP7). Every Windows way of starting a bare name looks in a working directory first,
/// and a terminal for a session opens in a repo Remembar didn't write, so a <c>claude.cmd</c> committed there would run
/// instead of the real one. Relative PATH entries are skipped for the same reason.
/// </summary>
public static class ExecutableSearch
{
    /// <summary>The first <paramref name="name"/> on <paramref name="pathVar"/>, trying each <paramref name="pathExt"/>
    /// extension (never the bare name: npm puts an extensionless sh script beside every <c>.cmd</c> shim).</summary>
    public static string? Find(string name, string? pathVar, string? pathExt, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['/', '\\']) >= 0 || string.IsNullOrEmpty(pathVar)) return null;
        string[] exts = (string.IsNullOrWhiteSpace(pathExt) ? ".COM;.EXE;.BAT;.CMD" : pathExt)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string own = Path.GetExtension(name);
        string[] candidates = own.Length > 0 && exts.Contains(own, StringComparer.OrdinalIgnoreCase)
            ? [name]
            : exts.Select(e => name + e.ToLowerInvariant()).ToArray();
        foreach (string raw in pathVar.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string dir = Environment.ExpandEnvironmentVariables(raw.Trim('"'));
            if (!Path.IsPathFullyQualified(dir)) continue;
            foreach (string c in candidates)
            {
                string full = Path.Combine(dir, c);
                if (exists(full)) return full;
            }
        }
        return null;
    }

    /// <summary><see cref="Find(string,string?,string?,Func{string,bool}?)"/> over this process's PATH and PATHEXT.</summary>
    public static string? Find(string name) =>
        Find(name, Environment.GetEnvironmentVariable("PATH"), Environment.GetEnvironmentVariable("PATHEXT"));
}
