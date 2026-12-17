using System.Text.Json;
using System.Text.Json.Serialization;
using Remembar.Platform;
using Remembar.Store;
using Remembar.Strip;

namespace Remembar.Settings;

/// <summary>User settings, persisted as <c>settings.json</c> in the <see cref="StateDirectory"/>.</summary>
public sealed class AppSettings
{
    /// <summary>The reminders an item gets when it doesn't set its own: minutes before its due point.
    /// Default: one day before (the user works in day scales). Add 0 to also remind at the due point.</summary>
    public List<int> DefaultReminderMinutes { get; set; } = [24 * 60];

    /// <summary>The time of day an all-day item's reminders count back from (and its "due point").</summary>
    public TimeOnly AllDayReminderTime { get; set; } = new(9, 0);

    /// <summary>When a task is flagged "waiting on…", how many days ahead its follow-up defaults to (and how far
    /// "Nudged, wait again" pushes it).</summary>
    public int FollowUpDays { get; set; } = 2;

    /// <summary>The global chord that opens the quick-add palette.</summary>
    public HotkeyChord QuickAddHotkey { get; set; } = HotkeyChord.DefaultQuickAdd;

    /// <summary>Show the strip: the narrow always-on bar on a screen edge counting overdue / coming up / later.</summary>
    public bool ShowStrip { get; set; } = true;

    /// <summary>Where the strip was last dropped. Null: the default (primary monitor, right edge).</summary>
    public StripPlacement? StripPlacement { get; set; }

    /// <summary>Show the start-up summary when the tray starts (as a card beside the strip, or a notification
    /// when the strip is off).</summary>
    public bool StartupDigest { get; set; } = true;

    /// <summary>The palette id (ArcticGizmo.Avalonia.Palette) the app paints with.</summary>
    public string Theme { get; set; } = "aurora-dark";

    /// <summary>The version that last ran here, for one-off upgrade behaviour.</summary>
    public string? LastSeenVersion { get; set; }

    /// <summary>A newer version the updater found and hasn't applied yet, so the tray and Settings still offer it
    /// after a restart, and its notification isn't shown twice. Null when none is waiting.</summary>
    public string? PendingUpdateVersion { get; set; }

    /// <summary>Claude Code config dirs (accounts) to find sessions in besides the primary (<c>~/.claude</c>), as the user
    /// added them in Settings → Claude. Ignored while <c>CLAUDE_CONFIG_DIR</c> pins the set to one dir.</summary>
    public List<string> ClaudeConfigDirs { get; set; } = [];

    /// <summary>The user's names for Claude config dirs, keyed by real path.</summary>
    public List<Claude.ConfigDirLabel> ClaudeConfigLabels { get; set; } = [];

    /// <summary>Where a linked session that isn't running opens: Remembar's own terminal launch, or through perch (when
    /// it's installed; otherwise Remembar's).</summary>
    public SessionOpener OpenSessionsWith { get; set; } = SessionOpener.Terminal;

    /// <summary>The Tasks list and the board show other people's tasks (meeting actions) too. Off: only yours. The strip
    /// and the start-up summary are always only yours.</summary>
    public bool ShowEveryonesTasks { get; set; }

    /// <summary>The Notes list's order, as last picked there.</summary>
    public Notes.NoteSort NoteSort { get; set; } = Notes.NoteSort.Created;
}

/// <summary>What resumes a stopped Claude session.</summary>
public enum SessionOpener
{
    /// <summary>Remembar opens Windows Terminal itself.</summary>
    Terminal,

    /// <summary>Perch opens a terminal (its terminal choice, and the account it remembers).</summary>
    PerchTerminal,

    /// <summary>Perch's own session window.</summary>
    PerchWindow,
}

/// <summary>Loads and saves <see cref="AppSettings"/>. Best-effort: a missing or corrupt file yields defaults.</summary>
public sealed class SettingsStore
{
    public string Path { get; }

    public SettingsStore() : this(StateDirectory.Combine("settings.json")) { }

    public SettingsStore(string path) => Path = path;

    /// <summary>True when no settings file exists yet, i.e. this is the first run.</summary>
    public bool IsFirstRun => !File.Exists(Path);

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(Path)) return new AppSettings();
            return JsonSerializer.Deserialize(File.ReadAllText(Path), SettingsJsonContext.Default.AppSettings)
                   ?? new AppSettings();
        }
        catch (Exception ex)
        {
            Diagnostics.Swallowed(ex, "SettingsStore.Load");
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        try { StateDirectory.WriteAtomic(Path, JsonSerializer.Serialize(settings, SettingsJsonContext.Default.AppSettings)); }
        catch (Exception ex) { Diagnostics.Swallowed(ex, "SettingsStore.Save"); }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;
