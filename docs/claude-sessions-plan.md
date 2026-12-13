# Claude sessions on a task: plan

Link Claude Code sessions to a task, and start new ones from it, so a task is one click from the work it's about.
Remembar does this on its own; perch, when installed, adds what only it can do (jumping to a running terminal,
its session window, account labels). Written 2026-12-11. All five steps built 2026-12-13 (Core, Settings → Claude, the Sessions section and `remembar link`, resume and start
in a terminal, and perch: jump and open, against perch 0.6.27).

## What the user gets

- A **Sessions** section on the task page: the sessions linked to the task, each with its title, folder, account
  and whether it's running. Under it: **Start a session** and **Link a session**.
- **Open** on a linked session asks where:
  - **Terminal**: Windows Terminal running `claude --resume <id>`, in its folder, under its account.
  - **Perch**: perch's own session window (only offered when perch is installed).
  - **Claude Desktop**: see "Open questions".

  If it's already running, the first choice is **Jump to it**: its terminal, its perch window or Desktop.
- **Start a session** asks for a folder (recent folders first), an account (config dir) and where (as above).
  Remembar chooses the session id up front (`claude --session-id <uuid>`), so the new session is linked before
  it starts and nothing has to be matched up afterwards. There's an option to seed it with the task's title and
  notes as the first prompt.
- **Link a session** lists the sessions on disk, running first and then recent, across every account, and
  filters by folder and title.

## Model (Core)

A task gets `List<SessionLink> Sessions`, in the history like everything else:

```
SessionLink { SessionId, Cwd, ConfigDir?, Title?, LinkedUtc, Pid?, StartedAtMs?, FormerIds }
```

- `SessionId` is Claude Code's session UUID: the key everything else hangs off.
- `Cwd` is required. A resume runs there, and it's how a transcript is found when the account is unknown.
- `ConfigDir` is the account it ran under, or null for the primary. Snapshotted when linked, and re-checked before
  each launch (see Accounts).
