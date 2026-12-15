# System monitor: implementation plan

Status: **in progress on branch `system-monitor`. SM1–SM6 built (checkpoints 1–6).** Turns `docs/system-monitor-scope.md` into build steps. The
scope doc keeps the research (capability matrix, unattributed memory, WSL findings); this doc is the build order,
the design and the checkpoints.

## Goals

From the user, in priority order:

1. **Point at the culprit.** Opening the Resource monitor should name what is using the machine right now, without
   starting a recording or scrubbing a chart.
2. **GPU vs RAM on unified memory.** Say how much of the machine's memory the GPU holds, and how much of it the OS
   never sees.
3. **Temperature**, as a chip on the overlay's system metrics strip (shown only while system metrics are on) and
   in full in the monitor.
4. **Whimsy on top:** a weather report, a bird that reacts to the heat, and kitchen comparisons plus an
   achievement. All `playful: true`, so Quiet mode silences them.

The existing recorder, attribution, findings and Hooks page stay. This **improves** the Resource monitor rather than
replacing it: the live view becomes the landing page and recordings become the way back in time.

## Findings that shape the design

Measured unelevated on the dev machine (NVIDIA RTX Spark N1X, Windows on ARM64), 2026-12-14. These close scope
open question 2.

| Source | Reading |
|---|---|
| `GetPhysicallyInstalledSystemMemory` | **128 GB installed** |
| `GlobalMemoryStatusEx` / `Win32_ComputerSystem` | **94.48 GB visible to Windows** |
| Display adapter class key, `HardwareInformation.qwMemorySize` (= DXGI `DedicatedVideoMemory`) | **31.94 GB GPU carve-out** |
| PDH `GPU Adapter Memory(*)\Dedicated Usage` | 3.56 GB (inside the carve-out) |
| PDH `GPU Adapter Memory(*)\Shared Usage` | 0.58 GB (inside the 94.48 GB) |
| Remainder: 128 - 94.48 - 31.94 | ~1.6 GB firmware/other reserved |

So on this machine the unified pool splits cleanly:

- **GPU reserved (carve-out):** 31.9 GB that Windows never sees. "Dedicated" GPU memory lives here. It is *not*
  part of the 11.5 GB unattributed figure, which settles the scope doc's worry.
- **GPU shared:** allocated out of the OS's RAM. This one *is* inside in-use memory and is a real band for R9.
- **Firmware reserved:** whatever is left of installed RAM.

On a discrete-GPU PC the same arithmetic gives "dedicated = VRAM on the card, not in installed RAM", so the model
needs one flag: does the adapter's dedicated memory come out of installed RAM? DXGI says it with
`DXGI_ADAPTER_DESC1.DedicatedVideoMemory` + D3D12 `ARCHITECTURE1.UMA`. A cheaper proxy that needs no D3D device:
if installed - visible ≥ 90% of the adapter's dedicated size, the dedicated pool is carved from installed RAM.

Thermal zones this time (values move): `TSOC` 80 °C, `TS1P` 80, `TUNC` 71, `TS0P` 67, `TS1E` 65, `TS0E` 62, `TGPU`
58, `TDLA` 57; `PSOC` 3899 and `PSYS` 4120 (not temperatures); `\_SB.TPOL` 0 K (an empty zone). `nvml.dll` is in
`System32` (ships with the driver).

## Architecture

```
Perch.Core/Platform/ISensorReader.cs        seam: one best-effort Read() → SensorSnapshot; never throws
Perch.Core/Data/Sensors/
  SensorModels.cs        TemperatureReading, GpuAdapterReading, SensorSnapshot
  ThermalZones.cs        zone id → friendly label, plausibility filter (hides PSOC/PSYS/0 K), heat level
  SensorMonitor.cs       timer (5 s), gated like MetricsMonitor; disks every 30 s; raises Updated
  MemoryLayout.cs        installed / visible / GPU reserved / GPU used / shared → ordered bands (pure, tested)
  WeatherReport.cs       snapshot → forecast line (pure, seeded, tested)        [SM4]
Perch.Platform.Windows/
  WindowsSensorReader.cs  PDH thermal zones, NVML (if present), storage temperature IOCTL, DXGI/PDH GPU memory
Perch.Core/Platform/ISensorReader.cs       also holds NullSensorReader, the macOS head's reader until its phase
Perch.App/Services/SensorMonitorHost.cs     marshals readings onto the UI thread; feeds overlay + monitor window
```

