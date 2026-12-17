# Remembar plan

Remembar (remember + persistent bar) is a small Windows tray app for personal tasks and reminders. (The UI says "task"; the code's model is
still `TodoItem`/`TodoStore`, a name worth keeping stable now that `todos.json` exists on disk.)
You add an item in plain English ("send invoice friday", "call Bob tomorrow 3pm"), it reminds you before
the item falls due, and a narrow always-on strip shows how much is outstanding. It's built in the same
family and on the same foundations as perch, hypertree and sprig: .NET 10, Avalonia 12, Velopack, x64 and ARM64.

## Decisions

- **Remembar is its own app and its own source of truth.** It is not perch's Todo feature and doesn't share
  its model or file. When perch integrates (M6), it reads and writes remembar's items *through remembar*
  (the sprig pattern), never by opening remembar's file.
- **Windows only.** There's no Mac head. Win32 still sits behind `Remembar.Core` interfaces, as in perch and
  hypertree, so the Core stays testable and the app code stays clean.
- **Local only.** There's no sync. Items have stable ids and an `UpdatedUtc`, so sync could be added later
  without migrating the data.
- **Reminders fire only while remembar is running.** It runs at login by default. There are no
  OS-scheduled toasts, which would have to be cancelled on every edit.

## Model

`TodoItem` (`Remembar.Core/Todos`), stored in `%APPDATA%\Remembar\todos.json`. The `REMEMBAR_STATE_DIR`
environment variable relocates that folder.

| Field | Meaning |
|---|---|
| `Id` | Stable 32-hex id |
| `Title`, `Notes` | What the user wrote (with the parsed date phrase removed from the title) |
| `DueDate` | Local calendar date, or null for "no due date" |
| `DueTime` | Local wall-clock time; null with a `DueDate` means **all day** |
| `ReminderMinutes` | Minutes before the due point to remind. Null means use the default (`[1440]`, 24 h); an empty list means never remind |
| `SnoozedUntilUtc` | A one-off reminder set from a toast's Snooze |
| `FiredReminders` | Keys of reminders already shown, so a restart doesn't repeat one |
| `Stage` | To do / Doing / Done; one fact with `Completed` (change both through `TodoStore.SetStage`/`SetCompleted`) |
| `Flags` | Markers (Waiting on, Blocker, Question, Other), each with a reason and an optional revisit reminder |
| `Sessions` | Linked Claude Code sessions (`SessionLink`: id, folder, account, title); see `docs/claude-sessions-plan.md` |
| `History` | Every change, recorded by the store (`TaskEvent`, shown as Activity) |
| `Completed`, `CompletedUtc`, `CreatedUtc`, `UpdatedUtc` | Bookkeeping |

- **Due dates are wall-clock local, not UTC.** An item due "Friday" stays on Friday if you change time
  zone, and all-day items never shift across a DST boundary.
- **The due point.** A timed item's due point is its time. An all-day item's due point is the
  *all-day reminder time* (a setting, default 09:00) on its date. "24 h before" an all-day item due
  Friday therefore fires on Thursday at 09:00, which matches Google Calendar's all-day reminders.
- **Reminder keys include the due point** (`2026-12-12T09:00|1440`). Moving the due date automatically
  re-arms its reminders, with no reset logic.

## Buckets: what the strip counts

Every outstanding item falls into exactly one bucket.

