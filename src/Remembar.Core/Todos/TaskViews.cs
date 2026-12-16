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

    /// <summary>What a meeting's action typed as "me: …" or "@me …" is owned by: you (stored as no owner).</summary>
    public const string Me = "Me";

    /// <summary>Yours: no one else's name on it. The list, the board, the strip and the start-up summary show only these,
    /// unless you ask for everyone's.</summary>
    public static bool IsMine(TodoItem item) => item.Owner is null;

    /// <summary>Only your tasks, or all of them with <paramref name="everyone"/>.</summary>
    public static IEnumerable<TodoItem> Visible(IEnumerable<TodoItem> items, bool everyone) => everyone ? items : items.Where(IsMine);

    /// <summary>An action: from a meeting, or someone else's. The Actions tab lists these.</summary>
    public static bool IsAction(TodoItem item) => item.MeetingId is not null || item.Owner is not null;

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

    /// <summary>The people actions belong to, for the Actions tab's filter: everyone named on one, A to Z.</summary>
    public static List<string> Owners(IEnumerable<TodoItem> items) =>
        items.Where(t => t.Owner is not null).Select(t => t.Owner!)
             .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The Actions tab's order: overdue, then due a nudge, then open, then done; within those, the soonest due
    /// first (undated last), then the oldest.</summary>
    public static IEnumerable<TodoItem> ActionOrder(IEnumerable<TodoItem> items, DateTime nowLocal, TimeOnly allDayTime) =>
        items.OrderBy(t => State(t, nowLocal, allDayTime))
             .ThenBy(t => t.DueDate is null)
             .ThenBy(t => t.DuePoint(allDayTime) ?? DateTime.MaxValue)
             .ThenBy(t => t.CreatedUtc);

    /// <summary>True when a flag's revisit date has arrived (today or earlier).</summary>
    public static bool RevisitDue(TaskFlag flag, DateOnly today) => flag.RevisitDate is { } d && d <= today;

    /// <summary>True when an outstanding task has a flag due a revisit.</summary>
    public static bool AnyRevisitDue(TodoItem item, DateOnly today) =>
        !item.Completed && item.Flags.Any(fl => RevisitDue(fl, today));
}
