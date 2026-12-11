namespace Remembar.Navigation;

/// <summary>
/// Browser-style back and forward over places visited (the main window's tabs and tasks). Visiting somewhere new drops
/// the forward trail; going back or forward skips places that no longer exist (a deleted task), via the
/// <c>exists</c> test each call takes. Pure, so it's tested without a window.
/// </summary>
public sealed class History<T> where T : notnull
{
    private readonly List<T> _back = [];
    private readonly List<T> _forward = [];
    private readonly int _capacity;

    public History(int capacity = 50) => _capacity = Math.Max(1, capacity);

    /// <summary>Where we are; default until the first <see cref="Visit"/>.</summary>
    public T? Current { get; private set; }

    private bool HasCurrent { get; set; }

    /// <summary>Goes somewhere new. Revisiting where we already are changes nothing (so the trail holds no repeats).</summary>
    public void Visit(T place)
    {
        if (HasCurrent && EqualityComparer<T>.Default.Equals(Current, place)) return;
        if (HasCurrent)
        {
            _back.Add(Current!);
            if (_back.Count > _capacity) _back.RemoveAt(0);
        }
        _forward.Clear();
        Current = place;
        HasCurrent = true;
    }

    public bool CanGoBack(Func<T, bool> exists) => _back.Any(exists);

    public bool CanGoForward(Func<T, bool> exists) => _forward.Any(exists);

    /// <summary>Steps back to the nearest place that still exists, dropping any that don't. Null when there's none (and
    /// nothing moves).</summary>
    public T? Back(Func<T, bool> exists) => Step(_back, _forward, exists);

    /// <summary>Steps forward to the nearest place that still exists. Null when there's none.</summary>
    public T? Forward(Func<T, bool> exists) => Step(_forward, _back, exists);

    /// <summary>Swaps every <paramref name="old"/> in the trail (and where we are) for <paramref name="replacement"/>: a
    /// draft that became a real task.</summary>
    public void Replace(T old, T replacement)
    {
        var eq = EqualityComparer<T>.Default;
        for (int i = 0; i < _back.Count; i++) if (eq.Equals(_back[i], old)) _back[i] = replacement;
        for (int i = 0; i < _forward.Count; i++) if (eq.Equals(_forward[i], old)) _forward[i] = replacement;
        if (HasCurrent && eq.Equals(Current, old)) Current = replacement;
    }

    private T? Step(List<T> from, List<T> to, Func<T, bool> exists)
    {
        if (!from.Any(exists)) return default;
        while (from.Count > 0)
        {
            T next = from[^1];
            from.RemoveAt(from.Count - 1);
            if (!exists(next)) continue; // gone: drop it, so it never comes back
            if (HasCurrent) to.Add(Current!);
            Current = next;
            return next;
        }
        return default;
    }
}
