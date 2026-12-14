# System monitor: scope

Status: **scope, not started.** Written 2026-12-14 from an investigation on the dev machine. Builds on
`docs/resource-diagnostics-plan.md` (R1 to R7) and extends its proposed R6.

## Problem

The Resource monitor answers "which process tree used the machine, and which session or hook caused it". Three
things are still missing:

1. **A live, at-a-glance view** of the machine, in the spirit of tools like TMOG: CPU, memory, temperatures, GPU,
   disk and network, with the top processes, without starting a recording.
2. **Drilling into a process.** Knowing that `node` holds 2 GB is the start. The next questions are which thread
   is burning CPU and what the 2 GB is made of.
3. **Unattributed memory.** On the dev machine about 11.5 GB of 47.6 GB in use belongs to no process. The current
   view can't say whether that is something to worry about or something that can be tuned away.

Two questions decide the shape: should this live in Perch or in a separate app, and how much does running as admin
add?

## Decisions

- **In Perch, opt-in.** The process table, keep-set, redaction, attribution and session linking already exist, and
  linking load to Claude activity is something a standalone tool could never do. The live view runs only when the
  user turns it on.
- **The tray never runs elevated.** Perch installs per-user under `%LocalAppData%`, a folder any user-level program
  can write to, so an elevated `perch.exe` would hand admin to anything that replaces it. Admin-only data comes from
  a short-lived elevated helper (one UAC prompt, one read or trace, results over a pipe, then it exits), as R6
  already proposes and as Port Hawk does for kills.
- **Unelevated first.** Most of the drill-down needs no admin (see the capability matrix). The elevated helper is
  the last phase and only if it is still needed.
- **A separate app is only worth it** if the monitor must outlive Perch (to diagnose a hung Perch) or serve people
  who don't use Claude Code. The interfaces below keep that split possible later.

## Findings on the dev machine

Measured unelevated on 2026-12-14: Surface, NVIDIA RTX Spark N1X (Windows on ARM64), 94.5 GB RAM, about 370
processes, CrowdStrike and Defender for Endpoint installed.

### Temperatures without admin

| Source | Result | Notes |
|---|---|---|
| PDH `\Thermal Zone Information(*)\Temperature` | ✅ 11 ACPI zones | Whole kelvin. `TSOC` 93 °C, `TS1P` 93 °C, `TS0P` 85 °C, `TUNC` 76 °C, `TGPU` 59 °C, `TDLA` 59 °C. `PercentPassiveLimit` gives throttling (100% means not throttled). Updated every few seconds by firmware. |
| `nvml.dll` (as used by `nvidia-smi`) | ✅ | GPU 57 °C at 2.03 W; NPU 66 °C. NVIDIA only. |
| `IOCTL_STORAGE_QUERY_PROPERTY`, `StorageDeviceTemperatureProperty` (52) | ✅ | Micron NVMe 39 °C (two sensors), warning 86 °C, critical 88 °C. Works because `\\.\PhysicalDriveN` is opened with zero access rights. |
| WMI `MSAcpi_ThermalZoneTemperature` | ❌ access denied | Same data as the PDH counter, so nothing lost. |
| `Get-StorageReliabilityCounter` | ❌ access denied | The IOCTL above replaces it. |
| `Win32_TemperatureProbe` | Empty | Not useful on any machine tried. |

- **Zone names are firmware-specific.** `TS0P` and `TS1P` look like CPU cluster sensors, but that is a guess.
  Another machine will report different zones, so the UI lists what it finds and lets the user label or hide them.
- **`PSOC` and `PSYS` are not temperatures.** They read 3927 and 5574 "K". They are probably SoC and system power
  exposed as thermal zones. Hide them until confirmed (watch them under load).
- **CPU package temperature, per-core temperature and package power are out of reach,** with or without admin.
  The usual route reads x86 model-specific registers through a kernel driver; that doesn't exist on ARM64, and the
  common driver (WinRing0) is on Microsoft's vulnerable-driver blocklist anyway.

