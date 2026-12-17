using System.Globalization;
using Remembar.Parsing;
using Remembar.Reminders;

namespace Remembar.Todos;

/// <summary>
/// One entry in a task's history: what changed, when, from what to what. Values are stored raw (ISO dates, stage
/// words, minute lists) so the wording can follow the locale and improve without rewriting old entries; see
/// <see cref="TaskHistory.Describe"/>.
/// </summary>
public sealed class TaskEvent
{
    public DateTime AtUtc { get; set; }

    /// <summary>One of the <see cref="TaskHistory"/> kind names.</summary>
    public string Kind { get; set; } = "";

    /// <summary>For a flag event, the flag as it reads ("Waiting on Sam"); otherwise null.</summary>
    public string? Subject { get; set; }

    public string? From { get; set; }
    public string? To { get; set; }

    public TaskEvent Clone() => new() { AtUtc = AtUtc, Kind = Kind, Subject = Subject, From = From, To = To };
}

/// <summary>
/// A task's audit trail: worked out by comparing it before and after each change (<see cref="Diff"/>), so every
/// path that edits a task (the editor, the board, a toast's button, the CLI) is recorded the same way, by the store.
/// Pure and tested.
/// </summary>
public static class TaskHistory
{
    public const string Created = "created";
    public const string Title = "title";
    public const string Notes = "notes";
    public const string Due = "due";
    public const string Stage = "stage";
    public const string Reminders = "reminders";
    public const string Snoozed = "snoozed";
    public const string FlagAdded = "flag-added";
    public const string FlagRemoved = "flag-removed";
    public const string FlagChanged = "flag-changed";
    public const string FlagRevisit = "flag-revisit";
    public const string SessionLinked = "session-linked";
    public const string SessionUnlinked = "session-unlinked";
    public const string Ticked = "ticked";
    public const string Unticked = "unticked";
    public const string Owners = "owners";
    public const string FollowUp = "follow-up";

    /// <summary>Notes edited again within this long of the last edit fold into that entry (they save as you type).</summary>
    public static readonly TimeSpan NotesRun = TimeSpan.FromMinutes(10);

    /// <summary>The most entries a task keeps; the oldest go first.</summary>
    public const int Limit = 200;

    /// <summary>What changed between <paramref name="before"/> and <paramref name="after"/>, stamped
    /// <paramref name="nowUtc"/>. Bookkeeping (fired reminders, timestamps, the history itself) isn't an edit.</summary>
    public static List<TaskEvent> Diff(TodoItem before, TodoItem after, DateTime nowUtc)
    {
        var events = new List<TaskEvent>();
        void Add(string kind, string? from, string? to, string? subject = null) =>
            events.Add(new TaskEvent { AtUtc = nowUtc, Kind = kind, From = from, To = to, Subject = subject });

        if (before.Title != after.Title) Add(Title, before.Title, after.Title);
        if (before.Notes != after.Notes)
        {
            // Ticking a box in the notes' checklist says which; any other change is "Notes edited".
            if (Remembar.Markdown.MdChecklist.Toggles(before.Notes, after.Notes) is { } ticks)
                foreach ((string text, bool ticked) in ticks) Add(ticked ? Ticked : Unticked, null, null, text);
            else Add(Notes, null, null);
        }
        if (DueValue(before.DueDate, before.DueTime) is var d0 && DueValue(after.DueDate, after.DueTime) is var d1 && d0 != d1) Add(Due, d0, d1);
        if (before.Stage != after.Stage) Add(Stage, StageWord(before.Stage), StageWord(after.Stage));
        if (OwnersValue(before.Owners) is var o0 && OwnersValue(after.Owners) is var o1 && o0 != o1) Add(Owners, o0, o1);
        if (DueValue(before.FollowUpDate, before.FollowUpTime) is var f0 && DueValue(after.FollowUpDate, after.FollowUpTime) is var f1 && f0 != f1)
            Add(FollowUp, f0, f1);
        if (MinutesValue(before.ReminderMinutes) is var r0 && MinutesValue(after.ReminderMinutes) is var r1 && r0 != r1) Add(Reminders, r0, r1);
        if (before.SnoozedUntilUtc != after.SnoozedUntilUtc && !(after.SnoozedUntilUtc is null && after.Completed))
            Add(Snoozed, Instant(before.SnoozedUntilUtc), Instant(after.SnoozedUntilUtc));

        var was = before.Flags.ToDictionary(f => f.Id);
        var now = after.Flags.ToDictionary(f => f.Id);
        foreach (TaskFlag f in before.Flags.Where(f => !now.ContainsKey(f.Id))) Add(FlagRemoved, null, null, FlagText.Describe(f));
        foreach (TaskFlag f in after.Flags)
        {
            if (!was.TryGetValue(f.Id, out TaskFlag? old))
            {
                Add(FlagAdded, null, DueValue(f.RevisitDate, f.RevisitTime), FlagText.Describe(f));
                continue;
            }
            if (FlagText.Describe(old) != FlagText.Describe(f)) Add(FlagChanged, FlagText.Describe(old), FlagText.Describe(f), FlagText.Describe(f));
            string? v0 = DueValue(old.RevisitDate, old.RevisitTime), v1 = DueValue(f.RevisitDate, f.RevisitTime);
            if (v0 != v1) Add(FlagRevisit, v0, v1, FlagText.Describe(f));
        }

        // A /clear moving a link to its new id is the same session carrying on, not an unlink and a link.
        var linkedNow = new HashSet<string>(after.Sessions.Select(s => s.SessionId).Concat(after.Sessions.SelectMany(s => s.FormerIds)));
        var linkedBefore = new HashSet<string>(before.Sessions.Select(s => s.SessionId).Concat(before.Sessions.SelectMany(s => s.FormerIds)));
        foreach (SessionLink s in before.Sessions.Where(s => !linkedNow.Contains(s.SessionId))) Add(SessionUnlinked, null, s.SessionId, s.DisplayName);
        foreach (SessionLink s in after.Sessions.Where(s => !linkedBefore.Contains(s.SessionId) && !s.FormerIds.Any(linkedBefore.Contains)))
            Add(SessionLinked, null, s.SessionId, s.DisplayName);
        return events;
    }

