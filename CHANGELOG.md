# Changelog

## 0.2.0

- **The Remembar window.** A sidebar for To-dos and Completed, with Settings behind the cog at its foot. You can
  also open it from the tray ("Open Remembar", "Settings…"), from the palette's footer buttons, or with Ctrl+E or a
  double-click on a palette row. Clicking a reminder notification opens that to-do.
- **Edit a to-do:** its title, notes, due date and time (or all day), and its own reminders, set as
  "[1] [days] before" rows the way Google Calendar does them. Or it keeps the defaults.
- **Completed:** completed to-dos, newest first. Reopen or delete each one, or clear them all (two clicks).
- **Settings:**
  - press-to-set quick-add shortcut
  - default reminders
  - the time all-day reminders fire
  - start with Windows
  - the start-up summary
  - theme (18 palettes, light and dark)
  - where your data lives
- **One window per virtual desktop.** Opening Remembar on a desktop that already has its window brings that window
  up; on a desktop that doesn't, it opens a new one there. It never drags you back to another desktop.
- Opening the palette from a second launch now comes to the front instead of behind the window you launched from.

## 0.1.0

- M1 foundations:
  - the to-do model and store
  - a natural-language due-date parser
  - overdue / coming up / later buckets
  - reminders: 24 hours before by default, with Done and Snooze buttons on each toast
  - a startup digest
  - the quick-add palette (Alt+Shift+R), and starting with Windows
- `publish.bat` builds an installable x64 or ARM64 package (Velopack). Uninstalling removes the start-with-Windows entry.
