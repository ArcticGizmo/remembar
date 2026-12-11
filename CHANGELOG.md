# Changelog

## 0.5.0

- **Kanban.** A Kanban tab beside Tasks, with To do, Doing and Done.
  - Drag cards between columns, or right-click a card to move, edit or delete it. Add a task at the foot of
    To do or Doing.
  - Done is the same as done everywhere else. A done card stays in the Done column for two days so you can drag
    it back, then leaves the board.
- **Waiting on someone.** Flag a task as waiting on a person or a thing, with a follow-up date (2 days out by
  default; change that in Settings).
  - On the day, a follow-up reminder arrives. **Nudged, wait again** pushes the next one out; **Stop waiting**
    clears the flag.
  - Waiting tasks carry a badge in the list and on the board, and the start-up summary counts follow-ups due.
- **Search** (Ctrl+F) in the title bar filters the list and the board by title, notes and who a task is waiting on,
  and finds done tasks however long ago they were done.
- **Doing** comes first in the Tasks list and in quick add, and a task's editor has a To do / Doing / Done switch.
- "Completed" is now "done" everywhere.

## 0.4.0

- **A new window layout.** A slim title bar holds the tabs (Tasks, with Kanban to come), **+ New task** and the
  gear for Settings. Completed tasks now live in the Tasks list behind **Show completed**, which is off by default.
  Ctrl+N starts a new task, and Ctrl+, opens Settings.
- **A task opens full view.** It takes the whole window, with a back link to the list (or Esc). **New task** opens
  a blank one that's saved when you press **Create task**.
- **One due-date input.** Type it ("tomorrow 3pm", "next friday", "14 dec") with a live preview of what it reads,
  or open the picker for a calendar, all day or a time, and Today / Tomorrow / Next week / No date.
- **Reminders show what's actually set.** Every task lists its reminders as rows, your defaults included. Changing
  them makes them that task's own, and **Reset to my defaults** puts them back.
- **The strip goes on any edge.** Drag it to the top or bottom of the screen and it lies flat; it snaps to
  whichever edge of the monitor it's dropped nearest. Clicking it opens quick add **centred**, the same as the
  shortcut.
- **Settings scrolls.** It didn't.
- "To-dos" are now **tasks** everywhere.

## 0.3.2

- **A pencil at the foot of the strip** opens the Remembar window with your most pressing to-do open in the editor.
  The counters above it still open quick add.

## 0.3.1

- **The strip's counters have icons**: an alarm clock for overdue, a calendar for coming up, an inbox for later. Each
  has its own tooltip. The same icons now head those groups in quick add and the Remembar window.
- **Dragging the strip tucks the summary card away**, and the card comes back beside the strip once it's dropped,
  on whichever side it now sits. It also comes back after a full-screen app closes, instead of disappearing.

## 0.3.0

- **The strip.** A narrow bar on the edge of the screen counting what's overdue (red), coming up (amber) and the
  rest.
  - **Click** it to open quick add beside it. **Right-click** for Quick add, Open Remembar, today's summary,
    Settings and Hide.
  - **Drag** it up and down its edge, across to the other edge, or onto another monitor; it remembers where you put
    it.
  - It shows on every virtual desktop, never takes focus from what you're typing in, and steps aside while a
    full-screen app (a game, a video, a presentation) covers its monitor.
  - Turn it on or off from the tray menu or Settings, where "Put it back on the right" resets its position.
- **The start-up summary** now appears as a card beside the strip, staying until you dismiss it (click it to open
  quick add). With the strip off, it's still a notification.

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
