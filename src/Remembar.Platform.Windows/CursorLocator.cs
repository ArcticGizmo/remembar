using System.Runtime.InteropServices;
using Remembar.Platform;

namespace Remembar.Platform.Windows;

/// <summary>Windows <see cref="ICursorLocator"/> via <c>GetCursorPos</c> (physical pixels under per-monitor-v2 DPI awareness).</summary>
public sealed class CursorLocator : ICursorLocator
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    public (int X, int Y)? Position() => GetCursorPos(out POINT p) ? (p.X, p.Y) : null;
}
