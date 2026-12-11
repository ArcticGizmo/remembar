namespace Remembar.Todos;

/// <summary>The three groups the strip counts and the palette lists. Every outstanding item is in exactly one.</summary>
public enum TodoBucket
{
    /// <summary>A timed item past its time, or an all-day item whose date has passed.</summary>
    Overdue,
    /// <summary>Due today, or inside its own reminder lead ("due within a day" with the default).</summary>
    Upcoming,
    /// <summary>Everything else outstanding, including items with no due date.</summary>
    Other,
}

/// <summary>Counts per bucket: what the strip and the tray tooltip show.</summary>
public readonly record struct BucketCounts(int Overdue, int Upcoming, int Other)
{
    public int Total => Overdue + Upcoming + Other;
}

/// <summary>Pure classification of items into <see cref="TodoBucket"/>s against a local "now".</summary>
public static class TodoBuckets
{
    public static TodoBucket Classify(TodoItem item, DateTime nowLocal, IReadOnlyList<int> defaultReminders, TimeOnly allDayTime)
    {
        if (item.DueDate is not { } date) return TodoBucket.Other;

        DateOnly today = DateOnly.FromDateTime(nowLocal);
        bool overdue = item.DueTime is { } time
            ? date.ToDateTime(time) < nowLocal
            : date < today; // an all-day item due today isn't late until the day is over
        if (overdue) return TodoBucket.Overdue;
        if (date == today) return TodoBucket.Upcoming;

        IReadOnlyList<int> reminders = item.ReminderMinutes ?? defaultReminders;
        int lead = reminders.Count == 0 ? 0 : reminders.Max();
        DateTime duePoint = item.DuePoint(allDayTime)!.Value;
        return nowLocal >= duePoint.AddMinutes(-lead) ? TodoBucket.Upcoming : TodoBucket.Other;
    }

    public static BucketCounts Count(IEnumerable<TodoItem> items, DateTime nowLocal, IReadOnlyList<int> defaultReminders, TimeOnly allDayTime)
    {
        int overdue = 0, upcoming = 0, other = 0;
        foreach (TodoItem item in items)
        {
            if (item.Completed) continue;
            switch (Classify(item, nowLocal, defaultReminders, allDayTime))
            {
                case TodoBucket.Overdue: overdue++; break;
                case TodoBucket.Upcoming: upcoming++; break;
                default: other++; break;
            }
        }
        return new BucketCounts(overdue, upcoming, other);
    }

    /// <summary>
    /// Outstanding items in display order: overdue first, then upcoming, then the rest; within a bucket the
    /// soonest due first, undated last, then oldest created.
    /// </summary>
    public static List<(TodoItem Item, TodoBucket Bucket)> Ordered(
        IEnumerable<TodoItem> items, DateTime nowLocal, IReadOnlyList<int> defaultReminders, TimeOnly allDayTime)
        => items.Where(t => !t.Completed)
                .Select(t => (Item: t, Bucket: Classify(t, nowLocal, defaultReminders, allDayTime)))
                .OrderBy(x => x.Bucket)
                .ThenBy(x => x.Item.DueDate is null)
                .ThenBy(x => x.Item.DuePoint(allDayTime) ?? DateTime.MaxValue)
                .ThenBy(x => x.Item.CreatedUtc)
                .ToList();
}
