using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Remembar.Reminders;

namespace Remembar.App.Views;

/// <summary>
/// Google Calendar-style reminder rows: "[1] [days ▾] before  ×", then "+ Add reminder". Used by the item editor and
/// by Settings for the defaults. Every edit reports the whole list (normalised: sorted, de-duplicated) through the
/// callback; the rows themselves keep the order they were added in, so a row doesn't jump while you type in it.
/// </summary>
internal sealed class ReminderListEditor : StackPanel
{
    private static readonly string[] UnitNames = ["minutes", "hours", "days", "weeks"];

    private readonly Action<List<int>> _changed;
    private readonly StackPanel _rows = new() { Spacing = 6 };
    private readonly List<(NumericUpDown Amount, ComboBox Unit)> _editors = [];
    private readonly TextBlock _none;

    public ReminderListEditor(IEnumerable<int> minutes, Action<List<int>> changed)
    {
        _changed = changed;
        Spacing = 6;
        _none = Ui.Muted("No reminders");
        Children.Add(_rows);
        Children.Add(_none);

        var add = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { Ui.Icon(Icons.Add, 14, ThemeTokens.Accent), new TextBlock { Text = "Add reminder", Foreground = Ui.Brush(ThemeTokens.Accent) } },
            },
            Background = Avalonia.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 2),
        };
        add.Click += (_, _) =>
        {
            // A sensible next one: a day before if there isn't one yet, otherwise an hour before.
            int next = Current().Contains(1440) ? 60 : 1440;
            AddRow(next);
            Report();
        };
        Children.Add(add);

        foreach (int m in ReminderOffsets.Normalise(minutes)) AddRow(m);
        UpdateNone();
    }

    /// <summary>The rows as minutes, normalised.</summary>
    public List<int> Current() => ReminderOffsets.Normalise(_editors.Select(e =>
        ReminderOffsets.Join((int)(e.Amount.Value ?? 0), (OffsetUnit)Math.Max(0, e.Unit.SelectedIndex))));

    private void AddRow(int minutes)
    {
        (int amount, OffsetUnit unit) = ReminderOffsets.Split(minutes);
        var amountBox = new NumericUpDown
        {
            Value = amount,
            Minimum = 0,
            Maximum = 999,
            Increment = 1,
            FormatString = "0",
            Width = 110,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var unitBox = new ComboBox { ItemsSource = UnitNames, SelectedIndex = (int)unit, Width = 110 };
        var before = new TextBlock { Text = "before", VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush(ThemeTokens.TextMuted) };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        (NumericUpDown, ComboBox) editor = (amountBox, unitBox);
        Button remove = Ui.IconButton(Icons.Close, "Remove this reminder", () =>
        {
            _rows.Children.Remove(row);
            _editors.Remove(editor);
            UpdateNone();
            Report();
        }, 14);
        row.Children.Add(amountBox);
        row.Children.Add(unitBox);
        row.Children.Add(before);
        row.Children.Add(remove);

        amountBox.ValueChanged += (_, _) => Report();
        unitBox.SelectionChanged += (_, _) => Report();
        _editors.Add(editor);
        _rows.Children.Add(row);
        UpdateNone();
    }

    private void UpdateNone() => _none.IsVisible = _editors.Count == 0;

    private void Report() => _changed(Current());
}
