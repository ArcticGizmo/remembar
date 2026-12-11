namespace Remembar.Todos;

/// <summary>Where a task is on the board. <see cref="Done"/> is the same thing as <see cref="TodoItem.Completed"/>;
/// the store keeps the two in step.</summary>
public enum TaskStage { Todo, Doing, Done }

/// <summary>
/// "Waiting on someone": not a stage, a flag a task in any column can carry. Who or what it's waiting on, since when,
/// and when to follow up (a reminder fires then). Wall-clock local like the due date.
/// </summary>
public sealed class WaitingInfo
{
    public string On { get; set; } = "";
    public DateTime SinceUtc { get; set; } = DateTime.UtcNow;
    public DateOnly? FollowUpDate { get; set; }
    public TimeOnly? FollowUpTime { get; set; }

    /// <summary>The local instant the follow-up reminder fires: its time, or the all-day time on its date.</summary>
    public DateTime? FollowUpPoint(TimeOnly allDayTime) =>
        FollowUpDate is { } d ? d.ToDateTime(FollowUpTime ?? allDayTime) : null;

    public WaitingInfo Clone() => new() { On = On, SinceUtc = SinceUtc, FollowUpDate = FollowUpDate, FollowUpTime = FollowUpTime };
}

/// <summary>
/// One task. Mutable (edited in place, round-tripped through <see cref="TodoStore"/>'s JSON).
/// </summary>
/// <remarks>
/// <para><b>Due is wall-clock local, not UTC.</b> <see cref="DueDate"/> is a calendar date and
/// <see cref="DueTime"/> a local time of day; a null time means the item is due <i>all day</i>. Storing what
/// the user said ("Friday", "3pm") rather than an instant keeps an all-day item on its day across DST and time
/// zones. Bookkeeping instants (<see cref="CreatedUtc"/>, snoozes, completion) are UTC.</para>
/// <para><b>Reminders</b> are minutes before the item's due point (see <see cref="DuePoint"/>). Null
/// <see cref="ReminderMinutes"/> means "use the default from settings"; an empty list means "never remind".</para>
/// </remarks>
public sealed class TodoItem
{
    /// <summary>Stable identity, assigned once on create. Also the toast tag (so it must stay ≤ 64 chars).</summary>
    public string Id { get; set; } = NewId();

    public string Title { get; set; } = "";
    public string Notes { get; set; } = "";

    /// <summary>The local calendar date the item is due, or null for no due date.</summary>
    public DateOnly? DueDate { get; set; }

    /// <summary>The local time of day it's due. Null (with a <see cref="DueDate"/>) means all day.</summary>
    public TimeOnly? DueTime { get; set; }

    /// <summary>Minutes before the due point to remind. Null: use the settings default. Empty: never remind.</summary>
    public List<int>? ReminderMinutes { get; set; }

    /// <summary>A one-off reminder requested from a toast's Snooze. Cleared once it fires.</summary>
    public DateTime? SnoozedUntilUtc { get; set; }

    /// <summary>
    /// Keys of reminders already shown (see <see cref="Reminders.ReminderPlanner.Key"/>). A key embeds the due
    /// point, so moving the due date re-arms the reminders without any reset logic.
    /// </summary>
    public List<string> FiredReminders { get; set; } = [];

    /// <summary>To do, Doing or Done (the board's columns). Done ⇔ <see cref="Completed"/>.</summary>
    public TaskStage Stage { get; set; }

    /// <summary>Set while the task is waiting on someone or something; null otherwise.</summary>
    public WaitingInfo? Waiting { get; set; }

    public bool Completed { get; set; }
    public DateTime? CompletedUtc { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>True when the item has a due date and no time of day.</summary>
    public bool IsAllDay => DueDate is not null && DueTime is null;

    /// <summary>
    /// The local instant reminders count back from: the due time for a timed item, or
    /// <paramref name="allDayTime"/> on the due date for an all-day one (so "1 day before" an all-day item due
    /// Friday is Thursday at that time, as Google Calendar does). Null when there's no due date.
    /// </summary>
    public DateTime? DuePoint(TimeOnly allDayTime) =>
        DueDate is { } d ? d.ToDateTime(DueTime ?? allDayTime) : null;

    public TodoItem Clone() => new()
    {
        Id = Id,
        Title = Title,
        Notes = Notes,
        DueDate = DueDate,
        DueTime = DueTime,
        ReminderMinutes = ReminderMinutes is null ? null : [.. ReminderMinutes],
        SnoozedUntilUtc = SnoozedUntilUtc,
        Stage = Stage,
        Waiting = Waiting?.Clone(),
        FiredReminders = [.. FiredReminders],
        Completed = Completed,
        CompletedUtc = CompletedUtc,
        CreatedUtc = CreatedUtc,
        UpdatedUtc = UpdatedUtc,
    };

    public static string NewId() => Guid.NewGuid().ToString("n");
}
