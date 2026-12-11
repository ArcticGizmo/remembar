using System.Runtime.InteropServices;
using Remembar.Platform;

namespace Remembar.Platform.Windows;

/// <summary>Windows <see cref="IWindowChrome"/>: the extended styles perch's overlay uses.</summary>
public sealed class WindowChrome : IWindowChrome
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    public void MakeToolWindowNoActivate(nint hwnd)
    {
        if (hwnd == 0) return;
        nint ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
    }
}
