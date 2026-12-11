using System.Runtime.InteropServices;
using Remembar.Strip;

namespace Remembar.Platform.Windows;

/// <summary>
/// Windows <see cref="IDisplays"/>. Monitors are read live (<c>EnumDisplayMonitors</c>, <c>GetMonitorInfo</c>,
/// <c>GetDpiForMonitor</c>). Changes come from a hidden top-level window on its own thread, which receives the
/// broadcasts the OS sends every top-level window: <c>WM_DISPLAYCHANGE</c> (monitors, resolution, arrangement) and
/// <c>WM_SETTINGCHANGE</c> with <c>SPI_SETWORKAREA</c> (the work area moved: the taskbar, or an appbar such as perch's
/// docked sidebar reserving more or less of the edge).
/// </summary>
/// <remarks>
/// A hidden top-level window rather than a message-only one: message-only windows don't receive broadcasts. Avalonia's
/// <c>Screens.Changed</c> isn't enough on its own; perch found it unreliable, and its cached working area isn't
/// refreshed by <c>SPI_SETWORKAREA</c> at all. Best-effort throughout: a failure leaves the caller on its fallback.
/// </remarks>
public sealed class Displays : IDisplays
{
    private const uint WM_DISPLAYCHANGE = 0x007E;
    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_DESTROY = 0x0002;
    private const int SPI_SETWORKAREA = 0x002F;
    private const uint MONITORINFOF_PRIMARY = 1;
    private const int MDT_EFFECTIVE_DPI = 0;

    private Thread? _thread;
    private nint _hwnd;
    private WndProc? _proc; // held so the delegate outlives the window
    private volatile bool _disposed;

    public event Action? Changed;

    public IReadOnlyList<ScreenInfo> Current()
    {
        var screens = new List<ScreenInfo>();
        try
        {
            EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(monitor, ref info))
                {
                    double scale = 1.0;
                    try
                    {
                        if (GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX > 0) scale = dpiX / 96.0;
                    }
                    catch (Exception ex) { Diagnostics.Swallowed(ex, "Displays.Dpi"); }
                    screens.Add(new ScreenInfo(Rect(info.rcMonitor), Rect(info.rcWork), scale, (info.dwFlags & MONITORINFOF_PRIMARY) != 0));
                }
                return true;
            }, 0);
        }
        catch (Exception ex) { Diagnostics.Swallowed(ex, "Displays.Current"); }
        return screens;
    }

    public void Start()
    {
        if (_thread is not null || _disposed) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "RemembarDisplays" };
        _thread.Start();
    }

    private void Run()
    {
        try
        {
            _proc = Proc;
            string className = "RemembarDisplays." + Environment.ProcessId;
            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                hInstance = GetModuleHandle(null),
                lpszClassName = className,
            };
            if (RegisterClassEx(ref wc) == 0) return;
            // Top-level (no parent) and never shown: it receives the broadcasts and nothing else.
            _hwnd = CreateWindowEx(0, className, "Remembar displays", 0, 0, 0, 0, 0, 0, 0, wc.hInstance, 0);
            if (_hwnd == 0) return;
            while (!_disposed && GetMessage(out MSG msg, 0, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch (Exception ex) { Diagnostics.Swallowed(ex, "Displays.Run"); }
    }

    private nint Proc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_DISPLAYCHANGE || (msg == WM_SETTINGCHANGE && (int)wParam == SPI_SETWORKAREA))
        {
            try { Changed?.Invoke(); }
            catch (Exception ex) { Diagnostics.Swallowed(ex, "Displays.Changed"); }
        }
        else if (msg == WM_DESTROY)
        {
            PostQuitMessage(0);
            return 0;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private static ScreenRect Rect(RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hwnd != 0) PostMessage(_hwnd, WM_CLOSE, 0, 0); // DefWindowProc destroys it; WM_DESTROY ends the loop
        _thread?.Join(500);
    }

    // ── Win32 ─────────────────────────────────────────────────────────────────────────────────────────────

    private delegate nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam);
    private delegate bool MonitorEnumProc(nint monitor, nint hdc, nint rect, nint data);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public nint hwnd; public uint message; public nint wParam; public nint lParam; public uint time; public int ptX; public int ptY; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize; public uint style; public nint lpfnWndProc; public int cbClsExtra; public int cbWndExtra;
        public nint hInstance; public nint hIcon; public nint hCursor; public nint hbrBackground;
        public string? lpszMenuName; public string lpszClassName; public nint hIconSm;
    }

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc proc, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MONITORINFO info);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DefWindowProc(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}
