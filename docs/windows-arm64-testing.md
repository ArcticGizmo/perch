# Windows on ARM64: testing

Manual checks for the native ARM64 Windows build: the `win-arm64` Velopack channel, the `release.yml` matrix, the
`ci.yml` `windows-arm64` job, `publish.bat [version] [x64|arm64]` and `install.ps1`'s architecture detection.
Background is in [`distribution-plan.md`](distribution-plan.md#windows-on-arm64--implemented-2026-12-09).

## Already verified (on an ARM64 laptop, 2026-12-09)

- `publish.bat arm64` and then `publish.bat` both packed into one `releases\` with no name clash. ARM64:
  `Perch-win-arm64-Setup.exe`, `Perch-0.6.24-win-arm64-full.nupkg`, `RELEASES-win-arm64`,
  `releases.win-arm64.json`, `assets.win-arm64.json`, `Perch-win-arm64-Portable.zip`. x64: names unchanged.
  `SHA256SUMS.txt` lists all 12 files.
- The ARM64 nupkg's nuspec says `<channel>win-arm64</channel>` and `<rid>win-arm64</rid>`. `perch.exe`,
  `perch-hook.exe`, `perch.com` and the three native DLLs are all ARM64 (PE machine `0xAA64`). The x64 ones are
  `0x8664`.
- The ARM64 `perch.exe` runs natively: `--version` prints, and `render` writes all 369 PNGs.
- `tools\test-install.ps1`: 62 passed on Windows PowerShell 5.1 and pwsh 7, with real artifacts in `releases\`,
  including the download and verify path for both Setup files.
- `Get-NativeArch` returns `arm64` from an x64-emulated Windows PowerShell 5.1 (process sees `AMD64`) and from
  native pwsh 7 (process sees `ARM64`).

Locally, `perch-hook` and `perch.com` used the non-AOT fallback (no C++ ARM64 linker on the laptop), so the
NativeAOT ARM64 link has only been exercised in CI.

## Still to check

### 1. CI on the PR

The `windows-arm64` job in `ci.yml` should pass: tests, the three ARM64 publishes (NativeAOT included), and the
smoke run (`--version`, then `render` producing PNGs).

- **Before:** no ARM64 job.
- **After:** `windows-arm64` is green. If the NativeAOT publish fails with "Platform linker not found", the
  `windows-11-arm` image has lost its ARM64 C++ tools. Fall back to cross-compiling on `windows-latest`.

### 2. The release (next tag)

The `build-windows (arm64)` leg should pass and the release should carry `Perch-win-arm64-Setup.exe`,
`Perch-<v>-win-arm64-full.nupkg` and `releases.win-arm64.json`, all listed in `SHA256SUMS.txt`.

- **Before:** the release has x64 Windows assets only.
- **After:** both sets are there. The x64 asset names are identical to the previous release.

### 3. One-liner on an ARM64 machine

On the ARM64 laptop, uninstall the current x64 Perch (Settings → Apps; push or copy anything in PR-session
clones under `%LocalAppData%\Perch` first), then run the one-liner from **both** a native pwsh 7 and an x64 host
(Windows PowerShell started from Git Bash):

```powershell
irm https://raw.githubusercontent.com/ArcticGizmo/perch/main/install.ps1 | iex
```

- **Before:** "ARM64 Windows detected. Perch is x64-only, so it will run under emulation." (and nothing at all from
  the x64 host).
- **After:** `Installing Perch vX.Y.Z (arm64)` with no warning. Task Manager → Details, Architecture column:
  `perch.exe` is **ARM64** (not x64). Settings from before the uninstall are still there.

### 4. Override and fallback

```powershell
$env:PERCH_ARCH = 'x64'; irm https://raw.githubusercontent.com/ArcticGizmo/perch/main/install.ps1 | iex
```

- **After:** `Installing Perch vX.Y.Z (x64)` plus the "as asked; it will run under emulation" warning.

```powershell
$env:PERCH_ARCH = ''; $env:PERCH_VERSION = '0.6.24'; irm https://raw.githubusercontent.com/ArcticGizmo/perch/main/install.ps1 | iex
```

- **After:** `Installing Perch v0.6.24 (x64)` plus "has no native ARM64 build" (0.6.24 predates it).

Clear both variables afterwards. On an x64 machine, `$env:PERCH_ARCH = 'arm64'` must fail with "only runs on
ARM64 Windows".

### 5. In-app update stays on ARM64

After the release *following* the first ARM64 one, on the ARM64 install: tray → **Check for Updates…**

- **After:** it finds and applies the update, and `perch.exe` is still ARM64 afterwards (`%LocalAppData%\Perch\
  current\sq.version` still says `<channel>win-arm64</channel>`).

### 6. x64 users are untouched

On an x64 machine with an existing install: **Check for Updates…** picks up the new release as before, and
`sq.version` still says `<channel>win</channel>`.
