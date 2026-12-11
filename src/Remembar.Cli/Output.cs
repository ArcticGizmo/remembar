using System.Runtime.InteropServices;

namespace Remembar.Cli;

/// <summary>
/// Where each kind of message goes, and whether to colour it: results to stdout (so <c>remembar list | findstr</c>
/// works), diagnostics to stderr, and colour only for a person at a terminal (never into a redirect, never with
/// <c>NO_COLOR</c>). An instance rather than <see cref="Console"/> calls, so the tests can read what was written.
/// </summary>
internal sealed class Output(TextWriter stdout, TextWriter stderr, bool colour)
{
    public const string Reset = "\u001b[0m";
    public const string Dim = "\u001b[2m";
    public const string Bold = "\u001b[1m";
    public const string Red = "\u001b[31m";
    public const string Yellow = "\u001b[33m";
    public const string Cyan = "\u001b[36m";
    public const string Green = "\u001b[32m";

    public static Output ForConsole() => new(Console.Out, Console.Error, ShouldColour());

    public TextWriter Out => stdout;

    /// <summary><paramref name="text"/> in an escape, or untouched when colour is off.</summary>
    public string Paint(string text, string code) => colour && code.Length > 0 ? code + text + Reset : text;

    public void Line(string text = "") => stdout.WriteLine(text);

    public void Error(string text) => stderr.WriteLine($"{Paint("remembar:", Red)} {text}");

    /// <summary>Detail under an error (the tasks a description matched). stderr, like the error.</summary>
    public void Note(string text) => stderr.WriteLine(text);

    public void Flush() => stdout.Flush();

    private static bool ShouldColour()
    {
        // https://no-color.org: any value at all means "don't".
        if (Environment.GetEnvironmentVariable("NO_COLOR") is not null) return false;
        if (Console.IsOutputRedirected) return false;
        return TryEnableVirtualTerminal();
    }

    // Modern consoles understand ANSI once the mode bit is set; asking the OS to set it, and believing the answer, is the
    // only reliable way to know which console this is.
    private static bool TryEnableVirtualTerminal()
    {
        try
        {
            nint handle = GetStdHandle(StdOutputHandle);
            if (handle == 0 || handle == -1) return false;
            if (!GetConsoleMode(handle, out uint mode)) return false;
            if ((mode & EnableVirtualTerminalProcessing) != 0) return true;
            return SetConsoleMode(handle, mode | EnableVirtualTerminalProcessing);
        }
        catch (Exception) { return false; }
    }

    private const int StdOutputHandle = -11;
    private const uint EnableVirtualTerminalProcessing = 0x0004;

    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GetStdHandle(int nStdHandle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetConsoleMode(nint handle, out uint mode);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetConsoleMode(nint handle, uint mode);
}