### The seam

```csharp
public enum SensorSource { ThermalZone, Gpu, Disk }

public readonly record struct TemperatureReading(
    string Id,              // stable key for labels/hide: "tz:\_TZ.TSOC", "gpu:nvml:0", "disk:0"
    string RawName,         // what the OS calls it
    SensorSource Source,
    double Celsius,
    double? PassiveLimitPercent,   // thermal zones: < 100 means the firmware is throttling
    double? WarnCelsius, double? CriticalCelsius);  // disks report both

public sealed record GpuAdapterReading(
    string Id, string Name,
    long DedicatedBytes, long DedicatedUsedBytes,   // DXGI size, PDH usage
    long SharedBytes, long SharedUsedBytes,
    double? UtilizationPercent, double? Celsius, double? PowerWatts);

public sealed record SensorSnapshot(
    DateTime At,
    IReadOnlyList<TemperatureReading> Temperatures,
    IReadOnlyList<GpuAdapterReading> Gpus,
    long InstalledRamBytes)    // 0 = unknown
{ public static readonly SensorSnapshot Empty = …; }

public interface ISensorReader : IDisposable
{
    SensorSnapshot Read(bool includeDisks);
}
```

- **Thermal zones:** one PDH query with wildcard counters `\Thermal Zone Information(*)\High Precision Temperature`
  (tenths of kelvin; falls back to `Temperature`, whole kelvin) and `\Thermal Zone Information(*)\% Passive Limit`,
  read with `PdhGetFormattedCounterArrayW`. Same counters the scope measured, no admin.