    /// <summary>Appends <paramref name="events"/>, keeping at most <see cref="Limit"/>. Notes saved as they're typed make
    /// one entry for a run of editing: an edit within <see cref="NotesRun"/> of the last entry, itself a notes edit, moves
    /// that entry's time on instead of adding another.</summary>
    public static void Append(TodoItem item, IEnumerable<TaskEvent> events)
    {
        foreach (TaskEvent e in events)
        {
            if (e.Kind == Notes && item.History.Count > 0 && item.History[^1] is { Kind: Notes } last && e.AtUtc - last.AtUtc < NotesRun)
                last.AtUtc = e.AtUtc;
            else item.History.Add(e);
        }
        if (item.History.Count > Limit) item.History.RemoveRange(0, item.History.Count - Limit);
    }

    /// <summary>
    /// An entry in words, for the editor's Activity list: "Created", "Renamed from “old”", "Due tomorrow 3:00 PM (was
    /// Friday)", "Status: Todo → In progress", "Flagged: Waiting on Sam", "Revisit for Blocker: no key moved to Mon 9:00 AM".
    /// </summary>
    /// <param name="zone">Where to read a snooze's instant (UTC in the file) as a local time; the machine's by default.</param>
    public static string Describe(TaskEvent e, DateOnly today, CultureInfo culture, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        string When(string? v) => ReadDue(v) is { } d ? DueFormat.Due(d.Date, d.Time, today, culture).ToLowerFirst() : "none";
        return e.Kind switch
        {
            Created => "Created",
            Title => $"Renamed from “{e.From}”",
            Notes => "Notes edited",
            Due => e.To is null ? $"Due date removed (was {When(e.From)})"
                 : e.From is null ? $"Due {When(e.To)}"
                 : $"Due {When(e.To)} (was {When(e.From)})",
            Stage => $"Status: {StageLabel(e.From)} → {StageLabel(e.To)}",
            Owners => $"Assigned to {Whose(e.To)} (was {Whose(e.From)})",
            FollowUp => e.To is null ? $"Follow-up removed (was {When(e.From)})"
                      : e.From is null ? $"Follow up {When(e.To)}"
                      : $"Follow up {When(e.To)} (was {When(e.From)})",
            Reminders => e.To is null ? "Reminders back to your defaults" : $"Reminders: {ReminderOffsets.Summary(ReadMinutes(e.To))}",
            Snoozed => e.To is null ? "Snooze cancelled"
                     : DateTime.TryParse(e.To, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime until)
                         ? $"Snoozed until {When(LocalDue(until, zone))}"
                         : "Snoozed",
            FlagAdded => e.To is null ? $"Flagged: {e.Subject}" : $"Flagged: {e.Subject}, revisit {When(e.To)}",
            FlagRemoved => $"Flag cleared: {e.Subject}",
            FlagChanged => $"Flag changed from “{e.From}”",
            FlagRevisit => e.To is null ? $"Revisit removed for {e.Subject}" : $"Revisit for {e.Subject} moved to {When(e.To)}",
            SessionLinked => $"Claude session linked: {e.Subject}",
            SessionUnlinked => $"Claude session unlinked: {e.Subject}",
            Ticked => $"Ticked “{e.Subject}”",
            Unticked => $"Unticked “{e.Subject}”",
            _ => e.Kind,
        };
    }

    private static string? LocalDue(DateTime utc, TimeZoneInfo zone)
    {
        DateTime local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc.ToUniversalTime(), DateTimeKind.Utc), zone);
        return DueValue(DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local));
    }

    private static string StageWord(TaskStage s) => s switch { TaskStage.Doing => "doing", TaskStage.Done => "done", _ => "todo" };

    // The UI's words for a stage (see the app's Ui.StageLabel): Todo, In progress, Done.
    private static string StageLabel(string? word) => word switch { "doing" => "In progress", "done" => "Done", _ => "Todo" };

    private static string? DueValue(DateOnly? date, TimeOnly? time) =>
        date is not { } d ? null
        : time is { } t ? $"{d:yyyy-MM-dd}T{t:HH\\:mm}" : d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static ParsedDue? ReadDue(string? value)
    {
        if (value is null) return null;
        string[] parts = value.Split('T');
        if (!DateOnly.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date)) return null;
        TimeOnly? time = parts.Length > 1 && TimeOnly.TryParseExact(parts[1], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly t) ? t : null;
        return new ParsedDue(date, time);
    }

    // Owners stored raw, one per line; none is just you.
    private static string? OwnersValue(List<string> owners) => owners.Count == 0 ? null : string.Join('\n', owners);

    private static string Whose(string? value) => TaskViews.OwnersText(value?.Split('\n') ?? []);

    private static string? MinutesValue(List<int>? minutes) => minutes is null ? null : string.Join(",", minutes);

    private static List<int> ReadMinutes(string value) =>
        value.Length == 0 ? [] : value.Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToList();

    private static string? Instant(DateTime? utc) => utc?.ToString("O", CultureInfo.InvariantCulture);
}
