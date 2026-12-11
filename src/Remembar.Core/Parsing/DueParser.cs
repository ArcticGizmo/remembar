using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Remembar.Parsing;

/// <summary>A parsed due date: a local calendar date and, unless it's all day, a local time.</summary>
public sealed record ParsedDue(DateOnly Date, TimeOnly? Time);

/// <summary>The result of <see cref="DueParser.Parse"/>.</summary>
/// <param name="Title">The input with the date phrase (and a connector before it) removed and tidied.</param>
/// <param name="Due">The due date found, or null when the text names none.</param>
/// <param name="Matched">The exact slice of the input that was read as the date, for the palette to highlight.</param>
public sealed record DueParse(string Title, ParsedDue? Due, string? Matched);

/// <summary>
/// Reads a due date out of plain English, Slack-<c>/remind</c> style: "call Bob tomorrow at 3pm",
/// "send invoice friday", "renew rego on the 14th", "check the build in 2 hours".
/// </summary>
/// <remarks>
/// <para><b>How a phrase is chosen.</b> Every token position is tried as the start of a date expression; the
/// longest wins, and on a tie the one nearest the end (where people put the "when"). A connector right before
/// it ("on", "at", "by", "due", …) is removed with it. The rest of the text becomes the title.</para>
/// <para><b>Rules</b> (each pinned by a test): a time alone means today, or tomorrow once that time has passed;
/// a bare weekday is its next occurrence, which may be today; "next &lt;weekday&gt;" is that day in next week
/// (weeks start Monday); a date with no year that has passed means next year; a date with no time is all day;
/// a bare hour after "at" reads 1–7 as pm and 8–11 as am. Numeric dates (<c>14/12</c>) follow the culture's
/// day/month order.</para>
/// <para>English only, and pure: the clock and culture are parameters, so it's tested against fixed instants.</para>
/// </remarks>
public static partial class DueParser
{
    public static DueParse Parse(string input, DateTime nowLocal, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (string.IsNullOrWhiteSpace(input)) return new DueParse("", null, null);

        var tokens = Tokenize(input);
        var m = new Matcher(tokens, nowLocal, DueFormat.DayFirst(culture));

        int bestStart = -1;
        Piece best = default;
        for (int i = 0; i < tokens.Count; i++)
        {
            Piece p = m.Expression(i);
            if (p.Len > 0 && p.Len >= best.Len) { best = p; bestStart = i; } // >= : ties go to the later start
        }

        if (bestStart < 0 || best.Date is null && best.Time is null)
            return new DueParse(Tidy(input), null, null);

        return Build(input, tokens, bestStart, best, m);
    }

    private static DueParse Build(string input, List<Token> tokens, int start, Piece piece, Matcher m)
    {
        DateOnly today = DateOnly.FromDateTime(m.Now);
        DateOnly date;
        TimeOnly? time = piece.Time;
        if (piece.Date is { } d) date = d;
        else
        {
            // A time on its own: today, or tomorrow once that time has gone by.
            date = today;
            if (time is { } t && today.ToDateTime(t) <= m.Now) date = today.AddDays(1);
        }

        int end = start + piece.Len;
        int cutFrom = start;
        if (cutFrom > 0 && Connectors.Contains(tokens[cutFrom - 1].Norm)) cutFrom--;

        int charStart = tokens[cutFrom].Start;
        int charEnd = tokens[end - 1].End;
        string matched = input[tokens[start].Start..charEnd].TrimEnd(',', '.', ';', '!', '?');
        string title = Tidy(input[..charStart] + " " + input[charEnd..]);
        return new DueParse(title, new ParsedDue(date, time), matched);
    }

    // Words that introduce a date and go with it when it's removed: "pay rent ON friday", "report DUE monday".
    private static readonly HashSet<string> Connectors =
        ["on", "at", "@", "by", "due", "before", "for", "until", "till", "from"];

    /// <summary>Collapses whitespace, trims stray punctuation at the ends, and drops a leading "remind me (to)".</summary>
    private static string Tidy(string s)
    {
        string collapsed = WhitespaceRun().Replace(s, " ").Trim();
        collapsed = collapsed.Trim(',', ';', ':', '-', '–', '—', ' ');
        foreach (string prefix in (string[])["remind me to ", "remember to ", "remind me "])
        {
            if (collapsed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                collapsed = collapsed[prefix.Length..].TrimStart();
                break;
            }
        }
        return collapsed;
    }

