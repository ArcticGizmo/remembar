# Handover

Where Remembar stands, how to work on it, and what's next. Last updated 2026-12-13, after the first release
(v0.1.0). Read `CLAUDE.md` (the rules) and `docs/plan.md` (the design and milestones) alongside it.

## State

- **v0.1.0 is released** (2026-12-13) on GitHub (`ArcticGizmo/remembar`, public): Setup.exe and portable zip for
  x64 (`win` channel) and ARM64 (`win-arm64`), the update feeds and `SHA256SUMS.txt`. `[Unreleased]` in
  `CHANGELOG.md` is empty. **Only the user changes the version** (`/bump-version`); see "Releasing".
- **Built:** M1 (core, parser, reminders, quick add), M2 (window, settings), M3 (strip), M4 (Kanban, flags, search,
  history), M5 (CLI, control pipe, PATH entry, `install.ps1`, release pipeline, in-app updater), and Claude sessions on
  a task (`docs/claude-sessions-plan.md`, including perch's jump/open, against perch 0.6.27).
- **Next is M6, the perch integration.** Nothing is built and there's no perch-side plan yet; see "Next".
- 404 xUnit tests over Core and the CLI pass (`ControlPipeTests` drives the CLI against a real pipe server). Every
  window and strip orientation renders headless (`remembar.exe render <dir>`).
- **The v0.1.0 tag moved once.** It was first pushed after #2 (a Release run at 04:27) and moved to #3's merge, whose
  build is the published one. Anyone who installed the first build has a different 0.1.0, and the updater won't offer
  them the second (same version); the next release fixes that.
- **The dev icon tint is paused:** `DevChrome.TintIcons` is `false` so the dev tray shows the real logo while it's
  tried out. Set it back to `true` once the logo is settled. A dev strip still gets a pink border.
- **The user's machine** may still have a locally built **0.5.0** installed (from before the version reset).
  Installing 0.1.0 over it is a downgrade, so uninstall first. Tasks and settings live in `%APPDATA%\Remembar` and
  survive an uninstall.

## How to work here

- **Build and check in Release** (`dotnet build remembar.slnx -c Release`). The user often runs the Debug
  dev tray from `run.bat`, which locks `bin\Debug`. Never stop their process.
- **Test:** `dotnet test tests/Remembar.Tests/Remembar.Tests.csproj -c Release`.
- **Look at the UI headless only:** `src\Remembar.App\bin\Release\net10.0-windows10.0.19041.0\remembar.exe render <dir>`,
  then view the PNGs.
  - It redirects state to a temp folder and never touches a running tray.
  - **Never** launch the tray, pop windows, raise toasts, send keystrokes or screenshot the desktop
    unless asked. The user works on this machine, and the first session interrupted them doing exactly that.
  - Add a pose to `Rendering/HeadlessRenderer.cs` for every new surface or state.
  - Headless captures flatten transparency to black. Rounded corners look square there but are
    transparent on a real desktop.
- **Push** through the gh CLI, never SSH:
  `git -c credential.helper= -c 'credential.helper=!gh auth git-credential' push https://github.com/ArcticGizmo/remembar.git <ref>`.
  `git status` may then claim "ahead" because SSH fetch fails; compare with `git ls-remote <that URL>`.
- The user has been fine with work committed straight to `main`. For a release, work goes on a branch,
  because `/release-next-version` PRs a branch into `main`.

## Releasing

- `/bump-version` (`.claude/skills/bump-version/SKILL.md`): only when the user asks. It derives the next version from
  the last tag (now `v0.1.0`) and turns `[Unreleased]` into a `## [vX.Y.Z] - date` section.
- `/release-next-version` (`.claude/skills/release-next-version/SKILL.md`): PR → `ci.yml` green → squash-merge →
  tag `vX.Y.Z` → `release.yml`.
  - `release.yml` builds x64 (`win` channel) and ARM64 (`win-arm64`, on `windows-11-arm`) and publishes one Release
    with both Setup.exe files, the portable zips, the update feeds and `SHA256SUMS.txt`.
  - **Both have run for real** (v0.1.0). NativeAOT `remembar.com` links on both legs ("Generating native code").
  - `dependabot.yml` keeps the action SHAs fresh.
- **Repo settings** still differ from perch's: all merge types are allowed and merged branches aren't auto-deleted
  (checked 2026-12-13). The user may want perch's (squash only, auto-delete); not changed here.

## Decisions worth knowing (the why lives in `docs/plan.md` and `CLAUDE.md`)

- **Remembar is the single source of truth for its tasks.** Perch and the CLI go through the
  running tray, never `todos.json`. It's local only, with no sync.
- **Words:** the UI says **task** and **done**. The code keeps `TodoItem`/`TodoStore`/`Completed` and
  `todos.json` for stability.
- **Due dates** are wall-clock local (`DueDate` plus optional `DueTime`; no time means all day). The all-day
  "due point" is 09:00 (a setting), which reminders count back from. Default reminders: 1 day before.
- **Stage and done:** `Stage` (To do / Doing / Done) and `Completed` are one fact. Change them only through
  `TodoStore.SetStage`/`SetCompleted`.
  - The board's Done column shows the last 2 days; search finds older ones.
  - **Flags** are markers, not stages, several per task (Waiting on, Blocker, Question, Other), each with an optional
    revisit reminder (`ReminderKind.Revisit`). They replaced the single "waiting" marker, which old files still
    carry and the store folds into a flag on load.
  - **The task editor:** status is a dropdown (Done is marking it done), then Flag and a ⋯ menu (Delete). The
    reminders sit behind a chip beside the due date that counts down to the next alert; flag and reminder
    editing open in an in-window modal (`ModalHost`). Flag lives in the ⋯ menu.
  - **History:** the store records every change as a `TaskEvent` (shown as Activity at the foot of the editor).
    Title and notes save on ✓/Enter (Ctrl+Enter in notes), and every way out of a task (tabs, back/forward, Esc, New
    task, closing the window) asks first if one is unsaved. App exit closes without asking.
- **Natural language** comes from a hand-rolled parser (`Core/Parsing/DueParser`).
  - It's pinned by a large test table, English only.
  - Numeric dates follow the Windows locale.
  - The longest phrase wins; on a tie, the latest one.
- **The strip** is a no-activate tool window, so it shows on every virtual desktop and never takes focus.
  - It snaps to the nearest of the four edges and lies flat on the top and bottom.
  - Placement is pure Core (`Core/Strip/StripLayout`, tested).
  - It hides while a full-screen app covers its monitor.
  - Clicking it opens the Tasks window; its + opens quick add centred. Dragging shows where it will snap.
- **The main window** is one per virtual desktop (`MainWindowHost`, via the documented `IVirtualDesktopManager`):
  - It never switches you to another desktop.
  - It has Tasks and Kanban tabs, search (Ctrl+F), New task (Ctrl+N) and the gear (Ctrl+,).
  - A task opens full view over its tab.
- **Windows reach the app through `IAppShell`.** That seam is what lets the headless renderer pose every
  window against a fake.

## Gotchas learned the hard way

- **Subclassing a templated control:** a subclass of a templated Avalonia control
  (`class X : ScrollViewer`) gets no Fluent template unless it overrides
  `StyleKeyOverride => typeof(ScrollViewer)`. Settings shipped unscrollable this way. Prefer composition.
- **Date formats:** in .NET custom date formats, `t` is the AM/PM letter. Use the culture's
  `ShortTimePattern` (`ItemEditor.Stamp`).
- **Strip anchor names:** `StripAnchor` is `Start`/`End` but is written as `"Top"`/`"Bottom"` (so older
  settings load). Keep the `JsonStringEnumMemberName` attributes.
- **Shell commands:** a bare `cat > file` with no heredoc waits on stdin forever. Use heredocs, or
  `< /dev/null`.
- **A pwsh step's last `$LASTEXITCODE` is its result.** CI's smoke run expects `remembar.com list` to exit 1 (no
  tray), and the step failed on that expected 1 until it ended with `exit 0`. Do the same in any step that checks
  for a non-zero code.
- **Line endings and encoding:** batch files must stay CRLF (`.gitattributes`). Release scripts and
  workflows stay ASCII. Core `.cs` files carry a UTF-8 BOM; App files mostly don't.

## Not verified on a real desktop yet

These were built and render headless, but only the user can confirm them:

- **The CLI against the real tray:** `remembar add/list/done/snooze/open/watch` from a terminal. The pipe, handler
  and CLI are tested end to end in-process, but not against a running tray. A Debug CLI
  (`dotnet run --project src/Remembar.Cli -- list`) talks to the Debug dev tray (`.Dev` pipe and mutex names);
  a Release one to the installed tray. An installed 0.5.0 predates the pipe, so a Release CLI reports "isn't running".
- **`remembar open`** bringing the window forward (the CLI hands on its foreground right first).
- **The PATH entry** after a real install, and its removal on uninstall.
- **Page transitions and history:** the slide's feel at real frame rates (220 ms in, 140 ms out, 36 px), and the
  mouse's side buttons for back/forward. The headless render runs a burst of navigation with transitions on
  (`main_nav_settled.png`) to prove a mid-slide navigation neither throws nor leaves a page half-drawn.
- **Input:** the global hotkey and rebinding it, and focus when the palette opens from a second launch.
- **Notifications:** Done, Snooze, a revisit's "Revisit later" and "Clear flag", and clicking a reminder to open its task.
- **The strip:** dragging across edges and monitors (and the snap preview, especially across monitors with
  different scaling), showing on every virtual desktop, hiding for full screen.
  - The preview once showed an opaque box on the top edge only (fine on the others). It was two windows, one a 3 px
    edge band; now it's a single window the strip's depth deep. Unconfirmed whether that fixed it: if not, ask for a
    screenshot (is the box strip-sized, or full-width?).
  - Following a work-area change (perch's docked sidebar resizing): `Displays` hears `SPI_SETWORKAREA` and the strip
    re-places after 250 ms of quiet. The live monitor read is smoke-tested; the broadcast itself isn't (it needs the
    work area to actually change).
- **The board:** Kanban drag and drop.
- **Windows:** one window per virtual desktop.
- **Start with Windows** on an installed build.
- **Claude sessions:** linking, resume and start in Windows Terminal, and perch's Jump / Open (perch keeps a test
  script for its half in `../perch/docs/remembar-sessions-testing.md`).
