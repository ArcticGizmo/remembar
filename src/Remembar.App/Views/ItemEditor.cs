using System.Globalization;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Remembar.App.Services;
using Remembar.Reminders;
using Remembar.Todos;

namespace Remembar.App.Views;

/// <summary>
/// One task, full view: a back link to the list, then the title, the due date (one <see cref="DueField"/>), the
/// reminders in force, notes, and Done/Delete. Opened from the list, the strip's pencil, a reminder notification, or
/// "New task" (a <b>draft</b>: nothing is saved until Create).
/// </summary>
/// <remarks>
/// An existing task saves as it's edited: pickers at once, text when you leave the box or press Enter, so typing
/// never fights a list repaint. The editor is built once per task and isn't rebuilt on store changes, so the box
/// you're typing in keeps its focus and caret while a toast's Done or another window changes the list.
/// </remarks>
internal sealed class ItemEditor : Border
{
    private readonly IAppShell _shell;
    private readonly TodoItem _item;
    private readonly bool _draft;
    private readonly Action<string?> _back;
    private readonly string _backLabel;
    private readonly TextBox _title;
    private readonly ContentControl _header = new();
    private readonly StackPanel _stage = new() { Orientation = Orientation.Horizontal, Spacing = 4 };

    /// <summary>Edits <paramref name="item"/>, or (null) a new task that's created when you press Create.</summary>
    /// <param name="back">Returns to the tab; given the new task's id when a draft was created, else null.</param>
    /// <param name="backLabel">The tab the back link names ("Tasks", "Kanban").</param>
    public ItemEditor(IAppShell shell, TodoItem? item, Action<string?> back, string backLabel = "Tasks")
    {
        _backLabel = backLabel;
        _shell = shell;
        _draft = item is null;
        _item = item ?? new TodoItem();
        _back = back;

        _title = new TextBox
        {
            Text = _item.Title,
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            PlaceholderText = _draft ? "What needs doing?" : "Title",
        };
        _title.LostFocus += (_, _) => { if (!_draft) CommitTitle(); };
        _title.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (_draft) Create(); else CommitTitle();
        };

        var notes = new TextBox
        {
            Text = _item.Notes,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 110,
            PlaceholderText = "Notes",
        };
        notes.LostFocus += (_, _) => Save(t => t.Notes = notes.Text ?? "");
        notes.TextChanged += (_, _) => { if (_draft) _item.Notes = notes.Text ?? ""; };

        var due = new DueField(_item.DueDate, _item.DueTime, shell.Settings.AllDayReminderTime,
            (d, t) => Save(item => { item.DueDate = d; item.DueTime = t; }));

        var body = new StackPanel
        {
            Spacing = 4,
            MaxWidth = 720,
            Margin = new Thickness(28, 16, 28, 28),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children =
            {
                _header,
                _title,
                Ui.Caption("Status"),
                _stage,
                Ui.Caption("Due"),
                due,
                Ui.Caption("Waiting"),
                Waiting(),
                Ui.Caption("Reminders"),
                Reminders(),
                Snooze(),
                Ui.Caption("Notes"),
                notes,
                Footnote(),
            },
        };
        Child = new ScrollViewer
        {
            Content = body,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        _header.Content = Header();
        PaintStage();
        AttachedToVisualTree += (_, _) => { if (_draft) _title.Focus(); };
    }

    // ── Header: back, and the task's actions ──────────────────────────────────────────────────────────────

