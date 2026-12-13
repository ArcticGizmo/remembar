using System.Globalization;
using Remembar.Todos;

namespace Remembar.Parsing;

/// <summary>
/// Renders due dates for people: the palette chip, list rows and toast bodies. Day/month order and the time
/// format follow the culture (the Windows locale), the same as the parser's reading of numeric dates.
/// </summary>
public static class DueFormat
{
    /// <summary>"Today", "Tomorrow", "Yesterday", a weekday name within the coming week, else e.g. "Fri 19 Dec"
    /// (or "Fri 19 Dec 2027" outside this year). Month/day order follows the culture.</summary>
    public static string Day(DateOnly date, DateOnly today, CultureInfo culture)
    {
        int delta = date.DayNumber - today.DayNumber;
        if (delta == 0) return "Today";
        if (delta == 1) return "Tomorrow";
        if (delta == -1) return "Yesterday";
        string weekday = culture.DateTimeFormat.GetAbbreviatedDayName(date.DayOfWeek);
        if (delta is > 1 and < 7) return culture.DateTimeFormat.GetDayName(date.DayOfWeek);

        string month = culture.DateTimeFormat.GetAbbreviatedMonthName(date.Month).TrimEnd('.');
        string dayMonth = DayFirst(culture) ? $"{date.Day} {month}" : $"{month} {date.Day}";
        return date.Year == today.Year ? $"{weekday} {dayMonth}" : $"{weekday} {dayMonth} {date.Year}";
    }

    /// <summary>The culture's short time, e.g. "3:00 pm" or "15:00".</summary>
    public static string Time(TimeOnly time, CultureInfo culture) =>
        time.ToString(culture.DateTimeFormat.ShortTimePattern, culture);

    /// <summary>A time as short as it can be said, for tight spots like a calendar chip: "3pm", "10:30am", or the
    /// culture's own "15:00" where it keeps a 24-hour clock.</summary>
    public static string CompactTime(TimeOnly time, CultureInfo culture)
    {
        DateTimeFormatInfo f = culture.DateTimeFormat;
        if (f.ShortTimePattern.Contains('H') || string.IsNullOrEmpty(f.AMDesignator)) return Time(time, culture);
        int hour = time.Hour % 12 == 0 ? 12 : time.Hour % 12;
        string minutes = time.Minute == 0 ? "" : $":{time.Minute:00}";
        string suffix = (time.Hour < 12 ? f.AMDesignator : f.PMDesignator).Replace(".", "").ToLowerInvariant();
        return $"{hour}{minutes}{suffix}";
    }

    /// <summary>"Today", "Tomorrow 3:00 pm", "Fri 19 Dec": a due date and optional time.</summary>
    public static string Due(DateOnly date, TimeOnly? time, DateOnly today, CultureInfo culture)
    {
        string day = Day(date, today, culture);
        return time is { } t ? $"{day} {Time(t, culture)}" : day;
    }

    /// <summary>The due label for an item, or "" when it has none.</summary>
    public static string Due(TodoItem item, DateOnly today, CultureInfo culture) =>
        item.DueDate is { } d ? Due(d, item.DueTime, today, culture) : "";

    /// <summary>
    /// A reminder toast's body line: "Due tomorrow", "Due today at 3:00 pm", "Due in 45 minutes",
    /// "Overdue: was due Fri 12 Dec".
    /// </summary>
    public static string ReminderBody(TodoItem item, DateTime nowLocal, CultureInfo culture)
    {
        if (item.DueDate is not { } date) return "Reminder";
        DateOnly today = DateOnly.FromDateTime(nowLocal);

        if (item.DueTime is { } time)
        {
            DateTime due = date.ToDateTime(time);
            TimeSpan until = due - nowLocal;
            if (until < TimeSpan.Zero) return $"Overdue: was due {Due(date, time, today, culture).ToLowerFirst()}";
            if (until < TimeSpan.FromHours(1))
            {
                int minutes = Math.Max(1, (int)Math.Round(until.TotalMinutes));
                return minutes == 1 ? "Due in 1 minute" : $"Due in {minutes} minutes";
            }
            return date == today
                ? $"Due today at {Time(time, culture)}"
                : $"Due {Day(date, today, culture).ToLowerFirst()} at {Time(time, culture)}";
        }

        if (date < today) return $"Overdue: was due {Day(date, today, culture).ToLowerFirst()}";
        return $"Due {Day(date, today, culture).ToLowerFirst()}";
    }

    /// <summary>
    /// A short countdown for the editor's reminder chip: "in 45m", "in 2h 15m" (minutes only under ten hours), "in 14h",
    /// "in 3d". Under a minute is "in <1m"; a span already past is "now".
    /// </summary>
    public static string Until(TimeSpan span)
    {
        if (span <= TimeSpan.Zero) return "now";
        if (span < TimeSpan.FromMinutes(1)) return "in <1m";
        if (span < TimeSpan.FromHours(1)) return $"in {(int)Math.Ceiling(span.TotalMinutes)}m";
        if (span < TimeSpan.FromDays(1))
        {
            int h = (int)span.TotalHours, m = span.Minutes;
            return m == 0 || h >= 10 ? $"in {h}h" : $"in {h}h {m}m";
        }
        return $"in {(int)span.TotalDays}d";
    }

    /// <summary>Whether the culture writes the day before the month (d/M vs M/d), read off its short date pattern.</summary>
    public static bool DayFirst(CultureInfo culture)
    {
        string pattern = culture.DateTimeFormat.ShortDatePattern;
        int d = pattern.IndexOf('d');
        int m = pattern.IndexOf('M');
        return d >= 0 && (m < 0 || d < m);
    }

    // "Today" → "today", "Tomorrow" → "tomorrow", but "Fri 19 Dec" and "Friday" keep their capital.
    internal static string ToLowerFirst(this string s)
    {
        foreach (string word in (string[])["Today", "Tomorrow", "Yesterday"])
        {
            // Mid-sentence: "due tomorrow 3:00 pm". A weekday or date keeps its capital.
            if (s == word || s.StartsWith(word + " ", StringComparison.Ordinal)) return char.ToLowerInvariant(s[0]) + s[1..];
        }
        return s;
    }
}
