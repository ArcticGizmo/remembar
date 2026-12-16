using System.Globalization;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Remembar.App.Services;
using Remembar.Parsing;
using Remembar.Platform;
using Remembar.Settings;
using Remembar.Todos;

namespace Remembar.App.Views;

/// <summary>
/// The quick-add palette (Alt+Shift+R, the tray icon, a second launch): one text box that reads the due date as
/// you type and shows it as a chip, over the outstanding list grouped Overdue / Coming up / Later.
/// </summary>
/// <remarks>
/// <para>Keyboard first. Enter adds, ↑/↓ move the selection, Ctrl+Enter marks the selected item done, Ctrl+Delete
/// deletes it, Esc (or clicking away) dismisses. The text box keeps focus throughout, so you can type the next
/// item straight away; the selection is drawn, not focused.</para>
/// <para>One reused instance (the perch idiom): dismissing hides it, and an unfinished line survives until the
/// next open. Clicking the chip opens a flyout to pick a different date, make it all day, or drop the date.</para>
/// </remarks>
internal sealed class QuickAddWindow : Window
{
    private const double PaletteWidth = 600;

    private readonly IAppShell _shell;
    private readonly IForegroundActivator _activator;
    private readonly ICursorLocator _cursor;

    private readonly TextBox _input;
    private readonly Border _chip;
    private readonly TextBlock _chipText;
    private readonly StackPanel _list;
    private readonly TextBlock _counts;
    private readonly Flyout _dueFlyout;

    private DueParse? _parse;
    private ParsedEntry? _entry;      // the whole of what's typed: who it's for and when to follow up, besides the date
    private readonly Border _whoChip;
    private readonly StackPanel _whoContent = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    // The chip's flyout overrides what was typed: a different date, or (null) no date at all.
    private bool _dueOverridden;
    private ParsedDue? _overrideDue;
    private bool _flyoutOpen;

    private List<(TodoItem Item, TaskGroup Group, TodoBucket Bucket)> _rows = [];
    private readonly List<Border> _rowViews = [];
    private int _selected = -1;
    private string? _justAdded;

