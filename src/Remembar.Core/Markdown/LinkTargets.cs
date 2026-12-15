namespace Remembar.Markdown;

/// <summary>Where a link in a note goes.</summary>
public enum LinkKind
{
    /// <summary>Nowhere this app can open (a relative path, a made-up scheme).</summary>
    None,
    /// <summary>A web page or an email address: the browser or mail app opens it.</summary>
    Web,
    /// <summary>A file or folder on this PC or the network.</summary>
    Path,
}

/// <summary>
/// The links in notes: which are web addresses and which are paths, how far a bare one runs, and which files are shown
/// in Explorer rather than opened (a program or script is never run from a click in a note). Pure; the opening itself
/// is <see cref="Platform.ILinkOpener"/>.
/// </summary>
public static class LinkTargets
{
    private static readonly string[] WebSchemes = ["http://", "https://", "mailto:"];

    // Opening these would run something. Clicking one shows it in its folder instead.
    private static readonly HashSet<string> Runnable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".msi",
        ".msp", ".msix", ".appx", ".scr", ".lnk", ".reg", ".hta", ".cpl", ".jar", ".pif", ".application", ".appref-ms",
        ".url", ".scf", ".inf", ".sys", ".dll", ".gadget", ".msc", ".ws", ".sh",
    };

    /// <summary>What <paramref name="raw"/> points at, and the target to hand the OS: a web address (<c>www.</c> gets
    /// <c>https://</c>), or a path (a <c>file:</c> URI becomes its path; <c>%VAR%</c> is left for the opener to expand).</summary>
    public static (LinkKind Kind, string Target) Resolve(string? raw)
    {
        string s = (raw ?? "").Trim();
        if (s.Length > 1 && s[0] == '<' && s[^1] == '>') s = s[1..^1].Trim();
        if (s.Length == 0) return (LinkKind.None, "");
        if (LooksLikePath(s)) return (LinkKind.Path, s.Replace('/', '\\'));
        if (s.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(s, UriKind.Absolute, out Uri? file) && file.IsFile)
            return (LinkKind.Path, file.LocalPath);
        foreach (string scheme in WebSchemes)
            if (s.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) && s.Length > scheme.Length) return (LinkKind.Web, s);
        if (s.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && s.Length > 4 && !s.Contains(' ')) return (LinkKind.Web, "https://" + s);
        return (LinkKind.None, s);
    }

    /// <summary>An absolute Windows path: <c>C:\…</c> (or <c>C:/…</c>), <c>\\server\share…</c>, or one starting at an
    /// environment variable (<c>%USERPROFILE%\…</c>).</summary>
    public static bool LooksLikePath(string s) =>
        (s.Length >= 3 && char.IsAsciiLetter(s[0]) && s[1] == ':' && s[2] is '\\' or '/')
        || (s.Length >= 3 && s[0] == '\\' && s[1] == '\\' && s[2] != '\\' && !char.IsWhiteSpace(s[2]))
        || (s.Length >= 4 && s[0] == '%' && s.IndexOf('%', 1) is var end && end > 1 && end + 1 < s.Length && s[end + 1] is '\\' or '/');

    /// <summary>A file that a click should show in its folder rather than open, because opening it would run it.</summary>
    public static bool ShouldReveal(string path) => Runnable.Contains(System.IO.Path.GetExtension(path.TrimEnd('\\', '/')));

    /// <summary>
    /// How long the bare web address or path starting at <paramref name="i"/> is (0 when there isn't one): up to the next
    /// space, less trailing punctuation that belongs to the sentence ("see C:\notes\a.txt." ends at "txt").
    /// </summary>
    public static int BareLength(string s, int i, int to)
    {
        string rest = s[i..to];
        bool web = WebSchemes.Any(p => rest.StartsWith(p, StringComparison.OrdinalIgnoreCase) && rest.Length > p.Length && !char.IsWhiteSpace(rest[p.Length]))
                   || (rest.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && rest.Length > 4 && char.IsLetterOrDigit(rest[4]));
        if (!web && !LooksLikePath(rest)) return 0;
        int end = i;
        while (end < to && !char.IsWhiteSpace(s[end]) && s[end] is not '<' and not '>' and not '"' and not '|' && (web || s[end] is not '*' and not '?')) end++;
        // Trailing sentence punctuation isn't part of it; a ")" is, when it closes a "(" inside it (Wikipedia links).
        while (end > i)
        {
            char last = s[end - 1];
            if (last is '.' or ',' or ';' or ':' or '!' or '?' or '\'' or ']' or '*' or '_' or '~' or '`') { end--; continue; }
            if (last == ')' && s[i..end].Count(c => c == '(') < s[i..end].Count(c => c == ')')) { end--; continue; }
            break;
        }
        // "C:\" alone is a path; "https://" alone isn't anything.
        int len = end - i;
        string? scheme = WebSchemes.FirstOrDefault(p => rest.StartsWith(p, StringComparison.OrdinalIgnoreCase));
        return web && len <= (scheme?.Length ?? 4) ? 0 : len;
    }

    private static readonly string[] Chromium = ["chrome", "msedge", "brave", "vivaldi", "opera", "chromium", "thorium"];
    private static readonly string[] Gecko = ["firefox", "librewolf", "waterfox", "floorp", "zen"];

    /// <summary>The switch that asks <paramref name="browserExe"/> (the default browser's program) for a new window:
    /// <c>--new-window</c> for Chrome, Edge and their kin, <c>-new-window</c> for Firefox and its; null for one it
    /// doesn't know.</summary>
    public static string? NewWindowSwitch(string? browserExe)
    {
        string name = System.IO.Path.GetFileNameWithoutExtension((browserExe ?? "").Trim().Trim('"')).ToLowerInvariant();
        if (Chromium.Contains(name)) return "--new-window";
        if (Gecko.Contains(name)) return "-new-window";
        return null;
    }

    /// <summary>The markdown for a link to a file or folder dropped or pasted into a note: its name, linking to it
    /// (in angle brackets, so a path with spaces or brackets in it still works).</summary>
    public static string FileLink(string path)
    {
        string trimmed = path.TrimEnd('\\', '/');
        string name = System.IO.Path.GetFileName(trimmed);
        if (name.Length == 0) name = trimmed;
        name = name.Replace("[", "\\[").Replace("]", "\\]");
        return $"[{name}](<{path}>)";
    }
}
