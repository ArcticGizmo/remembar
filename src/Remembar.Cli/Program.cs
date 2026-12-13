using System.Diagnostics;
using System.Reflection;
using System.Text;
using Remembar.Ipc;

namespace Remembar.Cli;

/// <summary>
/// <c>remembar</c> from a terminal. Every verb asks the running tray over the control pipe; the exit code is the
/// contract (see <see cref="ExitCode"/>): 0 done, 1 Remembar isn't running, 2 no such task (or several), 3 bad usage,
/// 4 the tray couldn't.
/// </summary>
internal static class Program
{
    private static int Main(string[] argv)
    {
        // Task titles are whatever people type; UTF-8 shows them, where the console's OEM code page would turn them to "?".
        // Put back on the way out, so a legacy program run next in this console isn't surprised.
        Encoding? original = null;
        try
        {
            original = Console.OutputEncoding;
            Console.OutputEncoding = new UTF8Encoding(false);
        }
        catch (Exception) { original = null; }

        try { return Run(argv, Output.ForConsole()); }
        finally
        {
            if (original is not null)
            {
                try { Console.OutputEncoding = original; } catch (Exception) { /* nothing to restore into */ }
            }
        }
    }

    internal static int Run(string[] argv, Output o, ControlEndpoint? endpoint = null)
    {
        // Bare `remembar` is what people type to get Remembar: open quick add, starting the tray if need be.
        if (argv.Length == 0) return LaunchApp(o, [], wait: false);
        // remembar.exe's own verb, which this file shadows in a shell.
        if (argv[0] == "render") return LaunchApp(o, argv, wait: true);

        var args = Args.Parse(argv);
        if (args.Has("--version") || args.Has("-V"))
        {
            o.Line(Version);
            return ExitCode.Ok;
        }
        if (args.Command is null || args.Command == "help" || args.Has("--help") || args.Has("-h"))
        {
            Help.Print(o);
            return args.Command is null && !args.Has("--help") && !args.Has("-h") ? ExitCode.BadUsage : ExitCode.Ok;
        }

        // A flag no command knows is refused rather than ignored: a typo like --jsonn mustn't quietly produce human output
        // a script then fails to parse.
        string[]? known = args.Command switch
        {
            "add" or "done" or "snooze" or "open" or "watch" => ["--json"],
            "list" or "ls" => ["--json", "--all", "-a"],
            "link" or "unlink" => ["--json", "--session"],
            _ => null,
        };
        if (known is null) return Unknown(o, args.Command);
        foreach (string bad in args.UnknownFlags(known))
        {
            o.Error($"Unknown option '{bad}'. Try: remembar help");
            return ExitCode.BadUsage;
        }

        var commands = new Commands(endpoint ?? ControlEndpoint.Default, o);
        return args.Command switch
        {
            "add" => commands.Add(args),
            "list" or "ls" => commands.List(args),
            "done" => commands.Done(args),
            "snooze" => commands.Snooze(args),
            "open" => commands.Open(args),
            "link" => commands.Link(args),
            "unlink" => commands.Unlink(args),
            "watch" => Watch(commands, args),
            _ => Unknown(o, args.Command),
        };
    }

    // Ends on Ctrl+C, or when whoever started it closes our stdin (a tool running watch keeps it open; closing it is how
    // it says it's gone). With no stdin to watch, only Ctrl+C or a kill ends it.
    private static int Watch(Commands commands, Args args)
    {
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        if (Console.IsInputRedirected)
        {
            _ = Task.Run(() =>
            {
                try { while (Console.In.ReadLine() is not null) { } }
                catch (Exception) { /* closed under us: the same answer */ }
                try { stop.Cancel(); } catch (ObjectDisposedException) { }
            });
        }
        try { return commands.Watch(args, stop.Token); }
        finally { Console.CancelKeyPress -= onCancel; }
    }

    private static int LaunchApp(Output o, string[] argv, bool wait)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "remembar.exe");
        if (!File.Exists(exe))
        {
            o.Error($"remembar.exe isn't beside this file ({AppContext.BaseDirectory}).");
            return ExitCode.Failed;
        }
        try
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (string a in argv) start.ArgumentList.Add(a);
            using Process? p = Process.Start(start);
            if (p is null) return ExitCode.Failed;
            if (!wait) return ExitCode.Ok;
            p.WaitForExit();
            return p.ExitCode;
        }
        catch (Exception ex)
        {
            o.Error($"Couldn't start remembar.exe: {ex.Message}");
            return ExitCode.Failed;
        }
    }

    private static int Unknown(Output o, string command)
    {
        o.Error($"Unknown command '{command}'. Try: remembar help");
        return ExitCode.BadUsage;
    }

    /// <summary>This build's version, from the assembly (publish passes <c>-p:Version</c>).</summary>
    public static string Version =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";
}
