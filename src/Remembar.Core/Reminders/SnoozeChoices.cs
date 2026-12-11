using System.Globalization;
using System.Text.RegularExpressions;
using Remembar.Parsing;

namespace Remembar.Reminders;

/// <summary>The snooze options a reminder toast offers, and what each resolves to.</summary>
public static partial class SnoozeChoices
{
    public const string TenMinutes = "10m";
    public const string OneHour = "1h";
    public const string Tomorrow = "tomorrow";

    /// <summary>The choices in display order, with their labels. The first is the default.</summary>
    public static IReadOnlyList<(string Id, string Label)> All { get; } =
    [
        (OneHour, "1 hour"),
        (TenMinutes, "10 minutes"),
        (Tomorrow, "Tomorrow morning"),
    ];

    /// <summary>The local instant a choice snoozes until. "Tomorrow" means tomorrow at the all-day reminder
    /// time. An unknown choice falls back to one hour.</summary>
    public static DateTime Resolve(string? choice, DateTime nowLocal, TimeOnly allDayTime) => choice switch
    {
        TenMinutes => nowLocal.AddMinutes(10),
        Tomorrow => DateOnly.FromDateTime(nowLocal).AddDays(1).ToDateTime(allDayTime),
        _ => nowLocal.AddHours(1),
    };

    /// <summary>
    /// Reads a typed snooze (<c>remembar snooze &lt;task&gt; &lt;when&gt;</c>): blank is an hour; a duration ("10m", "2h",
    /// "90 minutes", "3 days"); "tomorrow" is tomorrow at the all-day time, as on the toast; anything else is read as a
    /// due date ("friday 3pm", "in 2 hours"), all-day dates at the all-day time. False when it isn't a time, or isn't
    /// after <paramref name="nowLocal"/>.
    /// </summary>
    public static bool TryParse(string? text, DateTime nowLocal, TimeOnly allDayTime, CultureInfo culture, out DateTime untilLocal)
    {
        untilLocal = default;
        string t = (text ?? "").Trim();
        if (t.Length == 0) { untilLocal = nowLocal.AddHours(1); return true; }
        if (string.Equals(t, Tomorrow, StringComparison.OrdinalIgnoreCase))
        {
            untilLocal = Resolve(Tomorrow, nowLocal, allDayTime);
            return true;
        }

        if (Duration().Match(t) is { Success: true } m && int.TryParse(m.Groups["n"].Value, CultureInfo.InvariantCulture, out int n) && n > 0)
        {
            char unit = char.ToLowerInvariant(m.Groups["unit"].Value[0]);
            untilLocal = unit switch
            {
                'm' => nowLocal.AddMinutes(n),
                'h' => nowLocal.AddHours(n),
                _ => nowLocal.AddDays(n),
            };
            return true;
        }

        // The whole text must be the date: "call Bob friday" names a date but isn't one.
        DueParse parse = DueParser.Parse(t, nowLocal, culture);
        if (parse.Due is not { } due || parse.Title.Length > 0) return false;
        untilLocal = due.Date.ToDateTime(due.Time ?? allDayTime);
        return untilLocal > nowLocal;
    }

    [GeneratedRegex(@"^(?<n>\d{1,4})\s*(?<unit>m|mins?|minutes?|h|hrs?|hours?|d|days?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Duration();
}
