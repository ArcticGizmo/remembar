# Handover

Where Remembar stands, how to work on it, and what's next. Written 2026-12-11 at the end of the first
working session, and updated the same day after the second (the M5 CLI). Read `CLAUDE.md` (the rules) and `docs/plan.md` (the design and milestones) alongside it.

## State

- **M1–M4 are built** and on `main` on GitHub (`ArcticGizmo/remembar`, public):
  - **M1 core and quick add:** the parser, reminders, the start-up summary, the quick-add palette.
  - **Installable builds:** `publish.bat` packs a Velopack Setup.exe per architecture.
  - **M2 the window and settings, M3 the strip, M4 Kanban:** done tasks, flags, search.
  - **M5, most of it:** the CLI (`remembar.com`), the control pipe, the PATH entry, `remembar.com` in
    `publish.bat`, `release.yml` and CI's ARM64 leg, and `install.ps1` (with `tools/test-install.ps1`, run in CI).
  - **M5, the rest:** the in-app updater (`Services/UpdateService` + `InstallChannel`, Core `Updates/`), so M5 is
    done.
- **The version is 0.1.0 and nothing has been released yet** (no tags). Every change so far sits under
  `## [Unreleased]` in `CHANGELOG.md`. **Only the user changes the version** (`/bump-version`); see
  "Releasing".
- 230 xUnit tests over Core and the CLI pass (`ControlPipeTests` drives the CLI against a real pipe server). Every window and strip orientation renders headless
  (`remembar.exe render <dir>`).
- **The user's machine** may still have a locally built **0.5.0** installed (from before the version reset).
  Installing a 0.1.0 Setup over it is a downgrade, so they may need to uninstall first. Tasks and settings
  live in `%APPDATA%\Remembar` and survive an uninstall.
- `releases\` and `publish\` hold local build output (gitignored). The installers there predate the reset.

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

- `/bump-version` (`.claude/skills/bump-version/SKILL.md`): only when the user asks.
  - It derives the next version from the last tag. With no tags, the first release is the csproj's 0.1.0
    unchanged.
  - It turns `[Unreleased]` into a `## [vX.Y.Z] - date` section.
- `/release-next-version` (`.claude/skills/release-next-version/SKILL.md`): PR → `ci.yml` green →
  squash-merge → tag `vX.Y.Z` → `release.yml`.
  - `release.yml` builds x64 (`win` channel) and ARM64 (`win-arm64`, on `windows-11-arm`) and publishes
    one Release with both Setup.exe files, the portable zips, the update feed and `SHA256SUMS.txt`.
  - Both skills are adapted from perch's, with gh-credential pushes, no mac job and remembar's paths.
- **Neither workflow has run yet.** Expect to shake out small issues on the first PR and the first tag.
  The action SHAs are copied from perch's (current) workflows; `dependabot.yml` keeps them fresh.
- **Repo settings** differ from perch's: all merge types are allowed and merged branches aren't
  auto-deleted. The user may want perch's settings (squash only, auto-delete); not changed here.

## Decisions worth knowing (the why lives in `docs/plan.md` and `CLAUDE.md`)

- **Remembar is the single source of truth for its tasks.** Perch and the future CLI go through the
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
- **NativeAOT linking:** this machine has no C++ build tools, so `publish.bat` falls back to a single-file
  `remembar.com`. ILC compiles it with no AOT warnings; CI's ARM64 leg and `release.yml` do the real link.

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
- **The updater:** a real check, download and restart (Update now and the toast's click), the portable copy's
  message, and the switch to ARM64 on an ARM64 PC with an x64 install.

## Next: M5, the CLI and distribution (see `docs/plan.md`)

1. **CLI: done.** See `docs/plan.md` M5 for the contract (`watch --json` sends a whole snapshot per line,
   and a `tray` line while the tray is away; exit codes 0–4).
   - The pipe server lives in Core (`Ipc/ControlServer`), not the app, so tests run it without a tray. The app
     only wires it: requests run on the UI thread via the dispatcher, and it publishes on `Store.Changed` and
     every reminder tick.
   - Ideas not built: `doing`/`reopen` verbs, `add --notes`. Perch's M6 may want `doing`.
2. **`install.ps1`: done,** ported from perch (resolves the release, picks the architecture's Setup.exe,
   verifies `SHA256SUMS.txt`). `tools/test-install.ps1` passes 48/48 locally against the packed `releases\`.
   - It tells people to update by running it again. When the updater lands, say "Check for updates" instead
     (the closing lines of `Install-Remembar`, and the description block).
   - Run its tests under Windows PowerShell 5.1, not from pwsh directly (see the note at its top).
   - Not run for real yet: there's no GitHub release for it to find until the first tag.
3. **In-app updates: done.** perch's `UpdateService` and `InstallChannel` (a portable copy is told, never rewritten),
   `NativeBuild` (an emulated x64 install is offered the switch to ARM64), "Check for updates…" in the tray and the
   state on Settings → About (posed headless as `main_settings_update_*.png`).
   - **Not run for real:** there's no release to update from until the first tag. To try it before then, install an
     older local build, `publish.bat` a newer one, and set `REMEMBAR_UPDATE_SOURCE` to the `releases\` folder for
     the installed tray (the tray menu and About both flag a local feed).
   - `install.ps1` and the README now say it updates itself.
4. **Claude sessions on a task:** planned in `docs/claude-sessions-plan.md` (link, start and open sessions from a
   task across config dirs and accounts; terminal, perch or Desktop; two small perch changes).
5. Then **M6, the perch integration:** a perch-side plan mirroring `perch/docs/sprig-integration-plan.md`.

## Open ideas, not committed to

- **The logo** is a placeholder (it reads a bit like a traffic light; regenerate from `remembar.svg` with
  `tools\gen-icons.cmd`).
- **Recurrence** ("every Monday"): the parser and model leave room for it.
- **Kanban columns** the user can edit. They're fixed for now, by agreement.
- **A Doing counter on the strip.** Agreed against for now.
