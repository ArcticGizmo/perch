# Remembar integration: manual checks

Run a **dev Perch** (`dotnet run --project src/Perch.App -f net10.0-windows10.0.19041.0`) and a **dev Remembar**
(`..\remembar\run.bat`, a Debug build with a pink strip border). Each pairs only with the other.

| # | Do | Before | After |
|---|----|--------|-------|
| 1 | Settings → Integrations → turn **Remembar** on | No Remembar line | A Remembar line directly above the Hypertree line (or above To do if Hypertree is off), showing the logo, three counters, then the note and + at the right |
| 2 | Quit the dev Remembar | Line shows counts | Within ~3 s: "Remembar … not running", with no buttons |
| 3 | Start the dev Remembar again | "not running" | Counts come back within ~3 s, with no Perch restart |
| 4 | In Remembar, add a task due yesterday (`remembar add "test yesterday"` from the dev CLI, or quick add) | Overdue pill shows N | The overdue pill shows N+1 and is filled red, at once |
| 5 | Click the counters | — | Remembar's Tasks window opens and comes to the front |
| 6 | Click the + | — | Remembar's quick-add palette opens |
| 7 | Click the note button (just left of the +) | — | Remembar opens Notes with a new note |
| 8 | Hover the counters ~1 s | — | Tooltip: "N overdue" with up to three task titles, "N coming up" likewise, "N later", "Click to see your tasks" |
| 9 | With the **installed** Remembar running and the dev one quit, look at the dev Perch | — | "not running" (dev Perch never talks to the installed tray) |
| 10 | Settings preview → Rearrange: drag Remembar below Sessions, close Settings | Above Hypertree | The live overlay follows the new order |
| 11 | Turn the setting off | Line present | Line gone at once; `logs/remembar.log` gets no new lines |
| 12 | Against a Remembar without this change (e.g. installed v0.1.0 + release Perch): click + | — | Nothing opens; `logs/remembar.log` records "Unknown command 'quick-add'" |
