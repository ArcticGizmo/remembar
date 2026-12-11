using System.Globalization;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Remembar.App.Services;
using Remembar.Parsing;
using Remembar.Settings;
using Remembar.Reminders;
using Remembar.Todos;

namespace Remembar.App.Views;

/// <summary>
/// One task, full view: a back link to its tab and, across from it, its status, "Flag" and a ⋯ menu (Delete). Then the
/// title, the due date (one <see cref="DueField"/>) with a reminder chip beside it counting down to the next alert
/// (click it for every reminder, in a modal), the task's flags, and notes. Opened from the list, the board, a reminder,
/// or "New task" (a <b>draft</b>: nothing is saved until Create).
/// </summary>
/// <remarks>
/// An existing task saves as it's edited: pickers at once, text when you leave the box or press Enter, so typing
/// never fights a list repaint. The editor is built once per task and isn't rebuilt on store changes, so the box
/// you're typing in keeps its focus and caret while a toast's Done or another window changes the list; the parts that
/// can change under it (the chip, the flags) repaint on <see cref="Refresh"/>.
/// </remarks>
internal sealed class ItemEditor : Border
{
    private readonly IAppShell _shell;
    private readonly TodoItem _item;
    private readonly bool _draft;
    private readonly Action<string?> _back;
    private readonly string _backLabel;
    private readonly TextBox _title;
    private readonly ModalHost _modal;
    private readonly ComboBox _status = new() { Width = 160, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _chip;
    private readonly PathIcon _chipIcon = Ui.Icon(Icons.Bell, 14);
    private readonly TextBlock _chipText = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _flags = new() { Spacing = 6 };
    private readonly ContentControl _snooze = new();

    /// <summary>Edits <paramref name="item"/>, or (null) a new task that's created when you press Create.</summary>
    /// <param name="back">Returns to the tab; given the new task's id when a draft was created, else null.</param>
    /// <param name="backLabel">The tab the back link names ("Tasks", "Kanban").</param>
    public ItemEditor(IAppShell shell, TodoItem? item, Action<string?> back, string backLabel = "Tasks")
    {
        _shell = shell;
        _draft = item is null;
        _item = item ?? new TodoItem();
        _back = back;
        _backLabel = backLabel;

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

        var due = new DueField(_item.DueDate, _item.DueTime, shell.Settings.AllDayReminderTime, (d, t) =>
        {
            Save(item => { item.DueDate = d; item.DueTime = t; });
            UpdateChip();
        });

        // The reminder chip: the next alert's countdown, beside the date it counts back from.
        _chip = new Button
        {
            Padding = new Thickness(9, 6),
            Margin = new Thickness(8, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Background = Brushes.Transparent,
            BorderBrush = Ui.Brush(ThemeTokens.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _chipIcon, _chipText } },
        };
        _chip.Click += (_, _) => OpenReminders();
        var dueRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { due, _chip } };

        var body = new StackPanel
        {
            Spacing = 4,
            MaxWidth = 720,
            Margin = new Thickness(28, 16, 28, 28),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children =
            {
                Header(),
                _title,
                Ui.Caption("Due"),
                dueRow,
                _snooze,
                _flags,
                Ui.Caption("Notes"),
                notes,
                Footnote(),
            },
        };
        _modal = new ModalHost(new ScrollViewer
        {
            Content = body,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        });
        Child = _modal;
        PaintStatus();
        Refresh();
        AttachedToVisualTree += (_, _) => { if (_draft) _title.Focus(); };
    }

    /// <summary>Repaints what can change while it's open: the reminder countdown, the snooze, and the flags (a revisit
    /// coming due, a toast clearing one). The window calls it on every reminder tick and store change.</summary>
    public void Refresh()
    {
        UpdateChip();
        PaintSnooze();
        PaintFlags();
    }

    // ── Header: back, then status, Flag and ⋯ ─────────────────────────────────────────────────────────────

    private Control Header()
    {
        var back = new Button
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4, 4, 8, 4),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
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

