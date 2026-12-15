# System monitor: manual testing

Companion to `docs/system-monitor-plan.md`. One section per phase, added as each checkpoint lands.

## Builds

- **Before (main):** `git checkout main && dotnet run --project src/Perch.App -f net10.0-windows10.0.19041.0`
- **After (branch):** `git checkout system-monitor && dotnet run --project src/Perch.App -f net10.0-windows10.0.19041.0`
- **Headless:** `dotnet run --project src/Perch.App -f net10.0-windows10.0.19041.0 -- render <dir>` writes
  `sensors_live.txt` (this machine's sensors through the real reader) and `overlay_temperature_*.png`.

## SM1: sensors and the temperature chip

Verified so far: unit tests (`SensorTests`), the headless render (cool / warm / hot / throttling / chosen / none /
live) under Midnight and Daylight, and `sensors_live.txt` on the dev machine: 11 plausible thermal zones, 3 dropped
(`PSOC`, `PSYS`, the empty `TPOL`), NVML's GPU and NPU, and the NVMe disk with its 86/88 °C limits. **Not yet run
live:** the chip on the real overlay, its hover, click and menu.

| # | Do this | Before (main) | After (branch) |
|---|---|---|---|
| 1 | Settings → search "temperature" | Nothing | **Temperature** toggle (System & metrics), on |
| 2 | With System metrics on, look at the overlay's CPU/RAM strip | Two full-width bars | The bars stop short; a chip at the right spans both rows: thermometer, "82°", "SoC" beneath, tinted amber at 75–87 °C (green below, red from 88) |
| 3 | Wait 5 to 10 s | n/a | The number moves with the machine (compare `Get-Counter '\Thermal Zone Information(*)\High Precision Temperature'`, tenths of a kelvin) |
| 4 | Hover the chip ~1 s | n/a | Tooltip lists every sensor hottest first, the chip's one marked ◂; warm/hot ones coloured; no `PSOC`/`PSYS`/`TPOL` |
| 5 | Click the chip | n/a | The Resource monitor opens |
| 6 | Right-click the strip → **Temperature chip shows ▸** → a disk | Menu has only "Analyse…" / "Hide system metrics" | The chip switches to the disk ("39°", "Disk"); the choice survives a restart |
| 7 | Right-click → **Show sensors ▸** → untick the chip's sensor | n/a | It leaves the tooltip; the chip falls back to the hottest; re-tick brings it back |
| 8 | Settings → Temperature off | n/a | Chip gone, bars full width; `perch` stops reading sensors (no `nvml.dll` activity in Process Monitor after 10 s) |
| 9 | Turn System metrics off, then on (strip right-click / header menu) | n/a | Chip follows the strip both ways |
| 10 | Load the machine until a zone throttles (e.g. a long `dotnet build perch.slnx --no-incremental` loop on battery) | n/a | If `% Passive Limit` drops below 100 the chip goes red and breathes; tooltip says "throttling". Note if it never happens |

Not testable on the dev machine: a discrete or non-NVIDIA GPU (expect no GPU sensor beyond any `TGPU`-style zone), an
x64 laptop's zone names (expect raw names such as `TZ00`, `CPUZ` → "CPU"), and a machine with no thermal zones at
all (expect no chip and full-width bars).

## SM2: the live Summary

Verified so far: unit tests (`LiveSummaryTests`: verdict rules, memory bar arithmetic, rows, rolling window, the
file-less keep-everything sampler), and the headless render: `resource_summary_*.png` from the sample recording,
`resource_summary_live_1x.png` + `resource_summary_live.txt` from this machine's real processes (four 1 s ticks),
and `resource_sensors_1x.png`. The real window is probed too (`resource_window_*.png`, `resource_window.txt`: shown, live
for 7 s, then Recording and back; `PERCH_RENDER_PROBE=resource-window` runs only that). The first live run crashed
on open (the hidden Recording timeline painted at width 0 and threw); fixed in 97c0f3a and caught by that probe.
**Not yet run live since the fix:** the window itself, the 2 s refresh, clicks and the sensor edits.

| # | Do this | Before (main) | After (branch) |
|---|---|---|---|
| 1 | Click the overlay's temperature chip (or right-click the strip → Analyse resource usage…) | Opens on the last recording's timeline | Opens on **Summary**; "Measuring…" for ~2 s, then the verdict, cards, memory bar and the application list; status "Live · every 2 s · last 5 minutes" |
| 2 | Watch for 30 s | n/a | CPU card and row sparklines grow every 2 s; numbers roughly match Task Manager (Processes tab grouped by app) |
| 3 | Run a CPU hog: `powershell -c '$e=(Get-Date).AddSeconds(60); while((Get-Date) -lt $e){}'` (twice in parallel on a many-core machine) | n/a | Within ~6 s the verdict turns amber if total CPU passes 50%: "… is the busiest" / "using most of your CPU", naming Windows Terminal / PowerShell's group; its row is washed |
| 4 | In a Claude session, ask: `Run "dotnet build perch.slnx --no-incremental" and tell me how long it took.` (bills a short session) | n/a | During the build the verdict names `Claude session “<name>”` with "Mostly dotnet …" (or MSBuild/VBCSCompiler) |
| 5 | Click a row; click a big one (Windows, Chrome) | n/a | Small groups open as a process tree; big ones list their 12 heaviest processes then "+N more"; click again closes. Each process has a share bar + % in the CPU and Memory columns: its share of the **whole group** (a grandchild is measured against the group, not its parent), so the heaviest child stands out; 50%+ reads bold |
| 6 | Look at the memory bar legend | n/a | Six named groups, Other apps, Windows kernel & file cache, Shared and system overhead (estimated), Available; the sizes add up to the "of N GB" figure |
| 7 | Sensors column: double-click a sensor, type a name, Enter | n/a | Renamed here and on the overlay chip's tooltip; survives a restart. Right-click → Reset name restores it |
| 8 | Right-click a sensor → Hide; then right-click it under "Hidden" → Show | n/a | Moves to the greyed Hidden list and leaves the overlay chip/tooltip; comes back |
| 9 | Right-click a sensor → Show this on the overlay chip | n/a | The overlay chip switches to it; the row reads "◂ chip" |
| 10 | Switch to Recording, then Hooks, then back | n/a | Recording shows the last saved recording as before; the live sampler stops off Summary (Process Monitor: `perch` stops enumerating) and restarts on return with a fresh 5-minute window |
| 11 | Start recording from the Summary | n/a | Switches to Recording and records as before |
| 12 | Close the window with Summary showing | n/a | Sampling stops; the overlay chip keeps updating (its own demand) |
| 13 | On the Summary, press **Pause** (or Space) | n/a | A "Paused at …, showing …" strip above the verdict; status "Paused at … · still sampling"; numbers, graphs and sensors stop moving; rows still expand on click |
| 14 | Wait 20 s, then **Resume** (or Space) | n/a | Jumps straight to current numbers with the graphs filled in for the paused time (sampling never stopped) |
| 15 | Pause, then double-click a sensor and rename it | n/a | The rename works while paused; Space inside the rename box types a space rather than resuming |

## SM3: GPU and unified memory

Verified so far: unit tests (`GpuMemoryTests`: counter parsing, utilisation and per-process folds, the carve-out /
discrete / unknown layouts with the dev machine's numbers, the Summary's bar and GPU rows; `SensorTests`: GPU detail
only on a detail demand) and the render: `resource_summary_live.txt` on the dev machine reads 128 GB installed =
94.5 visible + 31.9 GPU (3.8 in use) + 1.6 firmware, 584 MB shared GPU memory, and per-process GPU (dwm 1.5 GB,
hypertree, chrome…). **Not yet run live:** the window refreshing GPU figures every 5 s.

| # | Do this | Before | After (branch) |
|---|---|---|---|
| 1 | Open the Resource monitor's Summary | The bar ends at the RAM Windows sees; "41 GB in use of 94 GB" | Header adds "· 128 GB installed"; after a white divider the bar shows **GPU memory in use** (solid), **Reserved for the GPU, free** (hatched) and **Firmware & hardware reserved**; the legend adds **GPU (shared system memory)** |
| 2 | Compare with Task Manager → Performance → GPU | n/a | "Dedicated GPU memory" ≈ GPU memory in use; "Shared GPU memory" ≈ GPU (shared system memory) |
| 3 | Open a GPU-heavy page (a WebGL demo, or a 4K video) in Chrome; wait 10 s | n/a | Chrome's row gains/grows "GPU … · N%"; its GPU process row shows "· GPU …"; GPU memory in use grows; close the tab and it falls back |
| 4 | Sensors column → GPU | NVML name, load, power, temperature | Adds "x of 32 GB dedicated · y shared" for the N1X; the NPU listed after |
| 5 | Overlay chip still updates with the window closed | n/a | Yes; the chip's sampler doesn't read per-process GPU counters (no detail without the window) |
| 6 | On a machine with a discrete GPU (if one is to hand) | n/a | No GPU slices on the bar; one line "Graphics card memory: x in use of y (on the card, not in RAM)" under the legend |

## SM4: whimsy

Verified so far: unit tests (`HeatWhimsyTests`, the Sauna case in `AchievementCatalogTests`, `QuietModeTests`' playful
set) and the render (`overlay_temperature_{cool,warm,hot,throttling}_1x.png` showed the bird's badge, since removed;
`resource_sensors_1x.png` the weather line and quips). **Not yet run live**, including the Sauna unlock (the machine
has to throttle).

| # | Do this | Before | After (branch) |
|---|---|---|---|
| 1 | Settings → search "whimsy" (or "weather") | Perch reacts, achievements, basketball… | Adds **Perch weather report**, **Kitchen thermometer**, all on (Perch feels the heat was removed after SM6) |
| 2 | Look at the overlay's bird at idle, then during a long build (`dotnet build perch.slnx --no-incremental` a few times) | Plain bird | *(Removed after SM6: the bird stays plain.)* |
| 3 | Hover the temperature chip | Sensor list | Plus a divider and "🌤 Hot and sticky over the SoC at 88°, gusty CPU winds, … a cool front from the Disk at 39°." |
| 4 | Resource monitor → sensor column | Sensor rows | A forecast line at the top; hot sensors carry a quip ("could poach an egg 🥚"); hidden sensors don't |
| 5 | Header right-click → Quiet mode → 30 minutes | n/a | The bird sleeps (💤); the chip tooltip loses the forecast; within 5 s the monitor's sensor column loses the forecast and quips. Turn Quiet off and they come back |
| 7 | If the machine ever throttles (chip goes red, "throttling") | n/a | Quip "the bird has left the sauna 🧖"; the hidden **Sauna** badge unlocks (Achievements window, Special) |

## SM5: process inspector

Verified so far: unit tests (`ProcessInspectorTests`: thread CPU deltas, module lookup, working-set composition,
region grouping with resident pages, thread states, the refusal list) and the window probe, which inspects the
render process itself through the real Windows reads (`resource_window.txt`, `process_inspector_{threads,memory,modules}_1x.png`).
**Not yet run live:** the 2 s thread refresh (the headless probe's timer doesn't tick, so its CPU column stays 0%),
and inspecting another app's process.

| # | Do this | Before | After (branch) |
|---|---|---|---|
| 1 | Resource monitor → Summary → open a group → right-click a process row | Nothing | Menu: **Inspect process…**, Copy command line / process ID / name |
| 2 | Inspect a busy process (start the CPU hog from the SM2 steps, inspect its `powershell`) | n/a | Inspector opens on Threads; within 2–4 s one thread shows ~100% of a core's share, "Running", started in a module |
| 3 | Memory tab | n/a | A working-set bar (private / shareable / shared) with the proportional share; totals for private, images and mapped files; groups with committed and resident; mapped file paths keep their file name when narrow |
| 4 | Modules tab | n/a | Every DLL by size with its path |
| 5 | Inspect a Chrome renderer, then **Refresh memory** after opening a heavy tab in it | n/a | Resident private data grows |
| 6 | Inspect `MsMpEng` (Defender) or `lsass` from a group | n/a | Header explains Perch doesn't look inside security processes; no threads, no handle opened |
| 7 | Inspect a SYSTEM service host (`svchost`) | n/a | Threads show (CPU, state; start module "—"); a notice says the rest needs admin |
| 8 | Recording page → breakdown → right-click a process from an old recording | Copy items only | **Inspect process (if still running)…**; for one that has exited, the status line says so and nothing opens |
| 9 | Close the Resource monitor with the inspector open | n/a | The inspector closes too |

## SM6: inside the WSL VM and Docker

Verified so far: unit tests (`LinuxVmTests`: meminfo, container list + stats join for cgroup v1 and v2, the engine's
plain and chunked HTTP replies, `.wslconfig` parsing, distro-name guard, the band arithmetic, advice thresholds and
wording, container CPU deltas, the verdict sentence) and the render harness against this machine's real VM
(`resource_summary_live_vm.txt` + `resource_summary_live_vm_1x.png`): docker-desktop running, 14 containers, one read
in ~225 ms; `vmmemWSL` 3.9 GB = containers 274 MB, other Linux processes 256 MB, file cache 1.6 GB, kernel 684 MB,
freed but not returned 1.1 GB. **Not yet run live:** the 30 s refresh inside the window, a second distro (Ubuntu)
running alongside Docker, Docker stopped while WSL runs, and Docker Desktop on its Hyper-V backend.

| # | Do this | Before | After (branch) |
|---|---|---|---|
| 1 | With Docker Desktop running, open the Resource monitor (Summary) | Docker / WSL row: Windows processes only | Within a couple of seconds the verdict ends "Inside it: containers …, file cache …, freed but not yet returned …" when Docker / WSL is the culprit or the largest |
| 2 | Click the **Docker / WSL** row | Its processes | Its processes, then **INSIDE THE WSL VM (vmmemWSL)**: "Linux uses X of the VM's Y · read via docker-desktop", a bar (containers, other Linux processes, file cache, kernel, hatched freed), the legend, **DOCKER CONTAINERS · N running** with CPU, share of the VM and memory, and (when cache + freed ≥ 1 GB and 30% of the VM) the autoMemoryReclaim advice |
| 3 | `docker run --rm -d --name perch-hog alpine sh -c "while :; do :; done"`, wait 30–60 s | n/a | `perch-hog` near the top of the containers with a few % CPU (a share of the whole machine); if CPU is busy enough for a verdict about Docker / WSL, it ends "Busiest container: perch-hog at …". `docker rm -f perch-hog` afterwards |
| 4 | Compare a container's memory with `docker stats --no-stream` | n/a | Perch's figure is its processes' memory, smaller than docker stats' (which adds its share of the file cache) |
| 5 | Add `[experimental]` / `autoMemoryReclaim=disabled` to `%USERPROFILE%\.wslconfig` (no restart needed for Perch to read it), wait 30 s | Advice says "dropCache, the default" | Advice says it's disabled in your .wslconfig and suggests `gradual`. Remove the lines afterwards |
| 6 | Quit Docker Desktop, `wsl --shutdown`, keep the monitor open | n/a | The Docker / WSL row loses the VM panel (no `vmmemWSL`); **no distro starts** (`wsl -l -v` still shows Stopped) |
| 7 | Start only an Ubuntu distro (`wsl -d Ubuntu`), leave Docker stopped | n/a | The panel reads "read via Ubuntu", no containers section; nothing about Docker |
| 8 | Close the monitor | n/a | No more `wsl.exe` spawns (Process Explorer / Task Manager: none every 30 s) |

## Follow-up: delete a recording

Verified so far: unit tests (`ResourceRecordingStoreTests`: deletes only that file, refuses other files, nested and
`..` paths). **Not yet run live:** the menu itself (the headless harness can't open a flyout and click it).

| # | Do this | Before | After (branch) |
|---|---|---|---|
| 1 | Resource monitor → **Recordings ▾** | Recordings listed, no delete | Each recording has a muted ✕ at its end; hovering it turns it red with a "Delete this recording" tooltip |
| 2 | Click a recording's text | Loads it | Still loads it (the ✕ isn't hit) |
| 3 | Click an older recording's ✕ | n/a | Menu closes; "Delete recording" asks; **Keep** leaves it; **Delete** removes it, the status line says "Deleted the recording from …", and it's gone from the menu and from **Show folder** |
| 4 | Load a recording, then delete that same one | n/a | The Recording page empties ("Not recording") |
| 5 | Start a recording | n/a | The Recordings button is disabled, so nothing can be deleted mid-write |

## Feedback round: "+N more", back to live

Verified so far: the window probe starts a recording, switches to **Live** and captures it updating while the
recording runs (`resource_window_live_while_recording_1x.png`; the probe records into its own output folder, not
yours); the render harness opens a big group past "+N more" (`resource_summary_live_all_1x.png`).

| # | Do this | Before | After (branch) |
|---|---|---|---|
| 1 | Live → open a group with more than 12 processes (Windows, or a session running tests) | "+20 more" is plain text | "+20 more" highlights on hover; a click lists every process; the last row then reads **Show fewer** and collapses it |
| 2 | Same on the Docker / WSL row's container list (more than 10 containers) | "+4 more, 14 MB" plain | Expands and collapses the same way |
| 3 | **Start recording** | Switched to Recording; "Summary" didn't read as the way back | The first tab is **Live** (tooltip: keeps running while you record); clicking it shows the live view updating while the recording carries on (the status line still says ● Recording) |

## Feedback round: temperature row and fire

Verified so far: unit tests (`TemperatureHistoryTests`: the row's series for hottest / chosen / hidden sensors,
duplicate and empty reads, the 120-reading window, the graph range and flame headroom; Quiet mode lists the fire
toggle), renders over ten minutes of sample history (`overlay_temperature_{cool,warm,hot,throttling,chosen,nofire,none}_1x.png`,
warm and hot at 1.5×), and the paint bench (unchanged at 214 KB/frame). **Not yet run live:** the history filling
over minutes, the flame flicker on screen, and the Settings preview.

| # | Do this | Before | After (branch) |
|---|---|---|---|
| 1 | Overlay with System metrics on | A chip beside CPU/RAM | Bars run full width; a third row **TEMP** with a graph and "SoC 82°" at the right. From the second reading the line spans the whole row, its points spreading out wide and tightening as readings arrive; after 10 minutes (120 readings) the oldest drop off the left |
| 2 | Hover / click / right-click the row | Same on the chip | Sensor tooltip (+ weather) / Resource monitor / "Temperature row shows ▸", "Show sensors ▸" |
| 3 | Pick **Disk** from "Temperature row shows" | n/a | The graph redraws from the disk's own past readings at once, not from empty |
| 4 | Run a long build (`dotnet build perch.slnx --no-incremental` a few times) until the hottest sensor passes 90 °C | n/a | The graph's edge moves gently (under a pixel), small flame tips drift along the part past 90 and tiny sparks rise from it; the relative heights still read; **TEMP** stays plain; the reading turns red. It goes still when the reading drops back under 90 |
| 4b | Look at the graph on an idle machine, then a warm one | A line over a faint fill | A filled bed coloured by height: grey-blue when cool, green shading into amber when warm, red at the top past 90; it doesn't move unless it's burning |
| 5 | Settings → search "fire" | n/a | **Temperature on fire** (toggle) and **Fire threshold (°C)** (stepper). Lower the threshold to 80: the flames follow at once on the overlay and in the preview |
| 6 | Turn **Temperature on fire** off, or Quiet mode on | n/a | The graph keeps its colours but stops moving; no tips or sparks |
| 7 | Windows → Accessibility → Visual effects → Animation effects off | n/a | Flames hold still (no flicker) |
| 8 | Turn **Temperature** off | n/a | The row goes and the strip shrinks back to CPU and RAM |

Feedback round 2: the flames behind **TEMP** and the bird's heat badges are gone (Settings → search "heat" no longer
finds **Perch feels the heat**; the bird is plain however hot it gets), and the burning edge moves far less.

