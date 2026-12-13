namespace Remembar.Claude;

/// <summary>One Claude Code config dir (an account): its root, and the root with links resolved, which is how two
/// spellings of one folder are told to be the same. <paramref name="Label"/> is the user's name for it, if any.</summary>
public sealed record ClaudeConfigDir(string Root, string RealRoot, bool IsPrimary, string? Label = null)
{
    /// <summary>What to call it: its label, else "Primary" or its folder's name.</summary>
    public string DisplayName => !string.IsNullOrWhiteSpace(Label) ? Label!
        : IsPrimary ? "Primary"
        : Path.GetFileName(Root) is { Length: > 0 } name ? name : Root;

    /// <summary><c>sessions/</c>: the live registry, one <c>&lt;pid&gt;.json</c> per running session, plus the
    /// <c>&lt;id&gt;.configdir</c> markers perch's hook writes.</summary>
    public string SessionsDir => Path.Combine(Root, "sessions");

    /// <summary><c>projects/</c>: transcripts, <c>projects/&lt;cwd-slug&gt;/&lt;id&gt;.jsonl</c>.</summary>
    public string ProjectsDir => Path.Combine(Root, "projects");
}

/// <summary>
/// The Claude Code config dirs Remembar looks in, primary first (perch's config-dir rules,
/// <c>perch/docs/config-dir-plan.md</c>). The primary is <c>CLAUDE_CONFIG_DIR</c> when that's set, which pins the set to
/// it alone (as Claude Code itself would see things); otherwise <c>~/.claude</c> plus the folders declared in Settings.
/// Membership is never guessed from a folder layout. Two roots that resolve to the same real folder are one dir.
/// </summary>
public sealed class ClaudeConfigSet
{
    private readonly Func<string, string> _resolveReal;

    public IReadOnlyList<ClaudeConfigDir> All { get; }

    public ClaudeConfigDir Primary => All[0];

    /// <summary>True when <c>CLAUDE_CONFIG_DIR</c> chose the primary, so declared dirs were left out.</summary>
    public bool IsPinned { get; }

    private ClaudeConfigSet(IReadOnlyList<ClaudeConfigDir> all, bool pinned, Func<string, string> resolveReal)
    {
        All = all;
        IsPinned = pinned;
        _resolveReal = resolveReal;
    }

    /// <param name="envConfigDir">The <c>CLAUDE_CONFIG_DIR</c> value, or null.</param>
    /// <param name="home">The user profile folder.</param>
    /// <param name="declared">Folders the user added in Settings.</param>
    /// <param name="labels">The user's names for dirs, keyed by real path.</param>
    /// <param name="resolveReal">Follows links to the real folder (the test seam; <see cref="ResolveRealPath"/> by default).</param>
    public static ClaudeConfigSet Build(string? envConfigDir, string home, IEnumerable<string> declared,
        Func<string, string>? resolveReal = null, IEnumerable<ConfigDirLabel>? labels = null)
    {
        resolveReal ??= ResolveRealPath;
        var named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (ConfigDirLabel l in labels ?? [])
            if (!string.IsNullOrWhiteSpace(l.Path) && !string.IsNullOrWhiteSpace(l.Label)) named[Clean(resolveReal(Clean(l.Path)))] = l.Label.Trim();
        ClaudeConfigDir Dir(string root, bool primary)
        {
            string real = Clean(resolveReal(root));
            return new ClaudeConfigDir(root, real, primary, named.GetValueOrDefault(real));
        }

        bool pinned = !string.IsNullOrWhiteSpace(envConfigDir);
        var all = new List<ClaudeConfigDir> { Dir(Clean(pinned ? envConfigDir! : Path.Combine(home, ".claude")), true) };
        if (!pinned)
        {
            foreach (string root in declared.Where(d => !string.IsNullOrWhiteSpace(d)).Select(Clean))
            {
                ClaudeConfigDir dir = Dir(root, false);
                if (all.Any(d => Same(d.RealRoot, dir.RealRoot))) continue;
                all.Add(dir);
            }
        }
        return new ClaudeConfigSet(all, pinned, resolveReal);
    }

    /// <summary><paramref name="path"/> tidied (full, no trailing separator) and with links resolved: the key a label is
    /// stored under.</summary>
    public string RealKey(string path) => Real(Clean(path));

    /// <summary>The real folder behind <paramref name="path"/>, following symlinks and junctions; the path itself when
    /// it isn't a link or can't be read.</summary>
    public static string ResolveRealPath(string path)
    {
        try
        {
            return Directory.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return path; // not there, or not ours to read: as written
        }
    }

    /// <summary>A path with links resolved, for comparing.</summary>
    public string Real(string path) => Clean(_resolveReal(path));

    /// <summary>The dir whose root is <paramref name="root"/> (compared by real path), or null. Never the primary by
    /// default: an unknown root is unknown.</summary>
    public ClaudeConfigDir? ForRoot(string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return null;
        string real = Real(Clean(root));
        return All.FirstOrDefault(d => Same(d.RealRoot, real));
    }

    /// <summary>Dirs grouped by the real folder <paramref name="select"/> picks (<c>sessions/</c> or <c>projects/</c>), so
    /// a folder linked into several accounts is read once. Each group lists its owners in set order.</summary>
    internal IReadOnlyList<(string Folder, IReadOnlyList<ClaudeConfigDir> Owners)> Distinct(Func<ClaudeConfigDir, string> select)
    {
        var groups = new List<(string Folder, string Real, List<ClaudeConfigDir> Owners)>();
        foreach (ClaudeConfigDir dir in All)
        {
            string folder = select(dir), real = Real(folder);
            int i = groups.FindIndex(g => Same(g.Real, real));
            if (i >= 0) groups[i].Owners.Add(dir);
            else groups.Add((folder, real, [dir]));
        }
        return groups.Select(g => (g.Folder, (IReadOnlyList<ClaudeConfigDir>)g.Owners)).ToList();
    }

    internal static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string Clean(string path)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim().Trim('"'))); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.Trim();
        }
    }
}