    // ── Tokens ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A whitespace-separated word: its normalised form (lower case, trailing punctuation off) and its
    /// span in the original text (including that punctuation, so removing it leaves no dangling comma).</summary>
    private readonly record struct Token(string Norm, int Start, int End);

    private static List<Token> Tokenize(string input)
    {
        var tokens = new List<Token>();
        int i = 0;
        while (i < input.Length)
        {
            if (char.IsWhiteSpace(input[i])) { i++; continue; }
            int start = i;
            while (i < input.Length && !char.IsWhiteSpace(input[i])) i++;

            // "@3pm" reads as "at 3pm".
            if (input[start] == '@' && i - start > 1)
            {
                tokens.Add(new Token("at", start, start + 1));
                start++;
            }
            string norm = input[start..i].ToLowerInvariant().TrimEnd(',', '.', ';', ':', '!', '?', ')');
            norm = norm.TrimStart('(');
            if (norm == "@") norm = "at";
            tokens.Add(new Token(norm, start, i));
        }
        return tokens;
    }

    // ── Matching ────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A match: how many tokens it spans, and the date and/or time it read.</summary>
    /// <param name="EveningContext">"tonight", "this evening", "this afternoon": a bare hour after it is pm.</param>
    /// <param name="ExplicitMeridiem">The time carried its own am/pm (or was 24-hour), so context mustn't move it.</param>
    private readonly record struct Piece(int Len, DateOnly? Date, TimeOnly? Time,
                                         bool EveningContext = false, bool ExplicitMeridiem = false);

    private sealed class Matcher(List<Token> tokens, DateTime now, bool dayFirst)
    {
        public DateTime Now { get; } = now;
        private DateOnly Today => DateOnly.FromDateTime(Now);

        private string At(int i) => i >= 0 && i < tokens.Count ? tokens[i].Norm : "";

        /// <summary>A date, a time, or both in either order ("friday 3pm", "3pm on friday").</summary>
        public Piece Expression(int i)
        {
            Piece best = default;

            Piece date = Date(i);
            if (date.Len > 0)
            {
                Piece combined = date;
                int j = i + date.Len;
                if (At(j) == "") j++; // a lone comma between the two
                Piece time = Time(j);
                if (time.Len > 0 && (date.Time is null || date.EveningContext))
                {
                    TimeOnly t = time.Time!.Value;
                    if (date.EveningContext && !time.ExplicitMeridiem && t.Hour is >= 1 and < 12) t = t.AddHours(12);
                    combined = new Piece(j - i + time.Len, date.Date, t);
                }
                else if (date.Time is null && TimeOfDay(At(j)) is { } tod)
                {
                    // "tomorrow morning", "friday evening"
                    combined = new Piece(j - i + 1, date.Date, tod);
                }
                best = combined;
            }

            Piece timeFirst = Time(i);
            if (timeFirst.Len > 0)
            {
                Piece combined = timeFirst;
                int j = i + timeFirst.Len;
                if (At(j) == "on") j++;
                Piece after = Date(j);
                if (after.Len > 0 && after.Time is null)
                    combined = new Piece(j - i + after.Len, after.Date, timeFirst.Time);
                if (combined.Len > best.Len) best = combined;
            }

            return best;
        }

