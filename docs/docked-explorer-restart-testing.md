# Docked mode after an explorer.exe restart: testing

## The bug

When explorer.exe crashes or restarts, Docked mode stops holding its space. Maximized windows slide under the
column, which is now just a topmost window.

**Why.** The column holds its space as an appbar (`SHAppBarMessage`). Explorer keeps the list of appbars in its own
process, so a new explorer starts with an empty list and the full work area. Perch got no signal, and
`EdgeReservation` still thought it was registered. Every later `Reserve` skipped `ABM_NEW` and sent
`QUERYPOS`/`SETPOS` for an appbar explorer didn't have, which did nothing. Collapsing or expanding the column
couldn't fix it. Only switching Overlay mode to Floating and back did, because `Release` cleared the flag.

## The fix

- **Detect.** A new explorer broadcasts the registered `TaskbarCreated` message to every top-level window once
  its taskbar exists. Tray icons use the same message to re-add themselves. `IEdgeReservation.IsShellRestartMessage`
  recognises it (the Windows implementation uses `RegisterWindowMessage("TaskbarCreated")`; macOS always returns
  false). `LiveOverlayWindow`'s existing wndproc hook calls `OverlayCanvas.OnShellRestarted` when it arrives.
- **Recover.** `OnShellRestarted` re-applies the docked geometry, which re-reserves, then does it once more after
  2 s while the new explorer finishes laying out its taskbar. `EdgeReservation.Reserve` now sends `ABM_NEW` on
  every call. That is a no-op returning FALSE while explorer still knows the window, and a fresh registration
  once it has forgotten it. So any later re-reserve also heals, including a collapse or expand.

**Cost.** Nothing while idle. There's no polling: one extra message compare in the existing hook, and one extra
shell message per `Reserve`. `Reserve` runs only when the column's geometry changes.

## Manual check

Restarting explorer briefly removes the taskbar, and it closes File Explorer windows that run in the shell's
process (the default). Save anything open in Explorer dialogs first.

1. Run a debug build: `dotnet run --project src/Perch.App -f net10.0-windows10.0.19041.0` (stop the installed
   tray first; only one instance runs).
2. Switch to Docked: right-click the overlay header, then **Dock to screen edge**. Maximize a window, such as
   Notepad. It should stop at the column's edge.
3. Open Settings, then the amber **Debug** page at the bottom of the nav (debug builds only), then **Restart
   explorer.exe**. It ends the explorer that
   owns the taskbar, the way a crash would. Folder windows running in their own explorer process are left
   alone. Windows normally starts a new shell by itself; if no taskbar is back after about 8 s, Perch starts
   explorer.exe.
   To test the **before** column on `main`, which has no menu item, use Task Manager, **Windows Explorer**,
   **Restart**. Or run this in PowerShell:
   ```powershell
   Stop-Process -Name explorer -Force; Start-Sleep 2; if (-not (Get-Process explorer -ErrorAction SilentlyContinue)) { Start-Process explorer }
   ```
4. Once the taskbar is back, restore the window and maximize it again. The tray icon should also come back,
   because Avalonia's Win32 backend handles `TaskbarCreated` too.

| Step | Before (main) | After (this fix) |
| --- | --- | --- |
| 2: maximize while docked | Stops at the column | Stops at the column |
| 4: maximize after the restart | Fills the monitor and goes under the column | Stops at the column again, within about 2 s of the taskbar returning |
| 4, then Ctrl+Shift+W twice | Still under the column | Still correct |
| Overlay mode to Floating after the restart | Work area returns to full width | Work area returns to full width (no leftover reserved strip) |

Also check the column's height after the restart. It should still end at the top of the taskbar. The new taskbar
moves the work area, and the display debounce picks that up.

## Not covered

- **An elevated Perch.** UIPI blocks the `TaskbarCreated` broadcast from a non-elevated explorer to an elevated
  window unless the window opts in with `ChangeWindowMessageFilterEx`. Perch doesn't run elevated, so this was left
  out.
- **Explorer staying down.** The re-reserve waits for `TaskbarCreated`. Until explorer comes back there's no shell
  to reserve against, and maximized windows cover the screen, which is how Windows behaves for every appbar.
