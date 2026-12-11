namespace Remembar.Todos;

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

    /// <summary>True when a flag's revisit date has arrived (today or earlier).</summary>
    public static bool RevisitDue(TaskFlag flag, DateOnly today) => flag.RevisitDate is { } d && d <= today;

    /// <summary>True when an outstanding task has a flag due a revisit.</summary>
    public static bool AnyRevisitDue(TodoItem item, DateOnly today) =>
        !item.Completed && item.Flags.Any(fl => RevisitDue(fl, today));
}
