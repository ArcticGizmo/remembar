using System.Globalization;
using Remembar.Parsing;
using Remembar.Todos;

namespace Remembar.Reminders;

/// <summary>
/// The startup summary: what's overdue, what's due today, and what's coming up (inside its reminder lead).
/// Shown once as a notification when the tray starts, and (M3) as a dismissable card beside the strip.
/// </summary>
public sealed class Digest
{
    public required IReadOnlyList<TodoItem> Overdue { get; init; }
    public required IReadOnlyList<TodoItem> DueToday { get; init; }
    public required IReadOnlyList<TodoItem> ComingUp { get; init; }

    /// <summary>Tasks waiting on someone whose follow-up date has arrived.</summary>
    public IReadOnlyList<TodoItem> FollowUps { get; init; } = [];

    public bool IsEmpty => Overdue.Count == 0 && DueToday.Count == 0 && ComingUp.Count == 0 && FollowUps.Count == 0;

    /// <summary>"2 overdue · 3 due today · 1 coming up", omitting empty parts.</summary>
    public string Headline
    {
        get
        {
            var parts = new List<string>(3);
            if (Overdue.Count > 0) parts.Add($"{Overdue.Count} overdue");
            if (DueToday.Count > 0) parts.Add($"{DueToday.Count} due today");
            if (ComingUp.Count > 0) parts.Add($"{ComingUp.Count} coming up");
            if (FollowUps.Count > 0) parts.Add($"{FollowUps.Count} to follow up");
            return parts.Count == 0 ? "Nothing due" : string.Join(" · ", parts);
        }
    }

    /// <summary>Up to <paramref name="max"/> lines naming the most pressing items, with "+N more" when cut short.</summary>
    public IReadOnlyList<string> Lines(DateTime nowLocal, CultureInfo culture, int max = 3)
    {
        DateOnly today = DateOnly.FromDateTime(nowLocal);
        var all = Overdue.Concat(DueToday).Concat(ComingUp)
            .Select(t => $"{t.Title} ({DueFormat.Due(t, today, culture)})")
            .Concat(FollowUps.Select(t => $"Follow up: {t.Title}" + (t.Waiting is { On.Length: > 0 } w ? $" ({w.On})" : "")))
            .ToList();
        var lines = all.Take(max).ToList();
        if (all.Count > max) lines[^1] += $"  +{all.Count - max} more";
        return lines;
    }

    public static Digest Build(IEnumerable<TodoItem> items, DateTime nowLocal,
                               IReadOnlyList<int> defaultReminders, TimeOnly allDayTime)
    {
        DateOnly today = DateOnly.FromDateTime(nowLocal);
        var overdue = new List<TodoItem>();
        var dueToday = new List<TodoItem>();
        var comingUp = new List<TodoItem>();
        foreach ((TodoItem item, TodoBucket bucket) in TodoBuckets.Ordered(items, nowLocal, defaultReminders, allDayTime))
        {
            if (bucket == TodoBucket.Overdue) overdue.Add(item);
            else if (bucket == TodoBucket.Upcoming)
                (item.DueDate == today ? dueToday : comingUp).Add(item);
        }
        var followUps = items.Where(t => TaskViews.FollowUpDue(t, today)).ToList();
        return new Digest { Overdue = overdue, DueToday = dueToday, ComingUp = comingUp, FollowUps = followUps };
    }
}
