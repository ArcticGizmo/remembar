using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Remembar.App.Services;
using Remembar.App.Views;
using Remembar.Platform;
using Remembar.Settings;
using Remembar.Store;
using Remembar.Todos;

namespace Remembar.App.Rendering;

/// <summary>
/// <c>remembar render &lt;outDir&gt; [themeId]</c>: draws every window offscreen (Avalonia headless + Skia) to PNGs,
/// so a UI change is checked without a display. Nothing appears on screen; no hotkey, tray or toast is touched;
/// the state directory is redirected to a throwaway folder, so a real to-do list is never read or written; and it
/// runs before the single-instance claim, so a running tray is never poked.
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

        var shell = new RenderShell(SampleStore());

        // The palette
        var palette = new QuickAddWindow(shell, new NoActivator(), new NoCursor());
        palette.ShowPalette();
        Capture(palette, outDir, "palette_list.png");
        palette.PoseForRender("call Bob friday at 3", selected: 1);
        Capture(palette, outDir, "palette_typing_timed.png");
        palette.PoseForRender("renew rego on the 14th", selected: -1);
        Capture(palette, outDir, "palette_typing_allday.png");

        // The main window, page by page
        var main = new MainWindow(shell);
        main.Navigate(MainPage.Todos);
        main.Show();
        Capture(main, outDir, "main_todos.png");
        main.Navigate(MainPage.Todos, shell.Store.All.First(t => t.DueTime is not null).Id);
        Capture(main, outDir, "main_todos_editing_timed.png");
        TodoItem custom = shell.Store.All.First(t => t.Title.StartsWith("Renew"));
        main.Navigate(MainPage.Todos, custom.Id);
        Capture(main, outDir, "main_todos_editing_custom_reminders.png");
        main.Navigate(MainPage.Completed);
        Capture(main, outDir, "main_completed.png");
        main.Navigate(MainPage.Settings);
        Capture(main, outDir, "main_settings.png");
        main.Close();

        // The strip (both edges) and the start-up summary card
        var settingsNow = shell.Settings;
        BucketCounts counts = TodoBuckets.Count(shell.Store.All, DateTime.Now, settingsNow.DefaultReminderMinutes, settingsNow.AllDayReminderTime);
        var strip = new StripWindow();
        strip.SetCounts(counts);
        strip.Show();
        Capture(strip, outDir, "strip_right.png");
        strip.SetEdge(Remembar.Strip.StripEdge.Left);
        Capture(strip, outDir, "strip_left.png");
        strip.SetEdge(Remembar.Strip.StripEdge.Right);
        strip.SetCounts(new BucketCounts(0, 0, 3));
        Capture(strip, outDir, "strip_nothing_pressing.png");
        strip.Close();

        var card = new DigestCard();
        card.SetDigest(Remembar.Reminders.Digest.Build(shell.Store.All, DateTime.Now, settingsNow.DefaultReminderMinutes, settingsNow.AllDayReminderTime), DateTime.Now);
        card.Show();
        Capture(card, outDir, "digest_card.png");
        card.Close();

        // Empty states
        shell.Store.DeleteWhere(_ => true);
        palette.PoseForRender("", selected: -1);
        Capture(palette, outDir, "palette_empty.png");
        var empty = new MainWindow(shell);
        empty.Navigate(MainPage.Todos);
        empty.Show();
        Capture(empty, outDir, "main_todos_empty.png");
        empty.Close();

        palette.AllowClose = true;
        palette.Close();
        return 0;
    }

    private static void Capture(Window window, string outDir, string name)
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
        TodoItem rego = store.Add("Renew car registration", today);
        store.Update(rego.Id, t => t.ReminderMinutes = [3 * 1440, 1440, 60]);
        store.Add("Stand-up notes", today, new TimeOnly(23, 30));
        TodoItem bob = store.Add("Call Bob about the release", today.AddDays(2), new TimeOnly(15, 0));
        store.Update(bob.Id, t => t.Notes = "Confirm the date for the 0.2 release and who writes the notes.");
        store.Add("Book dentist", today.AddDays(9));
        TodoItem notes = store.Add("Read the Avalonia 12 migration notes");
        store.Update(notes.Id, t => t.Notes = "Especially the WindowDecorations rename");
        foreach (string done in (string[])["Water the plants", "Pay the power bill", "Reply to Sam"])
            store.SetCompleted(store.Add(done).Id, true);
        return store;
    }

    /// <summary>The app as the windows see it, minus everything that would touch the OS.</summary>
    private sealed class RenderShell(TodoStore store) : IAppShell
    {
        public TodoStore Store { get; } = store;
        public AppSettings Settings { get; } = new();
        public IStartupManager Startup { get; } = new NoStartup();
        public string DataFolder => StateDirectory.Path;
        public event Action? SettingsChanged;
        public void SaveSettings() => SettingsChanged?.Invoke();
        public bool TrySetHotkey(HotkeyChord chord) { Settings.QuickAddHotkey = chord; return true; }
        public void SuspendHotkey() { }
        public void ResumeHotkey() { }
        public void ShowPalette() { }
        public void OpenWindow(MainPage page, string? itemId = null) { }
        public void ItemGone(string id) { }
    }

    private sealed class NoStartup : IStartupManager
    {
        public bool IsEnabled => true;
        public void SetEnabled(bool enabled) { }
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