- `/clear` keeps the process and gives it a new session id. Nothing on disk links the two (there is no `formerNames`;
  the registry is rewritten with the new id, as perch's `ClearedSessions` found). So a link remembers the process it
  was last seen running in (`Pid`, `StartedAtMs`, recorded by `TodoStore.NoteSessionSeen`), and a running registry
  entry with that same process under another id is the session it became: `ClaudeSessionReader.Find` returns it with
  `ReboundFrom`, and `TodoStore.RebindSession` moves the link on, keeping the old id in `FormerIds`. It's a rebind,
  not a new session, so it stays out of the history. A `/clear` made while Remembar never saw the session running
  can't be followed.

## Where sessions live: config dirs

There can be several Claude config dirs, one per account under `CLAUDE_CONFIG_DIR`. Each holds `sessions/<pid>.json`
(the live registry) and `projects/<cwd-slug>/<id>.jsonl` (transcripts). Remembar follows the same rules as perch's
config-dir layer (`perch/docs/config-dir-plan.md`):

- **The set** is the primary (`~/.claude`, or `CLAUDE_CONFIG_DIR` if set, which pins it to that alone) plus
  folders the user declares in Settings → Claude. If perch is installed, an "Import from perch" button reads its
  declared list. Remembar never decides membership by guessing a folder layout; a scan only suggests folders.
- **Dedup by real path.** Accounts often link `projects/`, and sometimes `sessions/`, onto one tree. Enumerating
  without resolving links lists every session once per account.
- **Attribution.** A session belongs to the dir whose `sessions/` registry holds it. Failing that, it belongs to
  the dir whose `projects/` holds its transcript; when that tree is shared, the `<id>.configdir` sidecar perch's
  hook writes settles it. If none of these settles it, it's unknown, never "the primary".
- **Running** means a registry file names the id and its `pid` is alive, with a start time matching `procStart`.
- Every read is best-effort: one unreadable dir doesn't sink the list.

This lives in Core (`Claude/ClaudeConfigSet`, `Claude/ClaudeSessionReader`), reading real files with the link
resolver and the process probe (`IProcessProbe`, `Platform.Windows/ProcessProbe`) passed in, and is tested against
fixture trees (`ClaudeSessionsTests`), including shared `sessions/` and `projects/`, markers and a `/clear` rebind.

- **Titles:** the latest `/rename` (a `custom-title` record) in the transcript's last 128 KB, else the registry's
  `name` for a running session. Claude's automatic `ai-title` is ignored, as perch does.
- **Measured on a real machine** (4 config dirs, claude-envs sharing one `projects/`): running sessions 54 ms, the
  list of 50 recent 150 ms, a lookup 4 ms. Only 5 of 52 recent sessions could be given an account: a shared
  `projects/` can't tell, and the hook's marker is only there while a session runs. Perch's own record of which
  account each session ran under (`session-accounts.json`, `SessionAccounts`) would settle most of the rest; worth
  reading alongside "Import from perch" (step 2).

## Accounts

- Every launch names its account: `CLAUDE_CONFIG_DIR=<dir>` for a non-primary dir. A resume uses the link's
  `ConfigDir`, re-checked against where the transcript is now. A start uses whichever account was picked; it
  defaults to the account last used for that folder, else the primary.
- Account names come from the user's labels in Settings, or perch's labels when imported. They don't come from
  credentials.
- **With perch:** perch also knows which account a session ran under (`session-accounts.json`) and has a richer
  account model. When perch is the target, Remembar passes the id and folder and lets perch resolve the account.
  The perch-side work could also expose `perch configdirs --json`, so Remembar reads perch's set directly instead
  of importing it.

## Launching (Platform)

- **Terminal:** `wt.exe -d "<cwd>" cmd /k set CLAUDE_CONFIG_DIR=<dir>&& "<claude>" --resume <id>` (or
  `--session-id <id>` to start), with a `cmd /k` fallback when Windows Terminal is missing. The quoting rules
  match perch's `ClaudeCli.WindowsCmdLine`. Ids are checked against `[A-Za-z0-9-_]{8,}` before they go anywhere
  near a command line.
- **Perch:** its control pipe, `\\.\pipe\perch-control-<user SID>` (CurrentUserOnly), sent
  `{"cwd":..,"resume":<id>}`. If the pipe isn't there, Remembar starts `perch --resume <id> <cwd>`.
- **Jump:** Remembar hands its foreground right on first (`AllowSetForegroundWindow`), then calls perch. Remembar
  doesn't re-implement terminal finding (process-tree walks, Windows Terminal tab selection). Without perch, "Jump"
  for a running terminal session isn't offered.
- **Claude Desktop:** see "Open questions".

## Perch side (small changes, part of M6)

1. **Focus instead of a dead end:** when `--resume <id>` (or the pipe) names a session that's live in a terminal,
   call `FocusSession` rather than opening a dormant window. Then "resume" means "jump if running, else open".
2. **`--terminal` on the intent**, so a resume goes through perch's `ReopenSession` (the user's terminal choice and
   the right account) instead of its window.
3. Optional: `perch configdirs --json` and `perch sessions --json` (live sessions with id, cwd, title, account).
4. Later: show the linked Remembar task on perch's session row, from the `remembar watch --json` stream M6 already
   reads.

## Order

1. **Built.** Core: `SessionLink` and the history entries (linked, unlinked; a rebind is quiet); the reader (config
   dirs, dedup, attribution, running, `/clear` rebind), with fixture tests.