        // ── Dates ─────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>The longest date expression starting at <paramref name="i"/>.</summary>
        public Piece Date(int i)
        {
            string w = At(i);
            if (w.Length == 0) return default;

            switch (w)
            {
                case "today" or "tod" or "tdy":
                    return new Piece(1, Today, null);
                case "tonight" or "tonite":
                    return new Piece(1, Today, new TimeOnly(20, 0), EveningContext: true);
                case "tomorrow" or "tmrw" or "tmr" or "tomorow" or "tommorow" or "tommorrow" or "tomoz":
                    return new Piece(1, Today.AddDays(1), null);
                case "eod" or "cob":
                    return new Piece(1, Today, new TimeOnly(17, 0));
                case "eow":
                    return new Piece(1, EndOfWeek(), null);
                case "eom":
                    return new Piece(1, EndOfMonth(), null);
                case "weekend":
                    return new Piece(1, Weekend(), null);
            }

            if (w == "the" && At(i + 1) == "weekend") return new Piece(2, Weekend(), null);

            // "the day after tomorrow", "day after tomorrow"
            int k = w == "the" ? i + 1 : i;
            if (At(k) == "day" && At(k + 1) == "after" && IsTomorrow(At(k + 2)))
                return new Piece(k - i + 3, Today.AddDays(2), null);

            // "end of (the) day|week|month", "close of business"
            if (w == "end" && At(i + 1) == "of")
            {
                int u = At(i + 2) == "the" ? i + 3 : i + 2;
                switch (At(u))
                {
                    case "day": return new Piece(u - i + 1, Today, new TimeOnly(17, 0));
                    case "week": return new Piece(u - i + 1, EndOfWeek(), null);
                    case "month": return new Piece(u - i + 1, EndOfMonth(), null);
                }
            }
            if (w == "close" && At(i + 1) == "of" && At(i + 2) == "business")
                return new Piece(3, Today, new TimeOnly(17, 0));

            if (w == "this")
            {
                string next = At(i + 1);
                if (Weekday(next) is { } dow) return new Piece(2, Upcoming(dow), null);
                if (next == "weekend") return new Piece(2, Weekend(), null);
                if (TimeOfDay(next) is { } tod)
                    return new Piece(2, Today, tod, EveningContext: next is "afternoon" or "arvo" or "evening");
            }

            if (w == "next")
            {
                string next = At(i + 1);
                if (Weekday(next) is { } dow) return new Piece(2, NextWeekMonday().AddDays(DaysFromMonday(dow)), null);
                switch (next)
                {
                    case "week": return new Piece(2, NextWeekMonday(), null);
                    case "weekend": return new Piece(2, NextWeekMonday().AddDays(5), null);
                    case "month": return new Piece(2, new DateOnly(Today.Year, Today.Month, 1).AddMonths(1), null);
                    case "year": return new Piece(2, new DateOnly(Today.Year + 1, 1, 1), null);
                }
            }

            // A bare weekday. The abbreviations that are also everyday words ("sun", "sat", "wed") only count
            // with something date-like around them, so "put on sun cream" stays a title.
            if (Weekday(w) is { } day && (!AmbiguousWeekdays.Contains(w) || DateContext(i)))
                return new Piece(1, Upcoming(day), null);

            Piece relative = Relative(i);
            if (relative.Len > 0) return relative;

            Piece absolute = Absolute(i);
            if (absolute.Len > 0) return absolute;

            return default;
        }

        private static readonly HashSet<string> AmbiguousWeekdays = ["sun", "sat", "wed"];

        // "on" isn't enough context on its own ("put on sun cream"); a time after it, or ending the text, is.
        private bool DateContext(int i) =>
            Time(i + 1).Len > 0 || TimeOfDay(At(i + 1)) is not null || i == tokens.Count - 1;

        private static bool IsTomorrow(string w) => w is "tomorrow" or "tmrw" or "tmr" or "tomorow";

        /// <summary>"in 2 hours", "in a week", "in half an hour", "in a couple of days", "in 2h",
        /// "3 days from now".</summary>
        private Piece Relative(int i)
        {
            if (At(i) == "in")
            {
                if (At(i + 1) == "half" && At(i + 2) is "an" or "a" && Unit(At(i + 3)) == RelUnit.Hour)
                    return Offset(4, RelUnit.Minute, 30);

                (int amount, int used) = Amount(i + 1);
                if (used > 0 && Unit(At(i + 1 + used)) is { } unit)
                    return Offset(1 + used + 1, unit, amount);

                if (Compact(At(i + 1)) is { } compact)
                    return Offset(2, compact.Unit, compact.Amount);
                return default;
            }

            // "3 days from now", "a week from today"
            {
                (int amount, int used) = Amount(i);
                if (used > 0 && Unit(At(i + used)) is { } unit && At(i + used + 1) == "from"
                    && At(i + used + 2) is "now" or "today")
                    return Offset(used + 3, unit, amount);
            }
            return default;
        }

