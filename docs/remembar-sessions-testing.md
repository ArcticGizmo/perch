# Resume brings a running session forward: testing

What changed (docs/remembar-sessions-proposal.md): every resume by id goes through one rule,
`SessionOpenRouting.Decide`. If Perch holds the session, its view is shown. If it's running anywhere else, it is brought
forward. Only a session nobody is running gets opened, in a session window or (with `--terminal` /
`"target":"terminal"`) a new terminal. The control pipe's reply now carries an `action`. Requests that arrive before the
monitor's first scan wait for it, for at most 5 s.

## Already verified

- `ControlProtocolTests`: `--terminal` parsing, `target` on the wire (round trip, absent, rejected values), `ControlReply`
  `action` round trip (old and unknown actions read as none), and the routing table.
- Builds clean on both heads; the full .NET suite passes.

Nothing below has been run live yet.

## Manual checks

In these checks, `perch` is the installed build, or a dev tray started with
`dotnet run --project src/Perch.App -f net10.0-windows10.0.19041.0 -- <args>`. A dev tray listens on its own pipe, so
use dev for both ends.

### 1. Resume a session that's running in Windows Terminal

Start `claude` in a Windows Terminal tab and note its session id (overlay row → copy id, or `~/.claude/sessions/<pid>.json`).
Switch to another window, then from a different terminal: `perch --resume <id>`.

- **Before:** a Perch session window opens on that conversation. Sending in it is refused ("live in a terminal").
- **After:** the Windows Terminal tab comes forward. No window opens. The terminal prints `Brought it forward.` and the
  exit code is 0.

### 2. The same with the tray not running

Exit Perch, then `perch.exe --resume <id of the running session>`.

- **Before:** the tray starts and opens a session window (the live list was still empty).
- **After:** the tray starts, waits for its first scan, and brings the terminal tab forward. No window opens.

### 3. A stopped session, in a terminal

Pick a stopped session id (Recent list → copy id). Run `perch --resume <id> --terminal`.

- **Before:** `--terminal` was ignored, and a session window opened.
- **After:** a new terminal tab (your Settings → Reopen terminal choice) runs `claude --resume <id>` under the account
  that owns it. The CLI prints `Resuming it in a terminal.`

### 4. A stopped session, no flag

`perch --resume <stopped id>`: a session window opens on it, as before. Prints `Opening in Perch.`

### 5. A running session with no window

Start `claude` in a terminal, then close the terminal window while leaving the process alive (or use a session whose
row says "No window to focus" when clicked). `perch --resume <id>`.

- **After:** the "No window to focus" toast appears. The CLI prints
  `It's running, but has no window on screen to bring forward.` and exits 1.

### 6. Raw pipe reply

With the tray running, in PowerShell (use the dev pipe name for a dev tray):

```powershell
$sid = ([Security.Principal.WindowsIdentity]::GetCurrent()).User.Value
$p = [IO.Pipes.NamedPipeClientStream]::new('.', "perch-control-$sid", 'InOut', [IO.Pipes.PipeOptions]::CurrentUserOnly)
$p.Connect(3000)
$w = [IO.StreamWriter]::new($p); $w.AutoFlush = $true
$w.WriteLine('{"cwd":"C:\\Users\\you\\repo","resume":"<id>","target":"terminal"}')
[IO.StreamReader]::new($p).ReadLine()
```

- Running id → `{"ok":true,"message":"Brought it forward.","action":"focused"}`.
- Stopped id → `"action":"terminal"`. With `"target":"window"` or no target, it's `"action":"opened"`.
- `"target":"desktop"`, or a folder that doesn't exist → `{"ok":false,…,"action":"failed"}`.

### 7. Recent list

Overlay → Recent, with the flyout opened *before* one of its sessions was started in a terminal: both the row click and
the terminal button bring that terminal forward instead of opening a second copy. (`/resume` in a session window is
unchanged: it still refuses a session live in a terminal before it gets this far.)
