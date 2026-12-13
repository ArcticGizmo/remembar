using System.Text.Json;
using Remembar.Ipc;

namespace Remembar.Cli;

/// <summary>
/// The verbs. Each builds one request, sends it to the tray, and turns the reply into output and an exit code; the tray
/// does the work (parsing, finding the task, saving), so this stays a thin, fast front door.
/// </summary>
/// <remarks>With <c>--json</c> the reply goes to stdout as JSON whether it succeeded or not (perch reads it there), and
/// the exit code says which. <c>list --json</c> prints the snapshot itself, the same shape as a <c>watch --json</c> line.</remarks>
internal sealed class Commands(ControlEndpoint endpoint, Output o)
{
    /// <summary>How long <c>watch</c> waits between tries while the tray is away.</summary>
    public TimeSpan WatchRetry { get; init; } = TimeSpan.FromSeconds(2);

    public int Add(Args a)
    {
        string text = string.Join(' ', a.Positional.Skip(1)).Trim();
        if (text.Length == 0) return Usage("Nothing to add. Try: remembar add \"call Bob tomorrow at 3pm\"");
        return Send(new ControlRequest { Command = ControlRequest.Add, Text = text }, a.Json,
            r => o.Line($"{o.Paint("Added", Output.Green)}  {Row(r.Task!)}"));
    }

    public int List(Args a)
    {
        string? query = a.Positional.Count > 1 ? string.Join(' ', a.Positional.Skip(1)) : null;
        bool all = a.Has("--all") || a.Has("-a");
        ControlResponse r = ControlClient.Send(endpoint, new ControlRequest { Command = ControlRequest.List, All = all, Query = query });
        if (!r.Ok || r.Snapshot is null) return Fail(r, a.Json);
        if (a.Json)
        {
            o.Line(JsonSerializer.Serialize(r.Snapshot, IpcJson.Snapshot));
            return ExitCode.Ok;
        }
        PrintList(r.Snapshot, query);
        return ExitCode.Ok;
    }

    public int Done(Args a)
    {
        string target = string.Join(' ', a.Positional.Skip(1)).Trim();
        if (target.Length == 0) return Usage("Which task? Try: remembar done <id or words>");
        return Send(new ControlRequest { Command = ControlRequest.Done, Text = target }, a.Json,
            r => o.Line(r.Note is { } note
                ? $"{note}  {Row(r.Task!)}"
                : $"{o.Paint("Done", Output.Green)}  {Row(r.Task!)}"));
    }

    // Two words at most: the task and when. A task named by several words goes in quotes, so "snooze call bob" can't be
    // read as task "call" until "bob".
    public int Snooze(Args a)
    {
        var words = a.Positional.Skip(1).ToList();
        if (words.Count == 0) return Usage("Which task? Try: remembar snooze <task> [10m | 2h | tomorrow]");
        if (words.Count > 2) return Usage("Put a task named by several words in quotes: remembar snooze \"call bob\" 2h");
        return Send(new ControlRequest { Command = ControlRequest.Snooze, Text = words[0], When = words.Count > 1 ? words[1] : null }, a.Json,
            r => o.Line($"{o.Paint("Snoozed", Output.Cyan)}  {Row(r.Task!, due: false)}  {r.Note}".TrimEnd()));
    }

    public int Open(Args a)
    {
        string target = string.Join(' ', a.Positional.Skip(1)).Trim();
        Foreground.AllowAny();
        return Send(new ControlRequest { Command = ControlRequest.Open, Text = target.Length == 0 ? null : target }, a.Json, _ => { });
    }

    // A Claude Code session onto a task: what a session runs to link itself.
    public int Link(Args a)
    {
        string target = string.Join(' ', a.Positional.Skip(1)).Trim();
        if (target.Length == 0 || a.Value("--session") is not { Length: > 0 } session)
            return Usage("Try: remembar link <task> --session <session id>");
        return Send(new ControlRequest { Command = ControlRequest.Link, Text = target, Session = session }, a.Json,
            r => o.Line($"{o.Paint(r.Note == "Already linked." ? "Already linked" : "Linked", Output.Green)}  {Row(r.Task!, due: false)}  {(r.Note == "Already linked." ? "" : r.Note)}".TrimEnd()));
    }

    public int Unlink(Args a)
    {
        string target = string.Join(' ', a.Positional.Skip(1)).Trim();
        if (target.Length == 0 || a.Value("--session") is not { Length: > 0 } session)
            return Usage("Try: remembar unlink <task> --session <session id>");
        return Send(new ControlRequest { Command = ControlRequest.Unlink, Text = target, Session = session }, a.Json,
            r => o.Line($"{o.Paint("Unlinked", Output.Cyan)}  {Row(r.Task!, due: false)}  {r.Note}".TrimEnd()));
    }