**Implementation note for the disk IOCTL:** input is a 12-byte `STORAGE_PROPERTY_QUERY` with `PropertyId = 52`
(51 is the adapter equivalent), `QueryType = 0`. Output `STORAGE_TEMPERATURE_DATA_DESCRIPTOR`: critical temperature
at offset 8 (`short`), warning at 10, sensor count at 12 (`ushort`), then 16-byte `STORAGE_TEMPERATURE_INFO` entries
from offset 24 with the temperature (`short`, °C) at entry offset 2. Property ID 10 fails with error 1.

### Other per-process data without admin

| Data | Source | Dev machine |
|---|---|---|
| GPU engine use per process | PDH `\GPU Engine(*)\Utilization Percentage`, instance name carries `pid_N` | Works |
| GPU memory per process | PDH `\GPU Process Memory(*)\Shared Usage` / `Dedicated Usage` | Windows Terminal top at 66 MB |
| TCP connections per process | `GetExtendedTcpTable` | Chrome 18, each `claude` 5 to 8 |
| Hard page faults, cycle time per process | Fields of the existing `SystemProcessInformation` snapshot | Not yet read |
| Per-thread CPU for every process | `SYSTEM_THREAD_INFORMATION` entries of the same snapshot | Not yet read |

### WSL and Docker

`vmmemWSL` held **4.4 GB**. Looked at from inside, without admin:

| Where it goes | Size | Source |
|---|---|---|
| Container processes (14 containers) | ~0.6 GB | `docker stats`; `ps` inside the `docker-desktop` distro |
| Linux file cache in the VM | ~2.1 GB | `/proc/meminfo` `Cached` + `Buffers` |
| Linux kernel (slab, shmem) | ~0.4 GB | `/proc/meminfo` |
| Freed in the VM, not yet returned to Windows | ~1.2 GB | `vmmem` minus Linux used |

Only about 15% of "Docker is using 4.4 GB" was containers. The fix for the rest is WSL's `autoMemoryReclaim`
(`.wslconfig`), not stopping containers.

### Where in-use memory goes

| | Size |
|---|---|
| In use | 47.6 GB |
| Process private working set | 27.8 GB |
| Kernel bands: paged pool 4.1, non-paged pool 2.2, modified list 1.3, file cache 0.6, driver code 0.06 | 8.3 GB |
| **Unattributed** | **11.5 GB** |
| Available | 46.8 GB |
| Commit | 55 GB of 100 GB |

## Capability matrix: what admin adds

The processes usually being chased (`claude`, `node`, `bash`, `dotnet`, Chrome, VS Code, Perch) run as the user,
and Windows allows deep inspection of a user's own processes without admin. Admin extends that to SYSTEM and
other-user processes and adds two machine-wide sources: kernel ETW and the physical-memory database.

Not yet verified elevated on the dev machine; based on documented access rules.

### CPU

| Capability | Own processes | SYSTEM / other users | Admin |
|---|---|---|---|
| CPU % per process (built) | ✅ | ✅ | ✅ |
| CPU per thread | ✅ | ✅ | ✅ |
| Module each thread is running in (`NtQueryInformationThread`, Win32 start address) | ✅ | ❌ | ✅ except protected processes |
| Loaded module list | ✅ | ❌ | ✅ except protected processes |
| Command line | ✅ (built) | ❌ SYSTEM services | ✅ |
| Stack sampling (ETW profile, as WPR/PerfView) | ❌ | ❌ | ✅ everything, kernel and drivers included |
| Every process start and exit, including short-lived ones | ❌ (estimated by R7c) | ❌ | ✅ via ETW |
| Interrupt and DPC time by driver | total only | total only | ✅ via ETW |
| Disk I/O per file, network bytes per process | ❌ | ❌ | ✅ via ETW |
| GPU use and memory per process | ✅ | ✅ | ✅ |

### Memory