2. **Built.** Settings → Claude: the config dirs (primary first, can't be removed), a name for each, "Add a folder…",
   and "Import from perch", which copies perch's `DeclaredConfigDirs` and `ConfigDirLabels` into Remembar's settings
   (`ClaudeConfigDirs`, `ClaudeConfigLabels`) and never writes perch's files. Perch's `session-accounts.json` isn't
   imported: the reader consults it live as the last word on a shared folder (after the hook's marker), which took
   the real machine from 5 to 48 of 52 sessions with an account.
3. **Built.** The Sessions section, under the notes (`Views/SessionsPanel`): each link with its name, folder, account
   (when there's more than one) and "running now" / "3 h ago" / "not on this PC any more", and an unlink button.
   "Link a session" opens a picker of running then recent sessions with a filter (Enter links the only match).
   Sessions are read off the UI thread (`Services/ClaudeSessions`), which also moves a link on after a `/clear` and
   records the process a running one is in. CLI: `remembar link <task> --session <id>` (the session must be on this
   PC; it's snapshotted like a pick) and `remembar unlink <task> --session <id or its start>`. A session doesn't yet
   know its own id to link itself; a hook or a slash command that passes it is the natural next step.
   `TaskLine` (the `--json` contract) doesn't carry sessions yet; add a field when perch wants them.
4. **Built.** Resume and Start, in a terminal (works without perch). A stopped session's row has ▶ (resume): a Windows
   Terminal tab running `cmd /k`, falling back to a console window, in its folder under its account (as found now,
   else as linked; the primary is inherited, not pinned). A running one has no button yet: jumping to it is step 5.
   "Start a session" asks for a folder (the task's own folders, then recent ones, or Browse), the account (the one last
   used there), and an opening prompt seeded with the title and notes, editable or clearable. It picks the id, links,
   then launches. Command lines are perch's, ported with its security rules (`Core/Claude/ClaudeCommand`, tested):
   `claude` and `wt` are absolute paths found on PATH (`ExecutableSearch`, never the folder the terminal opens in), the
   id is a checked token, an account path with `% " ; & | < > ^` refuses the launch, and the prompt is cut down to
   letters, digits and `. , - _ / \ : ( ) ' ? !`. When a launch can't happen (no claude on PATH, an unsafe account
   path, no terminal) a dialog shows why and offers to copy the command. Settled open question: the prompt is the title
   and the notes, editable before launch.
5. Perch target and Jump, then the perch-side changes above. **The perch half is scoped for perch to build on its own
   in `../perch/docs/remembar-sessions-proposal.md`** (2026-12-13): a resume of a running session focuses it, a
   `terminal: true` intent field (and `perch --resume <id> --terminal`), and an `action` in the pipe's reply. It also
   records the two perch files Remembar reads (`settings.json`'s config-dir keys and `session-accounts.json`). Remembar's
   side waits on it.

   **Built**, against what perch shipped in 0.6.27 (which differs a little from the ask; perch's proposal is the
   record):
   - The request is `{"cwd","resume"}` plus `"target":"terminal"` when asked (absent means its window; a string, not the
     `terminal: true` first proposed). The reply's `action` is focused, no-window, opened, terminal, copied or failed;
     an unknown or missing one reads as opened (`Core/Claude/Perch.cs`, `PerchProtocol`, tested).
   - `Platform.Windows/PerchBridge` opens `perch-control-<SID>` as perch's own CLI does (current user only,
     identification), after `AllowSetForegroundWindow(ASFW_ANY)`. Nothing listening (1 s): it starts `perch.exe`
     (`%LOCALAPPDATA%\Perch\current`, else on PATH; never a bare `perch`, which is perch's `.com` shim) with
     `--resume <id> [--terminal] <cwd>` as separate arguments, and says "Asked perch to open it". It waits up to 10 s for
     a reply (perch waits up to 5 s for its first scan).
   - On a row, with perch installed: a running session gets "Jump to it" (perch focuses it wherever it is); a stopped
     one gets ▶ and "Open it in a perch window". Settings → Claude → "Resume a session in" chooses what ▶ does: Windows
     Terminal (Remembar's own launch), a terminal through perch, or a perch window. Without perch, ▶ is Remembar's.
   - The reply becomes a short note under the sessions ("Brought it forward."). `no-window` adds nothing (perch shows
     its own notification); a folder that's gone is caught before asking.
   - A `/clear` is followed before asking (the section resolves links first), so a jump names the live id.
   - Talks to the installed perch only, as it reads only the installed perch's files.

## Open questions

- **Claude Desktop:** perch can raise the Desktop window for a session that's running there. Whether Desktop can be
  told to open a particular Claude Code session (a deep link or a command line) is unknown. Find out before
  offering "Desktop" for a session that isn't running.
- **One session on several tasks:** allowed. The session list in perch would then show more than one task.
- **Seeding the first prompt:** settled (step 4): the title and the notes, editable or clearable before launch.

## Should Remembar replace perch's to-do feature?

For anyone running Remembar, yes; for perch on its own, no.

Perch's to-dos are a small built-in: a title, a description, an optional due time, a top-three strip, and a toast.
Remembar is a superset (flags, the board, reminders, history, the CLI, and now sessions), and two to-do lists on
one desktop is one too many. The plan for M6:

- When perch's Remembar integration is on, perch's "To do" strip shows Remembar's tasks, from
  `remembar watch --json`, and its own list steps aside. Actions go through `remembar <verb> --json`. Perch's list
  isn't deleted.
- A one-time **import** moves perch's to-dos into Remembar (`remembar add`, keeping the due time and description),
  offered the first time the integration turns on.
- Perch keeps its built-in for users without Remembar. It's small, already shipped, and perch shouldn't need a
  second app to have a to-do list. Freezing it (no new features) is fine; anything new goes into Remembar.
