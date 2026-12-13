using System.Diagnostics;
using System.Globalization;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Remembar.App.Services;
using Remembar.Platform;

namespace Remembar.App.Views;

/// <summary>
/// Settings: the quick-add shortcut, default reminders and the all-day time, start-up behaviour, theme, and where
/// the data lives. Every control saves on change through <see cref="IAppShell.SaveSettings"/>, which applies it
/// live (no Save button).
/// </summary>
internal sealed class SettingsPage : ScrollViewer
{
    private readonly IAppShell _shell;

    /// <summary>The Claude card, for the headless renderer.</summary>
    internal ClaudeSettingsCard Claude { get; }

    // Fluent styles a ScrollViewer by its exact type, so a subclass must claim that type to get the template (the
    // scroll presenter and bars). Without this the page laid out unscrollable: extent 0, wheel ignored.
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    public SettingsPage(IAppShell shell)
    {
        _shell = shell;
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        var s = shell.Settings;

        // Quick add
        var hotkey = new HotkeyBox(shell);

        // Reminders
        var defaults = new ReminderListEditor(s.DefaultReminderMinutes, list =>
        {
            s.DefaultReminderMinutes = list;
            shell.SaveSettings();
        });
        var allDay = new TimePicker
        {
            SelectedTime = s.AllDayReminderTime.ToTimeSpan(),
            MinuteIncrement = 15,
            ClockIdentifier = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H') ? "24HourClock" : "12HourClock",
        };
        allDay.SelectedTimeChanged += (_, _) =>
        {
            if (allDay.SelectedTime is not { } t) return;
            s.AllDayReminderTime = TimeOnly.FromTimeSpan(t);
            shell.SaveSettings();
        };

        var followUp = new NumericUpDown
        {
            Value = s.FollowUpDays,
            Minimum = 1,
            Maximum = 60,
            Increment = 1,
            FormatString = "0",
            Width = 120,
        };
        followUp.ValueChanged += (_, _) =>
        {
            if (followUp.Value is not { } v) return;
            s.FollowUpDays = (int)v;
            shell.SaveSettings();
        };

        // Start-up
        var login = new CheckBox { Content = "Start Remembar when I sign in to Windows", IsChecked = shell.Startup.IsEnabled };
        var loginNote = Ui.Muted("Only an installed copy can start with Windows.", 11.5);
        loginNote.IsVisible = false;
        login.IsCheckedChanged += (_, _) =>
        {
            bool want = login.IsChecked == true;
            shell.Startup.SetEnabled(want);
            bool actual = shell.Startup.IsEnabled;
            loginNote.IsVisible = want && !actual;
            if (actual != want) login.IsChecked = actual;
        };
        var strip = new CheckBox { Content = "Show the strip on the edge of the screen", IsChecked = s.ShowStrip };
        strip.IsCheckedChanged += (_, _) => { s.ShowStrip = strip.IsChecked == true; shell.SaveSettings(); };
        var stripReset = Ui.TextButton("Put it back on the right", () => { s.StripPlacement = null; shell.SaveSettings(); });
        var digest = new CheckBox { Content = "Show a summary of what's due when Remembar starts", IsChecked = s.StartupDigest };
        digest.IsCheckedChanged += (_, _) => { s.StartupDigest = digest.IsChecked == true; shell.SaveSettings(); };

        // Appearance
        var palettes = PaletteCatalog.All.ToList();
        var theme = new ComboBox
        {
            ItemsSource = palettes.Select(p => $"{p.Name} · {(p.IsDark ? "Dark" : "Light")}").ToList(),
            SelectedIndex = Math.Max(0, palettes.FindIndex(p => p.Id == s.Theme)),
            Width = 260,
        };
        theme.SelectionChanged += (_, _) =>
        {
            if (theme.SelectedIndex < 0) return;
            s.Theme = palettes[theme.SelectedIndex].Id;
            shell.SaveSettings();
        };

        // About
        var folder = new TextBlock
        {
            Text = shell.DataFolder,
            FontSize = 12,
            Foreground = Ui.Brush(ThemeTokens.TextMuted),
            TextTrimming = TextTrimming.PrefixCharacterEllipsis, // a path keeps its tail (perch's rule)
            VerticalAlignment = VerticalAlignment.Center,
        };
        var openFolder = Ui.TextButton("Open folder", () =>
        {
            try { Process.Start(new ProcessStartInfo(shell.DataFolder) { UseShellExecute = true }); }
            catch (Exception ex) { Diagnostics.Swallowed(ex, "SettingsPage.OpenFolder"); }
        });

        // Centred and capped like the Tasks list, one card per subject.
        Content = new StackPanel
        {
            Margin = new Thickness(24, 18, 24, 28),
            MaxWidth = 820,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Spacing = 14,
            Children =
            {
                Ui.Heading("Settings"),
                Card("Quick add", Icons.Keyboard,
                    Row("Shortcut", hotkey),
                    Hint("Opens the quick-add palette from anywhere. Click the box, then press the new keys.")),
                Card("Reminders", Icons.Bell,
                    Hint("Every task gets these unless you give it its own."),
                    defaults,
                    Gap(),
                    Row("Your day starts at", allDay),
                    Hint("No reminder comes before this when there's no time to go by: an all-day task counts its reminders back from it (“1 day before” fires at this time the day before), a flag's revisit set to a day lands at it, and “Tomorrow morning” on a snooze means it."),
                    Gap(),
                    Row("Revisit later (days)", followUp),
                    Hint("A new flag's revisit date starts this many days out, and “Revisit later” on a revisit reminder pushes it this far again.")),
                Card("Strip", Icons.Strip,
                    strip,
                    Hint("Counts what's overdue, coming up and later. Click it to see your tasks, its + for quick add, drag it to another edge or monitor, right-click for more. It shows on every virtual desktop and steps aside while a full-screen app is in front."),
                    Gap(),
                    stripReset),
                Card("Start-up", Icons.Power, login, loginNote, digest),
                Card("Appearance", Icons.Palette, Row("Theme", theme)),
                Card("Claude", Icons.Terminal, Claude = new ClaudeSettingsCard(shell)),
                Card("About", Icons.Info,
                    new TextBlock { Text = $"Remembar {App.AppVersion}{(DevChrome.Active ? " (dev build)" : "")}", Foreground = Ui.Brush(ThemeTokens.TextPrimary) },
                    new UpdatePanel(shell.Updates),
                    Gap(),
                    Hint("Your tasks and settings live in:"),
                    new DockPanel { Children = { Dock(openFolder, Avalonia.Controls.Dock.Right), folder } }),
            },
        };
    }

