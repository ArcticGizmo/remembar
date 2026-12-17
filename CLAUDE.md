# Remembar

A Windows tray app (.NET 10 / Avalonia 12, C#) for personal tasks and reminders: a quick-add palette
(Alt+Shift+R) that reads due dates from plain English, reminder toasts, a startup digest, and (M3) a narrow
always-on strip. Same family and foundations as perch, hypertree and sprig (siblings in `..`). The plan and
milestones are in `docs/plan.md`; read it before starting a milestone.

## Layout

- `src/Remembar.Core/`: plain `net10.0`, no Win32, no Avalonia. `Todos/` (model, `TodoStore`, buckets, `CalendarMonth`:
  the month grid's sums), `Notes/` (`NoteStore`: free-text notes in `notes.json`, apart from the tasks), `Meetings/` (`MeetingStore`: meeting
  minutes in `meetings.json`; their actions are tasks), `Markdown/`
  (the markdown of notes: `MdBlocks` lines into blocks, `MdInline` a line's runs, `MdEdit` the editor's rules,
  `MdChecklist` the `- [ ]` boxes, `LinkTargets` what a link points at),
  `Parsing/` (`DueParser`, `DueFormat`), `Reminders/` (planner, digest, snooze), `Settings/`, `Store/`
  (`StateDirectory`), `Updates/` (`BuildIdentity`, `NativeBuild`, `UpdateFeed`: the updater's pure parts), `Claude/`
  (`ClaudeConfigSet`, `ClaudeSessionReader`: Claude Code sessions on disk, for linking them to tasks), `Platform/` (the interfaces the app resolves, and `PathEntries`), `Ipc/` (the control pipe:
  `ControlProtocol`, `ControlServer`/`ControlClient`, `ControlHandler`, `TaskSnapshot`, `TaskTarget`), `Diagnostics`.
- `src/Remembar.Platform.Windows/`: Win32 implementations of the Core interfaces (hotkey, run-at-login,
  foreground activation, cursor, the PATH entry, opening a note's links).
- `src/Remembar.Cli/`: **`remembar.com`**, the NativeAOT command line (`add`/`list`/`done`/`snooze`/`open`/`watch`/`link`/`unlink`).
  It only talks to the tray over the control pipe; publishing renames `remembar-cli.exe` to `remembar.com`, beside
  `remembar.exe`. A shell resolves a bare `remembar` to the `.com`, so it forwards bare `remembar` and `render` to the exe.
- `src/Remembar.App/`: the head (exe **`remembar`**). `Program` (Velopack + single instance + `render`),
  `App.axaml.cs` (tray/hotkey/toast wiring, and the windows' `IAppShell`), `PlatformServices` (composition root),
  `Services/` (`IAppShell`, `MainWindowHost`, `ReminderService`, `StripController`, `UpdateService` +
  `InstallChannel` + `IUpdater`, the Velopack updater, `ClaudeSessions`: sessions read off the UI thread), `Views/` (`QuickAddWindow` the
  palette, `StripWindow` + `DigestCard` the strip and its start-up summary, `MainWindow` (title bar with back/forward and
  tabs; browser-style history via Core `Navigation/History`, pages changing through `SlideFade`) with
  `TasksView` (the list), `KanbanView` (the board, hand-rolled drag), `CalendarView` (the month grid, tasks and meetings),
  `MeetingsView` (meeting minutes and their actions, rows from `ActionRows`), `NotesView` (notes, saved as you type) and `SettingsPage`; a task opens full view
  in `ItemEditor` (using `DueField`, `ReminderListEditor`, `MarkdownEditor` and `SessionsPanel`) over whichever tab it
  came from; `MarkdownEditor` (rows of `RichLine`, a line edited as rich text) is the notes' editor in both places; and
  `Ui`: token brushes, vector `Icons`, bucket icon/label/colour, shared control shapes), `Notifications/WindowsToastNotifier`, `Rendering/HeadlessRenderer`.
- `tests/Remembar.Tests/`: xUnit over Core and the CLI (`ControlPipeTests` runs the CLI against a real
  `ControlServer` on a pipe of its own, so the tray's side is proven without starting the tray).
- `tools/IconGen`: regenerates `Assets/icon.{png,ico}`, `tray.png` and `landing-icon.png` from `remembar.svg`
  (`tools\gen-icons.cmd`).

## Build, test, verify

- Build: `dotnet build remembar.slnx`. **Warnings are errors** (`Directory.Build.props`).
- Test: `dotnet test tests/Remembar.Tests/Remembar.Tests.csproj`. Logic changes (parsing, buckets, reminders,
  store) get a test. The parser's behaviour is pinned by the table in `DueParserTests`; add a row for any new
  phrase or rule.
- **UI is checked headless, never by launching the app on the desktop.** The user works on this machine, and a
  palette, toast or focus steal interrupts them. Build, then run
  `src\Remembar.App\bin\Debug\net10.0-windows10.0.19041.0\remembar.exe render <outDir> [themeId]` and look at
  the PNGs. It draws offscreen, redirects the state directory to a temp folder, and runs before the
  single-instance claim, so it never touches a running tray. Add a pose to `HeadlessRenderer` for any new
  surface or state. Don't start the tray, send keystrokes or take screenshots unless the user asks.
- **Build and render in Release (`-c Release`) when checking your work.** The user often has the Debug dev tray
  running from `run.bat`, which locks `bin\Debug`; Release builds to its own folder. Never stop their process.
- Package: `publish.bat [version] [x64|arm64]` publishes a self-contained single-file build and packs it with
  Velopack (`vpk`, pinned in `.config/dotnet-tools.json`) into `releases\`: `Remembar-win-Setup.exe` (x64, the
  default `win` channel) or `Remembar-win-arm64-Setup.exe` (`win-arm64` channel), the portable zips, the update
  feed and `SHA256SUMS.txt`. Never run a Setup.exe
  yourself (it installs and launches the app); smoke-test a publish with
  `publish\win-x64\remembar.exe render <dir>` instead.
- Run (for the user): `run.bat`. A Debug build keeps its state in `%APPDATA%\Remembar (Dev)`, uses its own
  single-instance names, and tints its icons pink, so it runs beside an installed copy.

## Versions and releases

- **Only the user changes the version.** Never edit `<Version>` in `src/Remembar.App/Remembar.App.csproj` (nor
  the changelog's version sections) as part of other work. The user does it with `/bump-version`
  (`.claude/skills/bump-version`), which derives the next version from the last git tag and writes the
  `## [vX.Y.Z]` changelog section. Ordinary work adds user-facing bullets under `## [Unreleased]` in
  `CHANGELOG.md` (task/done wording, snappy, dry humour welcome).
- **Releasing** is `/release-next-version` (`.claude/skills/release-next-version`): PR → green CI → squash-merge →
  lightweight `vX.Y.Z` tag on `main` → `release.yml` builds x64 and ARM64 with Velopack and publishes the GitHub
  Release (Setup.exe per architecture, portable zips, update feed, `SHA256SUMS.txt`). Run it only when asked.
- **CI** (`.github/workflows/ci.yml`) runs on pull requests: Windows x64 build and tests, plus an ARM64 leg that
  tests, publishes and headless-renders the published build. Docs-only PRs skip the build.
- **Pushing goes through the gh CLI's HTTPS credentials, never SSH** (the local key isn't on the account):
  `git -c credential.helper= -c 'credential.helper=!gh auth git-credential' push https://github.com/ArcticGizmo/remembar.git <ref>`.
  Workflow files need the token's `workflow` scope, which it has.

## Conventions

- **The UI says "task", never "to-do", and "done", never "complete".** The Core model keeps its `Todo*` names,
  `Completed` and `todos.json` for stability. The statuses read **Todo / In progress / Done** (`Ui.StageLabel`); the
  model's `TaskStage.Doing` and the CLI JSON's `"doing"` keep their names.
- **Stage and done are one fact.** `TodoItem.Stage` (To do / Doing / Done) and `Completed` must agree; go through
  `TodoStore.SetStage`/`SetCompleted` (which stamp `CompletedUtc` and clear snooze and flags), never set either
  directly. The store normalises on load and on every `Update`.
- **Flags are markers, not stages** (`TodoItem.Flags`, several per task: `FlagKind` Waiting on / Blocker / Question /
  Other, a reason, an optional revisit date read like the due date). Each revisit is a reminder of its own
  (`ReminderKind.Revisit`, key `flag|<flagId>|<point>`, so "Revisit later" moving the date re-arms it). Change them
  through `TodoStore.AddFlag`/`UpdateFlag`/`RemoveFlag`/`RevisitLater`. The old single `Waiting` is read from
  older files only and folded into a Waiting-on flag on load; never write it. Flag wording lives in `FlagText`.
  A revisit always has a time (it's a reminder): a date alone takes the day start (`AllDayReminderTime`, shown as
  "Your day starts at").
- **Every edit is audited by the store** (`TodoItem.History`, `TaskHistory.Diff` of before/after inside
  `TodoStore.Update`), whoever made it. Values are stored raw and worded by `TaskHistory.Describe`. Don't log from
  the UI; go through the store. The title commits explicitly in the editor (✓/Enter), so one edit is one entry;
  `MainWindow.Guard` asks before leaving a task with an unsaved title. Notes save as you type (debounced, at once for a
  ticked box, and on leaving); `TaskHistory.Append` folds a run of notes edits into one entry, and a change that only
  ticks boxes is recorded as "Ticked “…”".

- **Notes are markdown, edited as rich text.** `MarkdownEditor` is a row per line: the block marker (`- [ ] `, `## `)
  is structure drawn in a gutter or as the row's look, never text you edit, and the words are a `RichLine` (custom-drawn
  `TextLayout`, caret and selection) that edits them formatted, mapping every keystroke into the line's markdown through
  Core `MdLine` (typed text goes in raw, so `**x**` turns bold as it closes; deletes across styles rewrite the line via
  `MdWriter`, which checks what it writes reads back the same). A marker needs a space after it, so typing `- ` or
  `### ` reshapes the row (`MdEdit.InputRule` adds `[ ] ` → task). Lines you don't touch are never rewritten. Rules are
  pure Core (`Remembar.Markdown`, tested in `MarkdownTests`): add a test row for any new syntax or key rule. A line is a
  line (no soft wraps joining them); fenced code and pipe tables are the only multi-line blocks and are edited as plain
  text while focused. A selection within a line is the `RichLine`'s; one across lines is the editor's (`Pos` anchor and
  focus, drawn through `RichLine.Highlight`), and copying either gives the markdown underneath (`CrossMarkdown`: a line
  taken from its start keeps its marker). `RichLine` has no IME composition client yet (CJK input). A click on a link opens `LinkPopover` (its words and target, rewritten
  by Core `MdLine.EditLink`, which touches only that link), Ctrl+click opens it and a middle-click opens a web page in a new
  browser window (`ILinkOpener.OpenInNewWindow`). Links open through `ILinkOpener`, off the
  UI thread (a dead share can stall); a program or script is revealed in Explorer, never run.
- **Notes are not tasks.** `TodoItem.Notes` is a task's own notes; the Notes tab is `Remembar.Notes` (`Note`,
  `NoteStore`), kept in `notes.json` with no dates, reminders or history. A note has a `Name`, never blank in the store:
  one not named is "Unnamed (n)" (`NoteText.Unnamed`, the next free n), which is also what notes from before names
  (file version 1) get on load. Name and text save as you type (debounced, and on leaving it); a new one is a draft
  until something's typed, and one left with no text and an "Unnamed (n)" name is deleted.
- **Meetings are not notes; their actions are tasks.** A `Meeting` (Core `Remembar.Meetings`, `meetings.json`) has a
  title, a local day and optional time, attendees (trimmed, never repeated, case ignored) and markdown minutes. An
  action is a `TodoItem` with `MeetingId` pointing at it (`MeetingText.Actions` lists them); there's no separate action
  model (one was tried and dropped, 2026-12-16: it duplicated due dates, done and reminders). Typed actions are read by
  `TaskEntry.Parse`, as quick add's are (see below). Deleting a meeting clears `MeetingId` on its actions, which stay. A meeting left with
  nothing in it (`MeetingText.IsBlank`, no actions) is deleted on leaving it. Meetings themselves are app only (not on
  the pipe). The Calendar shows meetings beside tasks through Core `CalendarMonth.Entries`.
- **A task can be assigned to other people.** `TodoItem.Owners` is a list of names: empty is just yours, and
  `TaskViews.Me` among names is shared with you (`TaskViews.NormaliseOwners`: trimmed, each once, "me" in any case is
  `Me`, `[Me]` alone is `[]`; the old single `Owner` is read from older files and folded in). There's no separate action
  type or tab (one was built and dropped, 2026-12-16): an action is a task. Other people's tasks still remind you (due,
  and `FollowUpDate`/`FollowUpTime`: a reminder of its own, `ReminderKind.FollowUp`, key `follow|<point>`, toasted as
  "Nudge <owners>"), but stay off your own views: the Tasks list's "whose" chips (`TaskViews.Mine`/`Everyone`/a name,
  `TaskViews.IsFor`; Mine vs Everyone is kept in `ShowEveryonesTasks`, a person isn't) filter the list and the board
  (search finds everyone's), and the strip, palette, tray tooltip, start-up summary and the Tasks tab's count use
  `TaskViews.IsMine`. Rows show `Ui.ChatHeads` (initials in a colour picked from the name; yours is an accent ring with
  a person), `Ui.FollowUpBadge` (amber when `TaskViews.State` says it's time to nudge) and `Ui.MeetingLink`. Quick add
  and a meeting's action box both read entries with Core `TaskEntry.Parse`: "Priya: …", "Priya and Sam: …" (only names
  already known, so "Note: …" stays words), "@name …" (anyone), "@me", then the due, then "nudge/follow up <date>";
  tested in `ActionTests`. Owners and follow-up are audited (`TaskHistory.Owners`/`FollowUp`) and in `TaskSnapshot`
  (`owners`, `followUp`, `followUpTime`, left out when empty).
- **Windows talk to the app through `IAppShell`**, never `App` directly: the store, settings, `SaveSettings()`
  (persists and applies live: theme, reminder schedule), hotkey rebinding, and opening the palette or a window. The
  headless renderer supplies a fake shell; that's what keeps every window renderable offscreen.
- **The main window is one per virtual desktop** (`MainWindowHost`, via the documented `IVirtualDesktopManager`):
  opening it focuses the window on the current desktop, or creates one there. Never activate a window on another
  desktop (Windows would switch to it). Every instance shares the one store, so subscribe to `Store.Changed` and
  unsubscribe when the window closes.
- **The strip and its card are no-activate tool windows** (`IWindowChrome.MakeToolWindowNoActivate`, perch's
  overlay pattern): no taskbar or Alt+Tab entry, they never steal focus, and Windows shows them on every virtual
  desktop. Their geometry is pure Core (`Strip/StripLayout`, tested): a stored `StripPlacement` is an edge, a
  top/bottom anchor with a DIP offset, and the monitor's bounds (exact match, else most overlap, else primary).
  The strip never reserves screen space; it hides while a full-screen app covers its monitor.
  A drag shows one `StripGhost` window along the target edge (edge line plus landing outline) from
  `StripLayout.Preview`, the same sums the drop uses. A lost monitor sends the strip to the nearest screen
  (`PickScreen`), and `KeepInside` nudges the real window back in after any resize or DPI change. Screens come
  live from `IDisplays` (not Avalonia's cached `Screens`, whose working area goes stale), which also reports
  `WM_SETTINGCHANGE`/`SPI_SETWORKAREA`: the taskbar or an appbar (perch's docked sidebar) moving the edge. A click opens Tasks; its + (at the end) opens quick add; its note button (at the start, far from the +) opens Notes with a new note.
- **Icons are vector paths** (`Views/Icons`, Material Design, 24-unit grid) via `Ui.Icon`, never emoji or symbol
  fonts.
- **Don't subclass a templated control without claiming its style key.** Fluent styles controls by exact type, so
  a `class X : ScrollViewer` gets no template (no scroll presenter: extent 0, the wheel does nothing) unless it
  overrides `protected override Type StyleKeyOverride => typeof(ScrollViewer);`. Prefer composing (a panel that
  *holds* a ScrollViewer). Settings once shipped unscrollable this way; `main_settings_scrolled.png` guards it.
- **Colour a button or text box's states with a style class, not a local `Background`.** Fluent paints hover,
  pressed and focus on template parts, which beats a value set on the control, so a locally-blue button turns grey
  under the mouse. Use `Ui.AccentClass` / `Ui.FilteringClass` / `Ui.FlatClass` (styles in `Ui.MainWindowStyles`).
- **In .NET custom date formats `t` is the AM/PM letter, not the time.** Use the culture's `ShortTimePattern` (see
  `ItemEditor.Stamp`).

- **Remembar is the single source of truth for its items.** Other tools (the CLI, perch) go through the
  running tray, never `todos.json` directly: the control pipe (`Core/Ipc`), one JSON line each way, handled on the
  UI thread. `list --json` and `watch --json` lines are a public contract (`TaskSnapshot`, `schema` 1): add fields,
  don't rename them. The CLI's exit codes (`ExitCode`) are a contract too. All state resolves through `StateDirectory`
  (`REMEMBAR_STATE_DIR` overrides it); writes are atomic.
- **Due dates are wall-clock local** (`DueDate` + optional `DueTime`; no time = all day). Bookkeeping instants are
  UTC. Reminders are minutes before the *due point* (the time, or `AllDayReminderTime` for all-day items), and
  their fired keys embed the due point, so moving a date re-arms them.
- **Core logic is pure and takes its clock**: pass `nowLocal`/`TimeProvider` in; don't read `DateTime.Now`
  inside Core.
- **Every OS capability goes behind a Core interface**, with the implementation in `Remembar.Platform.Windows`
  (or the head, if it needs the Windows 10 SDK target, like toasts), resolved through `PlatformServices`.
- **Colour comes from `ArcticGizmo.Avalonia.Palette` tokens** (`ThemeManager.Current.Brush(ThemeTokens.X)`),
  never hard-coded hex in UI. Hold the brush instance (it's mutated in place on a theme swap).
- **Never use `TextBox.Watermark`**; use `PlaceholderText`.
- Best-effort catches go through `Diagnostics.Swallowed(ex, "Type.Method")`, never a silent `catch { }`
  (except where even logging could recurse).
- Windows-only: x64 and ARM64. Anything that names a release asset must handle both (M4; follow perch's
  `release.yml` and `install.ps1`).
- Release-pipeline scripts (`*.ps1`, `*.bat`, workflows) stay pure ASCII (see perch's CLAUDE.md for why).
