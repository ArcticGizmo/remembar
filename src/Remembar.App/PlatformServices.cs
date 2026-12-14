using Remembar.App.Notifications;
using Remembar.Platform;
using Impl = Remembar.Platform.Windows;

namespace Remembar.App;

/// <summary>
/// Composition root for platform services: the one place that names the Win32 implementations of Core's
/// interfaces, so no UI code references a concrete platform type (the perch/hypertree rule).
/// </summary>
internal static class PlatformServices
{
    public static IGlobalHotkey CreateGlobalHotkey() => new Impl.GlobalHotkey();
    public static IStartupManager CreateStartupManager() => new Impl.StartupManager();
    public static IForegroundActivator CreateForegroundActivator() => new Impl.ForegroundActivator();
    public static ICursorLocator CreateCursorLocator() => new Impl.CursorLocator();
    public static IVirtualDesktops CreateVirtualDesktops() => new Impl.VirtualDesktops();
    public static IWindowChrome CreateWindowChrome() => new Impl.WindowChrome();
    public static IFullscreenDetector CreateFullscreenDetector() => new Impl.FullscreenDetector();
    public static IPathInstaller CreatePathInstaller() => new Impl.PathInstaller();
    public static IDisplays CreateDisplays() => new Impl.Displays();
    public static IProcessProbe CreateProcessProbe() => new Impl.ProcessProbe();
    public static IClaudeLauncher CreateClaudeLauncher() => new Impl.ClaudeLauncher();
    public static IPerch CreatePerch() => new Impl.PerchBridge();
    public static ILinkOpener CreateLinkOpener() => new Impl.LinkOpener();

    // The notifier lives in the app head rather than the platform project: the toasts package needs the
    // Windows 10 SDK target, which only the head carries.
    public static INotifier CreateNotifier() => new WindowsToastNotifier();
}
