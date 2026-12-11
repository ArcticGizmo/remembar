using System.Reflection;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Remembar.App.Services;
using Remembar.App.Views;
using Remembar.Platform;
using Remembar.Reminders;
using Remembar.Settings;
using Remembar.Todos;

namespace Remembar.App;

/// <summary>
/// The tray shell: loads the store and settings, paints with the palette theme, and wires the tray icon, the
/// quick-add hotkey, the reminder service and the toasts' buttons to the palette and the store. Tray-only; it
/// outlives its windows (<see cref="ShutdownMode.OnExplicitShutdown"/>).
/// </summary>
public sealed class App : Application
{
    private SettingsStore? _settingsStore;
    private AppSettings _settings = new();
    private TodoStore? _store;
    private INotifier? _notifier;
    private IStartupManager? _startup;
    private IGlobalHotkey? _hotkey;
    private ReminderService? _reminders;
    private QuickAddWindow? _palette;
    private TrayIcon? _tray;
    private NativeMenuItem? _loginItem;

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
        _notifier = PlatformServices.CreateNotifier();
        _notifier.Activated += a => Dispatcher.UIThread.Post(() => OnNotification(a));

        _palette = new QuickAddWindow(_store, () => _settings,
            PlatformServices.CreateForegroundActivator(), PlatformServices.CreateCursorLocator());
        _palette.CompletedOrDeleted += id => _notifier.RemoveReminder(id);

        BuildTray();

        _reminders = new ReminderService(_store, () => _settings, _notifier);
        _reminders.Ticked += OnTick;
        _reminders.Start(); // the startup digest, then live reminders

        RegisterHotkey();
        Program.Instance?.OnActivated(() => Dispatcher.UIThread.Post(ShowPalette));
    }

    private void ShowPalette() => _palette?.ShowPalette();

    private void RegisterHotkey()
    {
        _hotkey?.Dispose();
        _hotkey = PlatformServices.CreateGlobalHotkey();
        HotkeyChord chord = _settings.QuickAddHotkey;
        if (!_hotkey.Register(chord, () => Dispatcher.UIThread.Post(ShowPalette)))
        {
            _notifier?.ShowInfo("Shortcut unavailable",
                $"{chord.Display()} is taken by another app. Click the Remembar tray icon to add to-dos instead.",
                tag: "hotkey");
        }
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
            default:
                ShowPalette();
                break;
        }
    }

    // ── Tray ──────────────────────────────────────────────────────────────────────────────────────────────

    private void BuildTray()
    {
        var header = new NativeMenuItem($"Remembar {AppVersion}{(DevChrome.Active ? " (dev)" : "")}") { IsEnabled = false };
        var open = new NativeMenuItem($"Add or view to-dos\t{_settings.QuickAddHotkey.Display()}");
        open.Click += (_, _) => Dispatcher.UIThread.Post(ShowPalette);
        var digest = new NativeMenuItem("Show today's summary");
        digest.Click += (_, _) => Dispatcher.UIThread.Post(ShowDigestOrNothingDue);
        _loginItem = new NativeMenuItem("Start with Windows")
        {
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = _startup?.IsEnabled ?? false,
        };
        _loginItem.Click += (_, _) => Dispatcher.UIThread.Post(ToggleLogin);
        var exit = new NativeMenuItem("Exit");
        exit.Click += (_, _) => (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();

        _tray = new TrayIcon
        {
            Icon = DevChrome.TrayIcon(),
            ToolTipText = "Remembar",
            IsVisible = true,
            Menu = new NativeMenu
            {
                header, new NativeMenuItemSeparator(), open, digest, new NativeMenuItemSeparator(), _loginItem,
                new NativeMenuItemSeparator(), exit,
            },
        };
        _tray.Clicked += (_, _) => Dispatcher.UIThread.Post(ShowPalette);
        TrayIcon.SetIcons(this, new TrayIcons { _tray });
    }

    private void ShowDigestOrNothingDue()
    {
        if (_store is null || _reminders is null) return;
        Digest digest = Digest.Build(_store.All, DateTime.Now, _settings.DefaultReminderMinutes, _settings.AllDayReminderTime);
        if (digest.IsEmpty) _notifier?.ShowInfo("Nothing due", "No overdue, due-today or coming-up to-dos.", tag: ReminderService.DigestTag);
        else _reminders.ShowDigest(DateTime.Now);
    }

    private void ToggleLogin()
    {
        if (_startup is null || _loginItem is null) return;
        bool want = !_startup.IsEnabled;
        _startup.SetEnabled(want);
        _loginItem.IsChecked = _startup.IsEnabled;
        // StartupManager refuses to register a build-tree copy (it would hijack login from the installed one).
        if (want && !_startup.IsEnabled)
            _notifier?.ShowInfo("Not an installed copy", "Only an installed Remembar can start with Windows.", tag: "login");
    }

    // Bucket counts shift with the clock, so the tooltip refreshes on every reminder tick (and store change).
    private void OnTick()
    {
        if (_store is null) return;
        BucketCounts c = TodoBuckets.Count(_store.All, DateTime.Now, _settings.DefaultReminderMinutes, _settings.AllDayReminderTime);
        if (_tray is not null)
        {
            _tray.ToolTipText = c.Total == 0
                ? "Remembar: nothing outstanding"
                : $"Remembar: {c.Overdue} overdue · {c.Upcoming} coming up · {c.Other} later";
        }
        if (_palette is { IsVisible: true }) _palette.Refresh();
    }

    private void Teardown()
    {
        _hotkey?.Dispose();
        _reminders?.Dispose();
        if (_palette is not null) { _palette.AllowClose = true; _palette.Close(); }
        if (_tray is not null) _tray.IsVisible = false;
    }
}
