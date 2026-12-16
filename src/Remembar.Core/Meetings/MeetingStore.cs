using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Remembar.Parsing;
using Remembar.Store;
using Remembar.Todos;

namespace Remembar.Meetings;

/// <summary>
/// A meeting's minutes: what it was, when, who came, and what was said. Its actions are tasks (<see
/// cref="TodoItem.MeetingId"/> points here, and <see cref="TodoItem.Owner"/> says whose), so they're due, remind you and
/// follow up like any task; most are someone else's, and stay off your own list.
/// </summary>
/// <remarks>The date and time are wall-clock local, like a task's due date; a meeting with no time is "some time that
/// day". Bookkeeping instants are UTC.</remarks>
public sealed class Meeting
{
    /// <summary>Stable 32-hex id.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("n");

    /// <summary>What it was. May be blank while it's being written (the list says "Untitled meeting").</summary>
    public string Title { get; set; } = "";

    public DateOnly Date { get; set; }

    /// <summary>When it started; null when only the day matters.</summary>
    public TimeOnly? Time { get; set; }

    /// <summary>Who was there, as typed, in the order added. Never blank or repeated (case ignored).</summary>
    public List<string> Attendees { get; set; } = [];

    /// <summary>The minutes, as markdown (the same editor as notes).</summary>
    public string Notes { get; set; } = "";

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>When anything about it last changed.</summary>
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>The local instant it starts (the day's start when it has no time), for ordering.</summary>
    public DateTime Start => Date.ToDateTime(Time ?? TimeOnly.MinValue);
}

/// <summary>
/// The meetings, persisted as <c>meetings.json</c> in the <see cref="StateDirectory"/>. Like <see cref="Notes.NoteStore"/>:
/// one shared instance per process, used on the UI thread; every mutation saves and raises <see cref="Changed"/>; a
/// file that won't parse is copied aside to <c>meetings.unreadable.json</c> before the list starts over.
/// </summary>
public sealed class MeetingStore
{
    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly List<Meeting> _meetings;

    private MeetingStore(string path, List<Meeting> meetings, TimeProvider clock)
    {
        _path = path;
        _meetings = meetings;
        _clock = clock;
    }

    /// <summary>Raised after any change has been saved.</summary>
    public event Action? Changed;

    /// <summary>Every meeting, in creation order.</summary>
    public IReadOnlyList<Meeting> All => _meetings;

    /// <summary>Every meeting, the latest first (by when it happens, then when it was written down).</summary>
    public IEnumerable<Meeting> Latest => MeetingText.Order(_meetings);

    public static string DefaultPath => StateDirectory.Combine("meetings.json");

    public static MeetingStore Load(TimeProvider? clock = null) => LoadFrom(DefaultPath, clock);

    public static MeetingStore LoadFrom(string path, TimeProvider? clock = null)
    {
        clock ??= TimeProvider.System;
        string? json = null;
        try
        {
            if (!File.Exists(path)) return new MeetingStore(path, [], clock);
            json = File.ReadAllText(path);
            List<Meeting> meetings = JsonSerializer.Deserialize(json, MeetingJsonContext.Default.MeetingFile)?.Meetings ?? [];
            foreach (Meeting m in meetings) Normalise(m);
            return new MeetingStore(path, meetings, clock);
        }
        catch (Exception ex)
        {
            Diagnostics.Swallowed(ex, "MeetingStore.Load");
            if (!string.IsNullOrWhiteSpace(json))
            {
                try { StateDirectory.WriteAtomic(UnreadableCopyPath(path), json); }
                catch (Exception copyEx) { Diagnostics.Swallowed(copyEx, "MeetingStore.Load.CopyUnreadable"); }
            }
            return new MeetingStore(path, [], clock);
        }
    }

    internal static string UnreadableCopyPath(string path) =>
        Path.Combine(Path.GetDirectoryName(path) ?? "", "meetings.unreadable.json");

    public Meeting? Get(string id) => _meetings.Find(m => m.Id == id);

    /// <summary>Adds a meeting on <paramref name="date"/> and saves. Returns it.</summary>
    public Meeting Add(string title, DateOnly date, TimeOnly? time = null)
    {
        DateTime now = _clock.GetUtcNow().UtcDateTime;
        var meeting = new Meeting { Title = (title ?? "").Trim(), Date = date, Time = time, CreatedUtc = now, UpdatedUtc = now };
        _meetings.Add(meeting);
        Commit();
        return meeting;
    }

    /// <summary>Applies <paramref name="edit"/>, tidies the result (a trimmed title, attendees trimmed and not repeated),
    /// stamps it and saves. False when there's no such meeting; true (and nothing saved) when nothing changed.</summary>
    public bool Update(string id, Action<Meeting> edit)
    {
        if (Get(id) is not { } meeting) return false;
        string before = Fingerprint(meeting);
        edit(meeting);
        Normalise(meeting);
        if (Fingerprint(meeting) == before) return true;
        meeting.UpdatedUtc = _clock.GetUtcNow().UtcDateTime;
        Commit();
        return true;
    }

