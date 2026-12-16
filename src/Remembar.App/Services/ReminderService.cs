using System.Globalization;
using Avalonia.Threading;
using Remembar.Parsing;
using Remembar.Platform;
using Remembar.Reminders;
using Remembar.Settings;
using Remembar.Todos;

namespace Remembar.App.Services;

/// <summary>
/// Turns the pure <see cref="ReminderPlanner"/> into toasts: the startup digest once, then each reminder as it
/// falls due while the tray runs. UI thread only.
/// </summary>
/// <remarks>
/// <para><b>One-shot deadline timer, not a poll.</b> The timer is set for the next un-fired reminder and re-armed
/// whenever the store changes. It's capped at <see cref="MaxWait"/> so sleep, a clock change or a time-zone
/// change self-corrects within a minute, and the same tick refreshes anything that depends on the clock (the
/// bucket counts shift as time passes) through <see cref="Ticked"/>.</para>
/// <para><b>Startup folds missed reminders into the digest.</b> Reminders that fell due while Remembar wasn't
/// running are recorded as shown without a toast each; the single digest summarises them instead.</para>
/// </remarks>
internal sealed class ReminderService : IDisposable
{
    private static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(1);
    public const string DigestTag = "digest";

    private readonly TodoStore _store;
    private readonly Func<AppSettings> _settings;
    private readonly INotifier? _notifier;
    private readonly DispatcherTimer _timer = new();
    private bool _firing;

    /// <summary>Raised after every pass (store change or clock tick), for clock-dependent UI like the tray tooltip.</summary>
    public event Action? Ticked;

    public ReminderService(TodoStore store, Func<AppSettings> settings, INotifier? notifier)
    {
        _store = store;
        _settings = settings;
        _notifier = notifier;
        _timer.Tick += (_, _) => Fire();
    }

    /// <summary>Records reminders missed while closed (the app's start-up summary covers them) and arms the timer.</summary>
    public void Start()
    {
        AppSettings s = _settings();
        DateTime now = DateTime.Now;
        ReminderPass missed = ReminderPlanner.Due(_store.All, now, DateTime.UtcNow, s.DefaultReminderMinutes, s.AllDayReminderTime);
        _store.Changed += Reschedule;
        if (missed.Record.Count > 0) _store.MarkFired(missed.Record); // Changed → Reschedule
        Reschedule();
    }

    /// <summary>The digest as a notification (when the strip, which shows it as a card, is off). Says nothing when
    /// nothing is due.</summary>
    public void ShowDigest(DateTime nowLocal)
    {
        AppSettings s = _settings();
        Digest digest = Digest.Build(_store.All.Where(TaskViews.IsMine), nowLocal, s.DefaultReminderMinutes, s.AllDayReminderTime);
        if (digest.IsEmpty) return;
        string body = string.Join(Environment.NewLine, digest.Lines(nowLocal, CultureInfo.CurrentCulture));
        _notifier?.ShowInfo(digest.Headline, body, NotificationActions.Open, DigestTag);
    }

    // "Waiting on Sam since Tue 8 Dec", "Blocker: no API key, since yesterday".
    private static string RevisitBody(TaskFlag flag)
    {
        string when = DueFormat.Day(DateOnly.FromDateTime(flag.SinceUtc.ToLocalTime()), DateOnly.FromDateTime(DateTime.Now), CultureInfo.CurrentCulture);
        if (when is "Today" or "Yesterday") when = when.ToLowerInvariant();
        string what = FlagText.Describe(flag);
        return flag.Kind == FlagKind.WaitingOn ? $"{what} since {when}" : $"{what}, since {when}";
    }

    // The people on a task besides you.
    private static List<string> Others(TodoItem item) => item.Owners.Where(o => o != TaskViews.Me).ToList();

    // Someone else's task says whose it is: "Priya: Check the numbers" (not when it's shared with you: it's yours too).
    private static string OwnerPrefix(TodoItem item) => TaskViews.IsMine(item) ? "" : $"{TaskViews.OwnersText(item.Owners)}: ";

    // "Due Fri 19 Dec" when it has a due date (or "Overdue: was due …"), else just that it's time to check.
    private static string FollowUpBody(TodoItem item, DateTime now) =>
        item.DueDate is null ? "Time to check how it's going." : DueFormat.ReminderBody(item, now, CultureInfo.CurrentCulture);

    private void Fire()
    {
        if (_firing) return;
        _firing = true;
        try
        {
            AppSettings s = _settings();
            DateTime now = DateTime.Now;
            ReminderPass pass = ReminderPlanner.Due(_store.All, now, DateTime.UtcNow, s.DefaultReminderMinutes, s.AllDayReminderTime);
            foreach (DueReminder due in pass.Show)
                _notifier?.ShowReminder(due switch
                {
                    { Kind: ReminderKind.Revisit, Flag: { } flag } => new ReminderNotice(due.Item.Id, $"Revisit: {due.Item.Title}", RevisitBody(flag), flag.Id),
                    { Kind: ReminderKind.FollowUp } => new ReminderNotice(due.Item.Id,
                        Others(due.Item) is { Count: > 0 } who ? $"Nudge {TaskViews.OwnersText(who)}: {due.Item.Title}" : $"Follow up: {due.Item.Title}",
                        FollowUpBody(due.Item, now)),
                    _ => new ReminderNotice(due.Item.Id, OwnerPrefix(due.Item) + due.Item.Title, DueFormat.ReminderBody(due.Item, now, CultureInfo.CurrentCulture)),
                });
            if (pass.Record.Count > 0) _store.MarkFired(pass.Record);
        }
        catch (Exception ex) { Diagnostics.Swallowed(ex, "ReminderService.Fire"); }
        finally { _firing = false; }
        Reschedule();
    }

    /// <summary>Re-arms the timer for the next reminder (after the store or the reminder settings change).</summary>
    public void Reschedule()
    {
        _timer.Stop();
        AppSettings s = _settings();
        DateTime now = DateTime.Now;
        DateTime? next = ReminderPlanner.NextDeadline(_store.All, now, s.DefaultReminderMinutes, s.AllDayReminderTime);
        TimeSpan wait = next is { } at ? at - now : MaxWait;
        if (wait > MaxWait) wait = MaxWait;
        if (wait < TimeSpan.FromMilliseconds(250)) wait = TimeSpan.FromMilliseconds(250);
        _timer.Interval = wait;
        _timer.Start();
        Ticked?.Invoke();
    }

    public void Dispose()
    {
        _timer.Stop();
        _store.Changed -= Reschedule;
    }
}
