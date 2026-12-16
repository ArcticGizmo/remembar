using System.Text.Json;
using System.Text.Json.Serialization;
using Remembar.Store;

namespace Remembar.Todos;

/// <summary>
/// The to-do list, persisted as <c>todos.json</c> in the <see cref="StateDirectory"/>. Remembar is the
/// <b>single source of truth</b> for these items: other tools (the CLI, perch) go through the running tray,
/// never this file.
/// </summary>
/// <remarks>
/// <para>One shared instance per process, used on the UI thread. Every mutation saves and raises
/// <see cref="Changed"/>, which is what re-arms the reminder timer and repaints the palette.</para>
/// <para>A file that won't parse is copied aside to <c>todos.unreadable.json</c> before the list starts over,
/// so the next save can never silently erase someone's to-dos (perch's settings lesson).</para>
/// </remarks>
public sealed class TodoStore
{
    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly List<TodoItem> _items;

    private TodoStore(string path, List<TodoItem> items, TimeProvider clock)
    {
        _path = path;
        _items = items;
        _clock = clock;
    }

    /// <summary>Raised after any change has been saved.</summary>
    public event Action? Changed;

    /// <summary>Every item, completed ones included, in creation order.</summary>
    public IReadOnlyList<TodoItem> All => _items;

    /// <summary>Outstanding (not completed) items.</summary>
    public IEnumerable<TodoItem> Outstanding => _items.Where(t => !t.Completed);

    public static string DefaultPath => StateDirectory.Combine("todos.json");

    public static TodoStore Load(TimeProvider? clock = null) => LoadFrom(DefaultPath, clock);

    public static TodoStore LoadFrom(string path, TimeProvider? clock = null)
    {
        clock ??= TimeProvider.System;
        string? json = null;
        try
        {
            if (!File.Exists(path)) return new TodoStore(path, [], clock);
            json = File.ReadAllText(path);
            var file = JsonSerializer.Deserialize(json, TodoJsonContext.Default.TodoFile);
            List<TodoItem> items = file?.Todos ?? [];
            foreach (TodoItem item in items) Normalise(item); // files from before stages existed say only "completed"
            return new TodoStore(path, items, clock);
        }
        catch (Exception ex)
        {
            Diagnostics.Swallowed(ex, "TodoStore.Load");
            if (!string.IsNullOrWhiteSpace(json))
            {
                try { StateDirectory.WriteAtomic(UnreadableCopyPath(path), json); }
                catch (Exception copyEx) { Diagnostics.Swallowed(copyEx, "TodoStore.Load.CopyUnreadable"); }
            }
            return new TodoStore(path, [], clock);
        }
    }

    internal static string UnreadableCopyPath(string path) =>
        Path.Combine(Path.GetDirectoryName(path) ?? "", "todos.unreadable.json");

    public TodoItem? Get(string id) => _items.Find(t => t.Id == id);

    /// <summary>Keeps <see cref="TodoItem.Stage"/> and <see cref="TodoItem.Completed"/> saying the same thing, and folds a
    /// legacy waiting marker into a flag.</summary>
    internal static void Normalise(TodoItem item)
    {
        item.Flags ??= [];
        item.Sessions ??= [];
        foreach (SessionLink s in item.Sessions) s.FormerIds ??= [];
        if (item.Waiting is { } w)
        {
            item.Flags.Insert(0, new TaskFlag
            {
                Kind = FlagKind.WaitingOn,
                Reason = w.On,
                SinceUtc = w.SinceUtc,
                RevisitDate = w.FollowUpDate,
                RevisitTime = w.FollowUpDate is null ? null : w.FollowUpTime,
            });
            item.Waiting = null;
        }
        foreach (TaskFlag flag in item.Flags) if (flag.RevisitDate is null) flag.RevisitTime = null;
        if (item.FollowUpDate is null) item.FollowUpTime = null;
        // Yours is no name: blank, or "me" (as typed in a meeting's action), is yours.
        item.Owner = string.IsNullOrWhiteSpace(item.Owner) || item.Owner.Trim().Equals(TaskViews.Me, StringComparison.OrdinalIgnoreCase)
            ? null : item.Owner.Trim();
        if (string.IsNullOrEmpty(item.MeetingId)) item.MeetingId = null;
        if (item.Completed && item.Stage != TaskStage.Done) item.Stage = TaskStage.Done;
        else if (!item.Completed && item.Stage == TaskStage.Done) item.Stage = TaskStage.Todo;
    }

