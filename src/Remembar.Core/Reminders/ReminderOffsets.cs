namespace Remembar.Reminders;

/// <summary>The units a reminder offset is edited in ("[2] [hours] before").</summary>
public enum OffsetUnit { Minutes, Hours, Days, Weeks }

/// <summary>
/// Converts reminder offsets between stored minutes and the "[amount] [unit] before" rows the editor shows
/// (Google Calendar-style), and describes them in words.
/// </summary>
public static class ReminderOffsets
{
    private const int Hour = 60, Day = 24 * Hour, Week = 7 * Day;

    /// <summary>The largest unit that divides <paramref name="minutes"/> exactly: 1440 → (1, Days), 90 → (90, Minutes).
    /// Zero (at the due point) reads as (0, Minutes).</summary>
    public static (int Amount, OffsetUnit Unit) Split(int minutes)
    {
        if (minutes <= 0) return (0, OffsetUnit.Minutes);
        if (minutes % Week == 0) return (minutes / Week, OffsetUnit.Weeks);
        if (minutes % Day == 0) return (minutes / Day, OffsetUnit.Days);
        if (minutes % Hour == 0) return (minutes / Hour, OffsetUnit.Hours);
        return (minutes, OffsetUnit.Minutes);
    }

    public static int Join(int amount, OffsetUnit unit) => Math.Max(0, amount) * unit switch
    {
        OffsetUnit.Weeks => Week,
        OffsetUnit.Days => Day,
        OffsetUnit.Hours => Hour,
        _ => 1,
    };

    /// <summary>"At the due time", "15 minutes before", "1 day before", "2 weeks before".</summary>
    public static string Describe(int minutes)
    {
        if (minutes <= 0) return "At the due time";
        (int amount, OffsetUnit unit) = Split(minutes);
        string word = unit switch
        {
            OffsetUnit.Weeks => "week",
            OffsetUnit.Days => "day",
            OffsetUnit.Hours => "hour",
            _ => "minute",
        };
        return $"{amount} {word}{(amount == 1 ? "" : "s")} before";
    }

    /// <summary>A whole list in words: "1 day before, 1 hour before", or "No reminders".</summary>
    public static string Summary(IReadOnlyList<int> minutes) =>
        minutes.Count == 0 ? "No reminders" : string.Join(", ", minutes.OrderByDescending(m => m).Select(Describe));

    /// <summary>Sorted, de-duplicated and non-negative: what gets stored.</summary>
    public static List<int> Normalise(IEnumerable<int> minutes) =>
        minutes.Select(m => Math.Max(0, m)).Distinct().OrderByDescending(m => m).ToList();
}
