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

    /// <summary>Keeps <see cref="TodoItem.Stage"/> and <see cref="TodoItem.Completed"/> saying the same thing.</summary>
    internal static void Normalise(TodoItem item)
    {
        if (item.Completed && item.Stage != TaskStage.Done) item.Stage = TaskStage.Done;
        else if (!item.Completed && item.Stage == TaskStage.Done) item.Stage = TaskStage.Todo;
    }

    /// <summary>Adds a new item and saves. Returns it.</summary>
    public TodoItem Add(string title, DateOnly? dueDate = null, TimeOnly? dueTime = null, string notes = "")
    {
        DateTime now = _clock.GetUtcNow().UtcDateTime;
        var item = new TodoItem
        {
            Title = title.Trim(),
            Notes = notes,
            DueDate = dueDate,
            DueTime = dueDate is null ? null : dueTime,
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        _items.Add(item);
        Commit();
        return item;
    }

    /// <summary>Applies <paramref name="edit"/> to the item with <paramref name="id"/>, stamps it and saves.
    /// Returns false when there's no such item.</summary>
    public bool Update(string id, Action<TodoItem> edit)
    {
        if (Get(id) is not { } item) return false;
        edit(item);
        if (item.DueDate is null) item.DueTime = null;
        if (item.Waiting is { FollowUpDate: null }) item.Waiting.FollowUpTime = null;
        Normalise(item);
        item.UpdatedUtc = _clock.GetUtcNow().UtcDateTime;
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
            t.Waiting = null; // nothing left to chase
        }
        if (!done) t.CompletedUtc = null;
        t.Completed = done;
        t.Stage = stage;
    });

    /// <summary>Flags a task as waiting on <paramref name="on"/> since now, following up at <paramref name="followUp"/>
    /// (null: no follow-up). Re-flagging (a nudge) restarts the "since".</summary>
    public bool SetWaiting(string id, string on, DateOnly? followUp, TimeOnly? followUpTime = null) => Update(id, t =>
        t.Waiting = new WaitingInfo
        {
            On = on.Trim(),
            SinceUtc = _clock.GetUtcNow().UtcDateTime,
            FollowUpDate = followUp,
            FollowUpTime = followUp is null ? null : followUpTime,
        });

    public bool ClearWaiting(string id) => Update(id, t => t.Waiting = null);

    public bool Snooze(string id, DateTime untilUtc) => Update(id, t => t.SnoozedUntilUtc = untilUtc);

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
