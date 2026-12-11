using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Remembar.App.Views;
using Remembar.Platform;
using Remembar.Settings;
using Remembar.Store;
using Remembar.Todos;

namespace Remembar.App.Rendering;

/// <summary>
/// <c>remembar render &lt;outDir&gt; [themeId]</c>: draws the UI offscreen (Avalonia headless + Skia) to PNGs, so
/// a change is checked without a display. Nothing appears on screen, no hotkey, tray or toast is touched, and
/// the state directory is redirected to a throwaway folder, so a real to-do list is never read or written.
/// </summary>
internal static class HeadlessRenderer
{
    public static int RenderAll(string outDir, string? themeId)
    {
        StateDirectory.Override(Path.Combine(Path.GetTempPath(), "remembar-render-" + Guid.NewGuid().ToString("n")));
        Directory.CreateDirectory(outDir);

        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .SetupWithoutStarting();

        ThemeManager.Initialize(Application.Current!, PaletteCatalog.Find(themeId ?? "aurora-dark") ?? PaletteCatalog.Default);

        TodoStore store = SampleStore();
        var settings = new AppSettings();
        var palette = new QuickAddWindow(store, () => settings, new NoActivator(), new NoCursor());
        palette.ShowPalette();

        Capture(palette, outDir, "palette_list.png");

        palette.PoseForRender("call Bob friday at 3", selected: 1);
        Capture(palette, outDir, "palette_typing_timed.png");

        palette.PoseForRender("renew rego on the 14th", selected: -1);
        Capture(palette, outDir, "palette_typing_allday.png");

        foreach (TodoItem item in store.All.ToList()) store.Delete(item.Id);
        palette.PoseForRender("", selected: -1);
        Capture(palette, outDir, "palette_empty.png");

        palette.AllowClose = true;
        palette.Close();
        return 0;
    }

    private static void Capture(QuickAddWindow window, string outDir, string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        if (window.CaptureRenderedFrame() is { } frame)
        {
            using FileStream fs = File.Create(Path.Combine(outDir, name));
            frame.Save(fs);
        }
    }

    // Items relative to today, so every bucket shows whatever day the render runs.
    private static TodoStore SampleStore()
    {
        TodoStore store = TodoStore.Load();
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        store.Add("Send invoice to Acme", today.AddDays(-1));
        store.Add("Renew car registration", today);
        store.Add("Stand-up notes", today, new TimeOnly(23, 30));
        store.Add("Call Bob about the release", today.AddDays(2), new TimeOnly(15, 0));
        store.Add("Book dentist", today.AddDays(9));
        TodoItem notes = store.Add("Read the Avalonia 12 migration notes");
        store.Update(notes.Id, t => t.Notes = "Especially the WindowDecorations rename");
        return store;
    }

    private sealed class NoActivator : IForegroundActivator
    {
        public void ForceForeground(nint hwnd) { }
        public void AllowAnyToTakeForeground() { }
    }

    private sealed class NoCursor : ICursorLocator
    {
        public (int X, int Y)? Position() => null;
    }
}
