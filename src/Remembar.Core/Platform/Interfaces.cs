namespace Remembar.Platform;

/// <summary>
/// A process-wide keyboard shortcut registered with the OS, so it fires with no Remembar window focused.
/// Resolved by the composition root; dispose to unregister.
/// </summary>
public interface IGlobalHotkey : IDisposable
{
    /// <summary>
    /// Registers the chord and invokes <paramref name="onPressed"/> whenever it fires, on an arbitrary thread
    /// (marshal to the UI thread yourself). Returns false if the OS refused it (another app owns the chord).
    /// Call once per instance.
    /// </summary>
    bool Register(HotkeyChord chord, Action onPressed);
}

/// <summary>
/// Whether Remembar launches when the user signs in. The OS is the source of truth (on Windows an
/// <c>HKCU\…\Run</c> value), so this reads and writes it directly instead of mirroring a flag in settings.
/// </summary>
public interface IStartupManager
{
    bool IsEnabled { get; }

    /// <summary>Best-effort. Only an installed build may enable itself (a build-tree copy must never hijack login).</summary>
    void SetEnabled(bool enabled);
}

/// <summary>
/// Forces a window to the foreground with keyboard focus. A tray process is a background process to Windows,
/// so a window it summons (the quick-add palette) can't take typing on its own.
/// </summary>
public interface IForegroundActivator
{
    void ForceForeground(nint hwnd);

    /// <summary>
    /// Lets another process take the foreground. A second launch (which Windows gave foreground rights,
    /// because the user just started it) calls this before signalling the running tray, so the tray's palette
    /// can come to the front instead of opening behind the window the user launched from.
    /// </summary>
    void AllowAnyToTakeForeground();
}

/// <summary>What the user did to a notification (see <see cref="INotifier.Activated"/>).</summary>
/// <param name="Action">One of the <see cref="NotificationActions"/> names.</param>
/// <param name="TodoId">The item a reminder toast was about, or null.</param>
/// <param name="SnoozeChoice">The value picked in a reminder's snooze box (see <see cref="Reminders.SnoozeChoices"/>), or null.</param>
/// <param name="FlagId">The flag a revisit toast was about, or null.</param>
public sealed record NotificationActivation(string Action, string? TodoId, string? SnoozeChoice, string? FlagId = null);

/// <summary>The action names a notification can carry back.</summary>
public static class NotificationActions
{
    public const string Open = "open";
    public const string Complete = "complete";
    public const string Snooze = "snooze";

    /// <summary>A revisit's "Revisit later": push the flag's revisit date out.</summary>
    public const string RevisitLater = "revisit-later";

    /// <summary>A revisit's "Clear flag": take the flag off.</summary>
    public const string ClearFlag = "clear-flag";
}

/// <summary>A reminder notification for one item.</summary>
/// <param name="FlagId">Set for a flag's revisit (different buttons, and its own slot, so it doesn't replace the task's
/// due reminder or another flag's revisit).</param>
public sealed record ReminderNotice(string TodoId, string Title, string Body, string? FlagId = null);

/// <summary>
/// Raises OS notifications (the Windows Action Center). Best-effort by contract: a notification the OS drops
/// (notifications off, Focus Assist) must never fail the operation that raised it, so nothing here throws.
/// </summary>
public interface INotifier
{
    /// <summary>Shows a reminder for one item, with Done / Snooze / Open. Showing another reminder for the same
    /// item replaces the first rather than stacking beside it.</summary>
    void ShowReminder(ReminderNotice notice);

    /// <summary>Shows an informational notification; clicking it raises <see cref="Activated"/> with
    /// <paramref name="action"/> when one is given. A non-null <paramref name="tag"/> replaces an earlier
    /// notification with the same tag.</summary>
    void ShowInfo(string title, string body, string? action = null, string? tag = null);

    /// <summary>Withdraws the reminder for an item (it was completed or deleted elsewhere).</summary>
    void RemoveReminder(string todoId);

    /// <summary>Raised when the user clicks a notification or one of its buttons. May fire on a background thread.</summary>
    event Action<NotificationActivation>? Activated;
}

/// <summary>Where the mouse pointer is, in physical screen pixels: so the palette opens on the monitor you're on.</summary>
public interface ICursorLocator
{
    /// <summary>The pointer's position, or null if the OS won't say.</summary>
    (int X, int Y)? Position();
}

/// <summary>
/// Which Windows virtual desktop a window is on, so the main window can be one-per-desktop: opening it on a desktop
/// that already has one focuses that one, and opening it on a desktop that doesn't makes a new one there, rather
/// than dragging you back to wherever the first was opened.
/// </summary>
public interface IVirtualDesktops
{
    /// <summary>True when <paramref name="hwnd"/> is on the desktop the user is looking at. True as well when the OS
    /// can't say (no virtual-desktop support, the shell restarting), so the caller falls back to reusing a window.</summary>
    bool IsOnCurrentDesktop(nint hwnd);
}

