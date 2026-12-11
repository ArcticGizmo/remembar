using Avalonia;
using Velopack;

namespace Remembar.App;

internal static class Program
{
    /// <summary>This process's single-instance claim. <see cref="App"/> opens the palette when another launch
    /// signals it.</summary>
    internal static SingleInstance? Instance { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        // Velopack's install/update/uninstall hooks. Must run before anything else; a no-op unless launched with
        // the --veloapp-* hook arguments. Uninstall takes the "start with Windows" entry back out of the Run key, so
        // an uninstall leaves nothing that launches a missing exe at sign-in. (The CLI's PATH entry joins these
        // callbacks in M4.)
        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ => PlatformServices.CreateStartupManager().SetEnabled(false))
            .Run();

        // `remembar render <outDir> [themeId]`: the headless UI check. Before the single-instance claim, so it
        // never signals (and so never pops up) a running tray.
        if (args.Length > 0 && args[0] == "render")
            return Rendering.HeadlessRenderer.RenderAll(args.Length > 1 ? args[1] : "render-out", args.Length > 2 ? args[2] : null);

        // One Remembar per session. A second launch asks the running copy to open its palette and exits.
        using SingleInstance? instance = SingleInstance.Claim();
        if (instance is null) return 0;
        Instance = instance;

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
