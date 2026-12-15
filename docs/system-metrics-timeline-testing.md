# System metrics timeline mode: manual testing

What changed:

- **CPU and RAM timelines.** A new setting, *CPU and RAM timelines* (`AppSettings.SystemMetricsTimeline`, default
  off), draws CPU and RAM as graphs of the last fifteen minutes, in the temperature row's heat-map style but over a fixed
  0–100% range. Simple bars stay the default.
- **Fifteen minutes, linear (all three graphs, TEMP included).** The graphs cover the last fifteen minutes (TEMP had
  ten), with time running evenly across the row (`Perch.Data.TimelineAxis`). At the default panel width a pixel is
  ~5 s: one temperature reading, two or three CPU/RAM readings averaged, so a short spike stays visible as a narrow
  bump. A young graph still fills the row until it holds fifteen minutes. (A compressed axis, the last five minutes
  wide and half an hour behind them squeezed left, was tried and dropped: linear read better.)
- **Slower fire animation.** While the TEMP graph burns (at or past the fire threshold, 90 °C by default) or the
  throttling wash breathes, the overlay now animates at ~8 fps (`HeatFrameMs` = 125 ms) instead of the shared pulse's
  ~17 fps. Each animation frame repaints the whole overlay, and these only show when the machine is already hot. Sparks
  keep their speed (their physics runs on elapsed time). If a mismatch outline or a Sprig spinner is on screen at the
  same time, the faster rate wins.
- **No sensor label on TEMP.** The temperature row no longer shows the sensor's short name (e.g. `TS1P`) before the
  reading. Its graph now spans the same columns as the CPU/RAM bar tracks, so all three rows line up. Hovering the row
  still lists every sensor by name.

Readings are recorded in both modes (CPU/RAM every 2 s, temperature every 5 s, kept for fifteen minutes: 450 and 180
readings), so switching to Timeline shows the history straight away rather than starting empty. A gap of more than
fifteen minutes (monitoring switched off) drops the old readings.

## How to run

- **Before:** `main` as released (v0.6.29), or your installed Perch.
- **After:** this branch: `dotnet run --project src/Perch.App -f net10.0-windows10.0.19041.0`.
- Turn on **System metrics** (Settings → System & metrics) if it's off.
- Headless renders: `dotnet run --project src/Perch.App -f net10.0-windows10.0.19041.0 -- render <dir>`, then open
  `overlay_sysmetrics_timeline*_1x.png` (`timeline` = a full fifteen minutes, `timeline_5min` = a young graph,
  `timeline_early` = one reading) and `overlay_temperature_*_1x.png`.
- Performance: set `PERCH_BENCH=1` for the same render command; the `system strip bench:` lines give each sampler's
  cost per tick and the canvas's cost per still frame, per new reading and per burning frame, each turned into a share
  of one core at the rate it happens.

## Checks

| # | Do this | Before | After |
|---|---------|--------|-------|
| 1 | Look at the TEMP row | Sensor label (`TS1P`, `SoC`, `GPU`…) before the reading; graph stops short of the bars' right edge | No label; graph's right edge lines up with the CPU/RAM tracks |
| 2 | Hover the TEMP row | Tooltip lists sensors | Same. Names are still there |
| 3 | Right-click the CPU/RAM bars | Analyse… / Temperature row shows / Show sensors / Hide | Adds **Simple bars ✓** and **Timeline** between separators |
| 4 | Pick **Timeline** | — | CPU and RAM become 26 px graph rows; the panel grows by 16 px; the history fills the row at once if Perch has run for a while |
| 5 | Run something CPU-heavy (e.g. `dotnet build perch.slnx` with no incremental state), watch for 30 s | — | The CPU graph rises at the right edge; the colour shifts cool → green → amber → red as the load climbs past 50/75/90% |
| 6 | Leave the machine idle for a minute | — | CPU graph sits low (a quiet machine is *not* stretched to fill the row: the range is fixed at 0–100) |
| 6a | Fresh start, watch the first few minutes | TEMP graph spans the row, linear | Same for all three graphs |
| 6b | Run a 30 s build, then wait ~10 minutes | TEMP: the bump drifts left and is gone after 10 minutes | The bump drifts left evenly (~6 px wide at the default width) and leaves after 15 minutes |
| 7 | Right-click → **Simple bars** | — | Back to bars; panel shrinks back |
| 8 | Open Settings → System & metrics while switching from the menu | — | *CPU and RAM timelines* toggle follows the menu choice |
| 9 | Restart Perch | — | The chosen mode survives; the timeline starts again from empty (history is in memory only) |
| 9a | Watch Task Manager's CPU column for `perch` with Timeline on, at idle, for a minute | — | No visible change from Simple bars (the `PERCH_BENCH` figures put the strip at well under 0.1% of a core) |
| 9b | Settings → Temperature fire threshold: set it just under the current TEMP reading so the graph burns; watch for 30 s | Flames and sparks at ~17 fps | Flames and sparks still move, a little steppier (~8 fps); sparks rise at the same speed |
| 9c | While it burns, watch Task Manager's CPU column for `perch` (compare with the threshold set back to 90) | Noticeable bump while burning | About half the bump |
| 10 | Settings → search "timeline" | No result | *CPU and RAM timelines* found; toggling it updates the docked preview |
| 11 | Timeline on, temperature row off (Settings → Temperature) | — | Two graph rows, strip padding even, separator under the strip unchanged |

Nothing here launches Claude sessions or costs usage.
