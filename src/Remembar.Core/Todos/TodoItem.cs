namespace Remembar.Todos;

/// <summary>Where a task is on the board. <see cref="Done"/> is the same thing as <see cref="TodoItem.Completed"/>;
/// the store keeps the two in step.</summary>
public enum TaskStage { Todo, Doing, Done }

/// <summary>What kind of flag: why a task is held up or needs another look.</summary>
public enum FlagKind
{
    /// <summary>Waiting on someone or something (the reason says who or what).</summary>
    WaitingOn,
    /// <summary>Something is in the way.</summary>
    Blocker,
    /// <summary>An open question to settle.</summary>
    Question,
    /// <summary>Anything else worth coming back to.</summary>
    Other,
}

/// <summary>
/// A flag on a task: not a stage, a marker a task in any column can carry, several at once and of different kinds.
/// Why it's flagged, since when, and when to revisit it (a reminder fires then). Revisit is wall-clock local like the
/// due date: a date, and a time unless it's all day.
/// </summary>
public sealed class TaskFlag
{
    /// <summary>Stable within its task (short: it goes in a toast tag beside the task id).</summary>
    public string Id { get; set; } = NewId();

    public FlagKind Kind { get; set; }

    /// <summary>Why: who it's waiting on, what's blocking, the question. May be empty.</summary>
    public string Reason { get; set; } = "";

    public DateTime SinceUtc { get; set; } = DateTime.UtcNow;
    public DateOnly? RevisitDate { get; set; }
    public TimeOnly? RevisitTime { get; set; }

    /// <summary>The local instant the revisit reminder fires: its time, or the all-day time on its date.</summary>
    public DateTime? RevisitPoint(TimeOnly allDayTime) =>
        RevisitDate is { } d ? d.ToDateTime(RevisitTime ?? allDayTime) : null;

    public TaskFlag Clone() => new()
    {
        Id = Id, Kind = Kind, Reason = Reason, SinceUtc = SinceUtc, RevisitDate = RevisitDate, RevisitTime = RevisitTime,
    };

    public static string NewId() => Guid.NewGuid().ToString("n")[..8];
}

/// <summary>
/// The single "waiting on someone" marker from before flags. Only read from older files: the store turns it into a
/// <see cref="FlagKind.WaitingOn"/> flag on load and never writes it again.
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

    /// <summary>Its flags, in the order they were raised.</summary>
    public List<TaskFlag> Flags { get; set; } = [];

    /// <summary>The Claude Code sessions linked to it, in the order they were linked.</summary>
    public List<SessionLink> Sessions { get; set; } = [];

    /// <summary>Who it's assigned to: empty for just you; otherwise their names, with <see cref="TaskViews.Me"/> among them
    /// when it's shared with you. Someone else's task (a meeting's action, usually) still reminds you, so you can chase it,
    /// but stays off your own list unless you ask (<see cref="TaskViews.IsMine"/>).</summary>
    public List<string> Owners { get; set; } = [];

    /// <summary>Legacy: a single owner, from files written before tasks could have several. Folded into
    /// <see cref="Owners"/> by the store; always null in memory after a load.</summary>
    public string? Owner { get; set; }

    /// <summary>The meeting it's an action from (<see cref="Meetings.Meeting.Id"/>), or null.</summary>
    public string? MeetingId { get; set; }

    /// <summary>When to check on it (wall-clock local), or null: a reminder of its own, for a nudge. A date alone means the
    /// start of your day.</summary>
    public DateOnly? FollowUpDate { get; set; }

    public TimeOnly? FollowUpTime { get; set; }

    /// <summary>What happened to it, oldest first (see <see cref="TaskHistory"/>). Recorded by the store.</summary>
    public List<TaskEvent> History { get; set; } = [];

    /// <summary>Legacy: the pre-flags waiting marker, read from older files and folded into <see cref="Flags"/> by the
    /// store. Always null in memory after a load.</summary>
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

    /// <summary>The local instant its follow-up reminder fires: its time, or <paramref name="allDayTime"/> on its date.</summary>
    public DateTime? FollowUpPoint(TimeOnly allDayTime) =>
        FollowUpDate is { } d ? d.ToDateTime(FollowUpTime ?? allDayTime) : null;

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
        Flags = Flags.Select(fl => fl.Clone()).ToList(),
        Sessions = Sessions.Select(s => s.Clone()).ToList(),
        Owners = [.. Owners],
        Owner = Owner,
        MeetingId = MeetingId,
        FollowUpDate = FollowUpDate,
        FollowUpTime = FollowUpTime,
        History = History.Select(e => e.Clone()).ToList(),
        Waiting = Waiting?.Clone(),
        FiredReminders = [.. FiredReminders],
        Completed = Completed,
        CompletedUtc = CompletedUtc,
        CreatedUtc = CreatedUtc,
        UpdatedUtc = UpdatedUtc,
    };

    public static string NewId() => Guid.NewGuid().ToString("n");
}
