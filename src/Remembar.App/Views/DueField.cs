using System.Globalization;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Remembar.Parsing;

namespace Remembar.App.Views;

/// <summary>
/// One due-date input instead of a date picker, an all-day box and a time picker side by side. Type it the way you'd
/// say it ("tomorrow 3pm", "next friday", "14 dec"), read by the same parser as quick add, or open the picker (the
/// calendar button) for a calendar, all day or a time, and quick choices. Empty (or "none") means no due date.
/// </summary>
/// <remarks>
/// The box shows the current due date ("Tomorrow 3:00 PM", "Fri 19 Dec · all day"). While you type, a line under it
/// previews what it reads; Enter or leaving the box sets it, Esc puts it back. Text is only re-read when you changed it,
/// so leaving the box untouched never moves a date (a past date shown without its year would otherwise roll forward).
/// <para><b>Timed</b> (a flag's revisit): it always has a time, being a reminder. A date alone takes the all-day time
/// (the start of your day), and the picker offers no "All day".</para>
/// <para><b>Required</b> (a meeting's day): it can't be emptied: no clear button, no "No date", and an empty box reads
/// as a date it can't read, so leaving it puts the date back.</para>
/// </remarks>
internal sealed class DueField : StackPanel
{
    private readonly TimeOnly _allDayTime;
    private readonly bool _timed;
    private readonly bool _required;
    private readonly Action<DateOnly?, TimeOnly?> _changed;
    private readonly TextBox _box;
    private readonly TextBlock _hint;
    private readonly Button _clear;
    private readonly Flyout _flyout = new() { Placement = PlacementMode.BottomEdgeAlignedLeft };

    private DateOnly? _date;
    private TimeOnly? _time;
    private string _shown = "";

    public DueField(DateOnly? date, TimeOnly? time, TimeOnly allDayTime, Action<DateOnly?, TimeOnly?> changed,
                    string placeholder = "No due date. Type “tomorrow 3pm”, “next friday”, “14 dec”…", bool timed = false,
                    bool required = false)
    {
        _timed = timed;
        _required = required;
        _allDayTime = allDayTime;
        _date = date;
        _time = date is null ? null : timed ? time ?? allDayTime : time;
        _changed = changed;
        Spacing = 4;

        Button pick = Ui.IconButton(Icons.ComingUp, "Pick a date", OpenPicker, 15);
        _box = new TextBox
        {
            PlaceholderText = placeholder,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(4, 6),
        };
        foreach (string key in (string[])["TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
                     "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused"])
            _box.Resources[key] = Brushes.Transparent;
        _clear = Ui.IconButton(Icons.Close, "No due date", () => Set(null, null), 13);

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { pick, _box, _clear } };
        Grid.SetColumn(_box, 1);
        Grid.SetColumn(_clear, 2);
        var frame = new Border
        {
            Child = row,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = Ui.Brush(ThemeTokens.Border),
            Background = Ui.Brush(ThemeTokens.SurfaceSunken),
            Padding = new Thickness(2),
            Width = 420,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        _box.GotFocus += (_, _) => frame.BorderBrush = Ui.Brush(ThemeTokens.Accent);
        _box.LostFocus += (_, _) =>
        {
            frame.BorderBrush = Ui.Brush(ThemeTokens.Border);
            Commit();
            if (_required && (_box.Text ?? "") != _shown && Read(_box.Text ?? "", out _) is null) Show(); // can't be left unread
        };
        _box.TextChanged += (_, _) => Preview();
        _box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
            else if (e.Key == Key.Escape && _box.Text != _shown) { Show(); e.Handled = true; }
        };