Feedback round 3:

| # | Do this | Before | After (branch) |
|---|---|---|---|
| 1 | Live, with a few idle Claude sessions open and a busy machine | Sessions missing from "What's using it now" | Each session has a "Session · <folder>" row (after the busiest 12); "+N more applications" at the bottom opens the rest and **Show fewer** closes them |
| 2 | Sensor column with the kitchen thermometer and weather report on | Emoji slanted with the italic text | Text italic, emoji upright |

Feedback round 4: icons and search. Verified: `LiveSummaryTests` (filter), the window probe (box in the heading row,
icons arriving through the worker), and a render primed with this machine's real icons and a "claude" search.

| # | Do this | Before | After (branch) |
|---|---|---|---|
| 1 | Open Live | Coloured swatch, then the name | Swatch, then the program's icon (Chrome, Edge, Teams, MSBuild…), filling in within a second of opening; a generic square for anything without one (Memory Compression, `vmmemWSL`) |
| 2 | Look at a terminal Claude session's row, then a session Perch runs (a session window) | No icon | The Claude mark for the terminal one; the Perch bird for the Perch one |
| 3 | Open a group | Process names | Each process with its own icon |
| 4 | Type `claude` in the search box (or Ctrl+F, then type) | n/a | Only matching groups; sessions whose name matches stay whole; groups matched through some processes open on just those, "3 of 14"; past "+N more" too |
| 5 | Type a pid from Task Manager | n/a | That one process, in its group |
| 6 | Esc in the box, or clear it | n/a | The full list back |
| 7 | Type something that matches nothing | n/a | "Nothing running matches “…”." |