    /// <summary>Adds someone to a meeting (trimmed; ignored when blank or already there, case ignored).</summary>
    public bool AddAttendee(string id, string name) => Update(id, m => m.Attendees.Add(name));

    public bool RemoveAttendee(string id, string name) =>
        Update(id, m => m.Attendees.RemoveAll(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase)));

    public bool Delete(string id)
    {
        if (_meetings.RemoveAll(m => m.Id == id) == 0) return false;
        Commit();
        return true;
    }

    /// <summary>
    /// Everyone who's been at a meeting, the most recently seen first (one spelling each: the latest), for suggesting as
    /// you type. <paramref name="except"/>'s own attendees are left out.
    /// </summary>
    public IReadOnlyList<string> KnownAttendees(Meeting? except = null)
    {
        var skip = new HashSet<string>(except?.Attendees ?? [], StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        foreach (Meeting m in Latest)
            foreach (string a in m.Attendees)
                if (!skip.Contains(a) && seen.Add(a)) names.Add(a);
        return names;
    }

    internal static void Normalise(Meeting m)
    {
        m.Title = (m.Title ?? "").Trim();
        m.Notes ??= "";
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        m.Attendees = (m.Attendees ?? []).Select(a => (a ?? "").Trim()).Where(a => a.Length > 0 && seen.Add(a)).ToList();
    }

    private static string Fingerprint(Meeting m)
    {
        var c = CultureInfo.InvariantCulture;
        return string.Join('\u0001', [m.Title, m.Date.DayNumber.ToString(c), m.Time?.Ticks.ToString(c) ?? "", m.Notes, .. m.Attendees]);
    }

    private void Commit()
    {
        Save();
        Changed?.Invoke();
    }

    private void Save()
    {
        try
        {
            var file = new MeetingFile { Version = MeetingFile.CurrentVersion, Meetings = _meetings };
            StateDirectory.WriteAtomic(_path, JsonSerializer.Serialize(file, MeetingJsonContext.Default.MeetingFile));
        }
        // Losing a write is better than crashing the tray; the log keeps the trace.
        catch (Exception ex) { Diagnostics.Swallowed(ex, "MeetingStore.Save"); }
    }
}

/// <summary>How meetings read in a list, and whether one matches a search. Pure.</summary>
public static partial class MeetingText
{
    /// <summary>What a meeting with no title is called in a list.</summary>
    public const string Untitled = "Untitled meeting";


    /// <summary>The latest first: by day, then time (on the same day an untimed one comes after the timed ones), then
    /// the most recently written down, then the id.</summary>
    public static IEnumerable<Meeting> Order(IEnumerable<Meeting> meetings) =>
        meetings.OrderByDescending(m => m.Date).ThenByDescending(m => m.Time ?? TimeOnly.MinValue)
                .ThenByDescending(m => m.CreatedUtc).ThenBy(m => m.Id, StringComparer.Ordinal);

    /// <summary>Its title, or <see cref="Untitled"/>.</summary>
    public static string Title(Meeting m) => string.IsNullOrWhiteSpace(m.Title) ? Untitled : m.Title;

    /// <summary>"Sam, Priya and Lee"; "Sam, Priya and 3 others" past <paramref name="max"/> names; empty for nobody.</summary>
    public static string People(IReadOnlyList<string> attendees, int max = 3)
    {
        if (attendees.Count == 0) return "";
        if (attendees.Count == 1) return attendees[0];
        if (attendees.Count <= max) return string.Join(", ", attendees.Take(attendees.Count - 1)) + " and " + attendees[^1];
        int rest = attendees.Count - (max - 1);
        return string.Join(", ", attendees.Take(max - 1)) + $" and {rest} others";
    }