        _hint = Ui.Muted("", 11.5);
        Children.Add(frame);
        Children.Add(_hint);
        Show();
    }

    private void Show()
    {
        _shown = _date is { } d
            ? DueFormat.Due(d, _time, DateOnly.FromDateTime(DateTime.Now), CultureInfo.CurrentCulture) + (_time is null ? " · all day" : "")
            : "";
        _box.Text = _shown;
        _clear.IsVisible = _date is not null && !_required;
        _hint.Text = "";
        _hint.IsVisible = false;
    }

    private ParsedDue? Read(string text, out bool cleared)
    {
        string t = text.Trim();
        cleared = !_required && (t.Length == 0 || t.Equals("none", StringComparison.OrdinalIgnoreCase) || t.Equals("no date", StringComparison.OrdinalIgnoreCase));
        if (_required && t.Length == 0) return null;
        return cleared ? null : DueParser.Parse(t, DateTime.Now, CultureInfo.CurrentCulture).Due;
    }

    private void Preview()
    {
        string text = _box.Text ?? "";
        if (text == _shown) { _hint.Text = ""; _hint.IsVisible = false; return; }
        _hint.IsVisible = true;
        ParsedDue? due = Read(text, out bool cleared);
        _hint.Foreground = Ui.Brush(due is null && !cleared ? ThemeTokens.Warning : ThemeTokens.TextMuted);
        _hint.Text = cleared ? "No due date · Enter to set"
            : due is null ? "Not a date I can read. Try “tomorrow 3pm”, “fri”, “14 dec” or “in 2 days”."
            : $"→ {Describe(due.Date, due.Time)} · Enter to set";
    }

    private void Commit()
    {
        string text = _box.Text ?? "";
        if (text == _shown) return;
        ParsedDue? due = Read(text, out bool cleared);
        if (due is null && !cleared) return; // leave the text and its warning, so it can be fixed
        Set(due?.Date, due?.Time);
    }

    private void Set(DateOnly? date, TimeOnly? time)
    {
        SetQuietly(date, time);
        _changed(_date, _time);
    }

    /// <summary>Shows <paramref name="date"/> and <paramref name="time"/> without reporting it: the owner set it, so it
    /// already knows.</summary>
    public void SetQuietly(DateOnly? date, TimeOnly? time)
    {
        _date = date;
        _time = date is null ? null : _timed ? time ?? _allDayTime : time;
        Show();
    }

    private string Describe(DateOnly date, TimeOnly? time)
    {
        if (_timed) time ??= _allDayTime;
        return DueFormat.Due(date, time, DateOnly.FromDateTime(DateTime.Now), CultureInfo.CurrentCulture) + (time is null ? " · all day" : "");
    }

    // ── The picker ────────────────────────────────────────────────────────────────────────────────────────

    private void OpenPicker()
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        DateOnly shown = _date ?? today;
        var calendar = new Avalonia.Controls.Calendar
        {
            SelectedDate = shown.ToDateTime(TimeOnly.MinValue),
            DisplayDate = shown.ToDateTime(TimeOnly.MinValue),
        };
        var allDay = new CheckBox { Content = "All day", IsChecked = !_timed && (_date is null || _time is null), VerticalAlignment = VerticalAlignment.Center, IsVisible = !_timed };
        var time = new TimePicker
        {
            SelectedTime = (_time ?? _allDayTime).ToTimeSpan(),
            MinuteIncrement = 5,
            ClockIdentifier = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H') ? "24HourClock" : "12HourClock",
            IsEnabled = allDay.IsChecked != true,
        };

        void Apply()
        {
            time.IsEnabled = allDay.IsChecked != true;
            DateOnly d = calendar.SelectedDate is { } sd ? DateOnly.FromDateTime(sd) : shown;
            TimeOnly? t = allDay.IsChecked == true ? null : time.SelectedTime is { } ts ? TimeOnly.FromTimeSpan(ts) : _allDayTime;
            Set(d, t);
        }
        calendar.SelectedDatesChanged += (_, _) => Apply();
        allDay.IsCheckedChanged += (_, _) => Apply();
        time.SelectedTimeChanged += (_, _) => Apply();

        Button Quick(string text, Action pickIt)
        {
            var b = new Button { Content = text, FontSize = 12, Padding = new Thickness(10, 4) };
            b.Click += (_, _) => { pickIt(); _flyout.Hide(); };
            return b;
        }
        int toMonday = (8 - (int)today.DayOfWeek) % 7;
        var quick = new WrapPanel
        {
            ItemSpacing = 6,
            LineSpacing = 6,
            Children =
            {
                Quick("Today", () => Set(today, null)),
                Quick("Tomorrow", () => Set(today.AddDays(1), null)),
                Quick("Next week", () => Set(today.AddDays(toMonday == 0 ? 7 : toMonday), null)),
                Quick("No date", () => Set(null, null)),
            },
        };
        if (_required) quick.Children.RemoveAt(quick.Children.Count - 1); // no "No date"

        _flyout.Content = new StackPanel
        {
            Spacing = 8,
            Width = 300,
            Children =
            {
                quick,
                calendar,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { allDay, time } },
            },
        };
        _flyout.ShowAt(this);
    }
}