    private Control Header()
    {
        var back = new Button
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4, 4, 8, 4),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    Ui.Icon(Icons.Back, 14, ThemeTokens.TextMuted),
                    new TextBlock { Text = _backLabel, Foreground = Ui.Brush(ThemeTokens.TextMuted), VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        ToolTip.SetTip(back, $"Back to {_backLabel} (Esc)");
        back.Click += (_, _) => Leave();

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        if (_draft)
        {
            actions.Children.Add(Ui.TextButton("Cancel", () => _back(null)));
            actions.Children.Add(Ui.TextButton("Create task", Create, accent: true));
        }
        else
        {
            actions.Children.Add(_item.Completed
                ? Ui.TextButton("Reopen", () => { _shell.Store.SetCompleted(_item.Id, false); _back(null); })
                : Ui.TextButton("Mark done", () => { _shell.Store.SetCompleted(_item.Id, true); _shell.ItemGone(_item.Id); _back(null); }, accent: true));
            actions.Children.Add(Ui.TextButton("Delete", () => { _shell.Store.Delete(_item.Id); _shell.ItemGone(_item.Id); _back(null); }, danger: true));
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 0, 0, 12), Children = { back, actions } };
        Grid.SetColumn(actions, 2);
        return grid;
    }

    /// <summary>The task being edited, or null for a draft.</summary>
    public string? ItemId => _draft ? null : _item.Id;

    /// <summary>A new task not yet created.</summary>
    public bool IsDraft => _draft;

    /// <summary>Esc or the back link: commit the title, then return to the list (a draft is simply dropped).</summary>
    public void Leave()
    {
        if (!_draft) CommitTitle();
        _back(null);
    }

    // ── Status: Todo / In progress / Done ──────────────────────────────────────────────────────────────────────

    private void PaintStage()
    {
        _stage.Children.Clear();
        foreach ((TaskStage stage, string label, string icon) in (ReadOnlySpan<(TaskStage, string, string)>)
                 [(TaskStage.Todo, Ui.StageLabel(TaskStage.Todo), Icons.Later), (TaskStage.Doing, Ui.StageLabel(TaskStage.Doing), Icons.Doing),
                  (TaskStage.Done, Ui.StageLabel(TaskStage.Done), Icons.Done)])
        {
            bool on = _item.Stage == stage;
            var button = new Button
            {
                Padding = new Thickness(12, 5),
                Background = on ? Ui.Brush(ThemeTokens.AccentMuted) : Brushes.Transparent,
                BorderThickness = new Thickness(1),
                BorderBrush = Ui.Brush(on ? ThemeTokens.Accent : ThemeTokens.Border),
                Cursor = new Cursor(StandardCursorType.Hand),
                IsEnabled = !(_draft && stage == TaskStage.Done), // a new task can't start out done
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        Ui.Icon(icon, 13, on ? ThemeTokens.Accent : ThemeTokens.TextMuted),
                        new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            TaskStage target = stage;
            button.Click += (_, _) => MoveTo(target);
            _stage.Children.Add(button);
        }
    }

    private void MoveTo(TaskStage stage)
    {
        if (stage == _item.Stage) return;
        if (_draft) _item.Stage = stage;
        else
        {
            _shell.Store.SetStage(_item.Id, stage);
            if (stage == TaskStage.Done) _shell.ItemGone(_item.Id);
            _header.Content = Header(); // Mark done ⇄ Reopen
        }
        PaintStage();
    }

    // ── Waiting on someone: a flag, not a stage ───────────────────────────────────────────────────────────

    private Control Waiting()
    {
        var flag = new CheckBox { Content = "Waiting on someone (I'll need to follow up)", IsChecked = _item.Waiting is not null };
        var details = new StackPanel { Spacing = 8, Margin = new Thickness(28, 4, 0, 0) };

        void Build()
        {
            details.Children.Clear();
            details.IsVisible = _item.Waiting is not null;
            if (_item.Waiting is not { } w) return;

            var on = new TextBox { Text = w.On, PlaceholderText = "Who or what? e.g. Sam, the client, a quote", Width = 420, HorizontalAlignment = HorizontalAlignment.Left };
            on.LostFocus += (_, _) => Save(t => { if (t.Waiting is not null) t.Waiting.On = (on.Text ?? "").Trim(); });
            var followUp = new DueField(w.FollowUpDate, w.FollowUpTime, _shell.Settings.AllDayReminderTime,
                (d, time) => Save(t => { if (t.Waiting is null) return; t.Waiting.FollowUpDate = d; t.Waiting.FollowUpTime = time; }),
                "No follow-up. Type “in 3 days”, “monday”…");
            details.Children.Add(on);
            details.Children.Add(new StackPanel
            {
                Spacing = 4,
                Children = { Ui.Muted("Follow up", 11.5), followUp },
            });
            details.Children.Add(Ui.Muted($"Waiting since {Stamp(w.SinceUtc)}. A reminder to follow up arrives on the day; “Nudged, wait again” on it pushes the next one {_shell.Settings.FollowUpDays} days out.", 11.5));
        }

        flag.IsCheckedChanged += (_, _) =>
        {
            bool waiting = flag.IsChecked == true;
            if (waiting == (_item.Waiting is not null)) return;
            Save(t => t.Waiting = waiting
                ? new WaitingInfo { SinceUtc = DateTime.UtcNow, FollowUpDate = DateOnly.FromDateTime(DateTime.Now).AddDays(Math.Max(1, _shell.Settings.FollowUpDays)) }
                : null);
            Build();
        };
        Build();
        return new StackPanel { Spacing = 4, Children = { flag, details } };
    }

    // ── Reminders: the list in force, always ──────────────────────────────────────────────────────────────

    private Control Reminders()
    {
        var note = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var host = new ContentControl();

        void Build()
        {
            host.Content = new ReminderListEditor(_item.ReminderMinutes ?? _shell.Settings.DefaultReminderMinutes, list =>
            {
                Save(t => t.ReminderMinutes = list); // any edit makes the list this task's own
                UpdateNote();
            });
            UpdateNote();
        }

        void UpdateNote()
        {
            note.Children.Clear();
            if (_item.ReminderMinutes is null)
            {
                note.Children.Add(Ui.Muted("Your default reminders. Change them here for this task, or for every task in Settings.", 11.5));
            }
            else
            {
                note.Children.Add(Ui.Muted("Set for this task.", 11.5));
                var reset = new Button
                {
                    Content = "Reset to my defaults",
                    FontSize = 11.5,
                    Padding = new Thickness(0),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Foreground = Ui.Brush(ThemeTokens.Link),
                    Cursor = new Cursor(StandardCursorType.Hand),
                };
                reset.Click += (_, _) => { Save(t => t.ReminderMinutes = null); Build(); };
                note.Children.Add(reset);
            }
        }

        Build();
        var panel = new StackPanel { Spacing = 6, Children = { host, note } };
        if (_item.DueDate is null)
            panel.Children.Add(Ui.Muted("Reminders count back from the due date, so they start once the task has one.", 11.5));
        return panel;
    }

    private Control Snooze()
    {
        if (_item.SnoozedUntilUtc is not { } until) return new Panel();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        row.Children.Add(Ui.Icon(Icons.Bell, 14, ThemeTokens.Warning));
        row.Children.Add(new TextBlock
        {
            Text = $"Snoozed until {Stamp(until)}",
            Foreground = Ui.Brush(ThemeTokens.Warning),
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(Ui.IconButton(Icons.Close, "Cancel the snooze", () => { Save(t => t.SnoozedUntilUtc = null); row.IsVisible = false; }, 12));
        return row;
    }

    private Control Footnote()
    {
        if (_draft) return new Panel();
        string text = $"Added {Stamp(_item.CreatedUtc)}";
        if (_item.CompletedUtc is { } done) text += $" · done {Stamp(done)}";
        TextBlock line = Ui.Muted(text, 11.5);
        line.Margin = new Thickness(0, 16, 0, 0);
        return line;
    }

    // ── Saving ────────────────────────────────────────────────────────────────────────────────────────────

    private void CommitTitle()
    {
        string text = (_title.Text ?? "").Trim();
        if (text.Length == 0) { _title.Text = _item.Title; return; } // never blank a title
        if (text != _item.Title) Save(t => t.Title = text);
    }

    // A draft collects edits on its own copy until Create; a saved task writes through the store.
    private void Save(Action<TodoItem> edit)
    {
        if (_draft) edit(_item);
        else _shell.Store.Update(_item.Id, edit);
    }

    private void Create()
    {
        string title = (_title.Text ?? "").Trim();
        if (title.Length == 0) { _title.Focus(); return; }
        TodoItem created = _shell.Store.Add(title, _item.DueDate, _item.DueTime, _item.Notes);
        _shell.Store.Update(created.Id, t =>
        {
            t.ReminderMinutes = _item.ReminderMinutes;
            t.Stage = _item.Stage;
            t.Waiting = _item.Waiting;
        });
        _back(created.Id);
    }

    /// <summary>"Fri 11 Dec, 3:05 PM": a UTC instant in local time, with the culture's short time.</summary>
    internal static string Stamp(DateTime utc)
    {
        DateTime local = utc.ToLocalTime();
        CultureInfo c = CultureInfo.CurrentCulture;
        string day = Remembar.Parsing.DueFormat.DayFirst(c) ? local.ToString("ddd d MMM", c) : local.ToString("ddd MMM d", c);
        if (local.Year != DateTime.Now.Year) day += local.ToString(" yyyy", c);
        return $"{day}, {local.ToString(c.DateTimeFormat.ShortTimePattern, c)}";
    }
}
