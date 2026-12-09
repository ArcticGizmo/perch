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

- The in-app switch's update check: an `UpdateManager` with Velopack's `TestVelopackLocator` pretending to be an
  installed x64 0.6.24 on channel `win`, against a local feed holding 0.6.24 for both channels. Results: its own
  channel gives no update. `ExplicitChannel = "win-arm64"` alone gives no update. Adding
  `AllowVersionDowngrade = true` (what `SwitchToNativeBuild` passes) gives `0.6.24`,
  `Perch-0.6.24-win-arm64-full.nupkg`, `IsDowngrade = True`. So the same-version lateral move is offered.
- .NET 10 `RuntimeInformation.OSArchitecture` from a self-contained x64 process on this ARM64 laptop: `Arm64`
  (process `X64`), which is what `NativeBuild.SwitchChannel()` relies on.

- **The switch button, end to end (2026-12-09, 13:37–13:39).** Installed x64 0.6.25-test.1 over the real 0.6.24
  with `PERCH_UPDATE_SOURCE` set, then clicked Settings → About → Switch to the ARM64 build. Velopack's
  `velopack_Perch.log` shows `Package version 0.6.25-test.1 applied successfully` and a relaunch. Afterwards
  `sq.version` says `win-arm64` / `win-arm64`, and `perch.exe`, `perch-hook.exe` and `perch.com` in `current\` are
  all `0xAA64`. The relaunched Perch's first check read `releases.win-arm64.json` ("No updates, remote version
  (0.6.25-test.1) is not newer"), so it now follows the ARM64 channel. Restarted without the variable, it checked
  GitHub. Every release lacked `releases.win-arm64.json` and was skipped ("No remote full releases found"): no
  update and no error. So before the first ARM64 release, the button on an x64 install reports "No ARM64 build
  yet".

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

## The in-app switch: Settings → About → "Switch to the ARM64 build"

The button appears only in an **installed x64 copy running on ARM64 Windows**. A `dotnet run` dev build isn't
installed, and an ARM64 build isn't emulated, so neither shows it. Testing it therefore means installing a test x64
build over your real install, then switching it to ARM64 from a local feed. `PERCH_UPDATE_SOURCE` makes the
updater read a local `releases\` folder instead of GitHub.

**Side effects on your real setup:** the test build replaces your installed Perch (settings in `%AppData%\Perch`
are untouched), and its hook installer re-points Claude Code's hooks at the test build's `perch-hook` (the same as
any update does). Use a **prerelease version** such as `0.6.25-test.1`. It sorts *below* `0.6.25`, so the real
release still updates over it afterwards.

### Build both packages

```bat
publish.bat 0.6.25-test.1
publish.bat 0.6.25-test.1 arm64
```

**Social will read as signed out in these builds.** The Supabase URL and publishable key are compiled in only by
`release.yml`, from repo secrets. `SupabaseDefaults.cs` is empty in a checkout, so a `publish.bat` build has no
Social backend. Your session is safe: the refresh token stays in `%AppData%\Perch\secrets.json`, keyed to its
server, and comes back as soon as a release build runs again. To keep Social working in a test build, set
`PERCH_SUPABASE_URL` / `PERCH_SUPABASE_PUBLISHABLE_KEY` in the same shell before running Setup. A build with no
compiled-in project honours them.

`releases\` now holds `Perch-win-Setup.exe` plus the x64 feed, and the ARM64 set (`releases.win-arm64.json`,
`Perch-0.6.25-test.1-win-arm64-full.nupkg`, ...). (Locally `perch-hook`/`perch.com` fall back to non-AOT builds.
That's fine for this.)

### Install the x64 test build, with the test feed set

In PowerShell, from the repo root. Exit Perch first (tray → Exit). Velopack's Setup then asks whether to
**overwrite the existing installation: answer Yes**. (Answering No logs "user cancelled overwrite" and changes
nothing.) Note what an overwrite install does: Setup renames the whole `%LocalAppData%\Perch` folder aside,
installs fresh, then deletes the old one. Anything else Perch keeps there goes with it, including the clones and
scratch folders it made for PR sessions. Check that folder before you start.

```powershell
$env:PERCH_UPDATE_SOURCE = "$PWD\releases"
.\releases\Perch-win-Setup.exe
```

Setup inherits the variable and so does the Perch it launches. A restart through the updater passes it on too.
(A Perch started later from the Start Menu won't have it. If you need that, use
`[Environment]::SetEnvironmentVariable('PERCH_UPDATE_SOURCE', "$PWD\releases", 'User')` and remember to clear it.)

- **Expected:** the tray menu's first line is `⚠ Updates come from C:\...\releases (PERCH_UPDATE_SOURCE), not
  GitHub`, and the tray tooltip ends `- test update feed`. Task Manager → Details → Architecture: `perch.exe` is
  **x64**.

### Click the button

Settings → About:

- **Before (any build before this change):** only "Check for updates".
- **After:** a paragraph ("This PC is ARM64, but this copy of Perch is the x64 build, running under emulation..."),
  a **Switch to the ARM64 build** button, and the `⚠ Updates come from ...` line.

Click **Switch to the ARM64 build**. (If a Perch session is mid-turn, it asks first, the same as Update now.)

- **Expected:** the status line and the overlay's progress strip show "Looking for the native ARM64 build…", then
  "Downloading the ARM64 build (v0.6.25-test.1)… N%", then "Switching to the ARM64 build — Perch will restart".
  Windows close and Perch comes back.
- **After the restart:** Task Manager shows `perch.exe` as **ARM64**. `%LocalAppData%\Perch\current\sq.version` says
  `<channel>win-arm64</channel>` and `<rid>win-arm64</rid>`. Settings → About no longer shows the paragraph or the
  button. Settings are as they were.

This is a same-version switch (x64 0.6.25-test.1 → ARM64 0.6.25-test.1), the real-world case. The check half
is verified above. What this run adds is the download, the apply over an x64 install, and the restart into ARM64.

### Edge cases (optional)

- **No ARM64 build in the feed:** move the `*win-arm64*` files and `RELEASES-win-arm64` out of `releases\`, then
  click the button. Expected: the "No ARM64 build yet" toast, or a "Couldn't switch to the ARM64 build" toast with
  Velopack's message. Either way Perch stays x64 and keeps running.
- **Older ARM64 build:** pack ARM64 at `0.6.25-test.0` only (`publish.bat 0.6.25-test.0 arm64` into an emptied
  `releases\`, then `publish.bat 0.6.25-test.1` for x64) and install the x64 one. Expected: "ARM64 build is older"
  toast, no switch.

### Clean up

Exit Perch, clear the variable (and the user-level one, if you set it), and start Perch from the Start Menu:

```powershell
Remove-Item Env:PERCH_UPDATE_SOURCE
[Environment]::SetEnvironmentVariable('PERCH_UPDATE_SOURCE', $null, 'User')
```

- **Expected:** no `⚠ Updates come from` line in the tray menu. The install now checks GitHub's
  `releases.win-arm64.json`, so the next real release (with an ARM64 build) updates it as ARM64.