    /// <summary>A settings group: a header (icon and title) over its controls, on a raised card.</summary>
    private static Border Card(string title, string icon, params Control[] content)
    {
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 8),
            Children =
            {
                Ui.Icon(icon, 16, ThemeTokens.Accent),
                new TextBlock
                {
                    Text = title,
                    FontSize = 14.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = Ui.Brush(ThemeTokens.TextTitle),
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        });
        foreach (Control c in content) body.Children.Add(c);
        return new Border
        {
            Background = Ui.Brush(ThemeTokens.SurfaceRaised),
            BorderBrush = Ui.Brush(ThemeTokens.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 14, 18, 16),
            Child = body,
        };
    }

    private static TextBlock Hint(string text) => Ui.Muted(text, 11.5);

    private static Control Gap() => new Border { Height = 6 };

    private static Control Row(string label, Control control) => new StackPanel
    {
        Orientation = Orientation.Horizontal,
        Spacing = 12,
        Margin = new Thickness(0, 2),
        Children =
        {
            new TextBlock { Text = label, Width = 170, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush(ThemeTokens.TextPrimary) },
            control,
        },
    };

    private static Control Dock(Control c, Dock dock)
    {
        DockPanel.SetDock(c, dock);
        c.Margin = new Thickness(12, 0, 0, 0);
        return c;
    }
}

/// <summary>
/// A press-to-capture shortcut box. Click it and it says "Press a shortcut…"; the next chord with Ctrl, Alt or Win
/// becomes the quick-add shortcut (Esc cancels). The global hotkey is released while capturing, so pressing the
/// current chord here isn't swallowed by it. A chord another app owns is refused with a message, keeping the old one.
/// </summary>
internal sealed class HotkeyBox : StackPanel
{
    private readonly IAppShell _shell;
    private readonly Button _box;
    private readonly TextBlock _error;
    private bool _capturing;