    /// <summary>
    /// Follows the list until <paramref name="ct"/> is cancelled. With <c>--json</c>, every line the tray sends (a whole
    /// snapshot each time) is printed as it comes; while the tray is away a <c>{"type":"tray","running":false}</c> line
    /// says so, once, and it keeps trying, so a long-lived consumer survives the tray restarting.
    /// </summary>
    public int Watch(Args a, CancellationToken ct)
    {
        bool json = a.Json;
        bool? running = null; // unknown until the first try
        while (!ct.IsCancellationRequested)
        {
            WatchEnd end = ControlClient.WatchAsync(endpoint, line =>
            {
                running = true;
                if (json) o.Line(line);
                else PrintCounts(line);
                o.Flush();
            }, ct).GetAwaiter().GetResult();

            if (end == WatchEnd.Cancelled || ct.IsCancellationRequested) break;
            if (running != false)
            {
                running = false;
                if (json) o.Line(JsonSerializer.Serialize(new TrayLine { Running = false }, IpcJson.Tray));
                else o.Line(o.Paint(end == WatchEnd.Dropped ? $"{Now}  Remembar has stopped; waiting for it to come back..." : "Remembar isn't running; waiting for it...", Output.Dim));
                o.Flush();
            }
            try { Task.Delay(WatchRetry, ct).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { break; }
        }
        return ExitCode.Ok;
    }

    // ── Output ────────────────────────────────────────────────────────────────────────────────────────────

    private int Send(ControlRequest request, bool json, Action<ControlResponse> onSuccess)
    {
        ControlResponse r = ControlClient.Send(endpoint, request);
        if (!r.Ok) return Fail(r, json);
        if (json) o.Line(JsonSerializer.Serialize(r, IpcJson.Response));
        else onSuccess(r);
        return ExitCode.Ok;
    }

    private int Fail(ControlResponse r, bool json)
    {
        int code = r.Code == ExitCode.Ok ? ExitCode.Failed : r.Code;
        if (json)
        {
            r.Ok = false;
            r.Code = code;
            o.Line(JsonSerializer.Serialize(r, IpcJson.Response));
            return code;
        }
        o.Error(r.Error ?? "Something went wrong.");
        foreach (TaskLine m in r.Matches ?? []) o.Note($"  {Row(m)}");
        return code;
    }

    private int Usage(string message)
    {
        o.Error(message);
        return ExitCode.BadUsage;
    }

    private static string Now => DateTime.Now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    private static readonly (string Group, string Caption)[] Groups =
    [
        (TaskWords.Doing, "In progress"),
        (TaskWords.Overdue, "Overdue"),
        (TaskWords.Upcoming, "Coming up"),
        (TaskWords.Later, "Later"),
        (TaskWords.Done, "Done"),
    ];

    private void PrintList(TaskSnapshot s, string? query)
    {
        if (s.Tasks.Count == 0)
        {
            o.Line(query is null ? "Nothing outstanding." : $"No tasks match \"{query}\".");
            return;
        }
        int width = Math.Min(MaxTitle, s.Tasks.Max(t => t.Title.Length));
        bool first = true;
        foreach (var (group, caption) in Groups)
        {
            var tasks = s.Tasks.Where(t => t.Group == group).ToList();
            if (tasks.Count == 0) continue;
            if (!first) o.Line();
            first = false;
            o.Line(o.Paint(caption, Output.Bold));
            foreach (TaskLine t in tasks) o.Line($"  {Row(t, width: width)}");
        }
    }

    private const int MaxTitle = 50;

    /// <summary>"3f2a1c  Call Bob  Tomorrow 3:00 pm  Waiting on Sam": the id, the title, then what's known about it.</summary>
    private string Row(TaskLine t, int width = 0, bool due = true)
    {
        string title = t.Title.Length > MaxTitle ? t.Title[..(MaxTitle - 3)] + "..." : t.Title;
        if (width > 0) title = title.PadRight(width);
        var parts = new List<string> { o.Paint(TaskTarget.ShortId(t.Id), Output.Dim), title };
        if (due && t.DueText is { } text)
        {
            string colour = t.Bucket switch { TaskWords.Overdue => Output.Red, TaskWords.Upcoming => Output.Yellow, _ => "" };
            parts.Add(colour.Length > 0 && t.Stage != TaskWords.Done ? o.Paint(text, colour) : text);
        }
        foreach (FlagLine f in t.Flags ?? [])
            parts.Add(o.Paint(f.RevisitDue ? $"{f.Text} (revisit now)" : f.Text, f.RevisitDue ? Output.Yellow : Output.Cyan));
        return string.Join("  ", parts).TrimEnd();
    }

    private void PrintCounts(string line)
    {
        TaskSnapshot? s;
        try { s = JsonSerializer.Deserialize(line, IpcJson.Snapshot); }
        catch (JsonException) { return; }
        if (s is null || s.Type != "snapshot") return;
        TaskCounts c = s.Counts;
        var parts = new List<string>
        {
            o.Paint($"{c.Overdue} overdue", c.Overdue > 0 ? Output.Red : ""),
            o.Paint($"{c.Upcoming} coming up", c.Upcoming > 0 ? Output.Yellow : ""),
            $"{c.Later} later",
        };
        if (c.Doing > 0) parts.Add($"{c.Doing} in progress");
        if (c.RevisitsDue > 0) parts.Add(o.Paint($"{c.RevisitsDue} to revisit", Output.Cyan));
        o.Line($"{o.Paint(Now, Output.Dim)}  {string.Join(" · ", parts)}");
    }
}
