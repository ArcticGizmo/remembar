using Remembar.Reminders;
using Remembar.Todos;

namespace Remembar.Tests;

public sealed class TodoStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "remembar-tests-" + Guid.NewGuid().ToString("n"));
    private string FilePath => Path.Combine(_dir, "todos.json");

    public TodoStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best-effort cleanup */ }
    }

    [Fact]
    public void Round_trips_items_through_the_file()
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        TodoItem a = store.Add("call Bob", new DateOnly(2026, 12, 10), new TimeOnly(15, 0));
        store.Update(a.Id, t => t.ReminderMinutes = [60, 0]);
        store.Add("someday");

        TodoStore reloaded = TodoStore.LoadFrom(FilePath);
        Assert.Equal(2, reloaded.All.Count);
        TodoItem b = reloaded.Get(a.Id)!;
        Assert.Equal("call Bob", b.Title);
        Assert.Equal(new DateOnly(2026, 12, 10), b.DueDate);
        Assert.Equal(new TimeOnly(15, 0), b.DueTime);
        Assert.Equal([60, 0], b.ReminderMinutes);
        Assert.Null(reloaded.All[1].DueDate);
        Assert.Null(reloaded.All[1].ReminderMinutes); // "use the default" survives as null, not as an empty list
    }

    [Fact]
    public void Every_change_raises_Changed()
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        int changes = 0;
        store.Changed += () => changes++;
        TodoItem item = store.Add("x");
        store.SetCompleted(item.Id, true);
        store.Delete(item.Id);
        Assert.Equal(3, changes);
    }

    [Fact]
    public void Completing_clears_a_snooze()
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        TodoItem item = store.Add("x");
        store.Snooze(item.Id, DateTime.UtcNow.AddHours(1));
        store.SetCompleted(item.Id, true);
        Assert.Null(store.Get(item.Id)!.SnoozedUntilUtc);
        Assert.NotNull(store.Get(item.Id)!.CompletedUtc);
    }

    [Fact]
    public void Clearing_the_date_clears_the_time()
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        TodoItem item = store.Add("x", new DateOnly(2026, 12, 10), new TimeOnly(9, 0));
        store.Update(item.Id, t => t.DueDate = null);
        Assert.Null(store.Get(item.Id)!.DueTime);
    }

    [Fact]
    public void MarkFired_records_keys_once_and_clears_snoozes()
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        TodoItem item = store.Add("x");
        store.Snooze(item.Id, DateTime.UtcNow);
        store.MarkFired([(item.Id, "k1"), (item.Id, "k1"), (item.Id, ReminderPlanner.SnoozeKey)]);
        Assert.Equal(["k1"], store.Get(item.Id)!.FiredReminders);
        Assert.Null(store.Get(item.Id)!.SnoozedUntilUtc);
    }

    [Fact]
    public void DeleteWhere_removes_matches_in_one_change()
    {
        TodoStore store = TodoStore.LoadFrom(FilePath);
        TodoItem a = store.Add("a");
        store.Add("b");
        store.SetCompleted(a.Id, true);
        int changes = 0;
        store.Changed += () => changes++;
        Assert.Equal(1, store.DeleteWhere(t => t.Completed));
        Assert.Equal(1, changes);
        Assert.Equal(["b"], TodoStore.LoadFrom(FilePath).All.Select(t => t.Title));
    }

    [Fact]
    public void An_unreadable_file_is_kept_aside_rather_than_overwritten()
    {
        File.WriteAllText(FilePath, "{ not json");
        TodoStore store = TodoStore.LoadFrom(FilePath);
        Assert.Empty(store.All);
        Assert.Equal("{ not json", File.ReadAllText(TodoStore.UnreadableCopyPath(FilePath)));
    }
}
