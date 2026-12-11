# Changelog

All notable changes to Remembar are documented here.
Format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

---

## [Unreleased]

- Quick add with Alt+Shift+R, dates read as you type ("call Bob friday 3pm")
- Reminders a day ahead by default, with Done and Snooze
- A start-up summary of what's overdue, due and coming up
- The strip: overdue, coming up and later, on any screen edge
- Tasks list, with what's in progress first and done tasks a toggle away
- Kanban: Todo, In progress, Done (done cards linger two days, then retire)
- Flags: waiting on, blocker, question… as many as a task needs, each with a revisit date and a reminder
- Search finds any task, done ones included
- One due-date box: type it or pick it
- Per-task reminders, or your defaults
- One window per virtual desktop (it never drags you back to another)
- Start with Windows, a rebindable shortcut, 18 themes
- Installs on x64 and native ARM64
- `remembar` in a terminal: add, list, done, snooze, open (your tasks never notice you didn't click)
- `remembar watch --json` streams the list, one snapshot per change, for other tools to follow
- The installer puts `remembar` on your PATH, and the uninstaller takes it back
- A one-line PowerShell install that picks x64 or ARM64 and checks the download before running it
- Back and forward in the window, browser style (Alt+Left/Right and the mouse's side buttons work too)
- Pages slide in the direction you went, so you can tell you've moved
- A search in force lights up, so a filter can't hide your tasks unnoticed
- "+ New task" is the one way in on the Tasks page, in a colour you can't miss
- Dragging the strip shows a ghost of where it'll land, the right way up, and lights the edge it'll join
- The strip: its + is quick add, a click anywhere else shows your tasks
- A task's status is a dropdown (choosing Done is marking it done), with Delete tucked in a ⋯ menu
- A bell beside the due date counts down to the next reminder; click it to change them
- Every task keeps a history: renames, status, dates, flags, snoozes, all of it, under Activity
- Title and notes save when you say so (✓, Enter), and leaving with an edit unsaved asks first
- A flag's revisit follows its reason ("with seng until tomorrow 9am"), with +1/+2/+3 days and +1 week picks
- "Your day starts at" keeps revisits and all-day reminders out of the small hours
- A strip stranded off-screen (monitor unplugged, scaling changed) walks back by the shortest route
- The strip keeps to the edge when the taskbar, or a docked bar like perch's sidebar, changes size
- Settings in tidy cards, centred like the task list
- Updates itself: an hourly look for a new version, "Check for updates" in the tray, and Update now in Settings → About
- An x64 copy on an ARM64 PC offers to switch to the native build (same tasks, less emulation)
- Settings → About says what you're running: architecture, install type and update channel
- Icons drawn big and shrunk down, so the small ones stay crisp in the taskbar, Explorer and the tray

---