- **NVML:** `NativeLibrary.TryLoad("nvml.dll")`; if it loads and `nvmlInit_v2` succeeds, per device:
  name, `nvmlDeviceGetTemperature(GPU)`, `nvmlDeviceGetPowerUsage` (mW), `nvmlDeviceGetUtilizationRates`. Absent
  or failing → not retried while loaded. **Only on detail reads** (the Resource monitor is open): the library costs
  Perch ~21 MB resident (found with the SM5 inspector), so a tray that never opens the monitor never loads it, and
  the overlay chip gets GPU heat from a firmware zone where there is one. A desktop with an NVIDIA card and no GPU
  zone shows its GPU temperature only while the monitor is open (user's call, 2026-12-14). NVML is shut down on the
  first plain read after the monitor closes, but **the DLL can't be unloaded**: once `nvmlInit` has run it pins
  itself (checked outside Perch: init, shutdown, FreeLibrary, still mapped), so after the monitor's first opening
  its ~21 MB image stays until Perch restarts. Keeping it out of process (spawning `nvidia-smi`) costs more than it
  saves. NVIDIA only; other vendors get utilisation/memory from PDH and no GPU
  temperature beyond any `TGPU`-style thermal zone.
- **Disks:** `\\.\PhysicalDrive0..15` opened with **zero access rights**, `IOCTL_STORAGE_QUERY_PROPERTY`
  `StorageDeviceTemperatureProperty` (52) for temperatures + warning/critical, `StorageDeviceProperty` (0) for the
  model name. Every 30 s, not every tick. Only the first sensor (the drive's composite temperature) is reported.
- **GPU memory (SM3):** DXGI `EnumAdapters1` + `GetDesc1` for sizes and LUIDs (vtable calls, no D3D device), PDH
  `GPU Adapter Memory(*)` usage matched by LUID, `GPU Engine(*)\Utilization Percentage` summed per adapter.
- **Installed RAM:** `GetPhysicallyInstalledSystemMemory`.

### Sampling and cost

- `SensorMonitor` runs **only while something shows it**: the overlay chip (system metrics on + temperature on) or
  the monitor window open. 5 s for zones/GPU (firmware updates zones every few seconds anyway), 30 s for disks.
- One PDH query object reused for the life of the reader. No process handles. NVML calls are microseconds.
- Paint never reads a sensor: the canvas keeps the last `SensorSnapshot` and paints from it (CLAUDE.md paint rule).

### Labels, hiding and the chip's sensor

- `ThermalZones.Label(reading)`: `TSOC`→"SoC", `TGPU`→"GPU", `TDLA`→"Accelerator", `TCPU`/`CPUZ`→"CPU",
  `BAT*`→"Battery", `SKN*`/`TSKN`→"Skin"; anything else keeps its raw name (no guessing `TS0P` = CPU cluster).
  Disks read "Disk · <model>", NVML devices their own name (NVML also lists NVIDIA's NPU; its short label is "NPU").
- **Plausibility filter:** hide readings outside −20..150 °C (drops `PSOC`/`PSYS`, the 0 K `TPOL`).
- `AppSettings.SensorLabels` (id → user label), `AppSettings.HiddenSensors` (ids), `AppSettings.TemperatureChipSensor`
  (id; null = hottest visible). Not Settings-window controls (`SettingsRegistryTests.NotSettings`); edited from the
  chip's right-click menu (SM1) and the Summary's sensor list (SM2).

### Heat levels

`ThermalZones.Level(reading)` → Cool / Normal / Warm / Hot / Throttling:

- **Throttling:** `0 < PassiveLimitPercent < 100` (an empty zone reports 0).
- Disks: Hot at ≥ warning, Throttling at ≥ critical.
- Otherwise fixed bands: < 45 Cool, < 75 Normal, < 88 Warm, else Hot.

Colours reuse semantic theme roles (no new ones): Cool = idle, Normal = running, Warm = warn, Hot/Throttling = error.
Every one is already contrast-gated by `PresetContrastTests`.

## Phases

Each phase ends at a **checkpoint**: tests green, headless render checked, a `docs/system-monitor-testing.md`
section with before/after prompts, then a review stop with the user.

### SM1 Sensors and the overlay temperature chip

- `ISensorReader` + Windows reader (thermal zones, NVML temperature/power, disk temperatures), Mac empty stub,
  `SensorMonitor`, `SensorMonitorHost`, `PlatformServices.SensorReader`.
- **The chip:** on the system metrics strip, right of the CPU and RAM bars, spanning both rows: a thermometer glyph
  and the temperature ("80°"), the sensor's short label beneath, tinted by heat level; throttling pulses. Shown only
  when **System metrics** is on and the new **Temperature** toggle (default on) is on and at least one sensor
  reads. With no sensors the bars keep their full width.
- **Hover** (dwell tooltip): every visible sensor, hottest first, with level colour, plus "throttling" where it
  applies. **Click** opens the Resource monitor. **Right-click** adds "Temperature chip shows ▸ Hottest / <each
  sensor>" and "Show sensors ▸ ✓<each sensor>" to the strip's existing menu.
- Settings: `ShowTemperature` toggle (System & metrics surface, `PreviewTarget.SystemMetrics`), canvas
  `SetShowTemperature` + `SetSensorPreferences` gates in `OverlaySettingsGates`; `App.ApplyDisplaySettings` (which
  every settings toggle reaches) and the strip's own toggle set the sampler's demand.
- Sample data: a `SampleData` sensor snapshot so the preview and `render` show the chip.
- Tests: `ThermalZones` labels/filter/levels, `SensorMonitor` gating against a fake reader, the storage temperature
  descriptor parser (pure byte-span parser, fed captured bytes), the PDH instance-name parsing.

**Checkpoint 1:** the chip live on the overlay with real readings; the plan itself.

### SM2 Live Summary: the landing page

Built (checkpoint 2). As built:

- **Summary** tab, first and default: Live | Recording (the old Overview) | Hooks (the tab was "Summary" until the
  user couldn't find the way back from a recording: it now reads **Live**). Starting a recording or
  loading one switches to Recording.
- **No new sampler class:** `ResourceRecorder` takes a null file path for a live, file-less run (`IsLive`, never
  auto-stops) and `KeepAllProcesses`, so every process is in every tick (a group is only complete when all of it is:
  Chrome showed 5 of its 30 processes with the recording's top-30 keep-set). Command lines are still read only for
  the processes the normal keep-set holds, so it opens no more processes than a recording does; a bare process that
  later makes the top is written again with its command line.
- **One interval, 2 s**, matching the overlay's strip (the scope's separate 2 s / 5 s split was dropped as
  machinery). It runs only while the Summary page is on screen and the window is open.
- **Rolling window:** the window's `ResourceRecording` keeps 5 minutes (`TrimTicksBefore`) and forgets processes
  that left it once a minute (`PruneUnreferencedProcs`, keeping ancestors that attribution walks through). Each tick
  is analysed on a worker, one build at a time, with the existing `ResourceAnalysis` + `ResourceContext.None`.
- **`LiveSummary`** (Core, pure, tested): the verdict, the memory bar segments and the rows.
  - Verdict: CPU busy at ≥ 50%, memory at ≥ 80%; the tighter one wins (tie → CPU); the culprit is the session, Perch
    or application group with the most of it, averaged over the last 3 ticks so a blip doesn't swap it. "Most of your
    CPU/memory" when it holds half or more, else "the busiest" / "the most memory"; the detail names its main process
    when one holds over half the group. Quiet → "Nothing is working hard" + the largest memory user.
  - Memory bar: the 6 largest groups, "Other apps", "Windows kernel & file cache", "Shared and system overhead
    (estimated)", "Available"; sums to installed-and-visible RAM.
- **View** (`LiveSummaryView`, one measure-or-paint `Draw`): verdict box, CPU / Memory / Commit cards (sparklines,
  commit as a gauge), the memory bar with a legend, and "What's using it now": up to 12 groups with CPU and memory
  sparklines over the window; the culprit row is washed; a click opens its processes (a tree for small groups, the
  heaviest 12 flat for big ones), each process with share bars of the whole group's CPU and memory (a grandchild
  against the group, not its parent). Only groups on the memory bar get a series colour (kept while they stay on it), the
  rest draw neutral, so a colour always means "that slice of the bar".
- **Sensors column** (`SensorsPanel`, real controls): every sensor with level dot, label, 5-minute sparkline and
  reading; double-click or right-click → Rename (inline), Reset name, Show this on the overlay chip, Hide/Show;
  hidden sensors listed greyed at the bottom; NVML GPUs with utilisation, power and temperature. Edits write
  `AppSettings` and the App saves and re-gates the overlay chip. The window holds a sensor demand while open.
- **Pause / Resume** (toolbar, or Space): freezes the Summary and the sensor column for a look in a pinch, with a
  "Paused at …, showing …" strip above the verdict; rows still expand and sensors can still be edited. Sampling
  carries on underneath, so Resume shows a current window at once rather than a gap.
- **Not built (dropped or moved):** "Record from here" seeding a recording with the window (Start recording simply
  starts one); per-core CPU, disk and network throughput rows (no culprit value; revisit if wanted).

**Checkpoint 2:** open the monitor and see the culprit named without recording.

### SM3 GPU and unified memory

Built (checkpoint 3). As built:

- **Reader.** DXGI (`CreateDXGIFactory1` → `EnumAdapters1` → `GetDesc1` through the COM vtables, no D3D device,
  software adapters skipped) gives each adapter's name, LUID, dedicated and shared sizes, once. The
  `GPU Adapter Memory(*)` dedicated/shared usage counters give its use on every read. On a **detail** read (only the
  Resource monitor asks: `SetDemand(…, gpuDetail: true)`, so the overlay chip never pays for ~400 engine instances)
  `GPU Engine(*)\Utilization Percentage` and `GPU Process Memory(*)\Total Committed` give utilisation per adapter and
  GPU use per process. New snapshot fields: `Adapters`, `GpuProcesses`; NVML stays for temperature/power.
- **Per-process GPU memory is "Total Committed", not "Dedicated Usage".** The per-process dedicated counter counts every
  surface a process references: `dwm` claimed 10.9 GB on an adapter with 3.8 GB in use. Committed sums to 6.0 GB
  against the adapter's 5.0 GB, close enough to add up per group. Utilisation is Task Manager's rule: each engine
  type's instances summed, the busiest type is the figure, capped at 100%.
- **`GpuCounters`** (Core, pure, tested): instance-name parsing (`pid_N_luid_0x…_0x…_phys_0[_eng_N_engtype_X]`), the
  utilisation fold and the per-process join.
- **Shadow adapters.** DXGI can list one GPU twice: with a DisplayLink dock attached, the dev machine's N1X appears
  again under a second LUID with the same vendor, device, subsystem, revision and sizes, and no `GPU Adapter Memory`
  instance. Summed, the two made 64 GB "dedicated", more than the RAM Windows can't see, so the layout called it a
  discrete card and showed 34 GB of "firmware". `GpuCounters.RealAdapters` keeps, among adapters with the same identity,
  the ones the counters know (two identical real cards both have instances); with no counters at all it keeps every
  adapter.
- **`MemoryLayout`** (Core, pure, tested): installed − visible = hidden RAM; when hidden ≥ 90% of the adapters'
  dedicated size the dedicated memory is a **carve-out** (unified memory), split into in use and free, and the rest
  of hidden is firmware & hardware reserved. Otherwise the card's VRAM is its own and is reported apart.
- **Summary memory bar** now covers installed RAM: the apps, other apps, kernel, **GPU (shared system memory)**
  (taken out of the overhead it used to hide in), overhead, available, then a divider and **GPU memory in use**,
  **Reserved for the GPU, free** (hatched, so a GPU slice never reads as an app with the same series colour) and
  **Firmware & hardware reserved**. The header adds "· 128 GB installed". A discrete card gets one line under the
  legend instead. On the dev machine: 128 GB = 94.5 Windows + 31.9 GPU (3.8 in use) + 1.6 firmware, and 584 MB of
  shared GPU memory named out of the overhead.
- **Rows:** a group shows "GPU 2.1 GB · 2%" after its name (its processes' committed GPU memory and summed busiest
  engines) and each process "· GPU 461 MB" when it uses any (≥ 32 MB or ≥ 1%).
- **Sensors column:** per adapter, "3.7 GB of 32 GB dedicated · 568 MB shared" with NVML's load, power and temperature
  when NVML names the same device; NVML-only devices (the NPU) after.
- **Deferred:** GPU columns in recordings (the recorder has no sensor reader; add when a recording needs it) and the
  overhead baseline finding (it belongs with recordings, R9).

**Checkpoint 3:** the memory bar shows 128 GB = OS 94.5 + GPU 31.9 + firmware 1.6 on the dev machine.

### SM4 Whimsy

Built (checkpoint 4). Three `playful: true` toggles on the Whimsy surface, default on, silenced by Quiet mode
(`QuietModeTests` lists them). The logic is `HeatWhimsy` (Core, pure, tested); phrase choices key on the reading
rounded to 5°, so the wording doesn't reshuffle every tick.

- **Perch weather report** (`WeatherReport`): sky from the hottest level ("Hot and sticky" / "Scorching" / …), wind from
  CPU (calm < 20%, breeze, gusty ≥ 60%, gale ≥ 85%), humidity from memory (≥ 75%, oppressive ≥ 90%), "scattered GPU
  showers" when a GPU sensor runs warm, "a cool front from the Disk at 39°" when the coolest sensor is 15° or more
  below, and a "Stay indoors" line when throttling. In the temperature chip's tooltip (under a divider) and at the top
  of the Resource monitor's sensor column.
- **Perch feels the heat**: emoji badges on the bird by heat level. **Removed** in the feedback round after SM6 (the user
  found they didn't land with how much the temperature moves); the setting and the bird's sensor demand went with it.
- **Kitchen thermometer** (`KitchenThermometer`): an italic quip under a sensor in the Resource monitor at 55 °C
  (steamed milk ☕), 63 (poach an egg 🥚), 71 (medium-well steak 🥩), 80 (green tea 🍵), 90 (frying pan 🍳); throttling →
  "the bird has left the sauna 🧖".
- **Sauna** 🧖: a hidden Silver moment badge (`AchievementMoments.SensorThrottled`, Special group), recorded the first
  time a visible sensor reports throttling while Perch is reading sensors. Recorded regardless of the whimsy toggles,
  like every achievement; its presentation follows the achievement settings.

**Checkpoint 4:** each whimsy item seen live and with Quiet mode on.

### SM5 Process drill-down (scope R11)

Built (checkpoint 5). Right-click a process row → **Inspect process…** (the Summary; the Recording breakdown too,
"if still running": the window checks a live process with that pid started when the recorded one did) opens the
**Process inspector** (`ProcessInspectorWindow`, one at a time, owned and closed by the Resource monitor).

- **Seam** `IProcessInspector` (Core) with `WindowsProcessInspector`; `NullProcessInspector` for the mac head.
  - **Threads** (any process, no handle): the `SYSTEM_THREAD_INFORMATION` entries after the process's entry in the
    `SystemProcessInformation` snapshot (x64 layout: 256-byte process entry, 80-byte thread entries; kernel + user
    time, priority, state, wait reason). Each thread's start address from
    `NtQueryInformationThread(ThreadQuerySetWin32StartAddress)` (limited, then query access), read once per thread.
    Refreshed every 2 s; CPU % is the delta between reads; the start address names a module + offset.
  - **Deep read** (on open and on Refresh; one `PROCESS_QUERY_INFORMATION | PROCESS_VM_READ` handle; no process
    memory is read): modules (`EnumProcessModulesEx` + `GetModuleInformation`), the memory map (`VirtualQueryEx`,
    images named by module, mapped views by `GetMappedFileName` with device paths turned back into drive letters),
    and the working set (`QueryWorkingSet`).
- **`ProcessMemoryMath`** (Core, pure, tested): thread CPU deltas, module lookup, working-set composition (private /
  shareable-but-unshared / shared, plus a proportional share that splits shared pages by share count, capped at 7
  by Windows), and the memory map grouped as private data / one row per image / one per mapped file (a view with no
  file is "Shared memory (no file behind it)", a pagefile-backed section) with committed, reserved and resident.
- **Window:** name, pid, command line, "CPU · threads · working set (private, proportional share) · modules"; tabs
  Threads (top 40 by CPU: thread, CPU, CPU time, started in, state), Memory (composition bar, totals per kind, top 60
  groups) and Modules (by size; paths keep their file name). Paths trim from the front.
- **Refused** (`ProcessInspection.Refuses`): pid 0/4, lsass, lsaiso, csrss, smss, wininit, winlogon, services, Registry,
  Secure System, Memory Compression and the Defender/CrowdStrike agents, by name, before any handle is opened.
  SYSTEM and other-user processes still show their threads (snapshot) and say the rest needs admin.
- On the dev machine, inspecting Perch's own render process: 18 threads all with start modules, 104 modules, 2,146
  regions, 209 MB working set (113 MB private, proportional share 127 MB).

**Checkpoint 5.**

### SM6 WSL and Docker (scope R10)

Built (checkpoint 6). Opening the **Docker / WSL** row on the Summary shows what its VM process is made of.

- **Seam** `ILinuxVmReader` (Core) returns raw text (`LinuxVmRaw`); `WindowsLinuxVmReader` fills it, `NullLinuxVmReader`
  for the mac head. It starts nothing:
  - running distros from `wsl.exe --list --running --quiet` (`WSL_UTF8=1`, System32's `wsl.exe`), asked only while a VM
    process is up; a list never starts the VM;
  - the VM's `/proc/meminfo` through `\\wsl.localhost\<distro>\proc\meminfo` (30 ms), only for a distro that list
    just named (opening a stopped distro's share would start it), docker-desktop first. Every distro shares one
    kernel, so any of them gives the VM-wide figures. Distro names are checked before they reach a path;
  - Docker Engine `GET /info`, `/containers/json` and one-shot `/containers/{id}/stats` (8 ms each, up to 60) over
    `\\.\pipe\docker_engine` with HTTP/1.0, only when the pipe already exists (connecting doesn't start Docker
    Desktop); 3 s and 4 MB bounds per reply. Read-only GETs; container ids are checked as hex before they reach a URL.
    Scope open question 4: the pipe needed nothing beyond what the CLI already has;
  - `%USERPROFILE%\.wslconfig` for `[experimental] autoMemoryReclaim`.
  One read is ~225 ms on the dev machine (14 containers), on a worker.
- **Cadence:** the window reads at most every 30 s, and only while the live Summary shows a `vmmem`/`vmmemWSL`
  process; the first read is at once. A reading older than 2 minutes is dropped. Not in recordings (like GPU detail).
- **`LinuxVm` / `VmBreakdown`** (Core, pure, tested). Bands sum to the VM process's private working set (what its row
  counts): **Docker containers** (their processes' anonymous memory, cgroup v2 `anon` or v1 `rss`, only when Docker's
  kernel is WSL's), **other Linux processes** (`AnonPages` less the containers), **Linux file cache** (`Buffers` +
  `Cached`), **Linux kernel & drivers** (the rest of Linux's used memory), **freed by Linux, not yet returned**
  (VM process less Linux's used, hatched). Container CPU is the delta of its CPU time between reads, as a share of the
  whole machine.
- **Which process:** `vmmemWSL`; a plain `vmmem` only when WSL lists a running distro and it's the only VM process
  (older Windows names WSL's VM that). Docker Desktop on its Hyper-V backend gets no panel (not testable here).
- **Summary:** under the open Docker / WSL row, "INSIDE THE WSL VM (vmmemWSL) · Linux uses 2.8 GB of the VM's 46 GB ·
  read via docker-desktop", the bar and legend, **Docker containers** (top 10 by memory, name elided in the middle,
  image, CPU, share of the VM, memory; "+N more"), then the advice. The **verdict** adds "Inside it: containers 274 MB,
  other Linux processes 256 MB, file cache 1.6 GB, kernel 684 MB, freed but not yet returned 1.1 GB." when Docker / WSL
  is the memory culprit or a quiet machine's largest, and "Busiest container: X at N%." when it's the CPU culprit.
- **Advice** when file cache + freed is at least 1 GB and 30% of the VM: WSL hands it back once the VM's CPU goes idle
  (`autoMemoryReclaim`, default `dropCache`; or `gradual`), so a VM that's never idle keeps it; with it `disabled`,
  suggest `gradual`; `wsl --shutdown` frees it now but stops every distro and Docker. No button: Perch never edits
  `.wslconfig` or stops the VM.
- On the dev machine: `vmmemWSL` 3.9 GB = containers 274 MB + other Linux processes 256 MB + file cache 1.6 GB + kernel
  684 MB + freed 1.1 GB. As the scope found, containers are about 7% of it.
- **Not built:** per-process lists inside the VM (reading `/proc/*/status` over the share costs ~0.5 s for 118
  processes), Docker on macOS (a Unix socket; with the mac head's phase).

**Checkpoint 6.**

### Feedback round after SM6

- **Temperature row** (replaces SM1's chip). Under CPU and RAM on the system metrics strip: "TEMP", a graph of the
  last ten minutes, and the sensor's short label and reading at the right, tinted by heat level; the strip grows by the
  row (`SysMetricsHeight`) only while it shows. Hover, click and right-click do what the chip did ("Temperature row
  shows ▸"). Throttling washes the row and breathes. `TemperatureHistory` (Core, pure, tested) keeps the last 120
  readings (5 s apart) of every plausible sensor, hidden ones included, so hiding a sensor or switching the row's
  sensor redraws the past; the series follows the same pick as the row (chosen sensor, else hottest visible). Whatever has been read spans the whole width
  (wide gradations at first, tightening until the 120-reading window is full, then the oldest drop off the left). The
  line and fill are built once per change of data or size, never while painting. The 5-second sampler only runs while the
  row (or the bird, or the monitor) wants it, so the history covers the time it has been on screen.
- **Temperature on fire** (playful, Whimsy, default on) + **Fire threshold (°C)** (stepper, default 90): see "Burning"
  below. Two earlier forms came and went in review: flames drawn on the line (hid the readings), then flames behind the
  **TEMP** caption (dropped once the graph itself burned).
- **The graph as a bed of heat** (style C, "Heat map", picked by the user from the three mocked in
  https://claude.ai/artifact/FL2QTtQRuxs57z44jgVZsm): each pixel column is filled up to its reading, coloured by height
  through the theme's own heat hues (cool → normal → warm → hot, blended between 40, 62, 80 and 92 °C, so a given
  temperature is always the same colour and an idle machine stays cool all the way up), strongest at the top and fading
  towards the bottom, under an edge in the same colours. Readings blend with their neighbours (`TemperatureHistory.Smooth`,
  1 4 6 4 1) and ease between columns (`Columns`); the range leaves a 6° bed below the coolest reading. Built once per
  reading or size change, so a graph that isn't burning never repaints on its own.
- **Burning** (playful, while the newest reading is at or past the threshold): the edge licks (`FireEdge.Lift`, 0.15 px
  when cool up to 0.6 px when hot), flame tips drift along the stretch past the threshold (`FireEdge.Tongue`, up to
  1.5 px) and sparks rise from it (a fixed pool of 40, so no per-frame allocation for them); the range gains 2° of
  headroom. The movement was 2 px / 4 px / 5° at first; the user couldn't read the relative heights through it. The
  edge is rebuilt each frame on the per-frame timer while it burns, and holds still under reduced motion. Paint bench
  with a burning graph: 214 KB/frame, unchanged.
- **Live tab, "+N more", delete a recording:** see Follow-ups and SM2.
- **Claude sessions always listed.** "What's using it now" showed only the top 12 groups by CPU or memory share, so an
  idle session (~250 MB at 0%) never made the cut on a busy machine and looked unattributed. Sessions now always get a
  row (after the top 12, in rank order), and the remaining groups wait behind "+N more applications"
  (`LiveSummary.MoreGroups`). The render harness tags its live run with this machine's real session files.
- **Upright emoji** in the italic kitchen quips and forecast line (`SensorsPanel.ItalicWithUprightEmoji`).
- **Program icons** on every group and process row of "What's using it now". The executable comes from
  `IProcessTable.ReadImagePath`: on Windows `NtQuerySystemInformation(SystemProcessIdInformation)`, which answers for
  any pid **without opening the process** (156 of 158 here, `lsass` and `services` included; pseudo-processes like
  `vmmemWSL` and Memory Compression have no file), its NT path turned back into a drive path (`DevicePaths`, shared
  with the process inspector). The icon is the shell's for that file through `IAppIconProvider` (cached PNG), loaded by
  `ProcessIconCache`: paint only looks up, misses queue for one background worker, one lookup per executable, failures
  remembered. No icon → a generic square. A group shows its first process's icon (so a session shows `claude.exe`'s own
  Claude mark); Perch's own group and the sessions Perch runs (`ClaudeSession.IsPerchControlled`) show the Perch mark.
- **Search** in the "What's using it now" heading row (a real `TextBox` the `LiveSummaryHost` places in the slot the
  view leaves; Ctrl+F focuses it, Esc clears): `LiveSummary.Filter`, case-insensitive substring over a group's name and
  its processes' names, what they run, command lines, services and pids, through every group (past "+N more"). A group
  matched by name stays whole; one matched only through some processes opens on just those ("3 of 14").

### Deferred: R6 elevated helper

Revisit after SM5. Default answer: offer to open WPR/RAMMap when a kernel-pool or overhead-growth finding fires.

## Follow-ups

- **Delete a recording.** Built: each recording in the Recordings menu has a "✕" at its end (red on hover); a confirm,
  then `ResourceRecordingStore.Delete`, which only removes a `resources-*.jsonl` directly in the store's folder. The
  menu is disabled while recording, so the file being written is never offered; deleting the one open on the
  Recording page empties the page. The keep-newest-20 retention is unchanged.

## Settings added

| Setting | Kind | Where |
|---|---|---|
| `ShowTemperature` | toggle, default on (the row; was the chip) | System & metrics; needs System metrics |
| `TemperatureFire` | toggle, `playful: true`, default on | Fun |
| `TemperatureFireCelsius` | stepper, default 90 | Fun |
| `TemperatureUnit` | Celsius / Fahrenheit | System & metrics (SM2) |
| `SensorLabels`, `HiddenSensors`, `TemperatureChipSensor` | not a Settings control | chip menu, Summary |
| `WeatherReport`, `KitchenThermometer` | toggles, `playful: true` | Fun (`PerchFeelsTheHeat` was removed) |

## Risks

- **Firmware variance.** Zone names and units differ by machine; every sensor is optional and the plausibility
  filter plus user hide cover nonsense values. Machines with no zones show no chip.
- **NVML in-process.** Loading the vendor DLL into the tray: guarded by `TryLoad`, init failure disables it for
  the run, `nvmlShutdown` on dispose.
- **Endpoint security.** Nothing here opens other processes per tick; disk handles carry no access rights. SM5's
  reads happen only for the process the user picks.
- **Not live-testable here:** discrete GPUs, AMD/Intel GPUs, x64 thermal zones. Unit tests cover the arithmetic;
  the testing doc lists what to check on another machine.
