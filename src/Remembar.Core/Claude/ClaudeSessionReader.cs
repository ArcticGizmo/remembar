using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Remembar.Platform;
using Remembar.Todos;

namespace Remembar.Claude;

/// <summary>A Claude Code session as found on disk.</summary>
/// <param name="ConfigDir">The account it belongs to, or null when that can't be settled (never assumed to be the primary).</param>
/// <param name="Pid">Its process while running, with that process's start (Unix ms, as Claude records it).</param>
/// <param name="TranscriptPath">Its <c>.jsonl</c>, when there is one yet.</param>
public sealed record ClaudeSessionInfo(
    string SessionId,
    string Cwd,
    string? Title,
    ClaudeConfigDir? ConfigDir,
    bool Running,
    int? Pid,
    long? StartedAtMs,
    DateTime LastActiveUtc,
    string? TranscriptPath)
{
    /// <summary>Its title, else its folder's name.</summary>
    public string DisplayName => !string.IsNullOrWhiteSpace(Title) ? Title!
        : Path.GetFileName(Cwd.TrimEnd('\\', '/')) is { Length: > 0 } folder ? folder : SessionId;
}

/// <summary>What a link resolves to now. <paramref name="ReboundFrom"/> is set when a <c>/clear</c> moved the session on
/// to a new id: the caller should <see cref="TodoStore.RebindSession"/> the link.</summary>
public sealed record SessionLookup(ClaudeSessionInfo? Session, string? ReboundFrom = null);