        private Piece Offset(int len, RelUnit unit, int amount)
        {
            if (amount < 0 || amount > 10_000) return default;
            switch (unit)
            {
                case RelUnit.Minute:
                case RelUnit.Hour:
                {
                    DateTime at = unit == RelUnit.Minute ? Now.AddMinutes(amount) : Now.AddHours(amount);
                    at = new DateTime(at.Year, at.Month, at.Day, at.Hour, at.Minute, 0);
                    return new Piece(len, DateOnly.FromDateTime(at), TimeOnly.FromDateTime(at), ExplicitMeridiem: true);
                }
                case RelUnit.Day: return new Piece(len, Today.AddDays(amount), null);
                case RelUnit.Week: return new Piece(len, Today.AddDays(7 * amount), null);
                case RelUnit.Month: return new Piece(len, Today.AddMonths(amount), null);
                default: return new Piece(len, Today.AddYears(amount), null);
            }
        }

        /// <summary>A count at <paramref name="i"/>: digits, a number word, "a"/"an", "a couple (of)", "a few".
        /// Returns how many tokens it used (0 when there's no count).</summary>
        private (int Amount, int Used) Amount(int i)
        {
            string w = At(i);
            if (int.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out int n)) return (n, 1);
            if (w is "a" or "an")
            {
                if (At(i + 1) == "couple") return (2, At(i + 2) == "of" ? 3 : 2);
                if (At(i + 1) == "few") return (3, 2);
                return (1, 1);
            }
            if (w == "couple") return (2, At(i + 1) == "of" ? 2 : 1);
            if (w == "few") return (3, 1);
            int word = Array.IndexOf(NumberWords, w);
            return word > 0 ? (word, 1) : (0, 0);
        }

        private static readonly string[] NumberWords =
            ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"];

        /// <summary>Absolute dates: ISO, numeric (culture order), month names, and "the 14th".</summary>
        private Piece Absolute(int i)
        {
            string w = At(i);

            // 2026-12-14
            Match iso = IsoDate().Match(w);
            if (iso.Success)
            {
                return TryDate(int.Parse(iso.Groups[1].Value), int.Parse(iso.Groups[2].Value),
                               int.Parse(iso.Groups[3].Value)) is { } isoDate
                    ? new Piece(1, isoDate, null)
                    : default;
            }

            // 14/12, 14/12/26, 14-12-2026 (or 12/14 in a month-first culture). A dot only with a year: "3.5" is
            // a number, but "3.5.2027" is a date.
            Match numeric = NumericDate().Match(w);
            if (numeric.Success && (numeric.Groups[3].Success || !w.Contains('.')))
            {
                int a = int.Parse(numeric.Groups[1].Value);
                int b = int.Parse(numeric.Groups[2].Value);
                (int day, int month) = dayFirst ? (a, b) : (b, a);
                if (numeric.Groups[3].Success)
                {
                    int year = int.Parse(numeric.Groups[3].Value);
                    if (year < 100) year += 2000;
                    return TryDate(year, month, day) is { } full ? new Piece(1, full, null) : default;
                }
                return FutureDate(month, day) is { } partial ? new Piece(1, partial, null) : default;
            }

            // dec 14, december 14th, dec 14 2027, dec 14, 2027
            if (Month(w) is { } m1 && DayNumber(At(i + 1)) is { } d1)
            {
                int len = 2;
                if (Year(At(i + 2)) is { } y1) return TryDate(y1, m1, d1) is { } dated ? new Piece(3, dated, null) : default;
                return FutureDate(m1, d1) is { } md ? new Piece(len, md, null) : default;
            }

            // (the) 14(th) (of) dec (2027), and "the 14th" on its own
            int s = w == "the" ? i + 1 : i;
            if (DayNumber(At(s)) is { } d2)
            {
                bool ordinal = Ordinal().IsMatch(At(s));
                int mi = At(s + 1) == "of" ? s + 2 : s + 1;
                if (Month(At(mi)) is { } m2)
                {
                    if (Year(At(mi + 1)) is { } y2)
                        return TryDate(y2, m2, d2) is { } dated ? new Piece(mi - i + 2, dated, null) : default;
                    return FutureDate(m2, d2) is { } dm ? new Piece(mi - i + 1, dm, null) : default;
                }
                // A bare ordinal ("the 14th", "14th") is a day of this month, or next month once it's gone by.
                // A bare number is not: "buy 14 eggs".
                if (ordinal) return DayOfMonth(d2) is { } dom ? new Piece(s - i + 1, dom, null) : default;
            }

            return default;
        }

