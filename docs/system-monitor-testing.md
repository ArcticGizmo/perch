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
