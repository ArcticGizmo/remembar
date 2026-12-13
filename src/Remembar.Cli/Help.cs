namespace Remembar.Cli;

/// <summary>The help text, written longhand: the examples are the part people read.</summary>
internal static class Help
{
    public static void Print(Output o)
    {
        string b(string s) => o.Paint(s, Output.Bold);
        string d(string s) => o.Paint(s, Output.Dim);

        o.Line($"{b("remembar")} {Program.Version}: tasks and reminders from the command line");
        o.Line();
        o.Line(b("USAGE"));
        o.Line("  remembar <command> [options]");
        o.Line("  remembar                      Open quick add (starting Remembar if it isn't running)");
        o.Line();
        o.Line(b("COMMANDS"));
        o.Line("  add <text>                    Add a task; the due date is read from the text, as in quick add");
        o.Line("  list, ls [words]              Outstanding tasks: In progress, Overdue, Coming up, Later");
        o.Line("  done <task>                   Mark a task done");
        o.Line("  snooze <task> [when]          Remind again later: 10m, 2h, tomorrow, \"friday 3pm\" (default 1h)");
        o.Line("  open [task]                   Open the Remembar window, at a task if given");
        o.Line("  link <task> --session <id>    Link a Claude Code session to a task");
        o.Line("  unlink <task> --session <id>  Unlink one (the start of its id will do)");
        o.Line("  watch                         Follow the list as it changes, until Ctrl+C");
        o.Line("  help                          This text");
        o.Line();
        o.Line(b("TASKS"));
        o.Line($"  A task is its id, the start of one ({d("list")} shows six characters), or words from its title.");
        o.Line("  Words that match more than one task are refused, with the candidates listed.");
        o.Line();
        o.Line(b("OPTIONS"));
        o.Line("  --json                        Machine-readable output (watch: one JSON snapshot per line)");
        o.Line("  --all, -a                     list: include done tasks");
        o.Line("  --version, -V                 Print the version");
        o.Line();
        o.Line(b("EXAMPLES"));
        o.Line(d("  remembar add \"call Bob tomorrow at 3pm\""));
        o.Line(d("  remembar done call bob"));
        o.Line(d("  remembar snooze 3f2a1c 2h"));
        o.Line(d("  remembar link \"strip bug\" --session 3f2a1c9e-..."));
        o.Line(d("  remembar watch --json"));
        o.Line();
        o.Line(b("EXIT CODES"));
        o.Line("  0 done   1 Remembar isn't running   2 no such task, or more than one   3 bad usage   4 failed");
    }
}