| Capability | Own processes | SYSTEM / other users | Admin |
|---|---|---|---|
| Private / full working set, commit (built) | ✅ | ✅ | ✅ |
| Virtual memory map (as VMMap: heap, stacks, images, mapped files with names, private data) | ✅ | ❌ | ✅ except protected processes |
| Page-level working set (`QueryWorkingSetEx`: private vs shared, share count) | ✅ | ❌ | ✅ except protected processes |
| Physical memory by use (as RAMMap: standby by priority, mapped file, page table, driver locked) | ❌ | ❌ | ✅ undocumented `SystemSuperfetchInformation`, layout varies by build |
| Which files are cached in RAM | ❌ | ❌ | ✅ same source |
| Kernel pool by driver tag (`SystemPoolTagInformation`) | ❌ | ❌ | ✅ |
| Objects inside a heap (JS, .NET) | runtime tools (`dotnet-gcdump`, Node inspector) | ❌ | admin doesn't help |

### What admin still can't see

- Inside protected processes (Defender, CrowdStrike, lsass, csrss): no memory map, no module list. ETW stack
  samples still show where their CPU goes.
- Secure System (VBS): nothing.
- Inside the WSL/Docker VM: ask from inside (unelevated), as above.
- An exact split of shared memory: share counts give an estimate only.

## Unattributed memory

Unattributed is in-use memory minus process private working sets minus the kernel bands. Its usual contents:

| Cause | Dev machine estimate | Worry? | Can it be reduced? |
|---|---|---|---|
| Shared pages: DLL/EXE code, memory-mapped files, shared sections (Chrome/Electron renderers, GPU process) | Largest part. Processes map 23.4 GB of shared pages, counted once per process that maps them, so the unique figure is far smaller. | No | Indirectly: fewer Chrome/Electron/VS Code processes, no per-session duplicate MCP servers |
| GPU allocations (unified memory on the N1X) | 0.55 GB shared + 3.51 GB "dedicated" (unconfirmed whether dedicated comes out of the 94.5 GB) | Only if it grows | Hardware acceleration in browsers and Electron apps, video calls, high-resolution windows |
| Page frame database (48 bytes per 4 KB page) | ~1.1 GB | No | No, scales with installed RAM |
| Page tables | typically 0.5 to 1.5 GB at ~370 processes | Rarely | Fewer processes; churn and duplicated helpers push it up |
| Driver-locked memory (GPU, VPN, endpoint security, Hyper-V) | unknown without admin | If it climbs | Update or restart the driver or service; naming it needs admin |
| Zombie processes (exited, kept alive by a leaked handle) | none: top handle count is `System` at 9.5k | If it appears | Restart or update the process leaking handles |

### When to worry

1. Size alone says little: it scales with RAM, process count and GPU use.
2. **Growth is the signal.** Unattributed climbing for hours while process memory is flat means a leak: driver,
   zombies or GPU.
3. The real pressure signals are available memory below about 10%, commit above about 90% of the limit, or a
   sustained hard-fault rate. When those are fine, unattributed memory isn't hurting anything.

## Scope

Phases continue the resource diagnostics numbering. Each is independently useful.

### R8 Live summary and sensors

- A **Summary** page in the Resource monitor that runs without a recording: CPU (total, per core, clock), memory
  (in use, available, commit, cached), temperatures, GPU (use, memory, temperature, power), disk (throughput,
  temperature), network throughput, top processes by CPU and memory.
- New Core seam `ISensorReader` with a Windows implementation: PDH thermal zones, NVML (loaded only if present),
  the storage temperature IOCTL, PDH GPU adapter counters, `GetIfTable2` network counters. Best-effort and
  never throws, like `ISystemMetrics`. Mac returns empty until its own phase.
- Thermal zones listed as found, with user labels and hide; `PSOC`/`PSYS` hidden by default.
- Optional tray mini-graph (CPU or memory).
- Owner-drawn bars and sparklines in the existing `OverlayDraw` style; headless render surfaces from sample data.

