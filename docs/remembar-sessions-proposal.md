# Remembar sessions: what Remembar needs from perch

[Remembar](https://github.com/ArcticGizmo/remembar) (`../remembar`) is a tray app for tasks and reminders. A task can
link Claude Code sessions, list them with whether they're running, resume a stopped one and start a new one, all
without perch (Remembar's `docs/claude-sessions-plan.md`, steps 1–4, built 2026-12-13). Step 5 lets Remembar hand a
session to perch, which can do two things Remembar deliberately doesn't: **jump to a running session** (perch already
knows which terminal, Desktop window or session window holds it) and **open one in perch's session window**.

This is the perch half, as agreed after review (2026-12-13). It is built here on its own (branch `remembar-sessions`).
Nothing in it depends on Remembar being installed, and the core of it is not Remembar-specific: it fixes what
`perch --resume <id>` does for a session that's already running, for every caller. Every change to the control pipe
is additive: an old Remembar or a hand-run `perch --resume` keeps working.

## How Remembar calls perch

- **The existing control pipe**, `ControlProtocol.PipeName` (`perch-control-<SID>`, or `perch-control-dev-<SID>` for a
  dev tray), `PipeOptions.CurrentUserOnly`, one `SessionOpenIntent` JSON line in, one `ControlReply` line back.
  Remembar sends `{"cwd": "<the session's folder>", "resume": "<session id>"}` plus `target` (below).
- **Perch not running:** Remembar starts `perch.exe --resume <id> <cwd>` (adding `--terminal` where asked). It finds
  perch at `%LOCALAPPDATA%\Perch\current\perch.exe` (the Velopack install), else `perch.exe` on `PATH`, the same rule
  perch uses for sprig. Name `perch.exe`, never a bare `perch`: that resolves to the `perch.com` console shim. There is
  no reply on this path; Remembar words it as "Asked perch to open it".
- **Foreground rights:** Remembar calls `AllowSetForegroundWindow(ASFW_ANY)` just before it connects, so whatever perch
  brings forward may take the foreground. Nothing extra is needed on perch's side; it's noted so a focus that "doesn't
  work" isn't chased here first.
- **The account:** Remembar sends only the id and the folder and lets perch resolve the account
  (`TranscriptLocator.ResumeConfigRoot`, which knows `session-accounts.json`). There is no `configDir` field.

## What changes in perch

### 1. Resuming a session that's running brings it forward

**Before:** `OpenSessionIntent` → `OpenSessionResume` shows the view when a Perch-hosted session drives the id, and
otherwise opens a new `SessionWindow` on it. For a session live in a terminal or in Claude Desktop, that window opens
dormant and then refuses to start ("live in a terminal"): a window nobody wanted, and no way to reach the real one.

**After:** one routine, `OpenOrFocus(id, cwd, target, origin)`, decides for every resume-by-id:

| Perch holds it (running or not) | Live in the monitor's list | `target`   | Route                                  |
|---------------------------------|----------------------------|------------|----------------------------------------|
| yes                             | –                          | –          | show its Perch view                    |
| no                              | yes                        | –          | `FocusSession` (terminal/Desktop/etc.) |
| no                              | no                         | `window`   | open a session window on it            |
| no                              | no                         | `terminal` | `ReopenSession` in a new terminal      |

The decision is a pure function in Core, `SessionOpenRouting.Decide(perchHolds, live, target)`, tested as a table. The
pipe, a first-launch `perch --resume <id>`, `-c` once it has picked its session, the overlay's Recent list (both
buttons) and the `/resume` "open in a new window" all go through it, so "resume a running session" means the same thing
everywhere. ("Take over" doesn't: it has just killed the terminal session and wants the window. `/resume` still refuses
a terminal-live session in its own picker first.)

**First launch waits for the first scan.** The pending intent from perch's own command line used to run before the
monitor's first scan, when the live list is still empty, so the live check would always miss. Intents that arrive
before the first scan (from the command line or the pipe) now wait for it, with a 5 s cap so a stuck scan can't
swallow them.

**Edge:** the monitor's list can lag a session that started a second ago. A miss there falls through to opening it,
and the session window's own guard still refuses to start a second process.

### 2. `target` picks where a stopped session opens

- **Intent field:** `"target": "window" | "terminal"`. Absent means `window`. Any other value, or a non-string, rejects
  the whole request, as every other field does. A string rather than a `terminal: true` bool leaves room for a
  `"desktop"` target if Claude Desktop ever accepts "open this Code session".
- **Applies to** a resume by id and to `-c` (once it has picked a session). A fresh session ignores it and opens a
  window.
