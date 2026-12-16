using System.Globalization;
using System.Text.Json.Serialization;
using Remembar.Parsing;
using Remembar.Settings;
using Remembar.Todos;

namespace Remembar.Ipc;

/// <summary>
/// The task list as <c>remembar list --json</c> prints it and <c>remembar watch --json</c> streams it: a public contract,
/// so these are their own types rather than <see cref="TodoItem"/>, which stays free to change. A consumer ignores any
/// <c>type</c> or field it doesn't know and reads a higher <see cref="Schema"/> for what it does. A field left out is null.
/// </summary>
/// <remarks>
/// <c>watch</c> sends one of these first and another whenever anything a consumer could show changes, including a task
/// sliding from Later to Coming up as the clock moves. A task list is small, so every line is the whole thing: a consumer
/// replaces what it had, and never replays or diffs.
/// </remarks>
public sealed class TaskSnapshot
{
    public const int CurrentSchema = 1;

    [JsonPropertyOrder(-2)] public string Type { get; set; } = "snapshot";
    [JsonPropertyOrder(-1)] public int Schema { get; set; } = CurrentSchema;

    public TaskCounts Counts { get; set; } = new();

    /// <summary>Outstanding tasks in the list's order (Doing, Overdue, Coming up, Later), then (with <c>--all</c>) done
    /// ones, newest first.</summary>
    public List<TaskLine> Tasks { get; set; } = [];
}

/// <summary>What the strip counts, plus what a consumer would otherwise have to work out from the tasks.</summary>
public sealed class TaskCounts
{
    /// <summary>Outstanding tasks per bucket; the three add up to every outstanding task.</summary>
    public int Overdue { get; set; }
    public int Upcoming { get; set; }
    public int Later { get; set; }

    public int Doing { get; set; }

    /// <summary>Outstanding tasks with at least one flag.</summary>
    public int Flagged { get; set; }

    /// <summary>Flags (not tasks) whose revisit date has arrived.</summary>
    public int RevisitsDue { get; set; }
}

/// <summary>One task.</summary>
public sealed class TaskLine
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Notes { get; set; }

    /// <summary><c>todo</c>, <c>doing</c> or <c>done</c>.</summary>
    public string Stage { get; set; } = TaskWords.Todo;

    /// <summary>Its group in the list: <c>doing</c>, <c>overdue</c>, <c>upcoming</c>, <c>later</c> or <c>done</c>.</summary>
    public string Group { get; set; } = TaskWords.Later;

    /// <summary>How pressing it is: <c>overdue</c>, <c>upcoming</c> or <c>later</c> (a Doing task still has one). Null when
    /// done.</summary>
    public string? Bucket { get; set; }

    /// <summary>The local date it's due.</summary>
    public DateOnly? Due { get; set; }

    /// <summary>The local time it's due; null with a <see cref="Due"/> means all day.</summary>
    public TimeOnly? Time { get; set; }

    /// <summary>The due date as the app shows it ("Tomorrow 3:00 pm"), in the tray's locale.</summary>
    public string? DueText { get; set; }

    /// <summary>Its flags, oldest first; left out when it has none.</summary>
    public List<FlagLine>? Flags { get; set; }

    /// <summary>A one-off reminder is due then (UTC).</summary>
    public DateTime? SnoozedUntil { get; set; }

    /// <summary>Who it's assigned to ("Me" among them when it's shared with you); left out when it's only yours.</summary>
    public List<string>? Owners { get; set; }

    /// <summary>When to follow it up (local); left out when there's no follow-up.</summary>
    public DateOnly? FollowUp { get; set; }

    public TimeOnly? FollowUpTime { get; set; }

    public DateTime Created { get; set; }
    public DateTime? Completed { get; set; }
}

/// <summary>One flag on a task.</summary>
public sealed class FlagLine
{
    public string Id { get; set; } = "";

    /// <summary><c>waitingOn</c>, <c>blocker</c>, <c>question</c> or <c>other</c>.</summary>
    public string Kind { get; set; } = "";

    /// <summary>Why, as typed (may be empty).</summary>
    public string Reason { get; set; } = "";

    /// <summary>"Waiting on Sam", "Blocker: no API key": how the app says it.</summary>
    public string Text { get; set; } = "";

    public DateTime Since { get; set; }
    public DateOnly? Revisit { get; set; }
    public TimeOnly? RevisitTime { get; set; }

    /// <summary>The revisit date has arrived.</summary>
    public bool RevisitDue { get; set; }
}

/// <summary>The words the contract uses for stages, groups and buckets.</summary>
public static class TaskWords
{
    public const string Todo = "todo";
    public const string Doing = "doing";
    public const string Done = "done";
    public const string Overdue = "overdue";
    public const string Upcoming = "upcoming";
    public const string Later = "later";

    public static string Of(TaskStage stage) => stage switch
    {
        TaskStage.Doing => Doing,
        TaskStage.Done => Done,
        _ => Todo,
    };