### R9 Making unattributed explainable

- **New bands:** GPU memory (adapter shared + dedicated, if confirmed to come from system RAM) and the page frame
  database (computed from installed RAM).
- **Shared memory charged to groups in aggregate:** each group shows "maps X GB shared" (full working set minus
  private), building on the per-process shared pages already recorded.
- **Rename** the remainder to "Shared and system overhead (estimated)".
- **Baseline finding:** learn the machine's normal level; raise a finding only when it grows past it, and say
  whether the growth tracks GPU memory or handle counts.
- **Zombie detection:** a process whose handle count climbs with process churn.

### R10 WSL and Docker drill-down

- When `vmmem` or `vmmemWSL` is in the keep-set, split it: containers (Docker Engine API over
  `\\.\pipe\docker_engine` rather than spawning the CLI), Linux processes, Linux file cache, Linux kernel, and
  "freed but not returned".
- Sample at a low rate (30 s) or on demand; never invoke `wsl.exe` for a distro that isn't running (it would start
  the VM).
- Advice for the "freed but not returned" and cache parts: `autoMemoryReclaim` in `.wslconfig`.

### R11 Process drill-down (unelevated)

On demand for one selected process the user owns:

- Per-thread CPU (from the snapshot) with the module each hot thread is running in.
- Memory map: heap, images, mapped files (named), stacks, private data, sized by committed and resident.
- Working-set composition: private, shared, share counts, giving a proportional share estimate.
- Loaded modules.
- For SYSTEM and other-user processes, show what the snapshot has and say that more needs admin.

### R6 (extended) Elevated deep-dive

The helper from R6, extended. Opt-in, one UAC prompt per use, never resident:

- Pool tags mapped to driver files (as R6).
- ETW capture for a bounded window (for example 30 to 60 s): CPU stack samples, process start/exit with command
  lines, DPC/ISR by driver. Perch analyses the trace afterwards.
- Thread modules and memory maps for SYSTEM processes (not protected ones).
- Physical memory by use (RAMMap-style): the riskiest item because the API is undocumented and build-specific.
  **Alternative:** when Unattributed or DPC findings fire, offer to launch WPR or RAMMap instead of reimplementing
  them.

### Out of scope

- CPU package temperature and power via a kernel driver.
- Per-process network bytes without admin.
- Heap object inspection (runtime tools already do it).
- macOS parity: a later phase (`host_statistics64`, `proc_pidinfo`; SMC temperatures are undocumented).

## Risks and constraints

- **Endpoint security.** The dev machine runs CrowdStrike and Defender for Endpoint. Enabling `SeDebugPrivilege` and
  reading many processes' memory resembles credential dumping and may be flagged or blocked. ETW sessions and the
  memory-list queries are less suspicious. Never open lsass. Admin may not be available on managed machines at all.
- **Cost.** Keep the plan's rule of no per-process handle opens on the sampling tick; R11's reads happen only for
  the process the user picked. Decide the live view's interval (open question below).
- **Undocumented APIs.** `SystemSuperfetchInformation` layout varies by Windows build; guard by build and fail soft.
- **Hardware variance.** Thermal zone names, NVML (NVIDIA only) and the storage IOCTL (driver support varies) all
  differ by machine; every sensor is optional.

## Open questions

1. Interval for the live Summary. The recorder's 5 s was fixed partly so it can't look like aggressive enumeration.
   Whole-machine counters at 1 s are cheap; the process snapshot could stay at 2 to 5 s.
2. Does the N1X's 3.5 GB "dedicated" GPU memory come out of the 94.5 GB the OS sees? Check by watching
   Unattributed while a GPU-heavy app opens and closes.
3. Are `PSOC`/`PSYS` power readings, and in what unit?
4. Does access to `\\.\pipe\docker_engine` need anything beyond the `docker-users` group the CLI already relies on?
5. After R9 to R11, is R6 still needed often enough to build, or is "open WPR/RAMMap" enough?