    /// <summary>Adds a new item and saves. Returns it. A meeting's action names its <paramref name="meetingId"/>, and
    /// someone else's its <paramref name="owner"/>.</summary>
    public TodoItem Add(string title, DateOnly? dueDate = null, TimeOnly? dueTime = null, string notes = "",
        string? owner = null, string? meetingId = null, DateOnly? followUpDate = null, TimeOnly? followUpTime = null)
    {
        DateTime now = _clock.GetUtcNow().UtcDateTime;
        var item = new TodoItem
        {
            Title = title.Trim(),
            Notes = notes,
            DueDate = dueDate,
            DueTime = dueDate is null ? null : dueTime,
            Owner = owner,
            MeetingId = meetingId,
            FollowUpDate = followUpDate,
            FollowUpTime = followUpDate is null ? null : followUpTime,
            CreatedUtc = now,
            UpdatedUtc = now,
            History = [new TaskEvent { AtUtc = now, Kind = TaskHistory.Created }],
        };
        Normalise(item);
        _items.Add(item);
        Commit();
        return item;
    }

    /// <summary>Applies <paramref name="edit"/> to the item with <paramref name="id"/>, records what changed in its
    /// <see cref="TodoItem.History"/>, stamps it and saves.
    /// Returns false when there's no such item.</summary>
    public bool Update(string id, Action<TodoItem> edit)
    {
        if (Get(id) is not { } item) return false;
        TodoItem before = item.Clone();
        edit(item);
        if (item.DueDate is null) item.DueTime = null;
        Normalise(item);
        item.UpdatedUtc = _clock.GetUtcNow().UtcDateTime;
        item.History ??= [];
        TaskHistory.Append(item, TaskHistory.Diff(before, item, item.UpdatedUtc)); // the audit trail, whoever edited it
        Commit();
        return true;
    }

    /// <summary>Marks a task done, or (false) reopens it into To do.</summary>
    public bool SetCompleted(string id, bool completed) => SetStage(id, completed ? TaskStage.Done : TaskStage.Todo);

    /// <summary>Moves a task to a column. Into Done completes it (stamped, snooze and waiting cleared); out of Done
    /// reopens it.</summary>
    public bool SetStage(string id, TaskStage stage) => Update(id, t =>
    {
        bool done = stage == TaskStage.Done;
        if (done && !t.Completed)
        {
            t.CompletedUtc = _clock.GetUtcNow().UtcDateTime;
            t.SnoozedUntilUtc = null;
            t.Flags.Clear(); // nothing left to chase
        }
        if (!done) t.CompletedUtc = null;
        t.Completed = done;
        t.Stage = stage;
    });

    /// <summary>Raises a flag on a task, since now. Returns it, or null when there's no such task.</summary>
    public TaskFlag? AddFlag(string id, FlagKind kind, string reason, DateOnly? revisit = null, TimeOnly? revisitTime = null)
    {
        TaskFlag? added = null;
        Update(id, t =>
        {
            added = new TaskFlag
            {
                Kind = kind,
                Reason = reason.Trim(),
                SinceUtc = _clock.GetUtcNow().UtcDateTime,
                RevisitDate = revisit,
                RevisitTime = revisit is null ? null : revisitTime,
            };
            t.Flags.Add(added);
        });
        return added;
    }

    /// <summary>Edits one flag (its kind, reason, revisit). False when the task or flag isn't there.</summary>
    public bool UpdateFlag(string id, string flagId, Action<TaskFlag> edit)
    {
        if (Get(id)?.Flags.Find(fl => fl.Id == flagId) is null) return false;
        return Update(id, t => edit(t.Flags.First(fl => fl.Id == flagId)));
    }

    /// <summary>Puts a flag's revisit <paramref name="days"/> after <paramref name="today"/> (a toast's "Revisit later"),
    /// keeping its time of day.</summary>
    public bool RevisitLater(string id, string flagId, DateOnly today, int days) =>
        UpdateFlag(id, flagId, fl => fl.RevisitDate = today.AddDays(Math.Max(1, days)));

    public bool RemoveFlag(string id, string flagId)
    {
        if (Get(id)?.Flags.Find(fl => fl.Id == flagId) is null) return false;
        return Update(id, t => t.Flags.RemoveAll(fl => fl.Id == flagId));
    }

    public bool Snooze(string id, DateTime untilUtc) => Update(id, t => t.SnoozedUntilUtc = untilUtc);

