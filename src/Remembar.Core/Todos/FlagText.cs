using System.Globalization;
using Remembar.Parsing;

namespace Remembar.Todos;

/// <summary>How flags read to people (the editor, the summary, toasts, the CLI): one source, so they all agree.</summary>
public static class FlagText
{
    /// <summary>Every kind, in the order a picker offers them.</summary>
    public static IReadOnlyList<FlagKind> Kinds { get; } = [FlagKind.WaitingOn, FlagKind.Blocker, FlagKind.Question, FlagKind.Other];

    public static string Label(FlagKind kind) => kind switch
    {
        FlagKind.WaitingOn => "Waiting on",
        FlagKind.Blocker => "Blocker",
        FlagKind.Question => "Question",
        _ => "Flag",
    };

    /// <summary>What the reason box asks for, per kind.</summary>
    public static string ReasonPrompt(FlagKind kind) => kind switch
    {
        FlagKind.WaitingOn => "Who or what? (Sam, the quote from Acme)",
        FlagKind.Blocker => "What's in the way?",
        FlagKind.Question => "What needs answering?",
        _ => "Why is it flagged?",
    };

    /// <summary>
    /// The revisit a flag's reason names, if it names one: "with seng until tomorrow 9am" is tomorrow at 9:00. Read by
    /// the same parser as due dates. A revisit always has a time (it's a reminder), so a date alone lands at
    /// <paramref name="dayStart"/>. Null when the reason names no date.
    /// </summary>
    public static (DateOnly Date, TimeOnly Time)? RevisitIn(string reason, DateTime nowLocal, CultureInfo culture, TimeOnly dayStart)
    {
        if (string.IsNullOrWhiteSpace(reason)) return null;
        DueParse parse = DueParser.Parse(reason, nowLocal, culture);
        return parse.Due is { } due ? (due.Date, due.Time ?? dayStart) : null;
    }

    /// <summary>A quick pick: <paramref name="days"/> from today, at the start of the day.</summary>
    public static (DateOnly Date, TimeOnly Time) RevisitAfter(int days, DateOnly today, TimeOnly dayStart) => (today.AddDays(days), dayStart);

    /// <summary>"Waiting on Sam", "Blocker: no API key", "Question: which colour?", or just the label without a reason.</summary>
    public static string Describe(TaskFlag flag)
    {
        string reason = flag.Reason.Trim();
        if (reason.Length == 0) return Label(flag.Kind);
        return flag.Kind == FlagKind.WaitingOn ? $"Waiting on {reason}" : $"{Label(flag.Kind)}: {reason}";
    }
}