        // ── Times ─────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>A time, optionally introduced by "at"/"@"/"around"/"by" (which also lets a bare hour count).</summary>
        public Piece Time(int i)
        {
            string w = At(i);
            // Not "about": "talk about 3 things" isn't 3pm.
            if (w is "at" or "around" or "by")
            {
                Piece core = TimeCore(i + 1, bareHour: true);
                return core.Len > 0 ? core with { Len = core.Len + 1 } : default;
            }
            if (w == "in" && At(i + 1) == "the" && TimeOfDay(At(i + 2)) is { } tod && At(i + 2) != "night")
                return new Piece(3, null, tod);
            return TimeCore(i, bareHour: false);
        }

        private Piece TimeCore(int i, bool bareHour)
        {
            string w = At(i);
            switch (w)
            {
                case "noon" or "midday": return new Piece(1, null, new TimeOnly(12, 0), ExplicitMeridiem: true);
                case "midnight": return new Piece(1, null, new TimeOnly(23, 59), ExplicitMeridiem: true);
                case "lunch" or "lunchtime" when bareHour: return new Piece(1, null, new TimeOnly(12, 0), ExplicitMeridiem: true);
            }

            Match m = ClockTime().Match(w);
            if (!m.Success) return default;

            int hour = int.Parse(m.Groups[1].Value);
            int minute = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
            char? separator = m.Groups[2].Success ? m.Groups[2].Value[0] : null;
            string meridiem = m.Groups[4].Value;
            int len = 1;
            if (meridiem.Length == 0 && Meridiem(At(i + 1)) is { } next) { meridiem = next; len = 2; }
            if (minute > 59) return default;

            if (meridiem.Length > 0)
            {
                if (hour is < 1 or > 12) return default;
                bool pm = meridiem[0] == 'p';
                hour = hour % 12 + (pm ? 12 : 0);
                return new Piece(len, null, new TimeOnly(hour, minute), ExplicitMeridiem: true);
            }

            // No am/pm. "15:00" is unambiguous. "3:30" and (after "at") "3" read 1–7 as pm, 8–11 as am.
            // A dot needs am/pm ("3.5" is a number, not a time), and so does a bare number without "at".
            if (separator == '.' || (separator is null && !bareHour)) return default;
            if (hour > 23) return default;
            if (hour >= 13 || hour == 0) return new Piece(len, null, new TimeOnly(hour, minute), ExplicitMeridiem: true);
            if (hour == 12) return new Piece(len, null, new TimeOnly(12, minute));
            return new Piece(len, null, new TimeOnly(hour is >= 1 and <= 7 ? hour + 12 : hour, minute));
        }

        private static string? Meridiem(string w) => w switch
        {
            "am" or "a.m" or "a.m." => "am",
            "pm" or "p.m" or "p.m." => "pm",
            _ => null,
        };

        /// <summary>"morning" → 09:00, "afternoon"/"arvo" → 14:00, "evening" → 18:00, "night" → 20:00.</summary>
        private static TimeOnly? TimeOfDay(string w) => w switch
        {
            "morning" => new TimeOnly(9, 0),
            "afternoon" or "arvo" => new TimeOnly(14, 0),
            "evening" => new TimeOnly(18, 0),
            "night" => new TimeOnly(20, 0),
            _ => null,
        };

        // ── Calendar helpers ──────────────────────────────────────────────────────────────────────────────

        private static int DaysFromMonday(DayOfWeek d) => ((int)d + 6) % 7;

        /// <summary>The next <paramref name="day"/>, today included.</summary>
        private DateOnly Upcoming(DayOfWeek day) => Today.AddDays(((int)day - (int)Today.DayOfWeek + 7) % 7);

        private DateOnly NextWeekMonday() => Today.AddDays(7 - DaysFromMonday(Today.DayOfWeek));

        /// <summary>This weekend's Saturday (today if it's Saturday or Sunday).</summary>
        private DateOnly Weekend() => Today.DayOfWeek == DayOfWeek.Sunday ? Today : Upcoming(DayOfWeek.Saturday);

        /// <summary>This week's Friday, or next week's once the weekend has started.</summary>
        private DateOnly EndOfWeek() => Today.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday
            ? NextWeekMonday().AddDays(4)
            : Upcoming(DayOfWeek.Friday);

        private DateOnly EndOfMonth() =>
            new DateOnly(Today.Year, Today.Month, DateTime.DaysInMonth(Today.Year, Today.Month));

