namespace Remembar.Reminders;

/// <summary>The snooze options a reminder toast offers, and what each resolves to.</summary>
public static class SnoozeChoices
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
}
