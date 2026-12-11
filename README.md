<p align="center"><img src="landing-icon.png" width="128" alt="Remembar"></p>

# Remembar

*remember + persistent bar.* A small Windows tray app for tasks and reminders.

- **Alt+Shift+R** opens the quick-add palette. Type "call Bob tomorrow 3pm" or "renew rego on the 14th" and
  the due date is read as you type.
- **Reminders** arrive as Windows notifications, a day ahead by default, with Done and Snooze buttons.
- **On start-up** you get a one-line digest of what's overdue, due today and coming up.
- **Kanban:** To do, Doing, Done. Drag cards between columns. Done tasks stay on the board for two days, then
  search finds them.
- **Flags:** waiting on someone, blocked, a question… a task can carry several, each with a date to revisit it,
  typed like a due date ("in 3 days"), and a reminder when that comes round.
- **The strip**: a narrow bar on the screen edge counting overdue, upcoming and other.
- **From a terminal:** `remembar add "call Bob tomorrow 3pm"`, `remembar list`, `remembar done call bob`,
  `remembar snooze <task> 2h`. `--json` on any of them, and `remembar watch --json` streams the list for other tools.
  The installer puts `remembar` on your PATH; it talks to the running tray, which stays the only writer.

Windows 10/11, x64 and ARM64. See `docs/plan.md` for the design and roadmap.

## Install

```powershell
irm https://raw.githubusercontent.com/ArcticGizmo/remembar/main/install.ps1 | iex
```

It picks the native build for your PC (x64 or ARM64), checks it against the release's `SHA256SUMS.txt`, and
runs the installer: no admin rights, and Remembar starts in the tray. After that it updates itself (hourly checks,
or "Check for updates" in the tray menu). Pin a version with
`$env:REMEMBAR_VERSION = '0.1.0'` first.

## Develop

```
dotnet build remembar.slnx
dotnet test tests/Remembar.Tests/Remembar.Tests.csproj
run.bat                                         # the dev tray (pink icon, separate state)
remembar.exe render <outDir>                    # draw the UI headless to PNGs
publish.bat [version] [x64|arm64]               # build releases\Remembar-win[-arm64]-Setup.exe
```

To install a local build, run `releases\Remembar-win-Setup.exe` (or the `-arm64` one on Windows on ARM).
Installing a newer one updates in place and keeps your tasks.
