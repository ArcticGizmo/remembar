namespace Remembar.Todos;

/// <summary>Where an action stands (<see cref="TaskViews.State"/>), most pressing first.</summary>
public enum ActionState { Overdue, Nudge, Open, Done }

/// <summary>The groups the Tasks list (and quick add) shows outstanding tasks in: what you're doing first, then the
/// rest by when they're due.</summary>
public enum TaskGroup { Doing, Overdue, Upcoming, Later }

/// <summary>Pure selection and ordering for the list, the board and search. No UI; tested against a fixed clock.</summary>
public static class TaskViews
{
    /// <summary>How long a done task stays in the board's Done column (it stays findable by search after that).</summary>
    public static readonly TimeSpan DoneVisibleFor = TimeSpan.FromDays(2);

    /// <summary>Outstanding tasks in list order: Doing first, then Overdue / Coming up / Later; within a group the
    /// soonest due first (undated last, then oldest). The bucket still says how pressing each one is.</summary>
    public static List<(TodoItem Item, TaskGroup Group, TodoBucket Bucket)> Grouped(
        IEnumerable<TodoItem> items, DateTime nowLocal, IReadOnlyList<int> defaultReminders, TimeOnly allDayTime)
        => TodoBuckets.Ordered(items, nowLocal, defaultReminders, allDayTime)
            .Select(x => (x.Item, Group: x.Item.Stage == TaskStage.Doing ? TaskGroup.Doing : (TaskGroup)((int)x.Bucket + 1), x.Bucket))
            .OrderBy(x => x.Group == TaskGroup.Doing ? 0 : 1) // stable: keeps the bucket order inside each half
            .ToList();

    /// <summary>The tasks in one board column. To do and Doing are ordered like the list; Done shows only what was done
    /// in the last <see cref="DoneVisibleFor"/>, newest first, so it can't grow forever but a slip can be dragged back.</summary>
    public static List<(TodoItem Item, TodoBucket Bucket)> Column(
        TaskStage stage, IEnumerable<TodoItem> items, DateTime nowLocal, DateTime nowUtc,
        IReadOnlyList<int> defaultReminders, TimeOnly allDayTime)
    {
        if (stage == TaskStage.Done)
        {
            return items.Where(t => t.Completed && t.CompletedUtc is { } c && nowUtc - c <= DoneVisibleFor)
                        .OrderByDescending(t => t.CompletedUtc)
                        .Select(t => (t, TodoBucket.Other))
                        .ToList();
        }
        return TodoBuckets.Ordered(items.Where(t => t.Stage == stage), nowLocal, defaultReminders, allDayTime);
    }

    /// <summary>
    /// Search: every word of <paramref name="query"/> appears (case-insensitively) in the title, the notes, or a flag's
    /// reason. An empty query matches everything. Done tasks are searchable however long ago they were done.
    /// </summary>
    public static bool Matches(TodoItem item, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        string haystack = $"{item.Title}\n{item.Notes}\n{string.Join('\n', item.Flags.Select(fl => fl.Reason))}";
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .All(word => haystack.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>You, among a task's owners (a task that's only yours has none).</summary>
    public const string Me = "Me";

    /// <summary>The Tasks list's "whose" filter: yours (shared ones included).</summary>
    public const string Mine = "";

    /// <summary>The Tasks list's "whose" filter: everyone's.</summary>
    public const string Everyone = "*";

    /// <summary>Owners as the store keeps them: trimmed, no blanks, "me" in any case as <see cref="Me"/>, each once (case
    /// ignored, first spelling kept); just you is none at all.</summary>
    public static List<string> NormaliseOwners(IEnumerable<string?> owners)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<string> list = owners.Select(o => (o ?? "").Trim()).Where(o => o.Length > 0)
            .Select(o => o.Equals(Me, StringComparison.OrdinalIgnoreCase) ? Me : o)
            .Where(seen.Add).ToList();
        return list is [Me] ? [] : list;
    }

    /// <summary>Yours: no one's name on it, or yours among them. The strip, the palette and the start-up summary show only
    /// these; the list and the board too, unless you pick everyone or someone.</summary>
    public static bool IsMine(TodoItem item) => item.Owners.Count == 0 || item.Owners.Contains(Me);

    /// <summary>Whether <paramref name="item"/> passes the "whose" filter: <see cref="Mine"/>, <see cref="Everyone"/>, or a
    /// person's name (theirs, alone or shared).</summary>
    public static bool IsFor(TodoItem item, string who) =>
        who == Everyone || (who == Mine ? IsMine(item) : item.Owners.Contains(who, StringComparer.OrdinalIgnoreCase));

    /// <summary>The tasks passing the "whose" filter.</summary>
    public static IEnumerable<TodoItem> Visible(IEnumerable<TodoItem> items, string who) => items.Where(t => IsFor(t, who));

    /// <summary>Everyone (besides you) with a task, A to Z, one spelling each: the filter's chips, and who to suggest.</summary>
    public static List<string> People(IEnumerable<TodoItem> items) =>
        items.SelectMany(t => t.Owners).Where(o => o != Me)
             .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>"you", "Priya", "you and Priya", "Priya, Sam and Lee": owners as words.</summary>
    public static string OwnersText(IEnumerable<string> owners)
    {
        List<string> names = owners.Select(o => o == Me ? "you" : o).ToList();
        return names.Count switch
        {
            0 => "you",
            1 => names[0],
            _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
        };
    }

    /// <summary>A person's initials for their chat head: "Priya" is "P", "Mary Jane" is "MJ" (two at most).</summary>
    public static string Initials(string name) =>
        string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).Take(2)
            .Select(w => char.ToUpperInvariant(w[0])));

    /// <summary>
    /// Where an action stands at <paramref name="nowLocal"/>: done; overdue (past its due time, or a day past its date when
    /// it has no time); due a nudge (its follow-up, or a flag's revisit, has come); or just open.
    /// </summary>
    public static ActionState State(TodoItem item, DateTime nowLocal, TimeOnly allDayTime)
    {
        if (item.Completed) return ActionState.Done;
        DateOnly today = DateOnly.FromDateTime(nowLocal);
        if (item.DueDate is { } d && (item.DueTime is { } t ? d.ToDateTime(t) < nowLocal : d < today)) return ActionState.Overdue;
        if (item.FollowUpPoint(allDayTime) is { } f && f <= nowLocal) return ActionState.Nudge;
        if (AnyRevisitDue(item, today)) return ActionState.Nudge;
        return ActionState.Open;
    }

    /// <summary>True when a flag's revisit date has arrived (today or earlier).</summary>
    public static bool RevisitDue(TaskFlag flag, DateOnly today) => flag.RevisitDate is { } d && d <= today;

    /// <summary>True when an outstanding task has a flag due a revisit.</summary>
    public static bool AnyRevisitDue(TodoItem item, DateOnly today) =>
        !item.Completed && item.Flags.Any(fl => RevisitDue(fl, today));
}
