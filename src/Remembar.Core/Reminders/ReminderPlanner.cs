using System.Globalization;
using Remembar.Todos;

namespace Remembar.Reminders;

/// <summary>What a reminder is about.</summary>
public enum ReminderKind
{
    /// <summary>The task is coming up to (or at) its due point.</summary>
    Due,
    /// <summary>A snooze coming back round.</summary>
    Snooze,
    /// <summary>The task is waiting on someone and it's time to follow up.</summary>
    FollowUp,
}

/// <summary>A reminder to show now: per item, at most one about its due date (or snooze) and one follow-up.</summary>
/// <param name="FireAtLocal">When it was meant to fire.</param>
public sealed record DueReminder(TodoItem Item, DateTime FireAtLocal, ReminderKind Kind)
{
    public bool IsSnooze => Kind == ReminderKind.Snooze;
}

/// <summary>The result of one <see cref="ReminderPlanner.Due"/> pass.</summary>
/// <param name="Show">One reminder per item that has something due.</param>
/// <param name="Record">Every (item id, key) to record as fired, including older reminders superseded by the
/// one being shown, so they never surface later. Pass straight to <see cref="TodoStore.MarkFired"/>.</param>
public sealed record ReminderPass(IReadOnlyList<DueReminder> Show, IReadOnlyList<(string Id, string Key)> Record)
{
    public bool IsEmpty => Show.Count == 0 && Record.Count == 0;
}

/// <summary>
/// Pure reminder scheduling: which reminders are due now, and when the next one falls. The tray's reminder
/// service runs <see cref="Due"/> on a one-shot timer set to <see cref="NextDeadline"/>.
/// </summary>
/// <remarks>
/// Each outstanding dated item gets one reminder per entry in its reminder list (or the default list), at
/// <c>due point − minutes</c>. A reminder is identified by <see cref="Key"/>, which embeds the due point, so
/// moving an item's due date re-arms all its reminders. A snooze is a one-off extra reminder, cleared once
/// shown. When several of an item's reminders are due at once (the app was closed through all of them), only
/// one is shown: "due tomorrow" followed by "due in 1 hour" for the same item is noise.
/// </remarks>
public static class ReminderPlanner
{
    /// <summary>The key a snooze is recorded under (<see cref="TodoStore.MarkFired"/> clears the snooze for it).</summary>
    public const string SnoozeKey = "snooze";

    /// <summary>The fired-reminder key for a follow-up at <paramref name="point"/>. A nudge moves the follow-up date,
    /// which makes a new key, so the next follow-up fires in its turn.</summary>
    public static string FollowUpKey(DateTime point) =>
        $"followup|{point.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture)}";

    /// <summary>The fired-reminder key for <paramref name="minutesBefore"/> against <paramref name="duePoint"/>.</summary>
    public static string Key(DateTime duePoint, int minutesBefore) =>
        $"{duePoint.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture)}|{minutesBefore}";

    /// <summary>Reminders that should have fired by now and haven't yet.</summary>
    public static ReminderPass Due(IEnumerable<TodoItem> items, DateTime nowLocal, DateTime nowUtc,
                                   IReadOnlyList<int> defaultReminders, TimeOnly allDayTime)
    {
        var show = new List<DueReminder>();
        var record = new List<(string, string)>();
        foreach (TodoItem item in items)
        {
            if (item.Completed) continue;

            DueReminder? chosen = null;
            if (item.SnoozedUntilUtc is { } snooze && snooze <= nowUtc)
            {
                chosen = new DueReminder(item, snooze.ToLocalTime(), ReminderKind.Snooze);
                record.Add((item.Id, SnoozeKey));
            }

            if (item.DuePoint(allDayTime) is { } point)
            {
                foreach (int minutes in (item.ReminderMinutes ?? defaultReminders).Distinct())
                {
                    DateTime fireAt = point.AddMinutes(-minutes);
                    string key = Key(point, minutes);
                    if (fireAt > nowLocal || item.FiredReminders.Contains(key)) continue;
                    record.Add((item.Id, key));
                    if (chosen is null || (!chosen.IsSnooze && fireAt > chosen.FireAtLocal))
                        chosen = new DueReminder(item, fireAt, ReminderKind.Due);
                }
            }

            if (chosen is not null) show.Add(chosen);

            if (item.Waiting?.FollowUpPoint(allDayTime) is { } followUp && followUp <= nowLocal)
            {
                string key = FollowUpKey(followUp);
                if (!item.FiredReminders.Contains(key))
                {
                    record.Add((item.Id, key));
                    show.Add(new DueReminder(item, followUp, ReminderKind.FollowUp));
                }
            }
        }
        return new ReminderPass(show, record);
    }

    /// <summary>The local instant of the next reminder after <paramref name="nowLocal"/>, or null when nothing is pending.</summary>
    public static DateTime? NextDeadline(IEnumerable<TodoItem> items, DateTime nowLocal,
                                        IReadOnlyList<int> defaultReminders, TimeOnly allDayTime)
    {
        DateTime? next = null;
        foreach (TodoItem item in items)
        {
            if (item.Completed) continue;
            if (item.SnoozedUntilUtc is { } snooze) Consider(snooze.ToLocalTime());
            if (item.Waiting?.FollowUpPoint(allDayTime) is { } followUp && !item.FiredReminders.Contains(FollowUpKey(followUp)))
                Consider(followUp);
            if (item.DuePoint(allDayTime) is not { } point) continue;
            foreach (int minutes in item.ReminderMinutes ?? defaultReminders)
            {
                if (!item.FiredReminders.Contains(Key(point, minutes))) Consider(point.AddMinutes(-minutes));
            }
        }
        return next;

        void Consider(DateTime at)
        {
            if (at > nowLocal && (next is null || at < next)) next = at;
        }
    }
}
