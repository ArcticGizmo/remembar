using System.Globalization;
using Remembar.Todos;

namespace Remembar.Claude;

/// <summary>How a Claude Code session reads in the UI and the CLI, and the link a found session becomes. Pure; the clock
/// and culture are parameters.</summary>
public static class SessionText
{
    /// <summary>The link to store for <paramref name="session"/>: its id, folder, account (null for the primary or when
    /// unknown), title, and the process it's in when running (so a later <c>/clear</c> can be followed).</summary>
    public static SessionLink ToLink(this ClaudeSessionInfo session) => new()
    {
        SessionId = session.SessionId,
        Cwd = session.Cwd,
        ConfigDir = session.ConfigDir is { IsPrimary: false } dir ? dir.Root : null,
        Title = session.Title,
        Pid = session.Running ? session.Pid : null,
        StartedAtMs = session.Running ? session.StartedAtMs : null,
    };

    /// <summary>"running now", "just now", "5 min ago", "3 h ago", "yesterday", "4 days ago", else the date.</summary>
    public static string When(bool running, DateTime lastUtc, DateTime nowUtc, CultureInfo culture)
    {
        if (running) return "running now";
        TimeSpan ago = nowUtc - lastUtc;
        if (ago < TimeSpan.FromMinutes(1)) return "just now";
        if (ago < TimeSpan.FromHours(1)) return $"{(int)ago.TotalMinutes} min ago";
        if (ago < TimeSpan.FromHours(24)) return $"{(int)ago.TotalHours} h ago";
        int days = (int)Math.Round(ago.TotalDays, MidpointRounding.AwayFromZero);
        if (days <= 1) return "yesterday";
        if (days < 7) return $"{days} days ago";
        string pattern = lastUtc.Year == nowUtc.Year ? "d MMM" : "d MMM yyyy";
        return lastUtc.ToLocalTime().ToString(pattern, culture);
    }

    /// <summary>The line under a session's name: its folder, its account when there's more than one, and when it ran.</summary>
    public static string Detail(ClaudeSessionInfo session, bool showAccount, DateTime nowUtc, CultureInfo culture)
    {
        var parts = new List<string>();
        if (Folder(session.Cwd) is { } folder) parts.Add(folder);
        if (showAccount) parts.Add(session.ConfigDir?.DisplayName ?? "account unknown");
        parts.Add(When(session.Running, session.LastActiveUtc, nowUtc, culture));
        return string.Join(" · ", parts);
    }

    /// <summary>The last part of a folder path, or null for none.</summary>
    public static string? Folder(string cwd) =>
        Path.GetFileName(cwd.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : null;

    /// <summary>
    /// The folders a new session could start in, for the Start dialog: <paramref name="preferred"/> first (the task's own
    /// sessions' folders), then every other folder sessions ran in, most recent first; each with the account last used
    /// there (null when none is known). Case-insensitive, trailing separators ignored.
    /// </summary>
    public static IReadOnlyList<(string Folder, ClaudeConfigDir? Account)> RecentFolders(
        IEnumerable<ClaudeSessionInfo> sessions, IEnumerable<string> preferred)
    {
        static string Key(string p) => p.TrimEnd('\\', '/');
        var latest = sessions.Where(s => !string.IsNullOrWhiteSpace(s.Cwd)).OrderByDescending(s => s.LastActiveUtc).ToList();
        ClaudeConfigDir? AccountFor(string folder) =>
            latest.FirstOrDefault(s => string.Equals(Key(s.Cwd), Key(folder), StringComparison.OrdinalIgnoreCase) && s.ConfigDir is not null)?.ConfigDir;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<(string, ClaudeConfigDir?)>();
        foreach (string folder in preferred.Concat(latest.Select(s => s.Cwd)))
        {
            if (string.IsNullOrWhiteSpace(folder) || !seen.Add(Key(folder))) continue;
            result.Add((Key(folder), AccountFor(folder)));
        }
        return result;
    }

    /// <summary>True when every word of <paramref name="query"/> is in the session's title, folder path, account or id
    /// (any case): the link picker's filter.</summary>
    public static bool Matches(ClaudeSessionInfo session, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        string haystack = string.Join(' ', session.Title, session.Cwd, session.ConfigDir?.DisplayName, session.SessionId);
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(w => haystack.Contains(w, StringComparison.OrdinalIgnoreCase));
    }
}