        var flag = new Button
        {
            Padding = new Thickness(10, 5),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { Ui.Icon(Icons.Flag, 14, ThemeTokens.TextMuted), new TextBlock { Text = "Flag", VerticalAlignment = VerticalAlignment.Center } },
            },
        };
        ToolTip.SetTip(flag, "Flag it: waiting on someone, blocked, a question… with a date to revisit");
        flag.Click += (_, _) => OpenFlag(null);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _status, flag } };
        if (_draft)
        {
            actions.Children.Add(Ui.TextButton("Cancel", () => _back(null)));
            actions.Children.Add(Ui.TextButton("Create task", Create, accent: true));
        }
        else
        {
            Button more = Ui.IconButton(Icons.MoreVert, "More", () => { }, 18);
            var delete = new MenuItem
            {
                Header = "Delete task",
                Icon = Ui.Icon(Icons.Delete, 14, ThemeTokens.Danger),
                Foreground = Ui.Brush(ThemeTokens.Danger),
            };
            delete.Click += (_, _) => { _shell.Store.Delete(_item.Id); _shell.ItemGone(_item.Id); _back(null); };
            more.Flyout = new MenuFlyout { Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedRight, Items = { delete } };
            actions.Children.Add(more);
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 0, 0, 12), Children = { back, actions } };
        Grid.SetColumn(actions, 2);
        return grid;
    }

    /// <summary>The task being edited, or null for a draft.</summary>
    public string? ItemId => _draft ? null : _item.Id;

    /// <summary>A new task not yet created.</summary>
    public bool IsDraft => _draft;

    /// <summary>Headless render only: opens the flag prompt (for a new flag, or the first one).</summary>
    internal void PoseFlagDialog(bool edit) => OpenFlag(edit ? _item.Flags.FirstOrDefault() : null);

    /// <summary>Headless render only: opens the reminders dialog.</summary>
    internal void PoseReminders() => OpenReminders();

    /// <summary>Esc or the back link: close an open modal first; otherwise commit the title and return to the list (a
    /// draft is simply dropped).</summary>
    public void Leave()
    {
        if (_modal.Close()) return;
        if (!_draft) CommitTitle();
        _back(null);
    }

    // ── Status: Todo / In progress / Done ──────────────────────────────────────────────────────────────────────

    private static readonly (TaskStage Stage, string Icon, string Token)[] Stages =
    [
        (TaskStage.Todo, Icons.Later, ThemeTokens.TextMuted),
        (TaskStage.Doing, Icons.Doing, ThemeTokens.Info),
        (TaskStage.Done, Icons.Done, ThemeTokens.Success),
    ];

    private bool _paintingStatus;

    // The status is a dropdown: choosing Done is marking it done, so there's no separate button for that.
    private void PaintStatus()
    {
        _paintingStatus = true;
        _status.Items.Clear();
        foreach ((TaskStage stage, string icon, string token) in Stages)
        {
            _status.Items.Add(new ComboBoxItem
            {
                Tag = stage,
                IsEnabled = !(_draft && stage == TaskStage.Done), // a new task can't start out done
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 7,
                    Children = { Ui.Icon(icon, 13, token), new TextBlock { Text = Ui.StageLabel(stage), VerticalAlignment = VerticalAlignment.Center } },
                },
            });
        }
        _status.SelectedIndex = Array.FindIndex(Stages, s => s.Stage == _item.Stage);
        ToolTip.SetTip(_status, "Status");
        _status.SelectionChanged -= OnStatusChanged;
        _status.SelectionChanged += OnStatusChanged;
        _paintingStatus = false;
    }

    private void OnStatusChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_paintingStatus || _status.SelectedItem is not ComboBoxItem { Tag: TaskStage stage }) return;
        MoveTo(stage);
    }

    private void MoveTo(TaskStage stage)
    {
        if (stage == _item.Stage) return;
        if (_draft) _item.Stage = stage;
        else
        {
            _shell.Store.SetStage(_item.Id, stage);
            if (stage == TaskStage.Done) _shell.ItemGone(_item.Id);
        }
        Refresh(); // done clears the flags and the reminders stop
    }

    // ── Flags: why it's held up, and when to look again ───────────────────────────────────────────────────

    private void PaintFlags()
    {
        _flags.Children.Clear();
        _flags.IsVisible = _item.Flags.Count > 0;
        if (!_flags.IsVisible) return;
        _flags.Children.Add(Ui.Caption("Flags"));
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        foreach (TaskFlag flag in _item.Flags.ToList()) _flags.Children.Add(FlagRow(flag, today));
    }

    private Border FlagRow(TaskFlag flag, DateOnly today)
    {
        (string icon, string token) = Ui.FlagLook(flag.Kind);
        bool due = !_item.Completed && TaskViews.RevisitDue(flag, today);
        string since = Ui.RevisitDay(DateOnly.FromDateTime(flag.SinceUtc.ToLocalTime()), today);
        string detail = $"since {since}";
        if (flag.RevisitPoint(_shell.Settings.AllDayReminderTime) is { } at)
        {
            detail += due ? " · revisit now" : $" · revisit {Ui.RevisitDay(flag.RevisitDate!.Value, today)}";
            if (flag.RevisitTime is { } t) detail += $" {Remembar.Parsing.DueFormat.Time(t, CultureInfo.CurrentCulture)}";
        }

        var text = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0),
            Children =
            {
                new TextBlock
                {
                    Text = FlagText.Describe(flag),
                    Foreground = Ui.Brush(ThemeTokens.TextPrimary),
                    TextWrapping = TextWrapping.Wrap,
                },
                new TextBlock { Text = detail, FontSize = 11.5, Foreground = Ui.Brush(due ? ThemeTokens.Warning : ThemeTokens.TextMuted) },
            },
        };
        Button remove = Ui.IconButton(Icons.Close, "Clear this flag", () => RemoveFlag(flag), 12);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { Ui.Icon(icon, 16, token), text, remove } };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(remove, 2);
        var row = new Border
        {
            Padding = new Thickness(12, 8, 6, 8),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Ui.Brush(due ? ThemeTokens.Warning : ThemeTokens.Border),
            Background = Ui.Brush(ThemeTokens.SurfaceSunken),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = grid,
        };
        ToolTip.SetTip(row, "Edit this flag");
        row.PointerPressed += (_, e) => { if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) OpenFlag(flag); };
        return row;
    }

    private void RemoveFlag(TaskFlag flag)
    {
        if (_draft) _item.Flags.Remove(flag);
        else _shell.Store.RemoveFlag(_item.Id, flag.Id);
        PaintFlags();
    }

    // The flag prompt: what kind, why, and when to revisit (read like the due date: "friday", "in 3 days").
    private void OpenFlag(TaskFlag? existing)
    {
        FlagKind kind = existing?.Kind ?? FlagKind.WaitingOn;
        DateOnly? revisit = existing is null ? DateOnly.FromDateTime(DateTime.Now).AddDays(Math.Max(1, _shell.Settings.FollowUpDays)) : existing.RevisitDate;
        TimeOnly? revisitTime = existing?.RevisitTime;

        var reason = new TextBox { Text = existing?.Reason ?? "", PlaceholderText = FlagText.ReasonPrompt(kind) };
        var kinds = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        void PaintKinds()
        {
            kinds.Children.Clear();
            foreach (FlagKind k in FlagText.Kinds)
            {
                bool on = k == kind;
                (string icon, string token) = Ui.FlagLook(k);
                var b = new Button
                {
                    Padding = new Thickness(10, 5),
                    Background = on ? Ui.Brush(ThemeTokens.AccentMuted) : Brushes.Transparent,
                    BorderThickness = new Thickness(1),
                    BorderBrush = Ui.Brush(on ? ThemeTokens.Accent : ThemeTokens.Border),
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        Children = { Ui.Icon(icon, 13, token), new TextBlock { Text = FlagText.Label(k), VerticalAlignment = VerticalAlignment.Center } },
                    },
                };
                FlagKind pick = k;
                b.Click += (_, _) => { kind = pick; reason.PlaceholderText = FlagText.ReasonPrompt(pick); PaintKinds(); };
                kinds.Children.Add(b);
            }
        }
        PaintKinds();

        var when = new DueField(revisit, revisitTime, _shell.Settings.AllDayReminderTime, (d, t) => { revisit = d; revisitTime = t; },
            "No revisit. Type “friday”, “in 3 days”, “tomorrow 2pm”…");

        void Commit()
        {
            string why = (reason.Text ?? "").Trim();
            if (existing is null)
            {
                if (_draft) _item.Flags.Add(new TaskFlag { Kind = kind, Reason = why, RevisitDate = revisit, RevisitTime = revisit is null ? null : revisitTime });
                else _shell.Store.AddFlag(_item.Id, kind, why, revisit, revisitTime);
            }
            else
            {
                void Edit(TaskFlag fl) { fl.Kind = kind; fl.Reason = why; fl.RevisitDate = revisit; fl.RevisitTime = revisit is null ? null : revisitTime; }
                if (_draft) Edit(existing);
                else _shell.Store.UpdateFlag(_item.Id, existing.Id, Edit);
            }
            _modal.Close();
        }
        reason.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Commit(); } };

        var body = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                kinds,
                Ui.Caption("Why"),
                reason,
                Ui.Caption("Revisit"),
                when,
                Ui.Muted("A reminder fires then, with “Revisit later” and “Clear flag”. Leave it empty for no reminder.", 11.5),
            },
        };
        var buttons = new List<Control>();
        if (existing is not null) buttons.Add(Ui.TextButton("Clear flag", () => { _modal.Close(); RemoveFlag(existing); }, danger: true));
        buttons.Add(Ui.TextButton("Cancel", () => _modal.Close()));
        buttons.Add(Ui.TextButton(existing is null ? "Add flag" : "Save", Commit, accent: true));
        _modal.Open(existing is null ? "Flag this task" : "Edit flag", body, buttons, PaintFlags);
        Dispatcher.UIThread.Post(() => reason.Focus(), DispatcherPriority.Background);
    }

    // ── Reminders: the list in force, always ──────────────────────────────────────────────────────────────

    // The chip: how long until the next alert, or why there won't be one.
    private void UpdateChip()
    {
        AppSettings s = _shell.Settings;
        IReadOnlyList<int> list = _item.ReminderMinutes ?? s.DefaultReminderMinutes;
        string icon = Icons.Bell, token = ThemeTokens.Accent, text, tip;
        if (list.Count == 0)
        {
            (icon, token, text, tip) = (Icons.BellOff, ThemeTokens.TextFaint, "Off", "No reminders for this task. Click to add some.");
        }
        else if (_item.DueDate is null && _item.SnoozedUntilUtc is null)
        {
            (token, text, tip) = (ThemeTokens.TextFaint, ReminderOffsets.Summary(list), "Reminders count back from the due date, so they start once it has one.");
        }
        else if (ReminderPlanner.NextFor(_item, DateTime.Now, s.DefaultReminderMinutes, s.AllDayReminderTime) is { } next)
        {
            text = DueFormat.Until(next - DateTime.Now);
            tip = $"Next reminder {DueFormat.Due(DateOnly.FromDateTime(next), TimeOnly.FromDateTime(next), DateOnly.FromDateTime(DateTime.Now), CultureInfo.CurrentCulture)}"
                  + $"\n{ReminderOffsets.Summary(list)}{(_item.ReminderMinutes is null ? " (your defaults)" : "")}. Click to change.";
        }
        else
        {
            (token, text, tip) = (ThemeTokens.TextFaint, "None left", "Every reminder for this due date has gone off. Click to change them.");
        }
        _chipIcon.Data = StreamGeometry.Parse(icon);
        _chipIcon.Foreground = Ui.Brush(token);
        _chipText.Text = text;
        _chipText.Foreground = Ui.Brush(token == ThemeTokens.Accent ? ThemeTokens.TextPrimary : ThemeTokens.TextMuted);
        ToolTip.SetTip(_chip, tip);
    }

    private void OpenReminders()
    {
        _modal.Open("Reminders", Reminders(), [Ui.TextButton("Done", () => _modal.Close(), accent: true)], UpdateChip);
    }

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

    private void PaintSnooze()
    {
        if (_item.SnoozedUntilUtc is not { } until || _item.Completed) { _snooze.Content = null; return; }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        row.Children.Add(Ui.Icon(Icons.Bell, 14, ThemeTokens.Warning));
        row.Children.Add(new TextBlock
        {
            Text = $"Snoozed until {Stamp(until)}",
            Foreground = Ui.Brush(ThemeTokens.Warning),
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(Ui.IconButton(Icons.Close, "Cancel the snooze", () => { Save(t => t.SnoozedUntilUtc = null); Refresh(); }, 12));
        _snooze.Content = row;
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
            t.Flags = _item.Flags.Select(fl => fl.Clone()).ToList();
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
