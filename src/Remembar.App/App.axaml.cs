using System.Globalization;
using System.Reflection;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Remembar.App.Services;
using Remembar.App.Views;
using Remembar.Ipc;
using Remembar.Platform;
using Remembar.Reminders;
using Remembar.Settings;
using Remembar.Store;
using Remembar.Todos;

namespace Remembar.App;

/// <summary>
/// The tray shell and the windows' <see cref="IAppShell"/>: loads the store and settings, paints with the palette
/// theme, and wires the tray icon, the quick-add hotkey, the reminder service, the toasts' buttons, the palette
/// and the per-desktop main windows together. Tray-only; it outlives its windows
/// (<see cref="ShutdownMode.OnExplicitShutdown"/>).
/// </summary>
public sealed class App : Application, IAppShell
{
    private SettingsStore? _settingsStore;
    private AppSettings _settings = new();
    private TodoStore? _store;
    private Remembar.Notes.NoteStore? _notes;
    private Remembar.Meetings.MeetingStore? _meetings;
    private INotifier? _notifier;
    private IStartupManager? _startup;
    private IGlobalHotkey? _hotkey;
    private ReminderService? _reminders;
    private QuickAddWindow? _palette;
    private MainWindowHost? _windows;
    private StripController? _strip;
    private ControlServer? _control;
    private UpdateService? _updates;
    private ClaudeSessionsService? _sessions;
    private NativeMenuItem? _updateItem;
    private NativeMenuItem? _stripItem;
    private TrayIcon? _tray;
    private NativeMenuItem? _paletteItem;
    private string _appliedTheme = "";

