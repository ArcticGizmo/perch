# About page build line: testing

Settings → About shows a line under the version that names the OS, the build's architecture (flagging
emulation), the install type and the Velopack update channel. Built by `Perch.Data.BuildIdentity`; the channel
comes from `InstallChannel.UpdateChannel` (Velopack's locator, i.e. the install's own `sq.version`).

## Already verified

- `BuildIdentityTests`: native, emulated, portable, dev-build and unknown-channel wording.
- Headless render (`render <dir>`, debug build, `settings_debug_unselected_1x.png`): the line sits under
  `v0.6.25` in the muted colour, reading `Windows ARM64 · not installed (dev build)` on an ARM64 laptop.

## Manual checks

### 1. Native ARM64 install (the next release)

Settings → About.

- **Before:** `Perch` / `v0.6.25` and nothing else.
- **After:** a third line `Windows ARM64 · win-arm64 channel`. It matches `<channel>` in
  `%LocalAppData%\Perch\current\sq.version`. The line can be selected and copied.

### 2. x64 install

On an x64 PC: `Windows x64 · win channel`. An x64 install on an ARM64 PC reads
`Windows x64 (emulated on ARM64) · win channel`, above the "Switch to the ARM64 build" button.

### 3. Portable copy and dev run

- Portable zip, extracted and run: `Windows <arch> · portable · <channel> channel`.
- `dotnet run`: `Windows <arch> · not installed (dev build)`.

### 4. macOS

The `.dmg` install: `macOS ARM64 · osx channel`.