    public static string Of(TodoBucket bucket) => bucket switch
    {
        TodoBucket.Overdue => Overdue,
        TodoBucket.Upcoming => Upcoming,
        _ => Later,
    };

    public static string Of(FlagKind kind) => kind switch
    {
        FlagKind.WaitingOn => "waitingOn",
        FlagKind.Blocker => "blocker",
        FlagKind.Question => "question",
        _ => "other",
    };

    public static string Of(TaskGroup group) => group switch
    {
        TaskGroup.Doing => Doing,
        TaskGroup.Overdue => Overdue,
        TaskGroup.Upcoming => Upcoming,
        _ => Later,
    };
}

/// <summary>Builds <see cref="TaskSnapshot"/>s and <see cref="TaskLine"/>s from the store. Pure: the clock and culture are
/// parameters.</summary>
public static class TaskSnapshots
{
    /// <param name="includeDone">Add every done task after the outstanding ones, newest first.</param>
    /// <param name="query">Only tasks matching it (<see cref="TaskViews.Matches"/>). The counts are of everything.</param>
    public static TaskSnapshot Build(IReadOnlyList<TodoItem> items, DateTime nowLocal, AppSettings settings, CultureInfo culture,
        bool includeDone = false, string? query = null)
    {
        DateOnly today = DateOnly.FromDateTime(nowLocal);
        var grouped = TaskViews.Grouped(items, nowLocal, settings.DefaultReminderMinutes, settings.AllDayReminderTime);
        BucketCounts c = TodoBuckets.Count(items, nowLocal, settings.DefaultReminderMinutes, settings.AllDayReminderTime);

        var snapshot = new TaskSnapshot
        {
            Counts = new TaskCounts
            {
                Overdue = c.Overdue,
                Upcoming = c.Upcoming,
                Later = c.Other,
                Doing = grouped.Count(x => x.Group == TaskGroup.Doing),
                Flagged = items.Count(t => !t.Completed && t.Flags.Count > 0),
                RevisitsDue = items.Where(t => !t.Completed).Sum(t => t.Flags.Count(fl => TaskViews.RevisitDue(fl, today))),
            },
        };

        foreach (var (item, group, bucket) in grouped)
        {
            if (TaskViews.Matches(item, query)) snapshot.Tasks.Add(Line(item, TaskWords.Of(group), TaskWords.Of(bucket), today, culture));
        }

        if (includeDone)
        {
            foreach (TodoItem item in items.Where(t => t.Completed).OrderByDescending(t => t.CompletedUtc ?? t.UpdatedUtc))
            {
                if (TaskViews.Matches(item, query)) snapshot.Tasks.Add(Line(item, TaskWords.Done, null, today, culture));
            }
        }
        return snapshot;
    }

    /// <summary>One task as it stands now, with its group and bucket worked out.</summary>
    public static TaskLine Line(TodoItem item, DateTime nowLocal, AppSettings settings, CultureInfo culture)
    {
        DateOnly today = DateOnly.FromDateTime(nowLocal);
        if (item.Completed) return Line(item, TaskWords.Done, null, today, culture);
        TodoBucket bucket = TodoBuckets.Classify(item, nowLocal, settings.DefaultReminderMinutes, settings.AllDayReminderTime);
        string group = item.Stage == TaskStage.Doing ? TaskWords.Doing : TaskWords.Of(bucket);
        return Line(item, group, TaskWords.Of(bucket), today, culture);
    }

    private static TaskLine Line(TodoItem item, string group, string? bucket, DateOnly today, CultureInfo culture) => new()
    {
        Id = item.Id,
        Title = item.Title,
        Notes = string.IsNullOrWhiteSpace(item.Notes) ? null : item.Notes,
        Stage = TaskWords.Of(item.Stage),
        Group = group,
        Bucket = bucket,
        Due = item.DueDate,
        Time = item.DueDate is null ? null : item.DueTime,
        DueText = item.DueDate is null ? null : DueFormat.Due(item, today, culture),
        Flags = item.Flags.Count == 0 ? null : item.Flags.Select(fl => new FlagLine
        {
            Id = fl.Id,
            Kind = TaskWords.Of(fl.Kind),
            Reason = fl.Reason,
            Text = FlagText.Describe(fl),
            Since = fl.SinceUtc,
            Revisit = fl.RevisitDate,
            RevisitTime = fl.RevisitDate is null ? null : fl.RevisitTime,
            RevisitDue = !item.Completed && TaskViews.RevisitDue(fl, today),
        }).ToList(),
        SnoozedUntil = item.SnoozedUntilUtc,
        Owners = item.Owners.Count == 0 ? null : [.. item.Owners],
        FollowUp = item.FollowUpDate,
        FollowUpTime = item.FollowUpTime,
        Created = item.CreatedUtc,
        Completed = item.Completed ? item.CompletedUtc : null,
    };
}