    /// <summary>Every word of <paramref name="query"/> appears in the title, an attendee or the minutes, case ignored.
    /// An empty query matches all.</summary>
    public static bool Matches(Meeting m, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .All(word => m.Title.Contains(word, StringComparison.OrdinalIgnoreCase)
                              || m.Notes.Contains(word, StringComparison.OrdinalIgnoreCase)
                              || m.Attendees.Any(a => a.Contains(word, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Nothing worth keeping: no title, no attendees, no minutes and no actions. A new meeting left like this
    /// goes away on its own.</summary>
    public static bool IsBlank(Meeting m, bool hasActions) =>
        !hasActions && string.IsNullOrWhiteSpace(m.Title) && m.Attendees.Count == 0 && string.IsNullOrWhiteSpace(m.Notes);

    /// <summary>A meeting's actions: the tasks from it, open ones first, then by when they're due (the undated last), then
    /// the order they were noted.</summary>
    public static List<TodoItem> Actions(IEnumerable<TodoItem> tasks, string meetingId) =>
        tasks.Where(t => t.MeetingId == meetingId)
             .OrderBy(t => t.Completed)
             .ThenBy(t => t.DueDate is null)
             .ThenBy(t => t.DueDate ?? DateOnly.MinValue)
             .ThenBy(t => t.DueTime ?? TimeOnly.MinValue)
             .ThenBy(t => t.CreatedUtc)
             .ToList();

    /// <summary>
    /// An action as typed: whose it is, then what, then when, read like quick add, and when to follow it up: the last
    /// "nudge …", "follow up …" or "follow-up …" whose rest is only a date ("… friday, nudge wed"). It's someone's when it starts with
    /// <c>@name</c> (anyone; an attendee's spelling when it's one of them), or with an attendee's name and a colon
    /// ("Priya: check the numbers"); <c>@me</c> or "me:" make it yours. The due date is read from the rest by
    /// <see cref="DueParser"/> ("friday", "next tue 3pm").
    /// </summary>
    public static ParsedAction ParseAction(string typed, IReadOnlyList<string> attendees, DateTime nowLocal, CultureInfo culture)
    {
        string text = (typed ?? "").Trim();
        string? owner = null;
        if (text.StartsWith('@'))
        {
            // The longest attendee whose name follows the @ (names can have spaces), else the word after it.
            string after = text[1..];
            string? who = attendees.Concat([TaskViews.Me]).Where(a => StartsWithWord(after, a)).OrderByDescending(a => a.Length).FirstOrDefault();
            who ??= after.Split(' ', 2)[0].TrimEnd(':', ',');
            if (who.Length > 0)
            {
                text = after[Math.Min(after.Length, who.Length)..].TrimStart(':', ',', ' ');
                owner = Owner(who, attendees);
            }
        }
        else if (text.IndexOf(':') is var colon and > 0
                 && attendees.Concat([TaskViews.Me]).FirstOrDefault(a => string.Equals(a, text[..colon].Trim(), StringComparison.OrdinalIgnoreCase)) is { } named)
        {
            owner = Owner(named, attendees);
            text = text[(colon + 1)..].Trim();
        }

        ParsedDue? followUp = null;
        foreach (System.Text.RegularExpressions.Match marker in FollowUpMarker().Matches(text).Reverse())
        {
            string rest = text[(marker.Index + marker.Length)..].Trim();
            string before = text[..marker.Index].TrimEnd(' ', ',', ';', '-');
            if (before.Length == 0 || rest.Length == 0) continue;
            DueParse when = DueParser.Parse(rest, nowLocal, culture);
            if (when.Due is null || when.Title.Length > 0) continue; // "nudge Priya": words, not a date
            followUp = when.Due;
            text = before;
            break;
        }

        DueParse parse = DueParser.Parse(text, nowLocal, culture);
        string words = parse.Title.Length > 0 ? parse.Title : text;
        // "@me write it up" reads "Write it up": the name came first, so the words start the sentence now.
        if (owner is not null && words.Length > 0) words = char.ToUpper(words[0], culture) + words[1..];
        return new ParsedAction(words, owner, parse.Due, followUp);
    }

    // An attendee's own spelling, "Me" for me, else the name as typed.
    private static string Owner(string name, IReadOnlyList<string> attendees) =>
        string.Equals(name, TaskViews.Me, StringComparison.OrdinalIgnoreCase) ? TaskViews.Me
            : attendees.FirstOrDefault(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase)) ?? name;

    [System.Text.RegularExpressions.GeneratedRegex(@"\b(?:nudge|follow[ -]?up)(?:\s+(?:on|by))?(?=\s)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex FollowUpMarker();

    private static bool StartsWithWord(string text, string word) =>
        text.StartsWith(word, StringComparison.OrdinalIgnoreCase) && (text.Length == word.Length || !char.IsLetterOrDigit(text[word.Length]));
}

/// <summary>An action as typed, read: its words, whose it is (null for nobody), when it's due and when to follow up.</summary>
public sealed record ParsedAction(string Text, string? Owner, ParsedDue? Due, ParsedDue? FollowUp = null);

/// <summary>The on-disk shape of <c>meetings.json</c>.</summary>
public sealed class MeetingFile
{
    public const int CurrentVersion = 1;
    public int Version { get; set; } = CurrentVersion;
    public List<Meeting> Meetings { get; set; } = [];
}

/// <summary>Source-generated JSON (trim/AOT-safe).</summary>
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(MeetingFile))]
internal sealed partial class MeetingJsonContext : JsonSerializerContext;
