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
        // the --veloapp-* hook arguments. Install and update put the install dir on the user's PATH (so `remembar`
        // reaches remembar.com in any new terminal; re-asserted on update, a no-op when it's there). Uninstall takes
        // that back out, and the "start with Windows" entry, so nothing is left pointing at a missing exe.
        VelopackApp.Build()
            .OnAfterInstallFastCallback(_ => PlatformServices.CreatePathInstaller().Register())
            .OnAfterUpdateFastCallback(_ => PlatformServices.CreatePathInstaller().Register())
            .OnBeforeUninstallFastCallback(_ =>
            {
                PlatformServices.CreateStartupManager().SetEnabled(false);
                PlatformServices.CreatePathInstaller().Unregister();
            })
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