    /// <summary>Links a Claude Code session to a task, stamped now. False when there's no such task or that session is
    /// already linked to it (one session may still be linked to several tasks).</summary>
    public bool LinkSession(string id, SessionLink link)
    {
        if (Get(id) is not { } item || item.Sessions.Any(s => s.SessionId == link.SessionId)) return false;
        SessionLink added = link.Clone();
        added.LinkedUtc = _clock.GetUtcNow().UtcDateTime;
        return Update(id, t => t.Sessions.Add(added));
    }

    public bool UnlinkSession(string id, string sessionId)
    {
        if (Get(id)?.Sessions.Find(s => s.SessionId == sessionId) is null) return false;
        return Update(id, t => t.Sessions.RemoveAll(s => s.SessionId == sessionId));
    }

    /// <summary>
    /// Moves a link on to the id a <c>/clear</c> gave its session (the old id is kept in
    /// <see cref="SessionLink.FormerIds"/>), and records the process it's running in. Quiet in the history: it's the same
    /// session carrying on. False when there's no such link, or the new id is already linked to the task.
    /// </summary>
    public bool RebindSession(string id, string oldSessionId, string newSessionId, int? pid = null, long? startedAtMs = null)
    {
        if (Get(id) is not { } item || item.Sessions.Find(s => s.SessionId == oldSessionId) is null) return false;
        if (oldSessionId == newSessionId || item.Sessions.Any(s => s.SessionId == newSessionId)) return false;
        return Update(id, t =>
        {
            SessionLink link = t.Sessions.First(s => s.SessionId == oldSessionId);
            link.FormerIds.Add(oldSessionId);
            link.SessionId = newSessionId;
            if (pid is not null) (link.Pid, link.StartedAtMs) = (pid, startedAtMs);
        });
    }

    /// <summary>Records the process a linked session is running in (so a later <c>/clear</c> can be followed), and its
    /// current title. Bookkeeping: saved without touching the history or the task's <see cref="TodoItem.UpdatedUtc"/>.</summary>
    public bool NoteSessionSeen(string id, string sessionId, int? pid, long? startedAtMs, string? title)
    {
        if (Get(id)?.Sessions.Find(s => s.SessionId == sessionId) is not { } link) return false;
        if (link.Pid == pid && link.StartedAtMs == startedAtMs && (title is null || link.Title == title)) return false;
        (link.Pid, link.StartedAtMs) = (pid, startedAtMs);
        if (title is not null) link.Title = title;
        Commit();
        return true;
    }

    public bool Delete(string id)
    {
        int removed = _items.RemoveAll(t => t.Id == id);
        if (removed == 0) return false;
        Commit();
        return true;
    }

    /// <summary>Deletes every item matching <paramref name="match"/> in one save. Returns how many went.</summary>
    public int DeleteWhere(Func<TodoItem, bool> match)
    {
        int removed = _items.RemoveAll(t => match(t));
        if (removed > 0) Commit();
        return removed;
    }

    /// <summary>Records reminder keys as shown (and clears fired snoozes) in one save, without bumping
    /// <see cref="TodoItem.UpdatedUtc"/>: firing a reminder isn't an edit.</summary>
    public void MarkFired(IEnumerable<(string Id, string Key)> fired)
    {
        bool any = false;
        foreach ((string id, string key) in fired)
        {
            if (Get(id) is not { } item) continue;
            if (key == Reminders.ReminderPlanner.SnoozeKey) { item.SnoozedUntilUtc = null; any = true; }
            else if (!item.FiredReminders.Contains(key)) { item.FiredReminders.Add(key); any = true; }
        }
        if (any) Commit();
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
            var file = new TodoFile { Version = TodoFile.CurrentVersion, Todos = _items };
            StateDirectory.WriteAtomic(_path, JsonSerializer.Serialize(file, TodoJsonContext.Default.TodoFile));
        }
        // Losing a write is better than crashing the tray; the log keeps the trace.
        catch (Exception ex) { Diagnostics.Swallowed(ex, "TodoStore.Save"); }
    }
}

/// <summary>The on-disk shape of <c>todos.json</c>.</summary>
public sealed class TodoFile
{
    public const int CurrentVersion = 1;
    public int Version { get; set; } = CurrentVersion;
    public List<TodoItem> Todos { get; set; } = [];
}

/// <summary>Source-generated JSON (trim/AOT-safe, so the M4 CLI can share it).</summary>
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UseStringEnumConverter = true)]
[JsonSerializable(typeof(TodoFile))]
internal sealed partial class TodoJsonContext : JsonSerializerContext;
