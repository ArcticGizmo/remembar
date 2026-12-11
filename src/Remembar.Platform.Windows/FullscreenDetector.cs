using System.Runtime.InteropServices;
using System.Text;
using Remembar.Platform;
using Remembar.Strip;

namespace Remembar.Platform.Windows;

/// <summary>
/// Windows <see cref="IFullscreenDetector"/>: the foreground window is full screen when it covers its whole monitor
/// (not just the working area). The desktop itself (<c>Progman</c>/<c>WorkerW</c>) also covers the monitor and is
/// excluded, as are our own windows. Cheap enough to poll every second or so.
/// </summary>
public sealed class FullscreenDetector : IFullscreenDetector
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    private const uint MONITOR_DEFAULTTONULL = 0;

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hWnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hWnd, StringBuilder name, int max);

    public ScreenRect? FullscreenMonitor()
    {
        try
        {
            nint fg = GetForegroundWindow();
            if (fg == 0) return null;
            GetWindowThreadProcessId(fg, out uint pid);
            if (pid == (uint)Environment.ProcessId) return null;

            var cls = new StringBuilder(64);
            GetClassName(fg, cls, cls.Capacity);
            if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd") return null;

            if (!GetWindowRect(fg, out RECT r)) return null;
            nint mon = MonitorFromWindow(fg, MONITOR_DEFAULTTONULL);
            if (mon == 0) return null;
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(mon, ref info)) return null;

            RECT m = info.rcMonitor;
            bool covers = r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
            return covers ? new ScreenRect(m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top) : null;
        }
        catch (Exception ex)
        {
            Diagnostics.Swallowed(ex, "FullscreenDetector.FullscreenMonitor");
            return null;
        }
    }
}