- **CLI flag:** `perch --resume <id> --terminal` (and `perch -c --terminal`) sets it. Listed in `CliUsage`.
- **The terminal launch** is perch's `ReopenSession`: it honours the user's `ReopenTerminal` choice and the account perch
  remembers, and refuses an id that isn't a plain token, falling back to copying the resume command.

### 3. The reply says what happened

`ControlReply` gains `"action"`. `ok` and `message` stay as they were.

| `action`    | `ok`  | Meaning                                                                         |
|-------------|-------|---------------------------------------------------------------------------------|
| `focused`   | true  | A running session was brought forward (its terminal, Desktop, or Perch view).   |
| `no-window` | false | It's running, but there's nothing on screen to bring forward (window hidden or closed, or an autonomous run). Perch also shows its own toast. |
| `opened`    | true  | A session window opened (a resume, `-c`, a fresh session or the picker).        |
| `terminal`  | true  | A new terminal is resuming it.                                                  |
| `copied`    | true  | No terminal could be started; `claude --resume <id>` is on the clipboard.        |
| `failed`    | false | The request was refused (malformed, or a folder that doesn't exist) or opening threw. |

Remembar should treat an `action` it doesn't know as `opened`, so perch can add one later.

**An older perch** sends no `action`, and ignores `target`: it opens a window even when the user chose a terminal.
Remembar treats a missing `action` as "opened, probably in a window" and words it vaguely. No version handshake.

**The cwd must exist.** `Parse` refuses a request whose folder is gone (a removed worktree, say), with
`action: "failed"`. That holds even when the session is running and only needs focusing; Remembar should say "the
folder is gone" rather than retry.

## Contracts Remembar relies on (keep them stable)

Remembar reads two of perch's files, **read-only**, so Settings → Claude can offer "Import from perch" and so a session
in a `projects/` folder shared by several accounts still gets its account:

- `%APPDATA%\Perch\settings.json`: `DeclaredConfigDirs` (array of root paths) and `ConfigDirLabels` (array of
  `{ "Path": <real path>, "Label": <text> }`). Only these two keys are read; a missing key reads as empty.
- `%APPDATA%\Perch\session-accounts.json`: `{ "<sessionId>": { "Root": <config-dir root>, "SeenUtc": … } }`. Only `Root`
  is read. The map is capped at 2000 entries (`SessionAccounts.MaxEntries`) and drops the oldest, so a missing id
  means "account unknown", never an error.

A dev tray keeps both under `%APPDATA%\Perch (Dev)\` (`AppProfile.DataFolderName`); Remembar reads only the installed
profile's folder.

`settings.json` member names are already treated as stable (perch-hook reads the raw file); this asks the same of
`session-accounts.json`. If either shape has to change, a `perch configdirs --json` (dirs, labels, and the
session-to-account map) would let Remembar stop reading files. Not wanted now; it's the way out.

## Known edges

- **A linked id can go stale.** After `/clear` the running session carries a new id. Remembar's link then names a
  conversation nobody runs, so perch opens it rather than focusing the live one. Remembar's to handle (re-link from
  `sessions/{pid}.json`), not perch's.
- **Two notes for one failed focus.** Perch toasts a tab miss or a missing window; Remembar may note it on the row too.
  Remembar shouldn't repeat perch's wording.

## Not asked for now

- **`perch sessions --json`** (live sessions with id, cwd, title, account). Remembar reads `sessions/` and `projects/`
  itself, by perch's rules (real-path dedup, the `.configdir` marker, `session-accounts.json`).
- **The linked task on perch's session row.** Belongs with perch's Remembar integration (Remembar's M6: one
  `remembar watch --json` child). Remembar's `watch` snapshot will gain an additive field (task id → linked session
  ids) when perch wants it.
- **Claude Desktop as a target for a stopped session.** Still unknown whether Desktop can be told to open a given Code
  session. `target` has room for it; the running case is covered by change 1.

## Testing

- **Pure (Core):** `SessionOpenIntent.Parse`/`FromArgs`/`ToJson` with `target` (window, terminal, absent, unknown
  string → rejected, non-string → rejected; `--terminal` on the command line); `ControlReply` round-trips `action`,
  an old reply without one parses with none, an unknown one parses as none; `SessionOpenRouting.Decide` over the table
  above.
- **By hand**, steps in `docs/remembar-sessions-testing.md`.

## Remembar's side, once this lands

- On a linked session's row: **Jump to it** for a running session, and **Open in perch** next to resume (when perch is
  installed). Both send the intent above.
- A setting for where ▶ opens a stopped session: Remembar's own terminal launch, or perch (`target: "terminal"` or
  `"window"`).
- The reply's `action` worded as a short note on the row.