/// <summary>Window styles the strip and its card need, behind an interface like every other OS capability.</summary>
public interface IWindowChrome
{
    /// <summary>
    /// Makes <paramref name="hwnd"/> a tool window that never takes activation: no taskbar or Alt+Tab entry, clicking it
    /// doesn't steal focus from what you're typing in, and (because Windows only assigns taskbar-style windows to a
    /// virtual desktop) it shows on every virtual desktop. Perch's overlay works the same way.
    /// </summary>
    void MakeToolWindowNoActivate(nint hwnd);
}

/// <summary>Whether a process is still running: how a Claude Code session file's process is told to be alive.</summary>
public interface IProcessProbe
{
    /// <summary>True when <paramref name="pid"/> is a live process and, when <paramref name="startedUtc"/> is given, not a
    /// later process that inherited a recycled pid (one that started well after that).</summary>
    bool IsAlive(int pid, DateTime? startedUtc);
}

/// <summary>How a terminal launch for a Claude session went.</summary>
public enum LaunchOutcome
{
    Started,
    /// <summary>The <c>claude</c> CLI isn't on PATH.</summary>
    NoClaude,
    /// <summary>The session's folder doesn't exist.</summary>
    NoFolder,
    /// <summary>The account's path or the prompt holds something that can't safely go on a command line.</summary>
    Unsafe,
    /// <summary>No terminal would start.</summary>
    Failed,
}

/// <summary>Opens a terminal running Claude Code: Windows Terminal, else a console window.</summary>
public interface IClaudeLauncher
{
    /// <summary>Runs <c>claude &lt;claudeArgs&gt;</c> (already-checked tokens) in <paramref name="cwd"/>, under
    /// <paramref name="configDir"/> as <c>CLAUDE_CONFIG_DIR</c> when given, with <paramref name="prompt"/> as its opening
    /// prompt when given.</summary>
    LaunchOutcome Launch(string cwd, string claudeArgs, string? configDir, string? prompt);
}

/// <summary>
/// Perch, when installed: hands it a Claude session to bring forward (if running) or open (in its window or a terminal),
/// over its control pipe, or by starting it with the request when it isn't running.
/// </summary>
public interface IPerch
{
    /// <summary>True when perch is installed (its exe was found).</summary>
    bool IsInstalled { get; }

    /// <summary>Asks perch to open <paramref name="sessionId"/> in <paramref name="cwd"/>. Blocks while perch answers (it
    /// may wait a few seconds for its first scan), so call it off the UI thread. Never throws.</summary>
    Remembar.Claude.PerchReply Open(string cwd, string sessionId, Remembar.Claude.PerchTarget target);
}

/// <summary>Spots a full-screen app (a game, a video, a presentation) in front, so the strip can step aside.</summary>
public interface IFullscreenDetector
{
    /// <summary>The bounds of the monitor a full-screen foreground window covers, or null when the foreground window
    /// isn't full screen (or is the desktop, or one of ours).</summary>
    Remembar.Strip.ScreenRect? FullscreenMonitor();
}

/// <summary>
/// The monitors as the OS has them right now, and word when that changes: a monitor added or removed, a resolution or
/// arrangement change, or a <b>working area</b> change (the taskbar resized or moved, or another app's docked bar,
/// such as perch's sidebar, growing or shrinking). The strip hangs off the working area's edge, so it must follow.
/// </summary>
/// <remarks>Read live rather than from the UI toolkit, whose screen list is cached and isn't refreshed when only the
/// working area moves.</remarks>
public interface IDisplays : IDisposable
{
    /// <summary>Every monitor: bounds and working area in physical pixels, and its scale.</summary>
    IReadOnlyList<Remembar.Strip.ScreenInfo> Current();

    /// <summary>Something about the monitors may have changed. Raised on an arbitrary thread, often several times for
    /// one change (marshal, and settle, yourself).</summary>
    event Action? Changed;

    /// <summary>Starts listening. Call once.</summary>
    void Start();
}

/// <summary>How opening a link from a note went.</summary>
public enum OpenOutcome
{
    /// <summary>The page, file or folder opened.</summary>
    Opened,
    /// <summary>It's a program or script, so its folder opened with it selected instead of running it.</summary>
    Revealed,
    /// <summary>The file or folder isn't there.</summary>
    Missing,
    /// <summary>Not something that can be opened (see <see cref="Markdown.LinkTargets.Resolve"/>).</summary>
    NotALink,
    /// <summary>The OS wouldn't open it.</summary>
    Failed,
}

/// <summary>
/// Opens a link from a note: a web page in the browser, a file in its app, a folder in Explorer. A program or script is
/// shown in its folder, never run (<see cref="Markdown.LinkTargets.ShouldReveal"/>).
/// </summary>
public interface ILinkOpener
{
    OpenOutcome Open(string target);

    /// <summary>A web page in a new window of the default browser (a middle-click). Anything else, or a browser it
    /// doesn't know how to ask, opens as <see cref="Open"/> does.</summary>
    OpenOutcome OpenInNewWindow(string target);

    /// <summary>Opens the folder a path is in, with it selected.</summary>
    OpenOutcome Reveal(string target);
}