- **Overdue:** a timed item past its time, or an all-day item whose date has passed (an all-day item due
  today isn't overdue until tomorrow).
- **Upcoming:** due today, or inside its own reminder lead (with the 24 h default, "due within a day").
- **Other:** everything else, including items with no due date.

## Notifications

- **Startup digest.** When the tray starts, it builds one summary toast: "2 overdue · 3 due today
  · 1 coming up", followed by the first few titles. Reminders that came due while remembar wasn't running
  are folded into the digest and marked shown; they don't fire individually. Clicking the digest opens the
  palette. The floating strip (M3) also shows the digest as a dismissable card beside itself.
- **Live reminders.** While running, a one-shot timer is set for the next un-fired reminder. It is
  re-armed whenever the store changes, and capped at a few minutes so sleep and clock changes self-correct.
  Each reminder toast offers **Done**, **Snooze** (10 min / 1 h / tomorrow morning) and **Open**. It is
  tagged with the item id, so completing the item elsewhere removes the toast.

## Natural-language dates (`Remembar.Core/Parsing/DueParser`)

The parser is hand-rolled and English only. It is pure (`Parse(text, nowLocal, culture)`) and covered by a
large test table. It finds the longest date/time phrase anywhere in the text (on a tie, the one nearest the
end) and also removes a connector before it ("on", "at", "by", "due"). The rest becomes the title, with any
leading "remind me (to)" removed. The palette shows the parse as a live chip, and the chip can be
overridden before saving.

- **Days:**
  - today, tonight, tomorrow (tmrw/tmr), the day after tomorrow
  - weekday names (mon … sunday), this/next <weekday>
  - weekend / this weekend / next weekend
  - next week / month / year
  - end of day / eod / cob, end of week / eow, end of month / eom
- **Relative:**
  - in N minutes / hours (gives a time)
  - in N days / weeks / months / years (gives an all-day date)
  - "in an hour", "in half an hour", "in a couple of days", "2 hours from now", compact `in 2h` / `in 30m`
- **Absolute:**
  - `2026-12-14`
  - numeric `14/12`, `14/12/26`, `14/12/2026`. **Day/month order follows the Windows locale.**
  - dec 14, december 14th, 14 dec, the 14th of december, each with an optional year
  - "the 14th"
- **Times:**
  - 3pm, 3 pm, 3:30pm, 15:00, at 3 (1–7 means pm, 8–11 means am)
  - noon/midday, midnight (23:59), lunch
  - morning (09:00), afternoon (14:00), evening (18:00), tonight (20:00)
- **Rules:**
  - A time on its own means today, or tomorrow if that time has already passed.
  - A date without a year that has already passed means next year.
  - A bare weekday means its next occurrence, which can be today.
  - "next <weekday>" means that day in next week (weeks start on Monday).
  - A date without a time is all day.

## Surfaces

- **Tray:** left-click opens the palette. The menu has: Quick add, Open Remembar, Show today's summary,
  Show strip, Settings…, Check for updates…, Exit.
- **Quick-add palette (`Alt+Shift+R`, rebindable):** a borderless, topmost window centred on the
  active monitor.
  - **Input:** one text box with the live due-date chip; Enter adds the item.
  - **List:** outstanding items grouped Overdue / Upcoming / Other. Arrow keys move through it; Ctrl+Enter
    or Space marks an item done; Delete removes it.
  - **Dismissal:** Esc or clicking away dismisses the palette.
  - "Open remembar" opens the full window.
- **The window (M2, since reshaped):** one per virtual desktop. An ochre-style title bar: back/forward, the
  mark, the **Tasks**, **Kanban**, **Calendar** and **Notes** tabs, search (Ctrl+F), "+ New task" (Ctrl+N; "+ New
  note" on Notes) and the gear for Settings (Ctrl+,).
  - **Tasks:** an add box over the list (Overdue / Coming up / Later); "Show completed" (off by default) adds
    the completed tasks underneath. Clicking a task opens it **full view**: title, one due-date input (type
    it or pick it), the reminders in force as rows (editing makes them the task's own; "Reset to my
    defaults"), notes, Mark done/Reopen and Delete. "New task" opens a blank one, created on "Create task".
    The editor has since gained a status dropdown, flags, linked Claude sessions and an Activity history.
  - **Calendar:** a month grid (weeks start on the culture's first day) with each task on its due date as a chip,
    edged in its bucket's colour (In progress in blue), a timed one leading with its time. As many as fit, then
    "+N more" beside the day's number. Today's square is faintly tinted. Arrows or Page Up/Down change month; "Today" comes
    back. Done tasks stay on their day, struck through, after the open ones. Clicking one opens it over the calendar; double-clicking a day starts a new
    task due that day at 9am. Undated tasks don't appear. Search filters it.
  - **Notes:** free text apart from the tasks (`notes.json`). The list on the left, most recently written first, each
    as its first line and a glimpse of the rest; the open note on the right, saved as you type. A new note is a draft
    until something's typed; a note left blank goes. Deleting one with words in it asks first. Search filters it.
  - **Settings:** quick-add shortcut, reminders (defaults, "Your day starts at"), strip, start-up, appearance,
    Claude (accounts, where a resume opens) and About (build, updates).
- **Strip (M3):** a slim bar on any screen edge, upright on the left and right, flat on the top and bottom:
  - A **note with a pencil** first (it opens Notes with a new note), then a divider.
  - **Overdue** (alarm clock, danger colour), **coming up** (calendar, warning), **later** (inbox, muted),
    then a +.
  - **Click** opens the Tasks window. The **+** opens quick add, centred like the shortcut. **Right-click**
    opens a menu.
  - **Drag** moves it; it snaps to the nearest edge of the monitor it's dropped on. Its placement is an edge,
    an end and a DIP offset, plus the monitor's bounds (perch's `PlacementMath` approach).
  - It hides when a full-screen app is in front and never reserves screen space.
- **Theming:** `ArcticGizmo.Avalonia.Palette`, with every surface painted with its tokens.

## Shape

```
remembar.slnx
src/Remembar.Core              net10.0: model, store, settings, parser, buckets, planner, digest, platform interfaces
src/Remembar.Platform.Windows  net10.0-windows: global hotkey, run-at-login, foreground activation, full-screen detection
src/Remembar.App               net10.0-windows10.0.19041.0, exe "remembar": tray, palette, windows, toasts, Velopack
src/Remembar.Cli               NativeAOT "remembar.com": add / list / done / snooze / open / watch --json / link / unlink
tests/Remembar.Tests           xUnit over Core and the CLI
```

## Milestones

- **M1 Foundations:** built (as of 2026-12-11).
   - Core: model, store, settings, parser, buckets, reminder planner, digest. All unit-tested.
   - App: single instance, Velopack bootstrap, tray, theming, toasts with Done/Snooze/Open, startup digest,
     live reminders, run at login on first launch, the palette, and the `Alt+Shift+R` hotkey.
   - `remembar render <dir>` draws the palette headless to PNGs, so UI is checked without a display.
   - Installable local builds: `publish.bat [version] [x64|arm64]` (Velopack Setup.exe per architecture).
- **M2 Full window and settings:** built (2026-12-11). One main window per virtual desktop; a cog in the
   sidebar and the palette footer, and "Settings…" in the tray menu, open Settings.
   - the editor with per-item reminders, and completed history
   - the settings page, including hotkey rebinding and default reminders
- **M3 Strip:** built (2026-12-11). the three-counter edge strip, the digest card, full-screen hiding, and placement.
- **M4 Kanban:** built (2026-12-11).
   - **Board:** To do / Doing / Done columns, with due dates on the cards. The columns are fixed for now and
     may become editable later.
   - **Done is completed:** `TodoItem.Stage` and `Completed` are kept in step by the store. The UI says "done"
     throughout.
   - **The Done column** shows the last 2 days, newest first, so a slip can be dragged back. Older done tasks
     leave the board but stay findable by **search** (title bar, Ctrl+F: title, notes, flag reasons).
   - **Flags** (since 2026-12-11, replacing the single "Waiting on…"): markers, not columns. A task carries any
     number, each a kind (Waiting on, Blocker, Question, Other), a reason, since when, and an optional revisit date
     typed like a due date. A revisit reminder fires then, with "Revisit later" (+`FollowUpDays`, default 2) and
     "Clear flag". The start-up summary counts revisits due. Done clears them.
   - **The Tasks list and quick add** show a Doing group first. The strip is unchanged.
- **M5 CLI and distribution:**
   - **CLI:** built (2026-12-11). `remembar.com` with `add` / `list` / `done` / `snooze` / `open` / `watch --json`.
     The CLI talks to the tray over a named pipe (`Core/Ipc`, per session, current user only) and the tray stays the
     single writer: it parses `add` like quick add and resolves a task (id, id prefix, or title words) itself.
     - **`watch --json`:** every line is a whole snapshot (`{"type":"snapshot","schema":1,"counts":…,"tasks":[…]}`),
       sent first and then whenever anything a consumer could show changes, including a bucket moving with the clock
       (the tray publishes on every store change and reminder tick, and skips repeats). A task list is small, so a
       consumer replaces what it had and never diffs. While the tray is away a `{"type":"tray","running":false}` line
       says so once, and watch keeps retrying, so perch's long-lived child survives a tray restart.
     - **Exit codes:** 0 ok, 1 no tray, 2 no such task or several, 3 bad usage, 4 failed. With `--json` the reply
       goes to stdout either way.
     - **PATH:** Velopack's install/update hooks put the install dir on the per-user PATH (hypertree's
       `PathInstaller`, raw registry value so `%VARS%` survive); uninstall takes it out.
   - **Release:** built. `publish.bat [version] [x64|arm64]`, then `release.yml` with an x64 leg on the `win`
     channel and an ARM64 leg on the `win-arm64` channel (on `windows-11-arm`). Also `ci.yml`, an
     `install.ps1` one-liner with SHA256SUMS, the portable zip, and the per-user PATH entry.
   - **In-app updater:** built (2026-12-11), perch's port. Checks at start-up and hourly against the GitHub
     releases; "Check for updates…" in the tray (it reads "Update to X" once one is found); Settings → About shows
     the build (architecture, install type, channel), the found version with Update now, progress while it runs,
     and, for an x64 install on ARM64, "Switch to the ARM64 build". A found version is remembered
     (`PendingUpdateVersion`) so it isn't announced twice. The portable zip is told, never rewritten; a dev build
     doesn't check. `REMEMBAR_UPDATE_SOURCE=<releases folder>` points it at a local feed for testing.
   - **v0.1.0 released** (2026-12-13): both architectures, NativeAOT `remembar.com` linked by `release.yml`.
- **Claude sessions on a task:** built (2026-12-13), between M5 and M6; the plan and its record are
  `docs/claude-sessions-plan.md`. Link Claude Code sessions to a task (picker or `remembar link`), see which are
  running, resume or start one in Windows Terminal under the right account, and, with perch 0.6.27+, jump to a
  running one or open it in a perch window. Settings → Claude names the accounts (or imports perch's).
- **Calendar and Notes:** built (2026-12-13), between M5 and M6. A Calendar tab (a month of tasks on their due
  dates) and a Notes tab (free-text notes, apart from the tasks), with a note button at the strip's start.
- **Markdown notes:** built (2026-12-14), between M5 and M6. Task notes and the Notes tab are markdown, edited as rich
  text (`MarkdownEditor` over `RichLine`, Tiptap-style): no markers show while editing, `### `/`- `/`1. `/`[] ` reshape
  a line as typed, Enter/Tab/Shift+Tab drive lists, and checkboxes tick with a click (the Activity says which; the list and board show the count), links to web pages, files and folders
  open (`ILinkOpener`; programs are shown in their folder, never run), pasted or dropped files become links, and a
  button shows the raw markdown. Task notes now save as you type, a run of typing folding into one Activity entry.
  Built in-house rather than on a web editor or a markdown package (2026-12-14): a WebView would escape the headless
  renders and sit over the in-window dialogs, and the Avalonia options were paid or not ready.
- **Meetings, and notes kept in order:** built (2026-12-15), between M5 and M6. A Meetings tab: minutes with a title,
  a day and optional time, attendees (suggested from earlier meetings) and markdown minutes, in `meetings.json`
  (`MeetingStore`). Actions are tasks with a `MeetingId`, `Owners` (empty is yours; several share it) and an optional
  follow-up date (its own reminder, "Nudge Priya"). The Tasks list's "whose" chips (Mine, Everyone, each person) filter
  the list and board; rows show chat heads, follow-ups and the meeting. Quick add reads "Priya: … nudge wed" too.
  (2026-12-16: a separate action model, then an Actions tab, were built and dropped on the user's call: a task with
  owners and a filter does the job.) Meetings show on the
  Calendar. Meetings are app
  only for now (not on the control pipe); tasks carry `owners` and `followUp` in `list --json`. Recurring meetings were left out on purpose. The Notes list sorts
  by newest made (the default), oldest, last edited or name, kept in the settings, and each card says when it was made
  and edited.
- **M6 Perch integration:** started (2026-12-13). Perch's first slice is its plan, `perch/docs/remembar-integration-plan.md`:
  a one-line strip in perch's overlay (the logo, then this strip's controls), fed by perch's own `watch` connection
  to the control pipe (not the CLI), with two new pipe commands for its buttons, `quick-add` and `note`. A dev perch
  talks to a dev Remembar. Still to do from the list below: hiding Remembar's strip, and the to-do handover.
  The original outline:
   - perch runs one long-lived `remembar watch --json` child and folds its lines into a status
     (`RemembarStatusFold`, tested from NDJSON fixtures)
   - a collapsible overlay section, `OverlaySection.Remembar`, separate from perch's own Todo strip
   - actions go through `remembar <verb> --json`
   - it's off by default, and nothing is located or spawned while it's off
   - **one edge surface:** while the integration is on and perch's sidebar shows Remembar's counts, Remembar's own
     strip hides itself (two always-on bars on one edge is one too many), and comes back when it's turned off
   - **one to-do list:** perch's built-in to-dos step aside for Remembar's tasks, with a one-time import of perch's
     list (see `docs/claude-sessions-plan.md`, "Should Remembar replace perch's to-do feature?")
   - **stay separate apps** (decided 2026-12-11): Remembar is a general task app that must stay small and dependable,
     and the family joins apps through CLIs and `watch --json`. Revisit merging only if, after M6, neither is ever run
     without the other

## Not doing (v1)

- Recurrence ("every Monday"). The parser and model leave room for it; it's a follow-up.
- Sync, priorities, tags and lists.
- Languages other than English for the parser.