- **`install.ps1`** against the real GitHub release (it was only tested against a local `releases\`).
- **The updater:** a real check, download and restart (Update now and the toast's click), the portable copy's
  message, and the switch to ARM64 on an ARM64 PC with an x64 install. This needs a release newer than 0.1.0 to
  update to, or `REMEMBAR_UPDATE_SOURCE` pointed at a local `releases\` with a newer build.

## Next: M6, the perch integration (see `docs/plan.md`)

1. **Write the perch-side plan** in `../perch/docs/` (say `remembar-integration-plan.md`), mirroring
   `sprig-integration-plan.md`: one long-lived `remembar watch --json` child folded by a tested
   `RemembarStatusFold`, an `OverlaySection.Remembar`, actions through `remembar <verb> --json`, off by default.
2. **One edge surface:** Remembar's strip hides while perch's sidebar shows its counts, and returns when the
   integration is off. Remembar needs a way to be told (or to notice) this.
3. **One to-do list:** perch's built-in to-dos step aside while the integration is on, with a one-time import into
   Remembar (`docs/claude-sessions-plan.md`, "Should Remembar replace perch's to-do feature?").
4. **Remembar-side pieces M6 will likely want:** `doing` and `reopen` verbs, `add --notes` (the import keeps
   descriptions), and a sessions field on `TaskSnapshot` if perch shows linked tasks on its session rows (add fields;
   `schema` 1 is a public contract).
5. **Sessions follow-ups:** a way for a running session to link itself (a hook or slash command passing its own id),
   and whether Claude Desktop can be told to open a given session.

## Open ideas, not committed to

- **The logo** was redrawn for v0.1.0 (one solid blue, a bigger toggle and tick) and is being tried out; regenerate
  from `remembar.svg` with `tools\gen-icons.cmd`.
- **Recurrence** ("every Monday"): the parser and model leave room for it.
- **Kanban columns** the user can edit. They're fixed for now, by agreement.
- **A Doing counter on the strip.** Agreed against for now.