    internal static string AppVersion =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0] ?? "0.0.0";

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.Exit += (_, _) => Teardown();
            try { Startup(); }
            catch (Exception ex)
            {
                Diagnostics.Swallowed(ex, "App.Startup");
                desktop.Shutdown(1);
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void Startup()
    {
        _settingsStore = new SettingsStore();
        bool firstRun = _settingsStore.IsFirstRun;
        _settings = _settingsStore.Load();

        // Before any window is built: registers every token brush in Application.Resources.
        ThemeManager.Initialize(this, PaletteCatalog.Find(_settings.Theme) ?? PaletteCatalog.Default);
        _appliedTheme = _settings.Theme;

        // Run at login by default. Seeded once on first run (and the settings file written) so a later opt-out
        // sticks; afterwards an enabled entry is re-asserted, which heals a Run value left pointing at an old
        // install location. Only an installed build ever writes it (see StartupManager).
        _startup = PlatformServices.CreateStartupManager();
        if (firstRun)
        {
            _startup.SetEnabled(true);
            _settingsStore.Save(_settings);
        }
        else if (_startup.IsEnabled) _startup.SetEnabled(true);

        if (_settings.LastSeenVersion != AppVersion)
        {
            _settings.LastSeenVersion = AppVersion;
            _settingsStore.Save(_settings);
        }

        _store = TodoStore.Load();
        _notes = Remembar.Notes.NoteStore.Load();
        _meetings = Remembar.Meetings.MeetingStore.Load();
        _sessions = new ClaudeSessionsService(this, PlatformServices.CreateProcessProbe(), PlatformServices.CreateClaudeLauncher(),
            PlatformServices.CreatePerch());
        _notifier = PlatformServices.CreateNotifier();
        _notifier.Activated += a => Dispatcher.UIThread.Post(() => OnNotification(a));

        IForegroundActivator activator = PlatformServices.CreateForegroundActivator();
        _palette = new QuickAddWindow(this, activator, PlatformServices.CreateCursorLocator());
        _windows = new MainWindowHost(() => new MainWindow(this), PlatformServices.CreateVirtualDesktops(), activator);

        _strip = new StripController(this, PlatformServices.CreateWindowChrome(), PlatformServices.CreateFullscreenDetector(),
            PlatformServices.CreateDisplays());

        BuildTray();
        _strip.Apply();

        _reminders = new ReminderService(_store, () => _settings, _notifier);
        _reminders.Ticked += OnTick;
        _reminders.Start(); // records reminders missed while closed, then fires live ones
        if (_settings.StartupDigest) ShowSummary(startup: true);

        RegisterHotkey(_settings.QuickAddHotkey, notifyOnFailure: true);
        Program.Instance?.OnActivated(() => Dispatcher.UIThread.Post(ShowPalette));
        StartControlServer();

        _updates = new UpdateService(_settings, () => _settingsStore.Save(_settings), _notifier, PrepareForRestart);
        _updates.Changed += UpdateTrayLabels;
        UpdateTrayLabels();
        _updates.Start();
    }

    // The updater is about to replace this process: let go of everything a new copy needs (the single-instance claim,
    // the pipe, the hotkey, the tray icon) and close the windows without asking.
    private void PrepareForRestart()
    {
        Teardown();
        Program.Instance?.Dispose();
    }

    // The CLI's way in (remembar add / list / done / snooze / open / watch). Requests run on the UI thread, where the
    // store lives; watchers hear about every store change and every tick (buckets move with the clock).
    private void StartControlServer()
    {
        var handler = new ControlHandler(_store!, () => _settings, TimeProvider.System, () => CultureInfo.CurrentCulture, AppVersion)
        {
            OpenWindow = id => OpenWindow(MainPage.Tasks, id),
            ShowQuickAdd = ShowPalette,
            NewNote = OpenNewNote,
            ItemGone = ItemGone,
            FindSession = link => _sessions!.Find(link),
        };
        _control = new ControlServer(ControlEndpoint.Default, handler, a => Dispatcher.UIThread.InvokeAsync(a).GetTask());
        _store!.Changed += _control.Publish;
        _control.Start();
    }

    // ── IAppShell ─────────────────────────────────────────────────────────────────────────────────────────

    TodoStore IAppShell.Store => _store!;
    Remembar.Notes.NoteStore IAppShell.Notes => _notes!;
    Remembar.Meetings.MeetingStore IAppShell.Meetings => _meetings!;
    AppSettings IAppShell.Settings => _settings;
    IStartupManager IAppShell.Startup => _startup!;
    string IAppShell.DataFolder => StateDirectory.Path;
    IUpdater IAppShell.Updates => _updates!;
    IClaudeSessions IAppShell.Sessions => _sessions!;
    private readonly ILinkOpener _links = PlatformServices.CreateLinkOpener();
    ILinkOpener IAppShell.Links => _links;
    void IAppShell.Exit() => (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();

    Remembar.Claude.ClaudeConfigSet IAppShell.ClaudeConfigs() => Remembar.Claude.ClaudeConfigSet.Build(
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        _settings.ClaudeConfigDirs, labels: _settings.ClaudeConfigLabels);

    Remembar.Claude.PerchClaudeConfig? IAppShell.Perch() => Remembar.Claude.PerchClaudeConfig.Load(
        Remembar.Claude.PerchClaudeConfig.FolderIn(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)));

    public event Action? SettingsChanged;

    public void SaveSettings()
    {
        _settingsStore?.Save(_settings);
        if (_settings.Theme != _appliedTheme && PaletteCatalog.Find(_settings.Theme) is { } palette)
        {
            ThemeManager.Current?.Apply(palette);
            _appliedTheme = _settings.Theme;
        }
        _reminders?.Reschedule(); // default reminders or the all-day time may have moved the next deadline
        _strip?.Apply();
        _strip?.Refresh();
        if (_stripItem is not null) _stripItem.IsChecked = _settings.ShowStrip;
        SettingsChanged?.Invoke();
    }

    public bool TrySetHotkey(HotkeyChord chord)
    {
        HotkeyChord previous = _settings.QuickAddHotkey;
        if (RegisterHotkey(chord, notifyOnFailure: false))
        {
            _settings.QuickAddHotkey = chord;
            UpdateTrayLabels();
            SaveSettings();
            return true;
        }
        RegisterHotkey(previous, notifyOnFailure: false);
        return false;
    }

    public void SuspendHotkey()
    {
        _hotkey?.Dispose();
        _hotkey = null;
    }

    public void ResumeHotkey()
    {
        if (_hotkey is null) RegisterHotkey(_settings.QuickAddHotkey, notifyOnFailure: false);
    }

    public void ShowPalette() => _palette?.ShowPalette();

    public void OpenWindow(MainPage page, string? itemId = null)
    {
        _palette?.Dismiss();
        _windows?.Open(page, itemId);
    }

    public void OpenNewNote()
    {
        _palette?.Dismiss();
        _windows?.Open(MainPage.Notes, null, w => w.NewNote());
    }

    public void ItemGone(string id) => _notifier?.RemoveReminder(id);

    // ── Hotkey ────────────────────────────────────────────────────────────────────────────────────────────

    private bool RegisterHotkey(HotkeyChord chord, bool notifyOnFailure)
    {
        _hotkey?.Dispose();
        _hotkey = PlatformServices.CreateGlobalHotkey();
        if (_hotkey.Register(chord, () => Dispatcher.UIThread.Post(ShowPalette))) return true;

        _hotkey.Dispose();
        _hotkey = null;
        if (notifyOnFailure)
        {
            _notifier?.ShowInfo("Shortcut unavailable",
                $"{chord.Display()} is taken by another app. Pick another in Remembar's settings.",
                tag: "hotkey");
        }
        return false;
    }

    // ── Notifications ─────────────────────────────────────────────────────────────────────────────────────

    private void OnNotification(NotificationActivation a)
    {
        if (_store is null) return;
        switch (a.Action)
        {
            case NotificationActions.Complete when a.TodoId is { } doneId:
                _store.SetCompleted(doneId, true);
                break;
            case NotificationActions.Snooze when a.TodoId is { } snoozeId:
                DateTime until = SnoozeChoices.Resolve(a.SnoozeChoice, DateTime.Now, _settings.AllDayReminderTime);
                _store.Snooze(snoozeId, until.ToUniversalTime());
                break;
            case NotificationActions.RevisitLater when a is { TodoId: { } laterId, FlagId: { } laterFlag }:
                // Looked at, not settled: the next revisit is the default interval away.
                _store.RevisitLater(laterId, laterFlag, DateOnly.FromDateTime(DateTime.Now), _settings.FollowUpDays);
                break;
            case NotificationActions.ClearFlag when a is { TodoId: { } clearId, FlagId: { } clearFlag }:
                _store.RemoveFlag(clearId, clearFlag);
                break;
            case UpdateService.NotificationAction:
                _updates?.UpdateNow();
                break;
            case NotificationActions.Open when a.TodoId is { } openId && _store.Get(openId) is { Completed: false }:
                // A reminder's body: open that item in the full window.
                OpenWindow(MainPage.Tasks, openId);
                break;
            default:
                ShowPalette(); // the digest, or an item since completed
                break;
        }
    }

    // ── Tray ──────────────────────────────────────────────────────────────────────────────────────────────

    private void BuildTray()
    {
        var header = new NativeMenuItem($"Remembar {AppVersion}{(DevChrome.Active ? " (dev)" : "")}") { IsEnabled = false };
        _paletteItem = new NativeMenuItem();
        _paletteItem.Click += (_, _) => Dispatcher.UIThread.Post(ShowPalette);
        var open = new NativeMenuItem("Open Remembar");
        open.Click += (_, _) => Dispatcher.UIThread.Post(() => OpenWindow(MainPage.Tasks));
        var digest = new NativeMenuItem("Show today's summary");
        digest.Click += (_, _) => Dispatcher.UIThread.Post(() => ShowSummary(startup: false));
        _stripItem = new NativeMenuItem("Show strip") { ToggleType = MenuItemToggleType.CheckBox, IsChecked = _settings.ShowStrip };
        _stripItem.Click += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            _settings.ShowStrip = !_settings.ShowStrip;
            SaveSettings();
        });
        var settings = new NativeMenuItem("Settings…");
        settings.Click += (_, _) => Dispatcher.UIThread.Post(() => OpenWindow(MainPage.Settings));
        _updateItem = new NativeMenuItem("Check for updates…");
        _updateItem.Click += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (_updates is null) return;
            if (_updates.PendingVersion is not null) _updates.UpdateNow();
            else _updates.Check(notify: true);
        });
        var exit = new NativeMenuItem("Exit");
        exit.Click += (_, _) => ((IAppShell)this).Exit();

        _tray = new TrayIcon
        {
            Icon = DevChrome.TrayIcon(),
            ToolTipText = "Remembar",
            IsVisible = true,
            Menu = new NativeMenu
            {
                header, new NativeMenuItemSeparator(),
                _paletteItem, open, digest, new NativeMenuItemSeparator(),
                _stripItem, settings, _updateItem, new NativeMenuItemSeparator(),
                exit,
            },
        };
        _tray.Clicked += (_, _) => Dispatcher.UIThread.Post(ShowPalette);
        TrayIcon.SetIcons(this, new TrayIcons { _tray });
        UpdateTrayLabels();
    }

    private void UpdateTrayLabels()
    {
        if (_paletteItem is not null) _paletteItem.Header = $"Quick add\t{_settings.QuickAddHotkey.Display()}";
        if (_updateItem is not null && _updates is not null)
        {
            // Running: its stage. Found: the version, and clicking installs it. Otherwise: check. A local test feed says so.
            _updateItem.Header = _updates.Progress is { } p
                ? (p.Percent is { } pct ? $"{p.Caption} {pct}%" : p.Caption)
                : _updates.PendingVersion is { } v ? (_updates.SelfUpdates ? $"Update to {v}" : $"{v} is available")
                : "Check for updates…";
            if (_updates.FeedWarning is not null && _updates.Progress is null) _updateItem.Header += " (local feed)";
            _updateItem.IsEnabled = _updates.Progress is null;
        }
    }

    /// <summary>
    /// The summary of what's overdue, due today and coming up: a card beside the strip when it's showing, otherwise a
    /// notification. At start-up an empty summary says nothing; asked for from a menu, it says "Nothing due".
    /// </summary>
    private void ShowSummary(bool startup)
    {
        if (_store is null || _reminders is null) return;
        Digest digest = Digest.Build(_store.All.Where(TaskViews.IsMine), DateTime.Now, _settings.DefaultReminderMinutes, _settings.AllDayReminderTime);
        if (startup && digest.IsEmpty) return;
        if (_strip?.ShowDigest(digest) == true) return;
        if (digest.IsEmpty) _notifier?.ShowInfo("Nothing due", "No overdue, due-today or coming-up tasks.", tag: ReminderService.DigestTag);
        else _reminders.ShowDigest(DateTime.Now);
    }

    // Bucket counts shift with the clock, so the tooltip and open windows refresh on every reminder tick.
    private void OnTick()
    {
        if (_store is null) return;
        BucketCounts c = TodoBuckets.Count(_store.All.Where(TaskViews.IsMine), DateTime.Now, _settings.DefaultReminderMinutes, _settings.AllDayReminderTime);
        if (_tray is not null)
        {
            _tray.ToolTipText = c.Total == 0
                ? "Remembar: nothing outstanding"
                : $"Remembar: {c.Overdue} overdue · {c.Upcoming} coming up · {c.Other} later";
        }
        if (_palette is { IsVisible: true }) _palette.Refresh();
        _strip?.Refresh();
        _windows?.RefreshAll();
        _control?.Publish();
    }

    private bool _tornDown;

    // Once only: an update tears down before the process exits, and exiting would otherwise do it again.
    private void Teardown()
    {
        if (_tornDown) return;
        _tornDown = true;
        _updates?.Dispose();
        _control?.Dispose();
        _hotkey?.Dispose();
        _reminders?.Dispose();
        _windows?.CloseAll();
        _strip?.Dispose();
        if (_palette is not null) { _palette.AllowClose = true; _palette.Close(); }
        if (_tray is not null) _tray.IsVisible = false;
    }
}
