using System.Globalization;
using System.Text.RegularExpressions;
using Remembar.Parsing;

namespace Remembar.Todos;

/// <summary>A task as typed (quick add, or a meeting's action box), read: its words, who it's for (none: yours), when it's
/// due and when to follow it up.</summary>
public sealed record ParsedEntry(string Title, IReadOnlyList<string> Owners, ParsedDue? Due, ParsedDue? FollowUp = null);

/// <summary>
/// Reads a task as typed: whose it is, then what, then when (like quick add), then when to follow it up. Pure and tested.
/// </summary>
/// <remarks>
/// <para><b>Whose</b>: one or more <c>@name</c> first ("@priya @sam send the deck": anyone, a known person's spelling
/// when it's one of them; "@me" is you), or known names and a colon ("Priya: …", "Priya and Sam: …", "me, Lee: …"). A
/// colon only counts when every name before it is someone known (or "me"), so "Note: the room's booked" stays words.</para>
/// <para><b>Follow-up</b>: the last "nudge …", "follow up …" or "follow-up …" whose rest is only a date ("… friday nudge
/// wed"). <b>Due</b>: read from what's left by <see cref="DueParser"/>.</para>
/// </remarks>
public static partial class TaskEntry
{
    public static ParsedEntry Parse(string typed, IReadOnlyCollection<string> known, DateTime nowLocal, CultureInfo culture)
    {
        string text = (typed ?? "").Trim();
        var owners = new List<string>();
        IEnumerable<string> people = known.Append(TaskViews.Me);

        // @name, as many as there are.
        while (text.StartsWith('@'))
        {
            string after = text[1..];
            string? who = people.Where(p => StartsWithWord(after, p)).OrderByDescending(p => p.Length).FirstOrDefault();
            who ??= after.Split(' ', 2)[0].TrimEnd(':', ',');
            if (who.Length == 0) break;
            owners.Add(Spelling(who, known));
            text = after[Math.Min(after.Length, who.Length)..].TrimStart(':', ',', ' ');
        }

        // Known names and a colon.
        if (owners.Count == 0 && text.IndexOf(':') is var colon and > 0)
        {
            string[] names = NameList().Split(text[..colon]).Select(n => n.Trim()).Where(n => n.Length > 0).ToArray();
            if (names.Length > 0 && names.All(n => people.Contains(n, StringComparer.OrdinalIgnoreCase)))
            {
                owners.AddRange(names.Select(n => Spelling(n, known)));
                text = text[(colon + 1)..].Trim();
            }
        }

        ParsedDue? followUp = null;
        foreach (Match marker in FollowUpMarker().Matches(text).Reverse())
        {
            string rest = text[(marker.Index + marker.Length)..].Trim();
            string before = text[..marker.Index].TrimEnd(' ', ',', ';', '-');
            if (before.Length == 0 || rest.Length == 0) continue;
            DueParse when = DueParser.Parse(rest, nowLocal, culture);
            if (when.Due is null || when.Title.Length > 0) continue; // "nudge Priya": words, not a date
            followUp = when.Due;
            text = before;
            break;
        }

        DueParse parse = DueParser.Parse(text, nowLocal, culture);
        string words = parse.Title.Length > 0 ? parse.Title : text;
        // "@me write it up" reads "Write it up": the name came first, so the words start the sentence now.
        if (owners.Count > 0 && words.Length > 0) words = char.ToUpper(words[0], culture) + words[1..];
        return new ParsedEntry(words, TaskViews.NormaliseOwners(owners), parse.Due, followUp);
    }

    // A known person's own spelling, "Me" for me, else the name as typed.
    private static string Spelling(string name, IEnumerable<string> known) =>
        string.Equals(name, TaskViews.Me, StringComparison.OrdinalIgnoreCase) ? TaskViews.Me
            : known.FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) ?? name;

    private static bool StartsWithWord(string text, string word) =>
        text.StartsWith(word, StringComparison.OrdinalIgnoreCase) && (text.Length == word.Length || !char.IsLetterOrDigit(text[word.Length]));

    [GeneratedRegex(@"\b(?:nudge|follow[ -]?up)(?:\s+(?:on|by))?(?=\s)", RegexOptions.IgnoreCase)]
    private static partial Regex FollowUpMarker();

    // Between names: a comma, "and", or "&".
    [GeneratedRegex(@"\s*,\s*|\s+and\s+|\s*&\s*", RegexOptions.IgnoreCase)]
    private static partial Regex NameList();
}
