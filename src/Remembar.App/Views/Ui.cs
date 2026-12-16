using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Styling;

namespace Remembar.App.Views;

/// <summary>
/// Small shared builders for the code-built views: palette-token brushes, vector icons, and the few control shapes
/// used in several places (icon buttons, section headings, labels).
/// </summary>
internal static class Ui
{
    /// <summary>The live brush for a palette token. Token brushes are mutated in place on a theme swap, so holding
    /// the instance keeps the control recoloured.</summary>
    public static IBrush Brush(string token) => (IBrush?)ThemeManager.Current?.Brush(token) ?? Brushes.Transparent;

    /// <summary>A 24-unit vector icon from <see cref="Icons"/>, sized and tinted.</summary>
    public static PathIcon Icon(string pathData, double size = 16, string token = ThemeTokens.TextMuted) => new()
    {
        Data = StreamGeometry.Parse(pathData),
        Width = size,
        Height = size,
        Foreground = Brush(token),
    };

    /// <summary>A flat, square icon-only button with a tooltip.</summary>
    public static Button IconButton(string pathData, string tip, Action onClick, double size = 16)
    {
        var button = new Button
        {
            Content = Icon(pathData, size),
            Padding = new Thickness(6),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>A text button; <paramref name="accent"/> fills it with the accent colour.</summary>
    public static Button TextButton(string text, Action onClick, bool accent = false, bool danger = false)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(12, 5),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        if (accent) button.Classes.Add(AccentClass);
        else if (danger)
        {
            button.Foreground = Brush(ThemeTokens.Danger);
        }
        button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>The class that fills a button with the accent colour (see <see cref="MainWindowStyles"/>).</summary>
    public const string AccentClass = "accent";

    /// <summary>The class on the search box while it holds a query, so a filter in force is hard to miss.</summary>
    public const string FilteringClass = "filtering";

    /// <summary>The class for an icon button that stays flat when disabled (Fluent would grey a box behind it).</summary>
    public const string FlatClass = "flat";

    /// <summary>
    /// The main window's styles: accent buttons, and the search box while it filters. Styles rather than local values,
    /// because Fluent paints a button's hover and pressed states (and a text box's) on its template parts, which beats
    /// a colour set on the control itself: an accent button set locally turns grey under the mouse. Window styles sit
    /// nearer the control than Fluent's, so these win in every state.
    /// </summary>
    public static Styles MainWindowStyles()
    {
        IBrush accent = Brush(ThemeTokens.Accent), onAccent = Brush(ThemeTokens.OnAccent);
        Style Presenter(Func<Selector?, Selector> button) => new(x => button(x).Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, accent),
                new Setter(ContentPresenter.ForegroundProperty, onAccent),
                new Setter(ContentPresenter.BorderBrushProperty, accent),
            },
        };
        Style Field(Func<Selector?, Selector> box) => new(x => box(x).Template().OfType<Border>().Name("PART_BorderElement"))
        {
            Setters =
            {
                new Setter(Border.BackgroundProperty, accent),
                new Setter(Border.BorderBrushProperty, accent),
            },
        };
        Style Bare(Func<Selector?, Selector> box) => new(x => box(x).Template().OfType<Border>().Name("PART_BorderElement"))
        {
            Setters =
            {
                new Setter(Border.BackgroundProperty, Brushes.Transparent),
                new Setter(Border.BorderThicknessProperty, new Thickness(0)),
            },
        };
        return
        [
            Presenter(x => x.OfType<Button>().Class(AccentClass)),
            Presenter(x => x.OfType<Button>().Class(AccentClass).Class(":pointerover")),
            Presenter(x => x.OfType<Button>().Class(AccentClass).Class(":pressed")),
            new Style(x => x.OfType<Button>().Class(AccentClass).Class(":pointerover")) { Setters = { new Setter(Visual.OpacityProperty, 0.88) } },
            new Style(x => x.OfType<Button>().Class(AccentClass).Class(":pressed")) { Setters = { new Setter(Visual.OpacityProperty, 0.76) } },
            new Style(x => x.OfType<TextBox>().Class(FilteringClass))
            {
                Setters =
                {
                    new Setter(TextBox.ForegroundProperty, onAccent),
                    new Setter(TextBox.CaretBrushProperty, onAccent),
                    new Setter(TextBox.FontWeightProperty, FontWeight.SemiBold),
                },
            },
            new Style(x => x.OfType<TextBox>().Class(FilteringClass).Class(":focus")) { Setters = { new Setter(TextBox.ForegroundProperty, onAccent) } },
            new Style(x => x.OfType<Button>().Class(FlatClass).Class(":disabled").Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
            {
                Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent) },
            },
            // The markdown editor's line box: no field around it, in any state, so editing a line looks like the line.
            Bare(x => x.OfType<TextBox>().Class(MarkdownEditor.LineClass)),
            Bare(x => x.OfType<TextBox>().Class(MarkdownEditor.LineClass).Class(":pointerover")),
            Bare(x => x.OfType<TextBox>().Class(MarkdownEditor.LineClass).Class(":focus")),
            Field(x => x.OfType<TextBox>().Class(FilteringClass)),
            Field(x => x.OfType<TextBox>().Class(FilteringClass).Class(":pointerover")),
            Field(x => x.OfType<TextBox>().Class(FilteringClass).Class(":focus")),
        ];
    }

    public static TextBlock Heading(string text) => new()
    {
        Text = text,
        FontSize = 20,
        FontWeight = FontWeight.SemiBold,
        Foreground = Brush(ThemeTokens.TextTitle),
    };

    /// <summary>A small upper-case caption over a group ("OVERDUE", "REMINDERS").</summary>
    public static TextBlock Caption(string text, Thickness? margin = null) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 10.5,
        FontWeight = FontWeight.SemiBold,
        LetterSpacing = 0.6,
        Foreground = Brush(ThemeTokens.TextMuted),
        Margin = margin ?? new Thickness(0, 14, 0, 6),
    };

    public static TextBlock Muted(string text, double size = 12.5) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = Brush(ThemeTokens.TextMuted),
        TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>A bucket's icon, label and colour token: one source, so the strip, the palette and the list agree.</summary>
    public static (string Icon, string Label, string Token) Bucket(Remembar.Todos.TodoBucket bucket) => bucket switch
    {
        Remembar.Todos.TodoBucket.Overdue => (Icons.Overdue, "Overdue", ThemeTokens.Danger),
        Remembar.Todos.TodoBucket.Upcoming => (Icons.ComingUp, "Coming up", ThemeTokens.Warning),
        _ => (Icons.Later, "Later", ThemeTokens.TextMuted),
    };

    /// <summary>
    /// What the UI calls each stage: "Todo", "In progress", "Done". (Not "Doing": beside "Done" it read too alike.) The
    /// model keeps <see cref="Remembar.Todos.TaskStage.Doing"/>, and the CLI's JSON keeps "doing", for stability.
    /// </summary>
    public static string StageLabel(Remembar.Todos.TaskStage stage) => stage switch
    {
        Remembar.Todos.TaskStage.Doing => "In progress",
        Remembar.Todos.TaskStage.Done => "Done",
        _ => "Todo",
    };

    /// <summary>A list group's icon, label and colour: In progress, then the three buckets.</summary>
    public static (string Icon, string Label, string Token) Group(Remembar.Todos.TaskGroup group) => group switch
    {
        Remembar.Todos.TaskGroup.Doing => (Icons.Doing, StageLabel(Remembar.Todos.TaskStage.Doing), ThemeTokens.Info),
        Remembar.Todos.TaskGroup.Overdue => Bucket(Remembar.Todos.TodoBucket.Overdue),
        Remembar.Todos.TaskGroup.Upcoming => Bucket(Remembar.Todos.TodoBucket.Upcoming),
        _ => Bucket(Remembar.Todos.TodoBucket.Other),
    };

    /// <summary>A bucket heading: its icon in its colour, then the caption ("⏰ OVERDUE").</summary>
    public static Control BucketCaption(Remembar.Todos.TodoBucket bucket, Thickness margin) => IconCaption(Bucket(bucket), margin);

    /// <summary>A list-group heading (In progress, Overdue, Coming up, Later).</summary>
    public static Control GroupCaption(Remembar.Todos.TaskGroup group, Thickness margin) => IconCaption(Group(group), margin);

    /// <summary>A flag kind's icon and colour token.</summary>
    public static (string Icon, string Token) FlagLook(Remembar.Todos.FlagKind kind) => kind switch
    {
        Remembar.Todos.FlagKind.WaitingOn => (Icons.Waiting, ThemeTokens.Info),
        Remembar.Todos.FlagKind.Blocker => (Icons.Block, ThemeTokens.Danger),
        Remembar.Todos.FlagKind.Question => (Icons.Help, ThemeTokens.Accent),
        _ => (Icons.Flag, ThemeTokens.TextMuted),
    };

    /// <summary>"Fri", "today", "tomorrow": a revisit date as a badge says it.</summary>
    public static string RevisitDay(DateOnly date, DateOnly today)
    {
        string day = Remembar.Parsing.DueFormat.Day(date, today, System.Globalization.CultureInfo.CurrentCulture);
        return day is "Today" or "Tomorrow" or "Yesterday" ? day.ToLowerInvariant() : day;
    }

    /// <summary>
    /// The flags on list rows and board cards: each its kind's icon and its reason ("⛔ no API key · revisit Fri"), the
    /// text amber once a revisit is due. Two at most, then "+N". Null when the task has none. <paramref name="wrap"/>
    /// lets them wrap onto further lines (board cards); otherwise they sit in one row (list rows).
    /// </summary>
    public static Control? FlagBadges(Remembar.Todos.TodoItem item, DateOnly today, bool wrap = false)
    {
        if (item.Flags.Count == 0) return null;
        Panel row = wrap
            ? new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 10, LineSpacing = 2 }
            : new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        foreach (Remembar.Todos.TaskFlag flag in item.Flags.Take(2))
        {
            bool due = !item.Completed && Remembar.Todos.TaskViews.RevisitDue(flag, today);
            (string icon, string token) = FlagLook(flag.Kind);
            string text = flag.Reason.Trim().Length > 0 ? flag.Reason.Trim() : Remembar.Todos.FlagText.Label(flag.Kind);
            if (flag.RevisitDate is { } d) text += due ? " · revisit now" : $" · revisit {RevisitDay(d, today)}";
            var badge = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    Icon(icon, 12, token),
                    new TextBlock
                    {
                        Text = text,
                        FontSize = 12,
                        MaxWidth = 220,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Foreground = Brush(due ? ThemeTokens.Warning : ThemeTokens.TextMuted),
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            };
            ToolTip.SetTip(badge, Remembar.Todos.FlagText.Describe(flag));
            row.Children.Add(badge);
        }
        if (item.Flags.Count > 2)
            row.Children.Add(new TextBlock { Text = $"+{item.Flags.Count - 2}", FontSize = 12, Foreground = Brush(ThemeTokens.TextFaint), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    /// <summary>
    /// A task's notes on its list row or board card: how far along its checklist is ("2/5", green once every box is
    /// ticked) when the notes have one, else the notes icon. Null when there are no notes.
    /// </summary>
    public static Control? NotesBadge(Remembar.Todos.TodoItem item, double size)
    {
        if (string.IsNullOrWhiteSpace(item.Notes)) return null;
        (int done, int total) = Remembar.Markdown.MdChecklist.Count(item.Notes);
        if (total == 0)
        {
            PathIcon icon = Icon(Icons.Notes, size, ThemeTokens.TextFaint);
            ToolTip.SetTip(icon, "Has notes");
            return icon;
        }
        string token = done == total ? ThemeTokens.Success : ThemeTokens.TextMuted;
        var badge = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Icon(done == total ? Icons.CheckBoxOn : Icons.CheckBoxOff, size, token),
                new TextBlock { Text = $"{done}/{total}", FontSize = size - 0.5, Foreground = Brush(token), VerticalAlignment = VerticalAlignment.Center },
            },
        };
        ToolTip.SetTip(badge, $"{done} of {total} ticked");
        return badge;
    }

    private static Control IconCaption((string Icon, string Label, string Token) look, Thickness margin)
    {
        (string icon, string label, string token) = look;
        TextBlock caption = Caption(label, new Thickness(0));
        caption.VerticalAlignment = VerticalAlignment.Center;
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = margin,
            Children = { Icon(icon, 12, token), caption },
        };
    }

    /// <summary>When to follow a task up: an hourglass and the day, amber once it's time for a nudge. Null when it has no
    /// follow-up or it's done.</summary>
    public static Control? FollowUpBadge(Remembar.Todos.TodoItem item, DateTime now, TimeOnly allDayTime)
    {
        if (item.Completed || item.FollowUpDate is not { } date) return null;
        bool due = item.FollowUpPoint(allDayTime) <= now;
        string token = due ? ThemeTokens.Warning : ThemeTokens.TextMuted;
        var badge = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Icon(Icons.Waiting, 12, token),
                new TextBlock
                {
                    Text = Remembar.Parsing.DueFormat.Due(date, item.FollowUpTime, DateOnly.FromDateTime(now), System.Globalization.CultureInfo.CurrentCulture),
                    FontSize = 12,
                    Foreground = Brush(token),
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };
        ToolTip.SetTip(badge, due ? $"Time to nudge {Remembar.Todos.TaskViews.OwnersText(item.Owners.Where(o => o != Remembar.Todos.TaskViews.Me))}" : "Follow up then");
        return badge;
    }

    /// <summary>The meeting a task came from, as a small link that opens it. Null when it's from none.</summary>
    public static Control? MeetingLink(Remembar.App.Services.IAppShell shell, Remembar.Todos.TodoItem item, Action<string> openMeeting, double maxWidth = 150)
    {
        if (item.MeetingId is not { } id || shell.Meetings.Get(id) is not { } meeting) return null;
        var link = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            Children =
            {
                Icon(Icons.Meeting, 12, ThemeTokens.Link),
                new TextBlock
                {
                    Text = Remembar.Meetings.MeetingText.Title(meeting),
                    FontSize = 12,
                    MaxWidth = maxWidth,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = Brush(ThemeTokens.Link),
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };
        ToolTip.SetTip(link, $"From “{Remembar.Meetings.MeetingText.Title(meeting)}”. Click to open it");
        link.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(link).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            openMeeting(id);
        };
        return link;
    }

    // A person's colour, picked from their name so it's the same everywhere. Solid, with the accent's ink on it.
    private static readonly string[] HeadColours = [ThemeTokens.Info, ThemeTokens.Success, ThemeTokens.Warning, ThemeTokens.Danger];

    /// <summary>
    /// Who a task is assigned to, as chat heads: a circle of initials per person, overlapping, three at most then "+N".
    /// Yours (no one, or you among them) is a head of its own: a ring in the accent with a person in it, unlike anyone's.
    /// </summary>
    public static Control ChatHeads(IReadOnlyList<string> owners, double size = 22)
    {
        IReadOnlyList<string> people = owners.Count == 0 ? [Remembar.Todos.TaskViews.Me] : owners;
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        // You first, then the rest as they were added.
        List<string> ordered = people.OrderBy(p => p == Remembar.Todos.TaskViews.Me ? 0 : 1).ToList();
        int shown = ordered.Count > 3 ? 2 : ordered.Count;
        for (int i = 0; i < shown; i++)
        {
            Border head = Head(ordered[i], size);
            if (i > 0) head.Margin = new Thickness(-size * 0.3, 0, 0, 0);
            row.Children.Add(head);
        }
        if (ordered.Count > shown)
        {
            Border more = Circle(size, ThemeTokens.SurfaceRaised, new TextBlock
            {
                Text = $"+{ordered.Count - shown}",
                FontSize = size * 0.42,
                FontWeight = FontWeight.SemiBold,
                Foreground = Brush(ThemeTokens.TextMuted),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
            more.Margin = new Thickness(-size * 0.3, 0, 0, 0);
            row.Children.Add(more);
        }
        ToolTip.SetTip(row, owners.Count == 0 ? "Yours" : $"Assigned to {Remembar.Todos.TaskViews.OwnersText(owners)}");
        return row;
    }

    private static Border Head(string name, double size)
    {
        if (name == Remembar.Todos.TaskViews.Me)
        {
            PathIcon me = Icon(Icons.Person, size * 0.6, ThemeTokens.Accent);
            me.HorizontalAlignment = HorizontalAlignment.Center;
            me.VerticalAlignment = VerticalAlignment.Center;
            Border ring = Circle(size, ThemeTokens.AccentMuted, me);
            ring.BorderBrush = Brush(ThemeTokens.Accent);
            ring.BorderThickness = new Thickness(1.5);
            return ring;
        }
        string initials = Remembar.Todos.TaskViews.Initials(name);
        return Circle(size, HeadColours[ColourIndex(name)], new TextBlock
        {
            Text = initials,
            FontSize = size * (initials.Length > 1 ? 0.4 : 0.48),
            FontWeight = FontWeight.Bold,
            Foreground = Brush(ThemeTokens.OnAccent),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
    }

    // A ring in the surface colour separates overlapping heads.
    private static Border Circle(double size, string back, Control child) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(size / 2),
        Background = Brush(back),
        BorderBrush = Brush(ThemeTokens.Surface),
        BorderThickness = new Thickness(1.5),
        Child = child,
    };

    // Stable across runs (string.GetHashCode isn't): the same name, the same colour.
    private static int ColourIndex(string name)
    {
        int sum = 0;
        foreach (char c in name.ToLowerInvariant()) sum = unchecked(sum * 31 + c);
        return (int)((uint)sum % (uint)HeadColours.Length);
    }

    /// <summary>A round "mark done" target, filling on hover.</summary>
    public static Border CheckCircle(Action onClick)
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
        check.PointerPressed += (_, e) => { e.Handled = true; onClick(); };
        return check;
    }
}

/// <summary>Material Design icon paths (Apache 2.0), all on a 24-unit grid. Vector, so they stay sharp at every
/// scale and need no emoji or symbol font (perch's lesson: font fallback for glyphs is unreliable).</summary>
internal static class Icons
{
    public const string Settings = "M19.14,12.94c0.04-0.3,0.06-0.61,0.06-0.94c0-0.32-0.02-0.64-0.07-0.94l2.03-1.58c0.18-0.14,0.23-0.41,0.12-0.61l-1.92-3.32c-0.12-0.22-0.37-0.29-0.59-0.22l-2.39,0.96c-0.5-0.38-1.03-0.7-1.62-0.94L14.4,2.81c-0.04-0.24-0.24-0.41-0.48-0.41h-3.84c-0.24,0-0.43,0.17-0.47,0.41L9.25,5.35C8.66,5.59,8.12,5.92,7.63,6.29L5.24,5.33c-0.22-0.08-0.47,0-0.59,0.22L2.74,8.87C2.62,9.08,2.66,9.34,2.86,9.48l2.03,1.58C4.84,11.36,4.8,11.69,4.8,12s0.02,0.64,0.07,0.94l-2.03,1.58c-0.18,0.14-0.23,0.41-0.12,0.61l1.92,3.32c0.12,0.22,0.37,0.29,0.59,0.22l2.39-0.96c0.5,0.38,1.03,0.7,1.62,0.94l0.36,2.54c0.05,0.24,0.24,0.41,0.48,0.41h3.84c0.24,0,0.44-0.17,0.47-0.41l0.36-2.54c0.59-0.24,1.13-0.56,1.62-0.94l2.39,0.96c0.22,0.08,0.47,0,0.59-0.22l1.92-3.32c0.12-0.22,0.07-0.47-0.12-0.61L19.14,12.94z M12,15.6c-1.98,0-3.6-1.62-3.6-3.6s1.62-3.6,3.6-3.6s3.6,1.62,3.6,3.6S13.98,15.6,12,15.6z";
    public const string List = "M4 10.5c-.83 0-1.5.67-1.5 1.5s.67 1.5 1.5 1.5 1.5-.67 1.5-1.5-.67-1.5-1.5-1.5zm0-6c-.83 0-1.5.67-1.5 1.5S3.17 7.5 4 7.5 5.5 6.83 5.5 6 4.83 4.5 4 4.5zm0 12c-.83 0-1.5.68-1.5 1.5s.68 1.5 1.5 1.5 1.5-.68 1.5-1.5-.67-1.5-1.5-1.5zM7 19h14v-2H7v2zm0-6h14v-2H7v2zm0-8v2h14V5H7z";
    public const string Done = "M22,5.18L10.59,16.6l-4.24-4.24l1.41-1.41l2.83,2.83l10-10L22,5.18z M19.79,10.22C19.92,10.79,20,11.39,20,12c0,4.42-3.58,8-8,8s-8-3.58-8-8c0-4.42,3.58-8,8-8c1.58,0,3.04,0.46,4.28,1.25l1.44-1.44C16.1,2.67,14.13,2,12,2C6.48,2,2,6.48,2,12c0,5.52,4.48,10,10,10s10-4.48,10-10c0-1.19-0.22-2.33-0.6-3.39L19.79,10.22z";
    public const string OpenWindow = "M19 19H5V5h7V3H5c-1.11 0-2 .9-2 2v14c0 1.1.89 2 2 2h14c1.1 0 2-.9 2-2v-7h-2v7zM14 3v2h3.59l-9.83 9.83 1.41 1.41L19 6.41V10h2V3h-7z";
    public const string Delete = "M6 19c0 1.1.9 2 2 2h8c1.1 0 2-.9 2-2V7H6v12zM19 4h-3.5l-1-1h-5l-1 1H5v2h14V4z";
    public const string Close = "M19 6.41L17.59 5 12 10.59 6.41 5 5 6.41 10.59 12 5 17.59 6.41 19 12 13.41 17.59 19 19 17.59 13.41 12z";
    public const string Add = "M19 13h-6v6h-2v-6H5v-2h6V5h2v6h6v2z";
    public const string Bell = "M12 22c1.1 0 2-.9 2-2h-4c0 1.1.9 2 2 2zm6-6v-5c0-3.07-1.64-5.64-4.5-6.32V4c0-.83-.67-1.5-1.5-1.5s-1.5.67-1.5 1.5v.68C7.63 5.36 6 7.92 6 11v5l-2 2v1h16v-1l-2-2zm-2 1H8v-6c0-2.48 1.51-4.5 4-4.5s4 2.02 4 4.5v6z";
    // The three buckets, used everywhere a bucket is labelled (strip, palette and list headings).
    public const string Overdue = "M22 5.72l-4.6-3.86-1.29 1.53 4.6 3.86L22 5.72zM7.88 3.39L6.6 1.86 2 5.71l1.29 1.53 4.59-3.85zM12.5 8H11v6l4.75 2.85.75-1.23-4-2.37V8zM12 4c-4.97 0-9 4.03-9 9s4.02 9 9 9c4.97 0 9-4.03 9-9s-4.03-9-9-9zm0 16c-3.87 0-7-3.13-7-7s3.13-7 7-7 7 3.13 7 7-3.13 7-7 7z";
    public const string ComingUp = "M19 4h-1V2h-2v2H8V2H6v2H5c-1.11 0-1.99.9-1.99 2L3 20c0 1.1.89 2 2 2h14c1.1 0 2-.9 2-2V6c0-1.1-.9-2-2-2zm0 16H5V10h14v10zM9 14H7v-2h2v2zm4 0h-2v-2h2v2zm4 0h-2v-2h2v2zm-8 4H7v-2h2v2zm4 0h-2v-2h2v2zm4 0h-2v-2h2v2z";
    public const string Later = "M19 3H4.99c-1.11 0-1.98.89-1.98 2L3 19c0 1.1.88 2 1.99 2H19c1.1 0 2-.9 2-2V5c0-1.11-.9-2-2-2zm0 12h-4c0 1.66-1.35 3-3 3s-3-1.35-3-3H4.99V5H19v10z";

    public const string Edit = "M3 17.25V21h3.75L17.81 9.94l-3.75-3.75L3 17.25zM20.71 7.04c.39-.39.39-1.02 0-1.41l-2.34-2.34c-.39-.39-1.02-.39-1.41 0l-1.83 1.83 3.75 3.75 1.83-1.83z";
    public const string Doing = "M10 16.5l6-4.5-6-4.5v9zM12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm0 18c-4.41 0-8-3.59-8-8s3.59-8 8-8 8 3.59 8 8-3.59 8-8 8z";
    public const string Check = "M9 16.17L4.83 12l-1.42 1.41L9 19 21 7l-1.41-1.41z";
    public const string Flag = "M14.4 6L14 4H5v17h2v-7h5.6l.4 2h7V6z";
    public const string Block = "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zM4 12c0-4.42 3.58-8 8-8 1.85 0 3.55.63 4.9 1.69L5.69 16.9C4.63 15.55 4 13.85 4 12zm8 8c-1.85 0-3.55-.63-4.9-1.69L18.31 7.1C19.37 8.45 20 10.15 20 12c0 4.42-3.58 8-8 8z";
    public const string Help = "M11 18h2v-2h-2v2zm1-16C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm0 18c-4.41 0-8-3.59-8-8s3.59-8 8-8 8 3.59 8 8-3.59 8-8 8zm0-14c-2.21 0-4 1.79-4 4h2c0-1.1.9-2 2-2s2 .9 2 2c0 2-3 1.75-3 5h2c0-2.25 3-2.5 3-5 0-2.21-1.79-4-4-4z";
    public const string MoreVert = "M12 8c1.1 0 2-.9 2-2s-.9-2-2-2-2 .9-2 2 .9 2 2 2zm0 2c-1.1 0-2 .9-2 2s.9 2 2 2 2-.9 2-2-.9-2-2-2zm0 6c-1.1 0-2 .9-2 2s.9 2 2 2 2-.9 2-2-.9-2-2-2z";
    public const string BellOff = "M20 18.69L7.84 6.14 5.27 3.49 4 4.76l2.8 2.8v.01c-.52.99-.8 2.16-.8 3.42v5l-2 2v1h13.73l2 2L21 19.72l-1-1.03zM12 22c1.11 0 2-.89 2-2h-4c0 1.11.89 2 2 2zm6-7.32V11c0-3.08-1.64-5.64-4.5-6.32V4c0-.83-.67-1.5-1.5-1.5s-1.5.67-1.5 1.5v.68c-.15.03-.29.08-.42.12-.1.03-.2.07-.3.11h-.01c-.01 0-.01 0-.02.01-.23.09-.46.2-.68.31 0 0-.01 0-.01.01L18 14.68z";
    public const string Waiting = "M6 2v6h.01L6 8.01 10 12l-4 4 .01.01H6V22h12v-5.99h-.01L18 16l-4-4 4-3.99-.01-.01H18V2H6zm10 14.5V20H8v-3.5l4-4 4 4zm-4-5l-4-4V4h8v3.5l-4 4z";
    public const string Search = "M15.5 14h-.79l-.28-.27C15.41 12.59 16 11.11 16 9.5 16 5.91 13.09 3 9.5 3S3 5.91 3 9.5 5.91 16 9.5 16c1.61 0 3.09-.59 4.23-1.57l.27.28v.79l5 4.99L20.49 19l-4.99-5zm-6 0C7.01 14 5 11.99 5 9.5S7.01 5 9.5 5 14 7.01 14 9.5 11.99 14 9.5 14z";
    public const string Back = "M20 11H7.83l5.59-5.59L12 4l-8 8 8 8 1.41-1.41L7.83 13H20v-2z";
    public const string Forward = "M12 4l-1.41 1.41L16.17 11H4v2h12.17l-5.58 5.59L12 20l8-8z";
    public const string Notes = "M3 18h12v-2H3v2zM3 6v2h18V6H3zm0 7h18v-2H3v2z";
    public const string Meeting = "M12 12.75c1.63 0 3.07.39 4.24.9 1.08.48 1.76 1.56 1.76 2.73V18H6v-1.61c0-1.18.68-2.26 1.76-2.73 1.17-.52 2.61-.91 4.24-.91zM4 13c1.1 0 2-.9 2-2s-.9-2-2-2-2 .9-2 2 .9 2 2 2zm1.13 1.1c-.37-.06-.74-.1-1.13-.1-.99 0-1.93.21-2.78.58C.48 14.9 0 15.62 0 16.43V18h4.5v-1.61c0-.83.23-1.61.63-2.29zM20 13c1.1 0 2-.9 2-2s-.9-2-2-2-2 .9-2 2 .9 2 2 2zm4 3.43c0-.81-.48-1.53-1.22-1.85-.85-.37-1.79-.58-2.78-.58-.39 0-.76.04-1.13.1.4.68.63 1.46.63 2.29V18H24v-1.57zM12 6c1.66 0 3 1.34 3 3s-1.34 3-3 3-3-1.34-3-3 1.34-3 3-3z";
    public const string Person = "M12 12c2.21 0 4-1.79 4-4s-1.79-4-4-4-4 1.79-4 4 1.79 4 4 4zm0 2c-2.67 0-8 1.34-8 4v2h16v-2c0-2.66-5.33-4-8-4z";
    public const string Sort = "M3 18h6v-2H3v2zM3 6v2h18V6H3zm0 7h12v-2H3v2z";
    // A note with a pencil (Material Design Icons' note-edit-outline): the strip's new-note button.
    public const string NoteEdit = "M18.13 12L19.39 10.74C19.83 10.3 20.39 10.06 21 10V9L15 3H5C3.89 3 3 3.89 3 5V19C3 20.1 3.89 21 5 21H11V19.13L11.13 19H5V5H12V12H18.13M14 4.5L19.5 10H14V4.5M19.13 13.83L21.17 15.87L15.04 22H13V19.96L19.13 13.83M22.85 14.19L21.87 15.17L19.83 13.13L20.81 12.15C21 11.95 21.33 11.95 21.53 12.15L22.85 13.47C23.05 13.67 23.05 14 22.85 14.19Z";
    public const string ChevronLeft = "M15.41 7.41L14 6l-6 6 6 6 1.41-1.41L10.83 12z";
    public const string ChevronRight = "M10 6L8.59 7.41 13.17 12l-4.58 4.59L10 18l6-6z";
    // Settings card headers.
    public const string Keyboard = "M20 5H4c-1.1 0-1.99.9-1.99 2L2 17c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V7c0-1.1-.9-2-2-2zm-9 3h2v2h-2V8zm0 3h2v2h-2v-2zM8 8h2v2H8V8zm0 3h2v2H8v-2zm-1 2H5v-2h2v2zm0-3H5V8h2v2zm9 7H8v-2h8v2zm0-4h-2v-2h2v2zm0-3h-2V8h2v2zm3 3h-2v-2h2v2zm0-3h-2V8h2v2z";
    public const string Strip = "M3 15h8v-2H3v2zm0 4h8v-2H3v2zm0-8h8V9H3v2zm0-6v2h8V5H3zm10 0h8v14h-8V5z";
    public const string Power = "M13 3h-2v10h2V3zm4.83 2.17l-1.42 1.42C17.99 7.86 19 9.81 19 12c0 3.87-3.13 7-7 7s-7-3.13-7-7c0-2.19 1.01-4.14 2.58-5.42L6.17 5.17C4.23 6.82 3 9.26 3 12c0 4.97 4.03 9 9 9s9-4.03 9-9c0-2.74-1.23-5.18-3.17-6.83z";
    public const string Palette = "M12 3c-4.97 0-9 4.03-9 9s4.03 9 9 9c.83 0 1.5-.67 1.5-1.5 0-.39-.15-.74-.39-1.01-.23-.26-.38-.61-.38-.99 0-.83.67-1.5 1.5-1.5H16c2.76 0 5-2.24 5-5 0-4.42-4.03-8-9-8zm-5.5 9c-.83 0-1.5-.67-1.5-1.5S5.67 9 6.5 9 8 9.67 8 10.5 7.33 12 6.5 12zm3-4C8.67 8 8 7.33 8 6.5S8.67 5 9.5 5s1.5.67 1.5 1.5S10.33 8 9.5 8zm5 0c-.83 0-1.5-.67-1.5-1.5S13.67 5 14.5 5s1.5.67 1.5 1.5S15.33 8 14.5 8zm3 4c-.83 0-1.5-.67-1.5-1.5S16.67 9 17.5 9s1.5.67 1.5 1.5-.67 1.5-1.5 1.5z";
    public const string Info = "M11 7h2v2h-2zm0 4h2v6h-2zm1-9C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm0 18c-4.41 0-8-3.59-8-8s3.59-8 8-8 8 3.59 8 8-3.59 8-8 8z";
    public const string Terminal = "M20 4H4c-1.11 0-2 .9-2 2v12c0 1.1.89 2 2 2h16c1.1 0 2-.9 2-2V6c0-1.1-.9-2-2-2zm0 14H4V8h16v10zm-2-1h-6v-2h6v2zM7.5 17l-1.41-1.41L8.67 13l-2.59-2.59L7.5 9l4 4-4 4z";
    // The markdown editor: a note's boxes to tick, the markdown/formatted switch, and a link's menu.
    public const string CheckBoxOff = "M19 5v14H5V5h14m0-2H5c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2z";
    public const string CheckBoxOn = "M19 3H5c-1.11 0-2 .9-2 2v14c0 1.1.89 2 2 2h14c1.11 0 2-.9 2-2V5c0-1.1-.89-2-2-2zm-9 14l-5-5 1.41-1.41L10 14.17l7.59-7.59L19 8l-9 9z";
    public const string Code = "M9.4 16.6L4.8 12l4.6-4.6L8 6l-6 6 6 6 1.4-1.4zm5.2 0l4.6-4.6-4.6-4.6L16 6l6 6-6 6-1.4-1.4z";
    public const string Preview = "M12 4.5C7 4.5 2.73 7.61 1 12c1.73 4.39 6 7.5 11 7.5s9.27-3.11 11-7.5c-1.73-4.39-6-7.5-11-7.5zM12 17c-2.76 0-5-2.24-5-5s2.24-5 5-5 5 2.24 5 5-2.24 5-5 5zm0-8c-1.66 0-3 1.34-3 3s1.34 3 3 3 3-1.34 3-3-1.34-3-3-3z";
    public const string Folder = "M10 4H4c-1.1 0-1.99.9-1.99 2L2 18c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V8c0-1.1-.9-2-2-2h-8l-2-2z";
    public const string Link = "M3.9 12c0-1.71 1.39-3.1 3.1-3.1h4V7H7c-2.76 0-5 2.24-5 5s2.24 5 5 5h4v-1.9H7c-1.71 0-3.1-1.39-3.1-3.1zM8 13h8v-2H8v2zm9-6h-4v1.9h4c1.71 0 3.1 1.39 3.1 3.1s-1.39 3.1-3.1 3.1h-4V17h4c2.76 0 5-2.24 5-5s-2.24-5-5-5z";
    public const string LinkOff = "M17 7h-4v1.9h4c1.71 0 3.1 1.39 3.1 3.1 0 1.43-.98 2.63-2.31 2.98l1.46 1.46C20.88 15.61 22 13.95 22 12c0-2.76-2.24-5-5-5zm-1 4h-2.19l2 2H16zM2 4.27l3.11 3.11C3.29 8.12 2 9.91 2 12c0 2.76 2.24 5 5 5h4v-1.9H7c-1.71 0-3.1-1.39-3.1-3.1 0-1.59 1.21-2.9 2.76-3.07L8.73 11H8v2h2.73L13 15.27V17h1.73l4.01 4L20 19.74 3.27 3 2 4.27z";
    public const string Copy = "M16 1H4c-1.1 0-2 .9-2 2v14h2V3h12V1zm3 4H8c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h11c1.1 0 2-.9 2-2V7c0-1.1-.9-2-2-2zm0 16H8V7h11v14z";
    public const string Undo = "M12.5 8c-2.65 0-5.05.99-6.9 2.6L2 7v9h9l-3.62-3.62c1.39-1.16 3.16-1.88 5.12-1.88 3.54 0 6.55 2.31 7.6 5.5l2.37-.78C21.08 11.03 17.15 8 12.5 8z";
}
