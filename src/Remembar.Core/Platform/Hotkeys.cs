namespace Remembar.Platform;

/// <summary>Modifier keys held for a global hotkey to fire.</summary>
[Flags]
public enum HotkeyModifiers
{
    None    = 0,
    Alt     = 1,
    Control = 2,
    Shift   = 4,
    Win     = 8,
}

/// <summary>
/// The trigger key of a global hotkey. An enum rather than a raw virtual-key code so Core stays OS-agnostic.
/// The letter, digit and function-key ranges are contiguous so the Windows layer can map them by offset:
/// don't reorder them.
/// </summary>
public enum HotkeyKey
{
    Space,

    A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,

    D0, D1, D2, D3, D4, D5, D6, D7, D8, D9,

    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
}

/// <summary>A modifier combination plus a trigger key: the shape a global hotkey registers and settings persist.</summary>
public sealed record HotkeyChord(HotkeyModifiers Modifiers, HotkeyKey Key)
{
    /// <summary>The out-of-the-box quick-add chord: Alt+Shift+R.</summary>
    public static HotkeyChord DefaultQuickAdd { get; } = new(HotkeyModifiers.Alt | HotkeyModifiers.Shift, HotkeyKey.R);

    /// <summary>A human-readable rendering, e.g. <c>Alt+Shift+R</c>.</summary>
    public string Display()
    {
        var parts = new List<string>(5);
        if (Modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        parts.Add(Key switch
        {
            >= HotkeyKey.D0 and <= HotkeyKey.D9 => ((int)(Key - HotkeyKey.D0)).ToString(),
            _ => Key.ToString(),
        });
        return string.Join("+", parts);
    }
}
