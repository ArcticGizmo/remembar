using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Remembar.App.Services;
using Remembar.App.Views;
using Remembar.Claude;
using Remembar.Platform;
using Remembar.Settings;
using Remembar.Store;
using Remembar.Todos;

namespace Remembar.App.Rendering;

/// <summary>
/// <c>remembar render &lt;outDir&gt; [themeId]</c>: draws every window offscreen (Avalonia headless + Skia) to PNGs,
/// so a UI change is checked without a display. Nothing appears on screen; no hotkey, tray or toast is touched;
/// the state directory is redirected to a throwaway folder, so a real task list is never read or written; and it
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

        var shell = new RenderShell(SampleStore(), SampleNotes(), Remembar.Meetings.MeetingStore.Load());
        SampleMeetings(shell.Meetings, shell.Store);
        ((FakeSessions)shell.Sessions).Store = shell.Store;

        // The palette
        var palette = new QuickAddWindow(shell, new NoActivator(), new NoCursor());
        palette.ShowPalette();
        Capture(palette, outDir, "palette_list.png");
        palette.PoseForRender("call Bob friday at 3", selected: 1);
        Capture(palette, outDir, "palette_typing_timed.png");
        palette.PoseForRender("renew rego on the 14th", selected: -1);
        Capture(palette, outDir, "palette_typing_allday.png");
        palette.PoseForRender("Priya and Sam: send the deck friday nudge wed", selected: -1); // for someone else, with a nudge
        Capture(palette, outDir, "palette_typing_owners.png");

        // Page transitions, run for real: a burst of navigation mid-slide (the same tab instance leaving one presenter
        // as it enters the other) must not throw, and must settle on the last page.
        var animated = new MainWindow(shell);
        animated.Show();
        string someId = shell.Store.All.First(t => !t.Completed).Id;
        animated.OpenTask(someId);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        animated.PoseBack();
        animated.Navigate(MainPage.Kanban);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
        animated.Navigate(MainPage.Tasks);
        animated.NewTask();
        animated.PoseBack();
        animated.Navigate(MainPage.Kanban, someId);
        Dispatcher.UIThread.RunJobs();
        // Animations run on the clock, so let real time pass (more than the slide's 220 ms) between frames.
        for (int i = 0; i < 25; i++)
        {
            Thread.Sleep(20);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
        Capture(animated, outDir, "main_nav_settled.png");
        animated.Close();
        MainWindow.Animate = false; // every capture below is of a page at rest

        // The main window: the list, the list with completed, a task open, a new task, settings
        var main = new MainWindow(shell);
        main.Show();
        Capture(main, outDir, "main_tasks.png");
        main.Tasks.PoseShowDone(true);
        Capture(main, outDir, "main_tasks_show_done.png");
        main.Tasks.PoseShowDone(false);
        main.PoseSearch("flights"); // done a week ago: off the board, but search still finds it
        Capture(main, outDir, "main_tasks_search.png");
        main.PoseSearch("zzz no such task");
        Capture(main, outDir, "main_tasks_search_none.png");
        main.PoseSearch("");
        main.Navigate(MainPage.Kanban);
        Capture(main, outDir, "main_kanban.png");
        // The calendar: this month (a busy day folds into "+N more", a done task stays on its day), and next month.
        main.Navigate(MainPage.Calendar);
        Capture(main, outDir, "main_calendar.png");
        main.Calendar.PoseMonth(1);
        Capture(main, outDir, "main_calendar_next_month.png");
        main.Calendar.PoseMonth(0);
        main.PoseSearch("roofing");
        Capture(main, outDir, "main_calendar_search.png");
        main.PoseSearch("");
        main.Navigate(MainPage.Calendar, shell.Store.All.First(t => t.Title.StartsWith("Call Bob")).Id); // a task over the calendar
        Capture(main, outDir, "main_calendar_task.png");
        main.Navigate(MainPage.Calendar);
        main.Calendar.PoseNewOn(DateOnly.FromDateTime(DateTime.Now).AddDays(5)); // a double-click on a day: due then, 9am
        Capture(main, outDir, "main_calendar_new_task.png");
        main.PoseBack();
        // Notes: the newest open, a search, a new note, typing into it, then the delete prompt.
        main.Navigate(MainPage.Notes);
        Capture(main, outDir, "main_notes.png");
        main.PoseSearch("book");
        Capture(main, outDir, "main_notes_search.png");
        main.PoseSearch("");
        main.Notes.PoseSort(Remembar.Notes.NoteSort.Edited); // the one written in last jumps to the top
        Capture(main, outDir, "main_notes_sorted_edited.png");
        main.Notes.PoseSort(Remembar.Notes.NoteSort.Created);
        main.NewNote();
        Capture(main, outDir, "main_notes_new.png");
        main.Notes.PoseTyping("Things to ask at the 1:1", "- [ ] Whether the ARM64 build can ship by default\n- [ ] Time off in January");
        Capture(main, outDir, "main_notes_typed.png");
        main.Notes.PoseEdit(1, 6); // a line shows its markdown while it's edited
        Capture(main, outDir, "main_notes_editing.png");
        main.Notes.HandleEscape();
        main.Notes.PoseDelete();
        Capture(main, outDir, "main_notes_delete.png");
        main.Notes.HandleEscape();
        // Real keystrokes into a new note: its name, then Enter carries the checklist on, Tab nests, Enter on an empty item steps out and
        // then ends the list, and Ctrl+Z / Ctrl+Y undo and redo the last run of typing.
        main.NewNote();
        Dispatcher.UIThread.RunJobs();
        void Press(Avalonia.Input.Key key, Avalonia.Input.RawInputModifiers mods = Avalonia.Input.RawInputModifiers.None)
        {
            main.KeyPress(key, mods, Avalonia.Input.PhysicalKey.None, null);
            main.KeyRelease(key, mods, Avalonia.Input.PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs();
        }
        void Type(string text) { main.KeyTextInput(text); Dispatcher.UIThread.RunJobs(); }
        Type("Weekend"); // a new note starts at its name; Enter goes on to the words
        Press(Avalonia.Input.Key.Enter);
        Type("###");
        Type(" "); // "### " makes the line a heading, and the hashes go
        Type("Shopping");
        Press(Avalonia.Input.Key.Enter);
        Type("-");
        Type(" "); // "- " starts a list
        Type("milk");
        Press(Avalonia.Input.Key.Enter); // the next point
        Type("eggs");
        Press(Avalonia.Input.Key.Enter);
        Press(Avalonia.Input.Key.Tab); // nested under eggs
        Type("free range");
        Press(Avalonia.Input.Key.Enter);
        Press(Avalonia.Input.Key.Tab, Avalonia.Input.RawInputModifiers.Shift); // and back out
        Type("bread");
        Press(Avalonia.Input.Key.Enter);
        Press(Avalonia.Input.Key.Enter); // an empty point ends the list
        Type("[");
        Type("]");
        Type(" "); // "[] " makes a box to tick
        foreach (char c in "ring the **butcher**") Type(c.ToString()); // bold as the closing ** goes in
        Press(Avalonia.Input.Key.Enter);
        Type("1");
        Type(".");
        Type(" ");
        Type("pay at the till: https://example.com/hours");
        Capture(main, outDir, "main_notes_keyboard_editing.png");
        Press(Avalonia.Input.Key.Z, Avalonia.Input.RawInputModifiers.Control);
        Capture(main, outDir, "main_notes_keyboard_undo.png");
        Press(Avalonia.Input.Key.Y, Avalonia.Input.RawInputModifiers.Control);
        Press(Avalonia.Input.Key.Escape);
        Capture(main, outDir, "main_notes_keyboard.png");
        // Shift+Up across lines selects them; a copy is their markdown, markers and all.
        main.Notes.PoseEdit(6, 100);
        Press(Avalonia.Input.Key.Up, Avalonia.Input.RawInputModifiers.Shift);
        Press(Avalonia.Input.Key.Up, Avalonia.Input.RawInputModifiers.Shift);
        Capture(main, outDir, "main_notes_select_lines.png");
        File.WriteAllText(Path.Combine(outDir, "main_notes_select_lines.md"), main.Notes.PoseSelection());
        Press(Avalonia.Input.Key.Escape);
        // Ctrl+Backspace at the start of an item takes its bullet off, then joins it to the line above.
        main.Notes.PoseEdit(2, 2);
        Press(Avalonia.Input.Key.Back, Avalonia.Input.RawInputModifiers.Control);
        Press(Avalonia.Input.Key.Back, Avalonia.Input.RawInputModifiers.Control);
        Capture(main, outDir, "main_notes_ctrl_backspace.png");
        Press(Avalonia.Input.Key.Escape);
        // Meetings: one with minutes and actions, someone being added (suggested from earlier meetings), an action being
        // typed, an action open full view (linking back), a new meeting filled in, the delete prompt.
        string review = shell.Meetings.All.First(m => m.Title == "Design review").Id;
        main.Navigate(MainPage.Meetings);
        main.OpenMeeting(review);
        Capture(main, outDir, "main_meetings.png");
        main.Meetings.PoseTypingPerson("an");
        Capture(main, outDir, "main_meetings_suggest.png");
        main.Meetings.PoseTypingPerson("");
        main.Meetings.PoseTypingAction("Lee: send the budget next tue nudge mon");
        Capture(main, outDir, "main_meetings_action_typing.png");
        main.Meetings.PoseTypingAction("");
        main.OpenTask(shell.Store.All.First(t => t.Title.StartsWith("ARM64")).Id); // an action open: whose, follow-up, its meeting
        Capture(main, outDir, "main_meetings_task.png");
        main.PoseBack();
        main.NewMeeting();
        Capture(main, outDir, "main_meetings_new.png");
        main.Meetings.PoseTyping("Sprint retro", "## Went well\n- The ARM64 build\n## To change\n- Fewer meetings (noted, in a meeting)",
            ["Sam", "lee"], ["@me write up the retro tomorrow", "lee: share the retro board with Ana friday nudge thu", "Fix the flaky build"]);
        Capture(main, outDir, "main_meetings_typed.png");
        main.Meetings.PoseDelete();
        Capture(main, outDir, "main_meetings_delete.png");
        main.Meetings.HandleEscape();
        main.PoseSearch("planning");
        Capture(main, outDir, "main_meetings_search.png");
        main.PoseSearch("");
        // Whose: everyone's (chat heads, follow-ups, meetings), one person's (shared ones too), then back to yours; the
        // board follows.
        main.Navigate(MainPage.Tasks);
        main.Tasks.PoseWho(TaskViews.Everyone);
        Capture(main, outDir, "main_tasks_everyone.png");
        main.Tasks.PoseWho("Priya");
        Capture(main, outDir, "main_tasks_priya.png");
        main.Navigate(MainPage.Kanban);
        Capture(main, outDir, "main_kanban_priya.png");
        main.Navigate(MainPage.Tasks);
        main.Tasks.PoseWho(TaskViews.Mine);

        // Markdown notes on a task: as they read, a line being edited, then the markdown itself. Tall, to show them all.
        double height = main.Height;
        main.Height = 1250;
        main.Navigate(MainPage.Tasks, shell.Store.All.First(t => t.Title.StartsWith("Call Bob")).Id);
        Capture(main, outDir, "main_task_markdown.png");
        // A real click on a checkbox ticks it, saves at once, and the Activity says which.
        if (main.Editor!.PoseTickPoint(2, main) is { } tick)
        {
            main.MouseDown(tick, Avalonia.Input.MouseButton.Left);
            main.MouseUp(tick, Avalonia.Input.MouseButton.Left);
        }
        Capture(main, outDir, "main_task_markdown_ticked.png");
        // Drags with the mouse, forwards and backwards, within a line and across lines.
        void Drag(string name, int fromLine, int fromOffset, int toLine, int toOffset)
        {
            main.Editor!.PoseNotesEscape();
            if (main.Editor!.PoseLinePoint(fromLine, fromOffset, main) is not { } a || main.Editor!.PoseLinePoint(toLine, toOffset, main) is not { } b) return;
            main.MouseDown(a, Avalonia.Input.MouseButton.Left);
            for (int step = 1; step <= 6; step++)
            {
                main.MouseMove(a + (b - a) * (step / 6.0), Avalonia.Input.RawInputModifiers.LeftMouseButton);
                Dispatcher.UIThread.RunJobs();
            }
            main.MouseUp(b, Avalonia.Input.MouseButton.Left);
            Capture(main, outDir, name + ".png");
            File.WriteAllText(Path.Combine(outDir, name + ".md"), main.Editor!.PoseAnySelection());
        }
        Drag("drag_line_forward", 4, 4, 4, 12);
        Drag("drag_line_backward", 4, 12, 4, 4);
        Drag("drag_lines_forward", 2, 4, 4, 6);
        Drag("drag_lines_backward", 4, 6, 2, 4);
        // Backwards from the empty space below the notes, and from a list item's gutter, as a drag often starts.
        void DragFrom(string name, Point start, int toLine, int toOffset)
        {
            main.Editor!.PoseNotesEscape();
            if (main.Editor!.PoseLinePoint(toLine, toOffset, main) is not { } b) return;
            main.MouseDown(start, Avalonia.Input.MouseButton.Left);
            for (int step = 1; step <= 6; step++)
            {
                main.MouseMove(start + (b - start) * (step / 6.0), Avalonia.Input.RawInputModifiers.LeftMouseButton);
                Dispatcher.UIThread.RunJobs();
            }
            main.MouseUp(b, Avalonia.Input.MouseButton.Left);
            Capture(main, outDir, name + ".png");
            File.WriteAllText(Path.Combine(outDir, name + ".md"), main.Editor!.PoseAnySelection());
        }
        if (main.Editor!.PoseLinePoint(21, 400, main) is { } end) DragFrom("drag_from_below", end + new Point(0, 30), 9, 6);
        if (main.Editor!.PoseLinePoint(4, 0, main) is { } gutter) DragFrom("drag_from_gutter", gutter - new Point(30, 0), 2, 4);
        main.Editor!.PoseNotesEscape();
        // Select all, and the copy is the notes' markdown, exactly.
        string copied = main.Editor!.PoseSelectAllNotes();
        Capture(main, outDir, "main_task_markdown_select_all.png");
        File.WriteAllText(Path.Combine(outDir, "main_task_markdown_select_all.md"), copied);
        File.WriteAllText(Path.Combine(outDir, "main_task_markdown_notes.md"), shell.Store.All.First(t => t.Title.StartsWith("Call Bob")).Notes);
        main.Editor!.HandleEscape();
        main.Editor!.PoseNotesEdit(4, 12);
        Capture(main, outDir, "main_task_markdown_editing.png");
        main.Editor!.HandleEscape();
        // A real click on a link opens its popover (words and target); Enter saves new words, Ctrl+Z puts them back. A path
        // shows "Show in folder", and the focus starts in the target when the words are the address.
        string Notes() => shell.Store.All.First(t => t.Title.StartsWith("Call Bob")).Notes;
        void Click(Point at, Avalonia.Input.MouseButton button = Avalonia.Input.MouseButton.Left)
        {
            main.MouseDown(at, button);
            main.MouseUp(at, button);
            Dispatcher.UIThread.RunJobs();
        }
        if (main.Editor!.PoseLinePoint(1, 30, main) is { } github)
        {
            Click(github);
            Capture(main, outDir, "main_task_link_popover.png");
            main.Editor!.PoseLinkTyped("the releases page", null);
            Press(Avalonia.Input.Key.Enter);
            Capture(main, outDir, "main_task_link_edited.png");
            File.WriteAllText(Path.Combine(outDir, "main_task_link_edited.md"), Notes());
            Press(Avalonia.Input.Key.Z, Avalonia.Input.RawInputModifiers.Control);
            main.Editor!.FlushNotes(); // an undo saves after a pause, as typing does
            File.WriteAllText(Path.Combine(outDir, "main_task_link_undone.md"), Notes());
            main.Editor!.HandleEscape();
        }
        if (main.Editor!.PoseLinePoint(9, 12, main) is { } plan)
        {
            Click(plan);
            Capture(main, outDir, "main_task_link_popover_path.png");
            Press(Avalonia.Input.Key.Escape);
            Capture(main, outDir, "main_task_link_popover_closed.png");
            main.Editor!.HandleEscape();
        }
        main.Editor!.PoseNotesEdit(12, 3); // inside the table: it's edited as a whole
        Capture(main, outDir, "main_task_markdown_table.png");
        main.Editor!.HandleEscape();
        main.Editor!.PoseNotesSource();
        Capture(main, outDir, "main_task_markdown_source.png");
        main.Height = height;
        main.Navigate(MainPage.Tasks, shell.Store.All.First(t => t.Flags.Count > 1).Id);
        Capture(main, outDir, "main_task_flags.png");
        main.Editor!.PoseFlagDialog(edit: false, reason: "With seng until tomorrow 9am"); // the revisit follows the reason
        Capture(main, outDir, "main_task_flag_dialog.png");
        main.Editor!.Leave(); // closes the dialog
        main.Editor!.PoseReminders();
        Capture(main, outDir, "main_task_reminders_dialog.png");
        main.Editor!.Leave();
        // Claude sessions on a task: one running, one gone from this PC; then the picker, all of it and filtered.
        main.Navigate(MainPage.Tasks, shell.Store.All.First(t => t.Sessions.Count > 0).Id);
        Capture(main, outDir, "main_task_sessions.png");
        main.Editor!.PoseLinkPicker();
        Capture(main, outDir, "main_task_link_picker.png");
        main.Editor!.Leave();
        main.Editor!.PoseLinkPicker("perch");
        Capture(main, outDir, "main_task_link_picker_filtered.png");
        main.Editor!.Leave();
        main.Editor!.PoseStartSession();
        Capture(main, outDir, "main_task_start_session.png");
        main.Editor!.Leave();
        main.Editor!.PoseLaunchProblem();
        Capture(main, outDir, "main_task_launch_problem.png");
        main.Editor!.Leave();
        main.Editor!.PoseJump();
        Capture(main, outDir, "main_task_jump.png");
        main.Navigate(MainPage.Tasks, shell.Store.All.First(t => t.Flags.Count > 1).Id);
        main.Editor!.PosePendingTitle("Get the roofing quote signed and filed"); // ✓ / ✗ under the title
        Capture(main, outDir, "main_task_pending_title.png");
        main.Navigate(MainPage.Kanban); // leaving with it unsaved asks first
        Capture(main, outDir, "main_task_unsaved_prompt.png");
        main.Editor!.Leave(); // "Keep editing"
        main.Editor!.PosePendingTitle("Get the roofing quote signed");
        main.Navigate(MainPage.Tasks, shell.Store.All.First(t => t.DueTime is not null && !t.Completed).Id);
        Capture(main, outDir, "main_task_timed.png");
        main.Navigate(MainPage.Tasks, shell.Store.All.First(t => t.Title.StartsWith("Renew")).Id);
        Capture(main, outDir, "main_task_custom_reminders.png");
        main.PoseBack(); // back and forward both lit
        Capture(main, outDir, "main_task_back.png");
        main.NewTask();
        Capture(main, outDir, "main_task_new.png");
        main.Navigate(MainPage.Settings);
        Capture(main, outDir, "main_settings.png");
        // A short window and a real wheel event: proves Settings scrolls (it once didn't).
        main.Height = 420;
        Capture(main, outDir, "main_settings_short.png");
        main.MouseWheel(new Point(600, 250), new Vector(0, -8));
        Capture(main, outDir, "main_settings_scrolled.png");
        // The calendar squeezed: fewer chips a day, more of them folded into "+N more".
        main.Navigate(MainPage.Calendar);
        Capture(main, outDir, "main_calendar_short.png");
        main.Close();

        // Settings → About's updater, tall enough to show the card: found, running, and an x64 copy on ARM64 with a
        // local test feed and a failed check.
        var about = new MainWindow(shell) { Height = 1900 };
        about.Show();
        shell.FakeUpdates.Pose(pending: "0.2.0", checkedAt: DateTime.Today.AddHours(10).AddMinutes(42));
        about.Navigate(MainPage.Settings);
        Capture(about, outDir, "main_settings_update_ready.png");
        shell.FakeUpdates.Pose(progress: new UpdateProgress("Downloading 0.2.0…", 42));
        Capture(about, outDir, "main_settings_updating.png");
        shell.FakeUpdates.Pose(status: "Couldn't check for updates: No such host is known.", canSwitch: true,
            feedWarning: @"Updates come from C:\dev\remembar\releases (REMEMBAR_UPDATE_SOURCE), not GitHub",
            identity: "Windows x64 (emulated on ARM64) · win channel");
        Capture(about, outDir, "main_settings_update_arm64.png");
        about.Close();
        shell.FakeUpdates.Pose();

        // The strip (both edges) and the start-up summary card
        var settingsNow = shell.Settings;
        BucketCounts counts = TodoBuckets.Count(shell.Store.All, DateTime.Now, settingsNow.DefaultReminderMinutes, settingsNow.AllDayReminderTime);
        var strip = new StripWindow();
        strip.SetCounts(counts);
        strip.Show();
        Capture(strip, outDir, "strip_right.png");
        strip.SetEdge(Remembar.Strip.StripEdge.Left);
        Capture(strip, outDir, "strip_left.png");
        strip.SetEdge(Remembar.Strip.StripEdge.Top);
        Capture(strip, outDir, "strip_top.png");
        strip.SetEdge(Remembar.Strip.StripEdge.Bottom);
        Capture(strip, outDir, "strip_bottom.png");
        strip.SetEdge(Remembar.Strip.StripEdge.Right);
        strip.SetCounts(new BucketCounts(0, 0, 3));
        Capture(strip, outDir, "strip_nothing_pressing.png");
        strip.Close();

        // The drag preview on a 600×400 screen: the edge line along the whole edge, and the outline where the strip will
        // land, flat on the top edge and upright on the right.
        var ghostScreen = new Remembar.Strip.ScreenInfo(new(0, 0, 600, 400), new(0, 0, 600, 400), 1.0, true);
        var ghost = new StripGhost();
        int flatLong = (int)StripWindow.LongDip(Remembar.Strip.StripEdge.Top), depth = (int)StripWindow.ShortDip;
        ghost.Place(Remembar.Strip.StripLayout.EdgeBand(ghostScreen, Remembar.Strip.StripEdge.Top, depth),
            new Remembar.Strip.ScreenRect(150, 0, flatLong, depth), 1.0, Remembar.Strip.StripEdge.Top);
        ghost.Show();
        Capture(ghost, outDir, "strip_ghost_top.png");
        int uprightLong = (int)StripWindow.LongDip(Remembar.Strip.StripEdge.Right);
        ghost.Place(Remembar.Strip.StripLayout.EdgeBand(ghostScreen, Remembar.Strip.StripEdge.Right, depth),
            new Remembar.Strip.ScreenRect(600 - depth, 100, depth, uprightLong), 1.0, Remembar.Strip.StripEdge.Right);
        Capture(ghost, outDir, "strip_ghost_right.png");
        ghost.Close();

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
        empty.Navigate(MainPage.Tasks);
        empty.Show();
        Capture(empty, outDir, "main_tasks_empty.png");
        shell.Notes.DeleteWhere(_ => true);
        empty.Navigate(MainPage.Notes);
        Capture(empty, outDir, "main_notes_empty.png");
        foreach (var m in shell.Meetings.All.ToList()) shell.Meetings.Delete(m.Id);
        empty.Navigate(MainPage.Meetings);
        Capture(empty, outDir, "main_meetings_empty.png");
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
        store.Update(bob.Id, t => t.Notes = BobNotes);
        TodoItem quote = store.Add("Get the roofing quote signed", today.AddDays(6));
        store.SetStage(quote.Id, TaskStage.Doing);
        store.Update(quote.Id, t => t.Notes = "- [x] Get three quotes\n- [ ] Check the council permit\n- [ ] Sign and send it back");
        store.AddFlag(quote.Id, FlagKind.WaitingOn, "Dave at Roofline", today);
        store.AddFlag(quote.Id, FlagKind.Blocker, "Need the council permit number first", today.AddDays(2), new TimeOnly(14, 0));
        TodoItem slides = store.Add("Draft the quarterly review slides", today.AddDays(1), new TimeOnly(10, 0));
        store.SetStage(slides.Id, TaskStage.Doing);
        store.Add("Book dentist", today.AddDays(9));
        TodoItem notes = store.Add("Read the Avalonia 12 migration notes");
        store.Update(notes.Id, t => t.Notes = "Especially the WindowDecorations rename");
        TodoItem strip = store.Add("Strip snap preview flickers on the top edge", today.AddDays(3));
        store.SetStage(strip.Id, TaskStage.Doing);
        store.LinkSession(strip.Id, FakeSessions.Sessions[0].ToLink());
        store.LinkSession(strip.Id, FakeSessions.Sessions[3].ToLink()); // stopped: it can be resumed
        store.LinkSession(strip.Id, new SessionLink { SessionId = "99999999-0000-4000-8000-000000000000", Cwd = @"C:\work\remembar", Title = "First go at the ghost window" });
        store.Update(strip.Id, t => t.Sessions[^1].LinkedUtc = DateTime.UtcNow.AddDays(-20)); // long gone, not "starting"
        foreach (string done in (string[])["Water the plants", "Pay the power bill", "Reply to Sam"])
            store.SetCompleted(store.Add(done).Id, true);
        // A busy day, for the calendar's "+N more", and a done task with a date, struck through on its day.
        DateOnly busy = today.AddDays(today.Day <= 20 ? 4 : -4);
        store.Add("Pick up dry cleaning", busy);
        store.Add("Team lunch", busy, new TimeOnly(12, 30));
        store.Add("Pay the water bill", busy);
        store.Add("Send the board pack", busy, new TimeOnly(17, 0));
        store.Add("Ring the council about the permit", busy, new TimeOnly(9, 15));
        store.SetCompleted(store.Add("Return the library books", today.AddDays(-2)).Id, true);
        // An old one: done a week ago, so it's off the board's Done column but still found by search.
        TodoItem old = store.Add("Book flights to Wellington");
        store.Update(old.Id, t => { t.Completed = true; t.Stage = TaskStage.Done; t.CompletedUtc = DateTime.UtcNow.AddDays(-7); });
        return store;
    }

    // A task's notes using most of what the editor shows: headings, a nested checklist, links to a page, a file and a share,
    // a quote, a table, code, a rule and a numbered list.
    private const string BobNotes = """
        ## Before the call
        - [x] Check the **0.2 milestone** on [GitHub](https://github.com/ArcticGizmo/remembar/releases)
        - [ ] Confirm the date and who writes the notes
          - [x] Draft the changelog
          - [ ] Ask Sam about the *ARM64* build
        - [ ] Send the agenda

        > Bob prefers mornings. Keep it to twenty minutes.

        Plan: C:\work\remembar\docs\plan.md and the sign-off sheet <\\fileserver\shared\Release checklist.xlsx>

        | Build | Status |
        |---|:-:|
        | x64 | ~~blocked~~ ready |
        | ARM64 | `pending` |

        ```powershell
        .\publish.bat 0.2.0 arm64
        ```
        ---
        1. Tag `v0.2.0`
        2. Watch the *release* workflow
        """;

    // Three notes written over the last few days, newest first in the list.
    private static Remembar.Notes.NoteStore SampleNotes()
    {
        var notes = Remembar.Notes.NoteStore.Load();
        (string? Name, string Text, TimeSpan Ago, TimeSpan EditedAgo)[] samples =
        [
            (null, "A book for Sam (the new Le Guin?), seeds for Mum, something for the office secret santa", TimeSpan.FromDays(6), TimeSpan.FromDays(6)), // from before names
            ("Strip ideas", "A quiet mode for meetings. Maybe a count of notes too, or is that one bar too many?", TimeSpan.FromDays(1), TimeSpan.FromDays(1)),
            ("Podcast Dave mentioned", "The one about the **history of maps**: https://example.com/maps-podcast\n- [x] Find the first episode\n- [ ] Ask Dave which app he uses", TimeSpan.FromDays(3), TimeSpan.FromHours(2)),
        ];
        foreach ((string? name, string text, TimeSpan ago, TimeSpan editedAgo) in samples)
        {
            Remembar.Notes.Note n = notes.Add(name, text);
            n.CreatedUtc = DateTime.UtcNow - ago; // render only: spread them out in time
            n.UpdatedUtc = DateTime.UtcNow - editedAgo;
        }
        return notes;
    }

    // Meetings around today: one past with minutes and actions (one waiting on someone, one done), one today, one coming.
    private static void SampleMeetings(Remembar.Meetings.MeetingStore meetings, TodoStore store)
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        var review = meetings.Add("Design review", today.AddDays(-2), new TimeOnly(10, 0));
        meetings.Update(review.Id, m =>
        {
            m.Attendees.AddRange(["Sam", "Priya", "Lee"]);
            m.Notes = "## Decided\n- The strip keeps its **+** at the end\n- Meetings get their own tab\n## Open\n- [ ] Does the calendar need a week view?";
        });
        // Mine; Priya's, overdue; Lee's, due a nudge; Sam's, done.
        store.Add("Send Sam the updated mockups", today.AddDays(1), meetingId: review.Id);
        store.Add("ARM64 start-up numbers", today.AddDays(-1), owners: ["Priya"], meetingId: review.Id, followUpDate: today.AddDays(1));
        store.Add("Check the strip on a second monitor", today.AddDays(4), owners: ["Lee"], meetingId: review.Id, followUpDate: today);
        TodoItem room = store.Add("Book the room for next time", today.AddDays(-1), owners: ["Sam"], meetingId: review.Id);
        store.SetCompleted(room.Id, true);

        var oneOnOne = meetings.Add("1:1 with Priya", today, new TimeOnly(14, 30));
        meetings.AddAttendee(oneOnOne.Id, "Priya");
        store.Add("Agenda for Thursday", today.AddDays(2), owners: ["Priya"], meetingId: oneOnOne.Id);
        store.Add("Pair on the release notes", today.AddDays(3), owners: ["Me", "Priya", "Sam", "Lee"], meetingId: oneOnOne.Id);
        var planning = meetings.Add("Quarterly planning", today.AddDays(4));
        meetings.Update(planning.Id, m => m.Attendees.AddRange(["Sam", "Priya", "Lee", "Ana", "Bo"]));
    }

    /// <summary>The app as the windows see it, minus everything that would touch the OS.</summary>
    private sealed class RenderShell(TodoStore store, Remembar.Notes.NoteStore notes, Remembar.Meetings.MeetingStore meetings) : IAppShell
    {
        public TodoStore Store { get; } = store;
        public Remembar.Notes.NoteStore Notes { get; } = notes;
        public Remembar.Meetings.MeetingStore Meetings { get; } = meetings;
        public AppSettings Settings { get; } = new()
        {
            ClaudeConfigDirs = [@"C:\Users\you\.claude-envs\envs\work", @"C:\Users\you\.claude-envs\envs\personal"],
            ClaudeConfigLabels = [new Remembar.Claude.ConfigDirLabel { Path = @"C:\Users\you\.claude-envs\envs\work", Label = "Work" }],
        };
        public IStartupManager Startup { get; } = new NoStartup();
        public string DataFolder => StateDirectory.Path;
        public FakeUpdater FakeUpdates { get; } = new();
        public IUpdater Updates => FakeUpdates;
        public IClaudeSessions Sessions { get; } = new FakeSessions();
        public ILinkOpener Links { get; } = new NoLinks();

        // Two accounts besides the primary, one named, and perch installed with one more to import. Made-up paths: the
        // render never looks at the real ~/.claude.
        private const string Home = @"C:\Users\you";
        public Remembar.Claude.ClaudeConfigSet ClaudeConfigs() =>
            Remembar.Claude.ClaudeConfigSet.Build(null, Home, Settings.ClaudeConfigDirs, p => p, Settings.ClaudeConfigLabels);
        public Remembar.Claude.PerchClaudeConfig? Perch() => new()
        {
            ConfigDirs = [Home + @"\.claude-envs\envs\client"],
            Labels = [new Remembar.Claude.ConfigDirLabel { Path = Home + @"\.claude-envs\envs\client", Label = "Client" }],
        };
        public event Action? SettingsChanged;
        public void SaveSettings() => SettingsChanged?.Invoke();
        public bool TrySetHotkey(HotkeyChord chord) { Settings.QuickAddHotkey = chord; return true; }
        public void SuspendHotkey() { }
        public void ResumeHotkey() { }
        public void ShowPalette() { }
        public void OpenWindow(MainPage page, string? itemId = null) { }
        public void OpenNewNote() { }
        public void ItemGone(string id) { }
        public void Exit() { }
    }

    /// <summary>Made-up Claude sessions across three accounts, relative to now.</summary>
    private sealed class FakeSessions : IClaudeSessions
    {
        private static readonly Remembar.Claude.ClaudeConfigDir Primary = new(@"C:\Users\you\.claude", @"C:\Users\you\.claude", true);
        private static readonly Remembar.Claude.ClaudeConfigDir Work = new(@"C:\Users\you\.claude-envs\envs\work", @"C:\Users\you\.claude-envs\envs\work", false, "Work");
        private static readonly Remembar.Claude.ClaudeConfigDir Personal = new(@"C:\Users\you\.claude-envs\envs\personal", @"C:\Users\you\.claude-envs\envs\personal", false);

        private static Remembar.Claude.ClaudeSessionInfo S(string id, string cwd, string? title, Remembar.Claude.ClaudeConfigDir? dir, bool running, TimeSpan ago) =>
            new(id, cwd, title, dir, running, running ? 4100 : null, running ? 1_765_000_000_000 : null, DateTime.UtcNow - ago, null);

        public static readonly IReadOnlyList<Remembar.Claude.ClaudeSessionInfo> Sessions =
        [
            S("aaaaaaaa-1111-4111-8111-111111111111", @"C:\work\remembar", "Strip snap preview", Work, true, TimeSpan.FromMinutes(2)),
            S("bbbbbbbb-2222-4222-8222-222222222222", @"C:\work\perch", "Perch sidebar counts", Personal, true, TimeSpan.FromMinutes(20)),
            S("cccccccc-3333-4333-8333-333333333333", @"C:\work\hypertree", null, Primary, false, TimeSpan.FromHours(3)),
            S("dddddddd-4444-4444-8444-444444444444", @"C:\work\perch", "Release notes for 0.7", Personal, false, TimeSpan.FromDays(1)),
            S("eeeeeeee-5555-4555-8555-555555555555", @"C:\work\slides", "Quarterly review deck", null, false, TimeSpan.FromDays(5)),
        ];

        public bool SeveralAccounts => true;
        public Remembar.Claude.ClaudeConfigSet Accounts() => Remembar.Claude.ClaudeConfigSet.Build(null, @"C:\Users\you",
            [Work.Root, Personal.Root], p => p, [new Remembar.Claude.ConfigDirLabel { Path = Work.Root, Label = "Work" }]);
        public Task<IReadOnlyList<(string Folder, Remembar.Claude.ClaudeConfigDir? Account)>> RecentFoldersAsync(string taskId) =>
            Task.FromResult(Remembar.Claude.SessionText.RecentFolders(Sessions, (Store?.Get(taskId)?.Sessions ?? []).Select(s => s.Cwd)));
        public LaunchResult Resume(LinkedSession session) => new(Remembar.Platform.LaunchOutcome.Started, "");
        public bool PerchInstalled => true;
        public Task<string?> OpenInPerchAsync(LinkedSession session, Remembar.Claude.PerchTarget target) =>
            Task.FromResult<string?>(Remembar.Claude.PerchProtocol.Note(new(true, "", Remembar.Claude.PerchAction.Focused)));
        public LaunchResult Start(string taskId, string folder, Remembar.Claude.ClaudeConfigDir? account, string? prompt) =>
            new(Remembar.Platform.LaunchOutcome.Started, "");
        public Task<IReadOnlyList<Remembar.Claude.ClaudeSessionInfo>> ListAsync() => Task.FromResult(Sessions);
        public Remembar.Claude.SessionLookup Find(SessionLink link) => new(Sessions.FirstOrDefault(s => s.SessionId == link.SessionId));

        public Task<IReadOnlyList<LinkedSession>> ResolveAsync(string taskId) => Task.FromResult<IReadOnlyList<LinkedSession>>(
            (Store?.Get(taskId)?.Sessions ?? []).Select(l => new LinkedSession(l, Find(l).Session)).ToList());

        public TodoStore? Store { get; set; }
    }

    /// <summary>An updater that does nothing but hold the state it's posed in.</summary>
    private sealed class FakeUpdater : IUpdater
    {
        public string Identity { get; private set; } = "Windows x64 · not installed (dev build)";
        public string? FeedWarning { get; private set; }
        public bool CanCheck => true;
        public bool SelfUpdates => true;
        public string? PendingVersion { get; private set; }
        public UpdateProgress? Progress { get; private set; }
        public string? Status { get; private set; }
        public DateTime? LastCheckedLocal { get; private set; }
        public bool CanSwitchToNative { get; private set; }
        public string OwnershipNote => "Remembar looks for new versions every hour and tells you when one is ready.";
        public event Action? Changed;
        public void Check(bool notify) { }
        public void UpdateNow() { }
        public void SwitchToNative() { }

        public void Pose(string? pending = null, UpdateProgress? progress = null, string? status = null, DateTime? checkedAt = null,
            bool canSwitch = false, string? feedWarning = null, string identity = "Windows x64 · not installed (dev build)")
        {
            (PendingVersion, Progress, Status, LastCheckedLocal, CanSwitchToNative, FeedWarning, Identity) =
                (pending, progress, status, checkedAt, canSwitch, feedWarning, identity);
            Changed?.Invoke();
        }
    }

    /// <summary>Opens nothing: a render never starts a browser or Explorer.</summary>
    private sealed class NoLinks : ILinkOpener
    {
        public OpenOutcome Open(string target) => OpenOutcome.Opened;
        public OpenOutcome OpenInNewWindow(string target) => OpenOutcome.Opened;
        public OpenOutcome Reveal(string target) => OpenOutcome.Revealed;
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
