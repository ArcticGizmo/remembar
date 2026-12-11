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

    /// <summary>"Waiting on Sam", "Blocker: no API key", "Question: which colour?", or just the label without a reason.</summary>
    public static string Describe(TaskFlag flag)
    {
        string reason = flag.Reason.Trim();
        if (reason.Length == 0) return Label(flag.Kind);
        return flag.Kind == FlagKind.WaitingOn ? $"Waiting on {reason}" : $"{Label(flag.Kind)}: {reason}";
    }
}
