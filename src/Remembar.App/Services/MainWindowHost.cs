using Avalonia.Controls;
using Remembar.App.Views;
using Remembar.Platform;

namespace Remembar.App.Services;

/// <summary>
/// One main window <b>per virtual desktop</b>. Opening it on a desktop that already has one focuses that one;
/// opening it on a desktop that doesn't creates a new one there. Neither drags you back to the desktop where the
/// first was opened (activating a window on another desktop makes Windows switch to it), and neither piles up
/// duplicates on the desktop you're on.
/// </summary>
/// <remarks>
/// A desktop's window is found with <see cref="IVirtualDesktops.IsOnCurrentDesktop"/> (the documented
/// <c>IVirtualDesktopManager</c>). A minimised window still counts as being on its desktop, so it's restored rather
/// than duplicated. When the OS can't say, every window counts as here, which degrades to a single reused window.
/// Every window shares the one store, so they all stay in step.
/// </remarks>
internal sealed class MainWindowHost
{
    private readonly List<MainWindow> _windows = [];
    private readonly Func<MainWindow> _create;
    private readonly IVirtualDesktops _desktops;
    private readonly IForegroundActivator _activator;

    public MainWindowHost(Func<MainWindow> create, IVirtualDesktops desktops, IForegroundActivator activator)
    {
        _create = create;
        _desktops = desktops;
        _activator = activator;
    }

    /// <summary>Opens (or focuses) this desktop's window at <paramref name="page"/>; <paramref name="then"/> runs on it
    /// once it's there.</summary>
    public void Open(MainPage page, string? itemId, Action<MainWindow>? then = null)
    {
        MainWindow? window = _windows.FirstOrDefault(w => _desktops.IsOnCurrentDesktop(w.TryGetPlatformHandle()?.Handle ?? 0));
        if (window is null)
        {
            window = _create();
            window.Closed += (_, _) => _windows.Remove(window);
            _windows.Add(window);
            window.Navigate(page, itemId);
            window.Show();
        }
        else
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Navigate(page, itemId);
        }
        window.Activate();
        if (window.TryGetPlatformHandle() is { } handle) _activator.ForceForeground(handle.Handle);
        then?.Invoke(window);
    }

    /// <summary>The reminder tick: every open window re-reads its clock-dependent labels.</summary>
    public void RefreshAll()
    {
        foreach (MainWindow window in _windows) window.Refresh();
    }

    /// <summary>Closes every main window (on exit).</summary>
    public void CloseAll()
    {
        foreach (MainWindow window in _windows.ToList()) window.CloseNow(); // the app is exiting: no "unsaved changes" stop
        _windows.Clear();
    }
}
