using Remembar.Todos;

namespace Remembar.Ipc;

/// <summary>What <see cref="TaskTarget.Resolve"/> found: one task, none, or several (<see cref="Matches"/>).</summary>
public sealed record TargetResult(TodoItem? Item, IReadOnlyList<TodoItem> Matches)
{
    public bool Found => Item is not null;
    public bool Ambiguous => Item is null && Matches.Count > 1;
}

/// <summary>
/// Finds the task a command means from what was typed after it: an id, the start of one (as <c>remembar list</c>
/// shows them), or words of its title. Resolved in the tray, against the live list, so an id can't go stale between a
/// read and an act.
/// </summary>
public static class TaskTarget
{
    /// <summary>The shortest id prefix taken as an id rather than as words. <c>list</c> shows <see cref="ShortIdLength"/>.</summary>
    public const int MinIdPrefix = 4;

    /// <summary>How much of an id <c>remembar list</c> shows.</summary>
    public const int ShortIdLength = 6;

    public static string ShortId(string id) => id.Length <= ShortIdLength ? id : id[..ShortIdLength];

    /// <summary>
    /// In order: an exact id (any task); a unique id prefix of at least <see cref="MinIdPrefix"/> hex digits; then words
    /// (<see cref="TaskViews.Matches"/>) among <paramref name="items"/>, done ones only when <paramref name="includeDone"/>.
    /// Several word matches resolve to the one whose title is exactly what was typed, if there's one; otherwise the result
    /// is ambiguous and lists them.
    /// </summary>
    public static TargetResult Resolve(IEnumerable<TodoItem> items, string target, bool includeDone = false)
    {
        var all = items as IReadOnlyList<TodoItem> ?? items.ToList();
        string t = target.Trim();
        if (t.Length == 0) return new TargetResult(null, []);

        if (all.FirstOrDefault(i => string.Equals(i.Id, t, StringComparison.OrdinalIgnoreCase)) is { } exact)
            return new TargetResult(exact, [exact]);

        if (t.Length >= MinIdPrefix && t.All(Uri.IsHexDigit))
        {
            var byId = all.Where(i => i.Id.StartsWith(t, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byId.Count == 1) return new TargetResult(byId[0], byId);
            if (byId.Count > 1) return new TargetResult(null, byId);
        }

        var words = all.Where(i => (includeDone || !i.Completed) && TaskViews.Matches(i, t)).ToList();
        if (words.Count == 1) return new TargetResult(words[0], words);
        if (words.Count > 1)
        {
            var titled = words.Where(i => string.Equals(i.Title.Trim(), t, StringComparison.OrdinalIgnoreCase)).ToList();
            if (titled.Count == 1) return new TargetResult(titled[0], words);
        }
        return new TargetResult(null, words);
    }
}