/// <summary>
/// Reads Claude Code's sessions across the config dirs in a <see cref="ClaudeConfigSet"/>: the running ones from each
/// <c>sessions/&lt;pid&gt;.json</c> registry, the rest from the transcripts under <c>projects/</c>. Every folder linked
/// into several accounts is read once. Every read is best-effort: one unreadable file or dir drops out, it doesn't sink
/// the list. Touches the disk, so call it off the UI thread.
/// </summary>
/// <remarks>
/// <para><b>Running</b> means a registry file names the session and its process is alive, started when the file says
/// (a recycled pid is somebody else).</para>
/// <para><b>The account</b> is the dir whose <c>sessions/</c> holds the registry file, else whose <c>projects/</c> holds
/// the transcript. When that folder is shared by several accounts, the <c>&lt;id&gt;.configdir</c> marker perch's hook
/// writes settles it (only while the session runs), then perch's record of where each session ran
/// (<paramref name="knownAccounts"/>, <see cref="PerchClaudeConfig.Accounts"/>); failing both it's unknown.</para>
/// <para><b>A <c>/clear</c></b> keeps the process and gives it a new session id; nothing on disk links the two. A link
/// remembers the process it was last seen in (<see cref="SessionLink.Pid"/>), so a running session in that same process
/// under another id is the one it became (<see cref="Find"/>).</para>
/// </remarks>
public sealed class ClaudeSessionReader(ClaudeConfigSet set, IProcessProbe probe,
    IReadOnlyDictionary<string, string>? knownAccounts = null)
{
    private const int HeadLines = 64;
    private const int TailBytes = 128 * 1024;

    private static readonly Regex IdPattern = new("^[A-Za-z0-9_-]{8,}$", RegexOptions.Compiled);

    /// <summary>True for a session id safe to put on a command line or in a path: letters, digits, <c>-</c> and
    /// <c>_</c>, at least 8 of them.</summary>
    public static bool IsValidId(string? id) => id is not null && IdPattern.IsMatch(id);

    /// <summary>Claude Code's project-folder name for a working directory: every character that isn't an ASCII letter
    /// or digit becomes <c>-</c> (<c>C:\a\b.c</c> → <c>C--a-b-c</c>).</summary>
    public static string EncodeProjectDir(string cwd) =>
        string.Create(cwd.Length, cwd, static (span, s) =>
        {
            for (int i = 0; i < s.Length; i++) span[i] = char.IsAsciiLetterOrDigit(s[i]) ? s[i] : '-';
        });

    /// <summary>The running sessions, most recently active first.</summary>
    public IReadOnlyList<ClaudeSessionInfo> Running() =>
        ReadRegistry().Where(r => r.Running).Select(r => r.Info).OrderByDescending(s => s.LastActiveUtc).ToList();

    /// <summary>The running sessions, then up to <paramref name="recent"/> others newest first: what "Link a session"
    /// offers.</summary>
    public IReadOnlyList<ClaudeSessionInfo> List(int recent = 50)
    {
        IReadOnlyList<ClaudeSessionInfo> running = Running();
        var runningIds = running.Select(s => s.SessionId).ToHashSet(StringComparer.Ordinal);
        var others = Transcripts()
            .Where(t => !runningIds.Contains(t.SessionId))
            .OrderByDescending(t => t.LastWriteUtc)
            .Take(Math.Max(0, recent))
            .Select(t => FromTranscript(t, running: false))
            .ToList();
        return [.. running, .. others];
    }

    /// <summary>What <paramref name="link"/> is now: its session running, the session a <c>/clear</c> turned it into, or
    /// its transcript. A session with neither a registry file nor a transcript resolves to null.</summary>
    public SessionLookup Find(SessionLink link)
    {
        if (!IsValidId(link.SessionId)) return new SessionLookup(null);
        List<RegistryEntry> registry = ReadRegistry();
        if (registry.FirstOrDefault(r => r.Running && r.Info.SessionId == link.SessionId) is { } running)
            return new SessionLookup(running.Info);
        if (link.Pid is { } pid && link.StartedAtMs is { } started
            && registry.FirstOrDefault(r => r.Running && r.Info.Pid == pid && r.Info.StartedAtMs == started) is { } successor)
            return new SessionLookup(successor.Info, ReboundFrom: link.SessionId);
        return new SessionLookup(FindTranscript(link.SessionId, link.Cwd) is { } t ? FromTranscript(t, running: false) : null);
    }

    // ── The registry ─────────────────────────────────────────────────────────────────────────────────────

    private sealed record RegistryEntry(ClaudeSessionInfo Info, bool Running);

    private List<RegistryEntry> ReadRegistry()
    {
        var entries = new List<RegistryEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string folder, IReadOnlyList<ClaudeConfigDir> owners) in set.Distinct(d => d.SessionsDir))
        {
            foreach (string file in Files(folder, "*.json"))
            {
                if (ParseRegistry(file, folder, owners) is not { } entry || !seen.Add(entry.Info.SessionId)) continue;
                entries.Add(entry);
            }
        }
        return entries;
    }

    private RegistryEntry? ParseRegistry(string file, string folder, IReadOnlyList<ClaudeConfigDir> owners)
    {
        string? text = ReadText(file);
        if (text is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string? id = Str(root, "sessionId");
            if (!IsValidId(id) || Int(root, "pid") is not { } pid) return null;
            string cwd = Str(root, "cwd") ?? "";
            long? started = Long(root, "startedAt");
            long? updated = Long(root, "updatedAt");
            bool alive = probe.IsAlive((int)pid, started is { } s ? DateTimeOffset.FromUnixTimeMilliseconds(s).UtcDateTime : null);

            TranscriptFile? transcript = FindTranscript(id!, cwd);
            ClaudeConfigDir? account = owners.Count == 1 ? owners[0]
                : set.ForRoot(ReadMarker(Path.Combine(folder, id + ".configdir"))) ?? Known(id!);
            DateTime last = Max(updated is { } u ? DateTimeOffset.FromUnixTimeMilliseconds(u).UtcDateTime : DateTime.MinValue,
                transcript?.LastWriteUtc ?? DateTime.MinValue);
            string? title = (transcript is null ? null : ReadTitle(transcript.Path)) ?? Blank(Str(root, "name"));
            var info = new ClaudeSessionInfo(id!, cwd, title, account, alive, (int)pid, started, last, transcript?.Path);
            return new RegistryEntry(info, alive);
        }
        catch (JsonException)
        {
            return null; // caught mid-rewrite (a /clear rewrites it): the next read has it
        }
    }

    // ── Transcripts ──────────────────────────────────────────────────────────────────────────────────────

    private sealed record TranscriptFile(string SessionId, string Path, DateTime LastWriteUtc, IReadOnlyList<ClaudeConfigDir> Owners);

    private IEnumerable<TranscriptFile> Transcripts()
    {
        foreach ((string folder, IReadOnlyList<ClaudeConfigDir> owners) in set.Distinct(d => d.ProjectsDir))
        {
            foreach (string project in Directories(folder))
            {
                foreach (string file in Files(project, "*.jsonl"))
                {
                    string id = Path.GetFileNameWithoutExtension(file);
                    if (!IsValidId(id) || LastWrite(file) is not { } at) continue;
                    yield return new TranscriptFile(id, file, at, owners);
                }
            }
        }
    }

    // The cwd-encoded folder in each projects tree first (one stat each), then a scan of every project folder.
    private TranscriptFile? FindTranscript(string sessionId, string cwd)
    {
        var groups = set.Distinct(d => d.ProjectsDir);
        if (!string.IsNullOrEmpty(cwd))
        {
            string slug = EncodeProjectDir(cwd);
            foreach ((string folder, IReadOnlyList<ClaudeConfigDir> owners) in groups)
            {
                string direct = Path.Combine(folder, slug, sessionId + ".jsonl");
                if (LastWrite(direct) is { } at) return new TranscriptFile(sessionId, direct, at, owners);
            }
        }
        foreach ((string folder, IReadOnlyList<ClaudeConfigDir> owners) in groups)
        {
            foreach (string project in Directories(folder))
            {
                string candidate = Path.Combine(project, sessionId + ".jsonl");
                if (LastWrite(candidate) is { } at) return new TranscriptFile(sessionId, candidate, at, owners);
            }
        }
        return null;
    }

    private ClaudeSessionInfo FromTranscript(TranscriptFile t, bool running)
    {
        ClaudeConfigDir? account = t.Owners.Count == 1 ? t.Owners[0] : MarkedAccount(t.SessionId) ?? Known(t.SessionId);
        return new ClaudeSessionInfo(t.SessionId, ReadCwd(t.Path) ?? "", ReadTitle(t.Path), account, running, null, null,
            t.LastWriteUtc, t.Path);
    }

    private ClaudeConfigDir? Known(string sessionId) =>
        knownAccounts is not null && knownAccounts.TryGetValue(sessionId, out string? root) ? set.ForRoot(root) : null;

    // A shared projects/ can't say whose a transcript is; the hook's marker, in whichever sessions/ it went to, can.
    private ClaudeConfigDir? MarkedAccount(string sessionId)
    {
        foreach ((string folder, _) in set.Distinct(d => d.SessionsDir))
            if (set.ForRoot(ReadMarker(Path.Combine(folder, sessionId + ".configdir"))) is { } dir) return dir;
        return null;
    }

    /// <summary>The working directory from the transcript's first records that carry one.</summary>
    internal static string? ReadCwd(string path)
    {
        try
        {
            using var reader = new StreamReader(OpenShared(path));
            for (int i = 0; i < HeadLines && reader.ReadLine() is { } line; i++)
            {
                if (!line.Contains("\"cwd\"", StringComparison.Ordinal)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object && Blank(Str(doc.RootElement, "cwd")) is { } cwd) return cwd;
                }
                catch (JsonException) { /* a partial line: try the next */ }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Swallowed(ex, "ClaudeSessionReader.ReadCwd");
        }
        return null;
    }

    /// <summary>The latest <c>/rename</c> (a <c>custom-title</c> record) in the transcript's tail, where it almost always
    /// is; null when it was never renamed. Claude's automatic <c>ai-title</c> is ignored, as perch does.</summary>
    internal static string? ReadTitle(string path)
    {
        try
        {
            using FileStream fs = OpenShared(path);
            long start = Math.Max(0, fs.Length - TailBytes);
            fs.Seek(start, SeekOrigin.Begin);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            if (start > 0) reader.ReadLine(); // the first line is probably cut
            string? title = null;
            while (reader.ReadLine() is { } line)
            {
                if (!line.Contains("custom-title", StringComparison.Ordinal)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    JsonElement r = doc.RootElement;
                    if (r.ValueKind == JsonValueKind.Object && Str(r, "type") == "custom-title") title = Blank(Str(r, "customTitle")) ?? title;
                }
                catch (JsonException) { /* a partial line */ }
            }
            return title;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Swallowed(ex, "ClaudeSessionReader.ReadTitle");
            return null;
        }
    }

    // ── Small, safe file reads ───────────────────────────────────────────────────────────────────────────

    private static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static string? ReadText(string path)
    {
        try
        {
            using var reader = new StreamReader(OpenShared(path));
            return reader.ReadToEnd();
        }
        catch (FileNotFoundException) { return null; } // the session ended between listing and reading
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Swallowed(ex, "ClaudeSessionReader.ReadText");
            return null;
        }
    }

    private static string? ReadMarker(string path) =>
        File.Exists(path) ? Blank(ReadText(path)?.Trim()) : null;

    private static IEnumerable<string> Files(string dir, string pattern)
    {
        if (!Directory.Exists(dir)) return [];
        try { return Directory.GetFiles(dir, pattern); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Swallowed(ex, "ClaudeSessionReader.Files");
            return [];
        }
    }

    private static IEnumerable<string> Directories(string dir)
    {
        if (!Directory.Exists(dir)) return [];
        try { return Directory.GetDirectories(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Swallowed(ex, "ClaudeSessionReader.Directories");
            return [];
        }
    }

    private static DateTime? LastWrite(string file)
    {
        try { return File.Exists(file) ? File.GetLastWriteTimeUtc(file) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Swallowed(ex, "ClaudeSessionReader.LastWrite");
            return null;
        }
    }

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Long(JsonElement o, string name) =>
        o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : null;

    private static long? Int(JsonElement o, string name) =>
        Long(o, name) is { } n && n is > 0 and <= int.MaxValue ? n : null;

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
}
