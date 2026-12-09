# macOS DMG build: hdiutil retry - testing

The v0.6.26 release failed in `build-macos` at the DMG's first `hdiutil create` with
`hdiutil: create failed - Resource busy`, a transient fault on hosted macOS runners. A rerun of the job
passed. `publish-mac.sh` now sends `create`, `attach` and `convert` through `hdiutil_retry`. It retries only
"Resource busy" / "Resource temporarily unavailable", up to 6 attempts with a 5s, 10s, ... 25s pause (about 75s
in all), and fails at once on any other error. `detach` keeps its own existing retry loop.

## Already verified

- `bash -n publish-mac.sh` parses.
- The helper, extracted and run under `set -euo pipefail` with `hdiutil` and `sleep` stubbed as shell
  functions:
  - busy, busy, then success: returns 0 after 3 calls and passes the success output through;
  - a non-transient error ("No space left on device"): fails after 1 call;
  - always busy: gives up after 6 calls with a non-zero status;
  - `attach`'s caller still parses `/dev/diskN` out of the output after one busy retry.
- `tools/test-install.ps1`: `publish-mac.sh` is still pure ASCII, no BOM, LF-only.

## Still to check

CI doesn't run `publish-mac.sh`. The first real exercise is the next release's `build-macos` job.

- **Before:** a single "Resource busy" from `hdiutil create` failed the job, and no Release was published until
  someone reran it.
- **After:** a transient busy shows as `hdiutil create: resource busy (attempt N of 6), retrying in Ns ...` in
  the "Publish + pack" log, and the job carries on. A local `./publish-mac.sh` on a Mac builds the same styled
  DMG as before (no busy, no retry lines).