    public HotkeyBox(IAppShell shell)
    {
        _shell = shell;
        Orientation = Orientation.Horizontal;
        Spacing = 8;
        _box = new Button { MinWidth = 160, HorizontalContentAlignment = HorizontalAlignment.Center };
        _error = new TextBlock { Foreground = Ui.Brush(ThemeTokens.Danger), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
        Button reset = Ui.IconButton(Icons.Undo, $"Reset to {HotkeyChord.DefaultQuickAdd.Display()}", () => Apply(HotkeyChord.DefaultQuickAdd), 14);

        _box.Click += (_, _) => Begin();
        _box.KeyDown += OnKey;
        _box.LostFocus += (_, _) => End();
        Children.Add(_box);
        Children.Add(reset);
        Children.Add(_error);
        Show();
    }

    private void Show() => _box.Content = _capturing ? "Press a shortcut…" : _shell.Settings.QuickAddHotkey.Display();

    private void Begin()
    {
        if (_capturing) return;
        _capturing = true;
        _error.IsVisible = false;
        _shell.SuspendHotkey();
        Show();
    }

    private void End()
    {
        if (!_capturing) return;
        _capturing = false;
        _shell.ResumeHotkey();
        Show();
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (!_capturing) return;
        e.Handled = true;
        if (e.Key == Key.Escape) { End(); return; }

        HotkeyModifiers mods = HotkeyModifiers.None;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) mods |= HotkeyModifiers.Control;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) mods |= HotkeyModifiers.Alt;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) mods |= HotkeyModifiers.Shift;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Meta)) mods |= HotkeyModifiers.Win;

        if (ToHotkeyKey(e.Key) is not { } key) return; // a lone modifier, or a key a shortcut can't use: keep waiting
        if ((mods & (HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Win)) == 0)
        {
            _error.Text = "Include Ctrl, Alt or Win";
            _error.IsVisible = true;
            return;
        }
        _capturing = false;
        Apply(new HotkeyChord(mods, key));
    }

    private void Apply(HotkeyChord chord)
    {
        _capturing = false;
        bool ok = _shell.TrySetHotkey(chord); // re-registers (old chord kept on failure)
        _error.Text = ok ? "" : $"{chord.Display()} is taken by another app";
        _error.IsVisible = !ok;
        Show();
    }

    // Letters, digits, F1–F12 and Space: the keys HotkeyKey covers. Avalonia's ranges are contiguous like ours.
    private static HotkeyKey? ToHotkeyKey(Key key) => key switch
    {
        >= Key.A and <= Key.Z => HotkeyKey.A + (key - Key.A),
        >= Key.D0 and <= Key.D9 => HotkeyKey.D0 + (key - Key.D0),
        >= Key.F1 and <= Key.F12 => HotkeyKey.F1 + (key - Key.F1),
        Key.Space => HotkeyKey.Space,
        _ => null,
    };
}

/// <summary>
/// Settings → About's update row, live: what the updater is doing (a caption and a bar while an update runs), a found
/// version with Update now, or the last check's result with Check for updates; and, for an x64 install on ARM64
/// Windows, the switch to the native build. Listens to the updater only while it's on screen.
/// </summary>
internal sealed class UpdatePanel : StackPanel
{
    private readonly IUpdater _updates;

    public UpdatePanel(IUpdater updates)
    {
        _updates = updates;
        Spacing = 6;
        AttachedToVisualTree += (_, _) => { _updates.Changed += Build; Build(); };
        DetachedFromVisualTree += (_, _) => _updates.Changed -= Build;
        Build();
    }

    private void Build()
    {
        Children.Clear();
        Children.Add(Ui.Muted(_updates.Identity, 11.5));
        Children.Add(new Border { Height = 4 });

        if (_updates.FeedWarning is { } warning)
            Children.Add(new TextBlock { Text = warning, FontSize = 11.5, Foreground = Ui.Brush(ThemeTokens.Warning), TextWrapping = TextWrapping.Wrap });

        if (_updates.Progress is { } p)
        {
            Children.Add(Line(p.Percent is { } pct ? $"{p.Caption} {pct}%" : p.Caption));
            Children.Add(new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = p.Percent ?? 0,
                IsIndeterminate = p.Percent is null,
                Height = 4,
                MinHeight = 4,
                MaxWidth = 360,
                HorizontalAlignment = HorizontalAlignment.Left,
                Foreground = Ui.Brush(ThemeTokens.Accent),
            });
            return;
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (_updates.PendingVersion is { } version)
        {
            Children.Add(Line(_updates.SelfUpdates
                ? $"Remembar {version} is ready to install."
                : $"Remembar {version} is available. This is a portable copy: download the new release and replace it.",
                ThemeTokens.Accent));
            if (_updates.SelfUpdates) buttons.Children.Add(Ui.TextButton("Update now", _updates.UpdateNow, accent: true));
            buttons.Children.Add(Ui.TextButton("Check again", () => _updates.Check(notify: false)));
        }
        else
        {
            Children.Add(Ui.Muted(_updates.Status ?? _updates.OwnershipNote, 11.5));
            if (_updates.CanCheck) buttons.Children.Add(Ui.TextButton("Check for updates", () => _updates.Check(notify: false)));
        }
        if (_updates.LastCheckedLocal is { } at)
            buttons.Children.Add(new TextBlock
            {
                Text = $"Last checked {at.ToString(CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern, CultureInfo.CurrentCulture)}",
                FontSize = 11.5,
                Foreground = Ui.Brush(ThemeTokens.TextFaint),
                VerticalAlignment = VerticalAlignment.Center,
            });
        if (buttons.Children.Count > 0) Children.Add(buttons);

        if (_updates.CanSwitchToNative)
        {
            Children.Add(new Border { Height = 4 });
            Children.Add(Ui.Muted("This is the x64 build, running under emulation on an ARM64 PC. The native ARM64 build is faster and easier on the battery, and once switched it updates on its own.", 11.5));
            Children.Add(Ui.TextButton("Switch to the ARM64 build", _updates.SwitchToNative));
        }
    }

    private static TextBlock Line(string text, string token = ThemeTokens.TextPrimary) => new()
    {
        Text = text,
        FontSize = 12.5,
        Foreground = Ui.Brush(token),
        TextWrapping = TextWrapping.Wrap,
    };
}
