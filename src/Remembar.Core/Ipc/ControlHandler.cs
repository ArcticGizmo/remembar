using System.Globalization;
using Remembar.Parsing;
using Remembar.Reminders;
using Remembar.Settings;
using Remembar.Todos;

namespace Remembar.Ipc;

/// <summary>
/// Carries out the CLI's requests against the store: the tray's half of <c>remembar add / list / done / snooze /
/// open</c>. Pure apart from the store it's given; the clock and culture are parameters, so it's tested without a tray.
/// </summary>
/// <remarks>Not thread-safe, like the store: the tray calls it on its UI thread (see <see cref="ControlServer"/>).</remarks>
public sealed class ControlHandler
{
    private readonly TodoStore _store;
    private readonly Func<AppSettings> _settings;
    private readonly TimeProvider _clock;
    private readonly Func<CultureInfo> _culture;
    private readonly string _version;

    /// <param name="settings">The live settings (default reminders and the all-day time move what's due when).</param>
    /// <param name="culture">The tray's locale: numeric dates and the due text follow it.</param>
    /// <param name="version">The tray's version, for <c>ping</c>.</param>
    public ControlHandler(TodoStore store, Func<AppSettings> settings, TimeProvider clock, Func<CultureInfo> culture, string version)
    {
        _store = store;
        _settings = settings;
        _clock = clock;
        _culture = culture;
        _version = version;
    }

    /// <summary><c>open</c>: show the main window, at a task when given one. Null (headless, tests) refuses.</summary>
    public Action<string?>? OpenWindow { get; set; }

    /// <summary>A task was done from the CLI: withdraw any reminder toast still showing for it.</summary>
    public Action<string>? ItemGone { get; set; }

    private DateTime NowLocal => TimeZoneInfo.ConvertTime(_clock.GetUtcNow(), _clock.LocalTimeZone).DateTime;

    /// <summary>Everything outstanding (and, with <paramref name="includeDone"/>, done) as of now.</summary>
    public TaskSnapshot Snapshot(bool includeDone = false, string? query = null) =>
        TaskSnapshots.Build(_store.All, NowLocal, _settings(), _culture(), includeDone, query);

    public ControlResponse Handle(ControlRequest request) => request.Command switch
    {
        ControlRequest.Ping => new ControlResponse { Ok = true, Code = ExitCode.Ok, Version = _version },
        ControlRequest.Add => Add(request.Text),
        ControlRequest.List => new ControlResponse { Ok = true, Code = ExitCode.Ok, Snapshot = Snapshot(request.All, request.Query) },
        ControlRequest.Done => Done(request.Text),
        ControlRequest.Snooze => Snooze(request.Text, request.When),
        ControlRequest.Open => Open(request.Text),
        _ => ControlResponse.Failure(ExitCode.BadUsage, $"Unknown command '{request.Command}'."),
    };

    private TaskLine LineOf(TodoItem item) => TaskSnapshots.Line(item, NowLocal, _settings(), _culture());

    // Read like quick add: the date phrase comes out of the title, and a text that's only a date ("friday") stays as the
    // title with no date rather than adding an empty task.
    private ControlResponse Add(string? text)
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0) return ControlResponse.Failure(ExitCode.BadUsage, "Nothing to add.");
        DueParse parse = DueParser.Parse(t, NowLocal, _culture());
        ParsedDue? due = parse.Due;
        string title = parse.Title;
        if (title.Length == 0)
        {
            title = t;
            due = null;
        }
        TodoItem item = _store.Add(title, due?.Date, due?.Time);
        return ControlResponse.Success(LineOf(item));
    }

    private ControlResponse Done(string? target)
    {
        var (item, failure) = Find(target, includeDone: false);
        if (item is null) return failure!;
        if (item.Completed) return ControlResponse.Success(LineOf(item), "Already done.");
        _store.SetCompleted(item.Id, true);
        ItemGone?.Invoke(item.Id);
        return ControlResponse.Success(LineOf(item));
    }

    private ControlResponse Snooze(string? target, string? when)
    {
        var (item, failure) = Find(target, includeDone: false);
        if (item is null) return failure!;
        if (item.Completed) return ControlResponse.Failure(ExitCode.Failed, $"\"{item.Title}\" is done; there's nothing to snooze.");
        if (!SnoozeChoices.TryParse(when, NowLocal, _settings().AllDayReminderTime, _culture(), out DateTime until))
            return ControlResponse.Failure(ExitCode.BadUsage, $"Can't tell when \"{when}\" is. Try 10m, 2h, tomorrow or \"friday 3pm\".");
        _store.Snooze(item.Id, TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(until, DateTimeKind.Unspecified), _clock.LocalTimeZone));
        // Said in the tray's locale, so the CLI needn't format times.
        CultureInfo culture = _culture();
        string untilText = $"{DueFormat.Day(DateOnly.FromDateTime(until), DateOnly.FromDateTime(NowLocal), culture).ToLowerFirst()} {DueFormat.Time(TimeOnly.FromDateTime(until), culture)}";
        return ControlResponse.Success(LineOf(item), $"until {untilText}");
    }

    private ControlResponse Open(string? target)
    {
        if (OpenWindow is null) return ControlResponse.Failure(ExitCode.Failed, "This Remembar can't open windows.");
        if (string.IsNullOrWhiteSpace(target))
        {
            OpenWindow(null);
            return ControlResponse.Success();
        }
        var (item, failure) = Find(target, includeDone: true);
        if (item is null) return failure!;
        OpenWindow(item.Id);
        return ControlResponse.Success(LineOf(item));
    }

    // The task meant, or (null) the failure to send back.
    private (TodoItem? Item, ControlResponse? Failure) Find(string? target, bool includeDone)
    {
        if (string.IsNullOrWhiteSpace(target))
            return (null, ControlResponse.Failure(ExitCode.BadUsage, "Which task? Give its id or words from its title."));
        TargetResult r = TaskTarget.Resolve(_store.All, target, includeDone);
        if (r.Found) return (r.Item, null);
        if (r.Ambiguous)
        {
            return (null, ControlResponse.Failure(ExitCode.UnknownTarget,
                $"\"{target.Trim()}\" matches {r.Matches.Count} tasks. Use more words, or an id.",
                r.Matches.Select(LineOf).ToList()));
        }
        return (null, ControlResponse.Failure(ExitCode.UnknownTarget, $"No task matches \"{target.Trim()}\"."));
    }
}
