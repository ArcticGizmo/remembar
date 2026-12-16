# Changelog

All notable changes to Remembar are documented here.
Format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

---

## [Unreleased]

- Notes stay where you put them: sorted newest first by default, no longer by whatever you touched last
- Sort notes by newest, oldest, last edited or name (it remembers)
- Each note says when it was made and when it was last edited
- A Meetings tab for minutes: title, when, who came, what was said
- Meeting actions belong to someone: "Priya: check the numbers friday nudge wed" is Priya's, due Friday, chase on Wednesday
- Tasks can be assigned to people (several, even), shown as chat heads; yours wear the special "me" one
- A follow-up date on any task reminds you to nudge whoever has it
- Mine · Everyone · Priya…: chips above the list (and the board) show who has what
- Other people's tasks stay off your list, board and strip until you ask for them
- Quick add knows people too: "Priya and Sam: send the deck friday nudge wed"
- Attendees from earlier meetings are suggested as you type
- Meetings show on the calendar, and an action links back to the meeting it came from

---

## [v0.1.3] - 2026-12-15

- Notes have names, typed above the note (no longer borrowed from line one)
- New notes start at the name; Enter moves on to the words
- Older notes arrive as "Unnamed (1)", "Unnamed (2)"... (shown faintly, as a hint)
- Search looks in note names too
- Click a link to edit its words or where it goes
- Ctrl+click opens a link (clicking had other plans)
- Middle-click opens a web link in a new browser window
---

## [v0.1.2] - 2026-12-14

- Notes are rich text now, saved quietly as markdown
- Edit as it reads: `**bold**` turns bold as you close it
- `### ` for a heading, `- ` for bullets, `1. ` for numbers
- `[] ` makes a checkbox; click to tick (no typing required)
- Enter, Tab and Shift+Tab drive lists like you'd expect
- Headings, quotes, code and tables, all shown formatted
- Links open with a click: web pages, files, folders, shares
- Programs are shown in their folder, never run from a note
- Paste a link over words to link them; drop files to link those
- Select across lines or Ctrl+A; copying gives the markdown
- Ctrl+B, Ctrl+I, and undo that spans lines
- Ctrl+Backspace eats a word, then the bullet, then the line break
- A `<>` button for the raw markdown, for purists
- Task notes save as you type; the Activity says which box was ticked
- Checklist progress on the list and board (2/5, green when done)
- Exit Remembar from the strip's right-click menu (even slim bars need a break)

---

## [v0.1.1] - 2026-12-13

- Calendar: your tasks on their due dates, a month at a time
- Busy days fold into "+N more"
- Double-click a day for a task due then (9am, before the coffee wears off)
- Done tasks stay on the calendar, struck through
- Notes: for whatever comes to mind, no deadline attached
- Notes save as you type; blank ones tidy themselves away
- A note button on the strip (far from the +, so ideas don't become chores)
- Perch's overlay can quick add and start a note too

---

## [v0.1.0] - 2026-12-13

- Quick add on Alt+Shift+R, dates read as you type ("call Bob friday 3pm")
- Reminders a day ahead by default, with Done and Snooze
- Per-task reminders, or your defaults
- A start-up summary of what's overdue, due and coming up
- The strip: overdue, coming up and later, on any screen edge
- Drag the strip; a ghost shows where it'll land
- The strip keeps to the edge as the taskbar or perch's sidebar moves
- A stranded strip walks back on screen (monitors come and go)
- Click the strip for your tasks, its + for quick add
- Tasks list, in-progress first, done tasks a toggle away
- Kanban: Todo, In progress, Done (done cards retire after two days)
- Flags: waiting on, blocker, question, each with its own revisit reminder
- Search finds any task, done ones included
- One due-date box: type it or pick it
- A bell beside the due date counts down to the next reminder
- Every task keeps a history, under Activity
- Title and notes save when you say so (leaving unsaved asks first)
- "Your day starts at" keeps reminders out of the small hours
- Back and forward, browser style (mouse side buttons included)
- Pages slide the way you went, so you know you've moved
- A search in force lights up (a filter can't hide tasks quietly)
- One window per virtual desktop (it never drags you to another)
- Start with Windows, a rebindable shortcut, 18 themes
- `remembar` in a terminal: add, list, done, snooze, open
- `remembar watch --json` streams your tasks for other tools
- Installs on x64 and native ARM64, with `remembar` on your PATH
- A one-line PowerShell install that checks the download first
- Updates itself, hourly or from "Check for updates" in the tray
- An x64 copy on ARM64 offers to switch to the native build
- Settings → About says what you're running and where it updates from
- Link Claude Code sessions to a task, and see which are running
- Link from a picker, or `remembar link <task> --session <id>` (`unlink` undoes it)
- Resume a linked session in Windows Terminal, under the right account
- Start a session from a task: folder, account, opening prompt
- A `/clear` doesn't lose the link (it follows the session to its new id)
- With perch: jump to a running session, or open one in a perch window
- Settings → Claude: your Claude accounts, by name (or borrow perch's)
- A logo you can read at tray size (one colour, a bigger tick)

---
