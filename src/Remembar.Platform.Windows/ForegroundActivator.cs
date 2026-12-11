using System.Runtime.InteropServices;
using Remembar.Platform;

namespace Remembar.Platform.Windows;

/// <summary>
/// Windows <see cref="IForegroundActivator"/> (from hypertree, originally perch's <c>WindowChrome.ForceForeground</c>).
/// A bare <c>SetForegroundWindow</c> from a background process isn't honoured: Windows demotes it to a taskbar
/// flash and still returns TRUE. So: try a plain activation first (it lands when we hold foreground standing,
/// as on the hotkey path, since we just received <c>WM_HOTKEY</c>), and only if it didn't, neutralise the
/// foreground-lock timeout and borrow the foreground thread's input state for the length of the call. Used
/// by the quick-add palette, which must take typing the moment it appears.
/// </summary>
public sealed class ForegroundActivator : IForegroundActivator
{
    private const int SW_SHOW = 5;
    private const uint SPI_GETFOREGROUNDLOCKTIMEOUT = 0x2000;
    private const uint SPI_SETFOREGROUNDLOCKTIMEOUT = 0x2001;

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(nint hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern nint SetFocus(nint hWnd);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    // Two shapes of the same import: SPI_GET* writes the value through a pointer (ref), SPI_SET* passes
    // the new value *in* pvParam itself (as an integer cast to the pointer slot).
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint uiParam, ref uint pvParam, uint fWinIni);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint uiParam, nint pvParam, uint fWinIni);

    private const uint ASFW_ANY = unchecked((uint)-1);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint processId);

    public void AllowAnyToTakeForeground()
    {
        try { AllowSetForegroundWindow(ASFW_ANY); } catch { /* best-effort */ }
    }

    public void ForceForeground(nint handle)
    {
        if (handle == 0) return;

        ShowWindow(handle, SW_SHOW);
        BringWindowToTop(handle);

        // Stage 1: plain activation. Lands when we already hold foreground standing (hotkey / overlay).
        SetForegroundWindow(handle);
        SetFocus(handle);
        if (GetForegroundWindow() == handle) return;

        // Stage 2: it didn't take — we lack standing (e.g. opened from a toast or the tray menu). Force it: zero the foreground-lock timeout so SetForegroundWindow is granted rather than
        // flashed, and attach to the current foreground thread's input as a second lever. Both are undone
        // in the finally, so the system setting is neutralised only for the length of this call.
        uint thisThread = GetCurrentThreadId();
        nint fg = GetForegroundWindow();
        uint fgThread = fg == 0 ? 0 : GetWindowThreadProcessId(fg, out _);
        bool attached = fgThread != 0 && fgThread != thisThread && AttachThreadInput(thisThread, fgThread, true);

        uint savedTimeout = 0;
        bool timeoutZeroed = SystemParametersInfo(SPI_GETFOREGROUNDLOCKTIMEOUT, 0, ref savedTimeout, 0)
                             && SystemParametersInfo(SPI_SETFOREGROUNDLOCKTIMEOUT, 0, 0, 0);
        try
        {
            BringWindowToTop(handle);
            SetForegroundWindow(handle);
            SetFocus(handle);
        }
        finally
        {
            if (timeoutZeroed) SystemParametersInfo(SPI_SETFOREGROUNDLOCKTIMEOUT, 0, (nint)savedTimeout, 0);
            if (attached) AttachThreadInput(thisThread, fgThread, false);
        }
    }
}
