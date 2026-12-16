using Remembar.Platform;
using Remembar.Settings;
using Remembar.Todos;

namespace Remembar.App.Services;

/// <summary>The pages of the main window.</summary>
/// <remarks>In tab order, left to right, with Settings last: page transitions slide by this order.</remarks>
public enum MainPage { Tasks, Kanban, Calendar, Meetings, Actions, Notes, Settings }

/// <summary>
/// What the windows need from the app: the shared store and settings, and the app-wide actions (apply settings,
/// rebind the hotkey, open the palette or a main window). <see cref="App"/> implements it; the headless renderer
/// supplies a fake, so every window can be posed offscreen without a tray, hotkey or toast.
/// </summary>
internal interface IAppShell
{
    TodoStore Store { get; }

    /// <summary>The meetings (the Meetings tab): minutes, whose actions are tasks in <see cref="Store"/>.</summary>
    Remembar.Meetings.MeetingStore Meetings { get; }

    /// <summary>The notes (the Notes tab): free text, apart from the tasks.</summary>
    Remembar.Notes.NoteStore Notes { get; }

    /// <summary>The live settings object. Edit it, then call <see cref="SaveSettings"/>.</summary>
    AppSettings Settings { get; }

    IStartupManager Startup { get; }

    /// <summary>Where the task list and settings live, for Settings → About.</summary>
    string DataFolder { get; }

    /// <summary>The in-app updater, for Settings → About.</summary>
    IUpdater Updates { get; }

    /// <summary>The Claude Code config dirs (accounts) as the settings and <c>CLAUDE_CONFIG_DIR</c> have them now.</summary>
    Remembar.Claude.ClaudeConfigSet ClaudeConfigs();

    /// <summary>What perch knows about Claude config dirs, or null when perch isn't installed. Read fresh each call.</summary>
    Remembar.Claude.PerchClaudeConfig? Perch();

    /// <summary>Claude Code sessions: to link to tasks, and the state of the linked ones.</summary>
    IClaudeSessions Sessions { get; }

    /// <summary>Opens the links in notes: web pages, files and folders.</summary>
    ILinkOpener Links { get; }

    /// <summary>Persists <see cref="Settings"/> and applies what changed (theme, reminder schedule, labels), then
    /// raises <see cref="SettingsChanged"/>.</summary>
    void SaveSettings();

    event Action? SettingsChanged;

    /// <summary>Registers <paramref name="chord"/> as the quick-add shortcut and saves it. False (and the old chord
    /// kept) when the OS refuses it because another app owns it.</summary>
    bool TrySetHotkey(HotkeyChord chord);

    /// <summary>Releases the global shortcut while a new one is being typed, so pressing the current chord in the
    /// capture box isn't swallowed by the hotkey. <see cref="ResumeHotkey"/> puts it back.</summary>
    void SuspendHotkey();

    void ResumeHotkey();

    void ShowPalette();

    /// <summary>Opens the main window on this virtual desktop (reusing the one already here, if any) at
    /// <paramref name="page"/>, optionally with <paramref name="itemId"/> selected.</summary>
    void OpenWindow(MainPage page, string? itemId = null);

    /// <summary>Opens the main window on this virtual desktop at the Notes tab, with a new note ready to type in (the
    /// strip's note button).</summary>
    void OpenNewNote();

    /// <summary>An item was completed or deleted from a window: withdraw any reminder toast still showing for it.</summary>
    void ItemGone(string id);

    /// <summary>Quits Remembar altogether (the tray's and the strip's Exit): no tray, strip or reminders until it's
    /// started again.</summary>
    void Exit();
}
