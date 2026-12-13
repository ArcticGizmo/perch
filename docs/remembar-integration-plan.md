# Remembar integration

Remembar (`../remembar`) is the family's task app. This is Perch's side of Remembar's M6 milestone, first slice:
Remembar's strip, docked into the overlay.

## What's built

- **Setting:** `ShowRemembar` ("Remembar", Settings → Integrations). Off by default, and nothing is connected or
  probed while it's off.
- **Section:** `OverlaySection.Remembar`, a one-line strip. Default position: directly above Hypertree (between Quick
  links and Hypertree in `OverlaySectionOrder.Default`, so an older saved order splices it in after Quick links).
  It can be dragged elsewhere in the Settings preview's Rearrange mode like any section.
- **Look:** Remembar's logo (`Assets/remembar.png`, a copy of Remembar's `icon.png`) on the left. After it come the
  controls of Remembar's flat floating strip, with the same Material icons: overdue (alarm clock), coming up
  (calendar) and later (inbox), a divider, then the note-with-pencil and the + side by side at the right. (Remembar
  puts the note at the far end from the +; here both sit at the right, where the overlay keeps its buttons.) The
  icons, pills and logo are sized off the row height, so they fill the line. Overdue and coming
  up fill their pill red and amber (theme `StatusError`/`StatusAwaiting`) when non-zero. Later fills with the sunken
  surface. A zero goes faint. While no Remembar tray is running, the line reads "Remembar … not running" and has no
  buttons.
- **Actions:** a click on the counters opens Remembar's Tasks window (`open`). The note opens Notes with a new note
  (`note`). The + opens quick add (`quick-add`). A dwell tooltip lists the counts with the first few overdue and
  coming-up tasks.

## How it talks to Remembar

Perch connects to Remembar's control pipe directly (`Perch.Data.Remembar.RemembarPipe`) instead of running
`remembar watch --json`. The CLI is only a thin client of the same pipe, and the snapshot line is the same public
`TaskSnapshot` (schema 1). Going direct means there's no `remembar.com` to find and no child process to restart.

- `RemembarMonitorHost` holds one `watch` connection. Remembar sends a whole snapshot on connect and on every change.
  `RemembarStatus.Parse` reads only the counts and the outstanding tasks, and ignores anything it doesn't know.
- No tray: Remembar's single-instance mutex is missing, so the host knows at once. It re-probes every 3 s, which
  costs one mutex open and never a connect. A dropped connection (a tray restart or an update) retries after 1 s.
- `quick-add` and `note` are new pipe commands, added to Remembar alongside this work (`ControlRequest.QuickAdd` /
  `Note`). An older Remembar answers "Unknown command", which goes to `logs/remembar.log`.

### Dev pairs with dev

A Debug Remembar suffixes its pipe and mutex with `.Dev` (`Remembar.Control.Dev.<session>`,
`Local\Remembar.SingleInstance.Dev`). Perch picks the suffix from `AppProfile.IsDev`, so a dev Perch (a Debug
build, or `PERCH_DEV=1`) talks to the dev Remembar (`run.bat`). An installed Perch talks to the installed Remembar,
and updates to either side can be tested without touching the copies in daily use.

## Not done (rest of Remembar's M6)

- Hiding Remembar's own strip while Perch shows its counts. Two bars on one edge is one too many. This needs a signal
  from Perch to Remembar.
- Perch's built-in to-dos stepping aside for Remembar's tasks, and the one-time import.
- Session-row links (a task's linked Claude sessions).