    public QuickAddWindow(IAppShell shell, IForegroundActivator activator, ICursorLocator cursor)
    {
        _shell = shell;
        _activator = activator;
        _cursor = cursor;

        Title = "Remembar";
        Icon = DevChrome.AppWindowIcon();
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        Width = PaletteWidth;
        SizeToContent = SizeToContent.Height;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        _input = new TextBox
        {
            PlaceholderText = "Add a task: “call Bob tomorrow 3pm”, “renew rego on the 14th”",
            FontSize = 17,
            Padding = new Thickness(16, 14, 16, 10),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = Brush(ThemeTokens.TextPrimary),
        };
        // Fluent repaints a focused/hovered TextBox with its own fill and underline; the palette wants none.
        foreach (string key in (string[])["TextControlBackground", "TextControlBackgroundPointerOver",
                     "TextControlBackgroundFocused", "TextControlBorderBrush", "TextControlBorderBrushPointerOver",
                     "TextControlBorderBrushFocused"])
            _input.Resources[key] = Brushes.Transparent;
        _input.TextChanged += (_, _) => Reparse();

        _chipText = new TextBlock { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        _chip = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 3),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = _chipText,
            IsVisible = false,
        };
        ToolTip.SetTip(_chip, "Change the date");
        _dueFlyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        _dueFlyout.Opened += (_, _) => _flyoutOpen = true;
        _dueFlyout.Closed += (_, _) => { _flyoutOpen = false; _input.Focus(); };
        _chip.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            _dueFlyout.Content = BuildDuePicker();
            _dueFlyout.ShowAt(_chip);
        };
        // Who it's for ("Priya: …", "@sam …") and when to nudge them ("… nudge wed"), as read.
        _whoChip = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(4, 2, 9, 2),
            Background = Brush(ThemeTokens.SurfaceRaised),
            Child = _whoContent,
            IsVisible = false,
        };
        var chipRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(16, 0, 16, 10),
            Children = { _chip, _whoChip },
        };

        _list = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };
        var scroll = new ScrollViewer
        {
            Content = _list,
            MaxHeight = 380,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        _counts = new TextBlock { FontSize = 11.5, Foreground = Brush(ThemeTokens.TextMuted), HorizontalAlignment = HorizontalAlignment.Right };
        var hints = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Brush(ThemeTokens.TextFaint),
            Text = "Enter add · ↑↓ select · Ctrl+Enter done · Ctrl+E edit · Ctrl+Del delete",
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 12, 0),
        };
        Button openButton = Ui.IconButton(Icons.OpenWindow, "Open Remembar", () => _shell.OpenWindow(MainPage.Tasks, SelectedId()), 15);
        Button settingsButton = Ui.IconButton(Icons.Settings, "Settings", () => _shell.OpenWindow(MainPage.Settings), 15);
        openButton.Margin = new Thickness(8, 0, 0, 0);
        var footer = new Border
        {
            BorderBrush = Brush(ThemeTokens.Separator),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(16, 4, 8, 4),
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"),
                Children = { hints, _counts, openButton, settingsButton },
            },
        };
        _counts.VerticalAlignment = VerticalAlignment.Center;
        hints.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_counts, 1);
        Grid.SetColumn(openButton, 2);
        Grid.SetColumn(settingsButton, 3);

        var top = new StackPanel { Children = { _input, chipRow } };
        var separator = new Border { Height = 1, Background = Brush(ThemeTokens.Separator) };
        var body = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(separator, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(top);
        body.Children.Add(separator);
        body.Children.Add(footer);
        body.Children.Add(scroll);

        Content = new Border
        {
            Margin = new Thickness(14), // room for the shadow inside the transparent window
            CornerRadius = new CornerRadius(12),
            Background = Brush(ThemeTokens.Overlay),
            BorderBrush = Brush(ThemeTokens.Border),
            BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 10 28 0 #59000000"),
            ClipToBounds = false,
            Child = body,
        };

        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => { if (!_flyoutOpen) Dismiss(); };
        Closing += (_, e) =>
        {
            // Reused: closing (Alt+F4) just hides it. The app's shutdown closes it for real.
            if (!AllowClose) { e.Cancel = true; Dismiss(); }
        };
        _shell.Store.Changed += () => { if (IsVisible) Refresh(); };
        _shell.SettingsChanged += () => { if (IsVisible) Refresh(); };
    }

    /// <summary>Headless render only: poses typed text and a selection without a keyboard.</summary>
    internal void PoseForRender(string text, int selected)
    {
        _input.Text = text;
        Refresh();
        _selected = Math.Min(selected, _rows.Count - 1);
        PaintSelection();
    }

    /// <summary>Set by the app on exit so the window really closes.</summary>
    public bool AllowClose { get; set; }

    // Token brushes are mutated in place on a theme swap, so holding the instance keeps it live.
    private static IBrush Brush(string token) => Ui.Brush(token);

    // ── Showing ───────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Opens (or re-focuses) the palette on the monitor under the pointer, ready to type.</summary>
    public void ShowPalette()
    {
        Refresh();
        if (!IsVisible) PlaceOnPointerScreen();
        Show();
        Activate();
        if (TryGetPlatformHandle() is { } handle) _activator.ForceForeground(handle.Handle);
        Dispatcher.UIThread.Post(() => { _input.Focus(); _input.CaretIndex = _input.Text?.Length ?? 0; });
    }

    private void PlaceOnPointerScreen()
    {
        Screen? screen = null;
        if (_cursor.Position() is { } p) screen = Screens.ScreenFromPoint(new PixelPoint(p.X, p.Y));
        screen ??= Screens.Primary;
        if (screen is null) return;
        PixelRect area = screen.WorkingArea;
        int width = (int)(PaletteWidth * screen.Scaling);
        Position = new PixelPoint(area.X + (area.Width - width) / 2, area.Y + (int)(area.Height * 0.18));
    }

    /// <summary>Hides the palette (Esc, clicking away, or handing over to the main window).</summary>
    public void Dismiss()
    {
        if (!IsVisible) return;
        _selected = -1;
        Hide();
    }

    /// <summary>Repaints the chip, list and counts (the app calls this on the reminder tick too, since buckets
    /// shift as time passes).</summary>
    public void Refresh()
    {
        Reparse();
        RebuildList();
    }

    // ── Parsing and the chip ──────────────────────────────────────────────────────────────────────────────

    private void Reparse()
    {
        string text = _input.Text ?? "";
        _entry = string.IsNullOrWhiteSpace(text) ? null : TaskEntry.Parse(text, KnownPeople(), DateTime.Now, CultureInfo.CurrentCulture);
        _parse = _entry is null ? null : new DueParse(_entry.Title, _entry.Due, null);
        UpdateWho();
        if (string.IsNullOrWhiteSpace(text)) { _dueOverridden = false; _overrideDue = null; }
        UpdateChip();
    }

    // Who "Name:" can name: everyone with a task, and everyone who's been at a meeting.
    private List<string> KnownPeople() =>
        TaskViews.People(_shell.Store.All).Concat(_shell.Meetings.KnownAttendees()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private void UpdateWho()
    {
        _whoContent.Children.Clear();
        bool show = _entry is { } e && (e.Owners.Count > 0 || e.FollowUp is not null);
        _whoChip.IsVisible = show;
        if (!show) return;
        ParsedEntry entry = _entry!;
        _whoContent.Children.Add(Ui.ChatHeads(entry.Owners, 16));
        var words = new List<string>();
        if (entry.Owners.Count > 0) words.Add($"For {TaskViews.OwnersText(entry.Owners)}");
        if (entry.FollowUp is { } f)
        {
            string when = DueFormat.Due(f.Date, f.Time, DateOnly.FromDateTime(DateTime.Now), CultureInfo.CurrentCulture);
            if (when.StartsWith("Today") || when.StartsWith("Tomorrow")) when = char.ToLowerInvariant(when[0]) + when[1..]; // as the date chip does
            words.Add($"{(entry.Owners.Count > 0 ? "nudge" : "follow up")} {when}");
        }
        _whoContent.Children.Add(new TextBlock { Text = string.Join(" · ", words), FontSize = 12.5, Foreground = Brush(ThemeTokens.TextPrimary), VerticalAlignment = VerticalAlignment.Center });
    }

    private ParsedDue? EffectiveDue => _dueOverridden ? _overrideDue : _parse?.Due;

    private void UpdateChip()
    {
        bool hasText = !string.IsNullOrWhiteSpace(_input.Text);
        ParsedDue? due = EffectiveDue;
        _chip.IsVisible = hasText && (due is not null || _dueOverridden);
        if (!_chip.IsVisible) return;

        if (due is null)
        {
            _chipText.Text = "No date";
            _chip.Background = Brush(ThemeTokens.SurfaceSunken);
            _chipText.Foreground = Brush(ThemeTokens.TextMuted);
            return;
        }
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        string label = DueFormat.Due(due.Date, due.Time, today, CultureInfo.CurrentCulture);
        // "Due today 3:00 PM", not "Due Today 3:00 PM"; weekday and month names keep their capitals.
        if (label.StartsWith("Today") || label.StartsWith("Tomorrow") || label.StartsWith("Yesterday"))
            label = char.ToLowerInvariant(label[0]) + label[1..];
        _chipText.Text = due.Time is null ? $"Due {label} · all day" : $"Due {label}";
        _chip.Background = Brush(ThemeTokens.AccentMuted);
        _chipText.Foreground = Brush(ThemeTokens.TextPrimary);
    }

    /// <summary>The chip's flyout: a calendar, an optional time, and "All day" / "No date" / "As typed".</summary>
    private Control BuildDuePicker()
    {
        ParsedDue? current = EffectiveDue;
        DateOnly date = current?.Date ?? DateOnly.FromDateTime(DateTime.Now);

        var calendar = new Avalonia.Controls.Calendar
        {
            SelectedDate = date.ToDateTime(TimeOnly.MinValue),
            DisplayDate = date.ToDateTime(TimeOnly.MinValue),
        };
        var time = new TimePicker
        {
            SelectedTime = current?.Time?.ToTimeSpan(),
            ClockIdentifier = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H') ? "24HourClock" : "12HourClock",
            MinuteIncrement = 5,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        void Apply()
        {
            DateOnly d = calendar.SelectedDate is { } sd ? DateOnly.FromDateTime(sd) : date;
            TimeOnly? t = time.SelectedTime is { } ts ? TimeOnly.FromTimeSpan(ts) : null;
            _dueOverridden = true;
            _overrideDue = new ParsedDue(d, t);
            UpdateChip();
        }
        calendar.SelectedDatesChanged += (_, _) => Apply();
        time.SelectedTimeChanged += (_, _) => Apply();

        Button Action(string text, Action onClick)
        {
            var b = new Button { Content = text, FontSize = 12, Padding = new Thickness(10, 4) };
            b.Click += (_, _) => { onClick(); _dueFlyout.Hide(); };
            return b;
        }

        return new StackPanel
        {
            Spacing = 8,
            Children =
            {
                calendar,
                time,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        Action("All day", () => { time.SelectedTime = null; Apply(); }),
                        Action("No date", () => { _dueOverridden = true; _overrideDue = null; UpdateChip(); }),
                        Action("As typed", () => { _dueOverridden = false; _overrideDue = null; UpdateChip(); }),
                    },
                },
            },
        };
    }

    // ── The list ──────────────────────────────────────────────────────────────────────────────────────────

    private void RebuildList()
    {
        AppSettings s = _shell.Settings;
        DateTime now = DateTime.Now;
        DateOnly today = DateOnly.FromDateTime(now);
        string? selectedId = _selected >= 0 && _selected < _rows.Count ? _rows[_selected].Item.Id : null;

        _rows = TaskViews.Grouped(_shell.Store.All.Where(TaskViews.IsMine), now, s.DefaultReminderMinutes, s.AllDayReminderTime);
        _list.Children.Clear();
        _rowViews.Clear();

        if (_rows.Count == 0)
        {
            _list.Children.Add(new TextBlock
            {
                Text = "Nothing outstanding. Type above to add something.",
                Foreground = Brush(ThemeTokens.TextMuted),
                Margin = new Thickness(16, 10),
            });
        }

        TaskGroup? group = null;
        for (int i = 0; i < _rows.Count; i++)
        {
            (TodoItem item, TaskGroup g, TodoBucket bucket) = _rows[i];
            if (g != group)
            {
                group = g;
                _list.Children.Add(Ui.GroupCaption(g, new Thickness(16, i == 0 ? 6 : 12, 16, 4)));
            }
            Border row = BuildRow(item, bucket, i, today);
            _rowViews.Add(row);
            _list.Children.Add(row);
        }

        string? focusId = _justAdded ?? selectedId;
        _justAdded = null;
        _selected = focusId is null ? -1 : _rows.FindIndex(r => r.Item.Id == focusId);
        PaintSelection();

        BucketCounts c = TodoBuckets.Count(_shell.Store.All.Where(TaskViews.IsMine), now, s.DefaultReminderMinutes, s.AllDayReminderTime);
        _counts.Text = c.Total == 0 ? "" : $"{c.Overdue} overdue · {c.Upcoming} coming up · {c.Other} later";
    }

    private Border BuildRow(TodoItem item, TodoBucket bucket, int index, DateOnly today)
    {
        var check = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            BorderBrush = Brush(ThemeTokens.TextMuted),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(check, "Mark done");
        check.PointerEntered += (_, _) => check.Background = Brush(ThemeTokens.SuccessBg);
        check.PointerExited += (_, _) => check.Background = Brushes.Transparent;
        check.PointerPressed += (_, e) => { e.Handled = true; Complete(item.Id); };

        var title = new TextBlock
        {
            Text = item.Title,
            Foreground = Brush(ThemeTokens.TextPrimary),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0),
        };
        if (!string.IsNullOrWhiteSpace(item.Notes)) ToolTip.SetTip(title, item.Notes);

        var due = new TextBlock
        {
            Text = DueFormat.Due(item, today, CultureInfo.CurrentCulture),
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brush(bucket switch
            {
                TodoBucket.Overdue => ThemeTokens.Danger,
                TodoBucket.Upcoming => ThemeTokens.Warning,
                _ => ThemeTokens.TextMuted,
            }),
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { check, title, due } };
        Grid.SetColumn(title, 1);
        Grid.SetColumn(due, 2);

        var row = new Border
        {
            Padding = new Thickness(16, 7),
            Margin = new Thickness(6, 0),
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            Child = grid,
        };
        row.PointerPressed += (_, e) =>
        {
            _selected = index;
            PaintSelection();
            if (e.GetCurrentPoint(row).Properties.IsRightButtonPressed) ShowRowMenu(row, item);
            else if (e.ClickCount == 2) { _shell.OpenWindow(MainPage.Tasks, item.Id); return; }
            _input.Focus();
        };
        return row;
    }

    private void ShowRowMenu(Control anchor, TodoItem item)
    {
        var editItem = new MenuItem { Header = "Edit…", InputGesture = new KeyGesture(Key.E, KeyModifiers.Control) };
        editItem.Click += (_, _) => _shell.OpenWindow(MainPage.Tasks, item.Id);
        var done = new MenuItem { Header = "Mark done" };
        done.Click += (_, _) => Complete(item.Id);
        var delete = new MenuItem { Header = "Delete" };
        delete.Click += (_, _) => Delete(item.Id);
        var menu = new ContextMenu { Items = { editItem, done, delete } };
        menu.Open(anchor);
    }

    private void PaintSelection()
    {
        for (int i = 0; i < _rowViews.Count; i++)
            _rowViews[i].Background = i == _selected ? Brush(ThemeTokens.SurfaceRaisedHover) : Brushes.Transparent;
        if (_selected >= 0 && _selected < _rowViews.Count) _rowViews[_selected].BringIntoView();
    }

    // ── Actions ───────────────────────────────────────────────────────────────────────────────────────────

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        switch (e.Key)
        {
            case Key.Escape:
                if (_flyoutOpen) return;
                Dismiss();
                e.Handled = true;
                break;
            case Key.Enter when ctrl:
                if (SelectedId() is { } doneId) Complete(doneId);
                e.Handled = true;
                break;
            case Key.Enter:
                AddFromInput();
                e.Handled = true;
                break;
            case Key.E when ctrl:
                _shell.OpenWindow(MainPage.Tasks, SelectedId());
                e.Handled = true;
                break;
            case Key.Delete when ctrl:
                if (SelectedId() is { } deleteId) Delete(deleteId);
                e.Handled = true;
                break;
            case Key.Down:
                if (_rows.Count > 0) { _selected = Math.Min(_selected + 1, _rows.Count - 1); PaintSelection(); }
                e.Handled = true;
                break;
            case Key.Up:
                if (_rows.Count > 0) { _selected = _selected <= 0 ? -1 : _selected - 1; PaintSelection(); }
                e.Handled = true;
                break;
        }
    }

    private string? SelectedId() => _selected >= 0 && _selected < _rows.Count ? _rows[_selected].Item.Id : null;

    private void AddFromInput()
    {
        string text = (_input.Text ?? "").Trim();
        if (text.Length == 0) return;

        ParsedDue? due = EffectiveDue;
        string title = _parse?.Title ?? text;
        if (title.Length == 0)
        {
            // Only a date was typed ("friday"): keep it as the title rather than add an empty item.
            title = text;
            if (!_dueOverridden) due = null;
        }

        TodoItem item = _shell.Store.Add(title, due?.Date, due?.Time, owners: _entry?.Owners,
            followUpDate: _entry?.FollowUp?.Date, followUpTime: _entry?.FollowUp?.Time);
        _justAdded = item.Id;
        _input.Text = "";
        _dueOverridden = false;
        _overrideDue = null;
        Refresh();
    }

    private void Complete(string id)
    {
        // Keep the selection on the same position, so ctrl+enter can tick through a run of items.
        int keep = _selected;
        _shell.Store.SetCompleted(id, true);
        _shell.ItemGone(id);
        _selected = Math.Min(keep, _rows.Count - 1);
        PaintSelection();
    }

    private void Delete(string id)
    {
        int keep = _selected;
        _shell.Store.Delete(id);
        _shell.ItemGone(id);
        _selected = Math.Min(keep, _rows.Count - 1);
        PaintSelection();
    }
}
