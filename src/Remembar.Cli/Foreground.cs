using System.Runtime.InteropServices;

namespace Remembar.Cli;

/// <summary>
/// Lets the tray bring its window forward. Windows only lets a process take the foreground if it was handed the right,
/// and the tray is a background process; this one was just started from the user's terminal, so it can pass the right
/// on, as a second launch of remembar.exe does before it signals the tray.
/// </summary>
internal static class Foreground
{
    private const uint AsfwAny = unchecked((uint)-1);

    public static void AllowAny()
    {
        try { AllowSetForegroundWindow(AsfwAny); }
        catch (Exception) { /* best-effort: the window still opens, maybe behind */ }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
