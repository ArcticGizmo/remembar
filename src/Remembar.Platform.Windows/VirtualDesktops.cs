using System.Runtime.InteropServices;
using Remembar.Platform;

namespace Remembar.Platform.Windows;

/// <summary>
/// Windows <see cref="IVirtualDesktops"/> via <c>IVirtualDesktopManager</c>, the <b>documented</b> shell interface
/// (shobjidl_core.h, Windows 10+). Unlike the internal interfaces hypertree drives, its GUIDs don't move between
/// Windows builds. Best-effort: if the shell can't answer (explorer restarting, the feature unavailable), every
/// window counts as on the current desktop, which degrades to plain single-window reuse.
/// </summary>
public sealed class VirtualDesktops : IVirtualDesktops
{
    [ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(nint topLevelWindow, out int onCurrentDesktop);
        [PreserveSig] int GetWindowDesktopId(nint topLevelWindow, out Guid desktopId);
        [PreserveSig] int MoveWindowToDesktop(nint topLevelWindow, ref Guid desktopId);
    }

    private static readonly Guid ManagerClsid = new("aa509086-5ca9-4c25-8f95-589d3c07b48a");
    private IVirtualDesktopManager? _manager;

    public bool IsOnCurrentDesktop(nint hwnd)
    {
        if (hwnd == 0) return true;
        try
        {
            _manager ??= (IVirtualDesktopManager)Activator.CreateInstance(Type.GetTypeFromCLSID(ManagerClsid, throwOnError: true)!)!;
            return _manager.IsWindowOnCurrentVirtualDesktop(hwnd, out int on) != 0 || on != 0;
        }
        catch (Exception ex)
        {
            // A stale COM proxy (explorer restarted) is dropped so the next call makes a fresh one.
            _manager = null;
            Diagnostics.Swallowed(ex, "VirtualDesktops.IsOnCurrentDesktop");
            return true;
        }
    }
}