        /// <summary>A month/day with no year: this year, or next year once it has passed.</summary>
        private DateOnly? FutureDate(int month, int day)
        {
            if (TryDate(Today.Year, month, day) is not { } d)
                return TryDate(Today.Year + 1, month, day); // 29 Feb
            return d < Today ? TryDate(Today.Year + 1, month, day) : d;
        }

        /// <summary>A day of this month, or of the next month that has it once it has gone by.</summary>
        private DateOnly? DayOfMonth(int day)
        {
            var first = new DateOnly(Today.Year, Today.Month, 1);
            for (int add = 0; add < 13; add++)
            {
                DateOnly month = first.AddMonths(add);
                if (TryDate(month.Year, month.Month, day) is { } d && d >= Today) return d;
            }
            return null;
        }

        private static DateOnly? TryDate(int year, int month, int day) =>
            year is >= 1 and <= 9999 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month)
                ? new DateOnly(year, month, day)
                : null;
    }

    // ── Vocabulary ──────────────────────────────────────────────────────────────────────────────────────────

    private enum RelUnit { Minute, Hour, Day, Week, Month, Year }

    private static RelUnit? Unit(string w) => w switch
    {
        "minute" or "minutes" or "min" or "mins" or "m" => RelUnit.Minute,
        "hour" or "hours" or "hr" or "hrs" or "h" => RelUnit.Hour,
        "day" or "days" or "d" => RelUnit.Day,
        "week" or "weeks" or "wk" or "wks" or "w" => RelUnit.Week,
        "month" or "months" or "mo" or "mos" => RelUnit.Month,
        "year" or "years" or "yr" or "yrs" or "y" => RelUnit.Year,
        _ => null,
    };

    /// <summary>"2h", "30m", "3d", "2w", "6mo".</summary>
    private static (RelUnit Unit, int Amount)? Compact(string w)
    {
        Match m = CompactOffset().Match(w);
        if (!m.Success || Unit(m.Groups[2].Value) is not { } unit) return null;
        return (unit, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
    }

    private static DayOfWeek? Weekday(string w) => w switch
    {
        "mon" or "monday" => DayOfWeek.Monday,
        "tue" or "tues" or "tuesday" => DayOfWeek.Tuesday,
        "wed" or "weds" or "wednesday" => DayOfWeek.Wednesday,
        "thu" or "thur" or "thurs" or "thursday" => DayOfWeek.Thursday,
        "fri" or "friday" => DayOfWeek.Friday,
        "sat" or "saturday" => DayOfWeek.Saturday,
        "sun" or "sunday" => DayOfWeek.Sunday,
        _ => null,
    };

    private static int? Month(string w) => w switch
    {
        "jan" or "january" => 1,
        "feb" or "february" => 2,
        "mar" or "march" => 3,
        "apr" or "april" => 4,
        "may" => 5,
        "jun" or "june" => 6,
        "jul" or "july" => 7,
        "aug" or "august" => 8,
        "sep" or "sept" or "september" => 9,
        "oct" or "october" => 10,
        "nov" or "november" => 11,
        "dec" or "december" => 12,
        _ => null,
    };

    /// <summary>A day of the month, "14" or "14th" (1–31).</summary>
    private static int? DayNumber(string w)
    {
        Match m = DayToken().Match(w);
        if (!m.Success) return null;
        int day = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return day is >= 1 and <= 31 ? day : null;
    }

    private static int? Year(string w) =>
        w.Length == 4 && int.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out int y) && y is >= 2000 and <= 2100
            ? y
            : null;

    [GeneratedRegex(@"^(\d{4})-(\d{1,2})-(\d{1,2})$")]
    private static partial Regex IsoDate();

    [GeneratedRegex(@"^(\d{1,2})[/\-.](\d{1,2})(?:[/\-.](\d{2}|\d{4}))?$")]
    private static partial Regex NumericDate();

    [GeneratedRegex(@"^(\d{1,2})(?:([:.])(\d{2}))?(am|pm|a|p)?$")]
    private static partial Regex ClockTime();

    [GeneratedRegex(@"^(\d{1,2})(?:st|nd|rd|th)?$")]
    private static partial Regex DayToken();

    [GeneratedRegex(@"^\d{1,2}(?:st|nd|rd|th)$")]
    private static partial Regex Ordinal();

    [GeneratedRegex(@"^(\d{1,4})(m|min|mins|h|hr|hrs|d|w|wk|mo|y)$")]
    private static partial Regex CompactOffset();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRun();
}
