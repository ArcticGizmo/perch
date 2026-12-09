using System.Runtime.InteropServices;
using Perch.Platform;

namespace Perch.Platform.Windows;

/// <summary>
/// Windows <see cref="IEdgeReservation"/> via the application-desktop-toolbar API (<c>SHAppBarMessage</c>) —
/// the same shell facility the taskbar uses. Registering an appbar (<c>ABM_NEW</c>) and committing a
/// position (<c>ABM_SETPOS</c>) shrinks the desktop work area, so maximized windows stop at the reserved
/// strip's edge. The proven sequence (verified by the spike in <c>spikes/reserve-edge/</c>) is
/// NEW → QUERYPOS → re-pin thickness → SETPOS; re-issuing QUERYPOS/SETPOS moves or resizes the same bar
/// without re-registering, so <see cref="Reserve"/> can be called on every collapse/expand/side change.
///
/// <para>This MVP does not yet subscribe to the <c>ABN_*</c> notifications (a stray taskbar move won't be
/// auto-followed until Perch re-asserts on the next screen change); the callback message is registered but
/// left unhandled. Every call is best-effort and never throws.</para>
///
/// <para><b>Explorer restarts.</b> The appbar list lives inside explorer.exe, so a crash or restart forgets
/// every registration without telling anyone. The new desktop gets its full work area back and maximized
/// windows slide under the column, which is now just a topmost window. Two things recover it:
/// <see cref="Reserve"/> sends <c>ABM_NEW</c> every time (a no-op that returns FALSE while still registered,
/// a fresh registration once explorer has forgotten us), and <see cref="IsShellRestartMessage"/> recognises
/// the <c>TaskbarCreated</c> broadcast a new explorer sends to every top-level window, so the app knows when
/// to call <see cref="Reserve"/> again. Tray icons recover the same way.</para>
/// </summary>
public sealed class EdgeReservation : IEdgeReservation
{
    private const uint ABM_NEW      = 0x0;
    private const uint ABM_REMOVE   = 0x1;
    private const uint ABM_QUERYPOS = 0x2;
    private const uint ABM_SETPOS   = 0x3;

    private const uint ABE_LEFT   = 0;
    private const uint ABE_TOP    = 1;
    private const uint ABE_RIGHT  = 2;
    private const uint ABE_BOTTOM = 3;

    // A private window message the shell posts appbar notifications on. Registered with ABM_NEW; not yet
    // handled (see the class remarks). WM_APP + 1.
    private const uint CallbackMessage = 0x8000 + 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public int    cbSize;
        public IntPtr hWnd;
        public uint   uCallbackMessage;
        public uint   uEdge;
        public RECT   rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")]
    private static extern UIntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    // The message id explorer broadcasts to every top-level window once a new taskbar exists (after a crash or
    // restart). Registered messages share one system-wide id per name, so this matches what explorer sends.
    // Zero if registration failed, which IsShellRestartMessage treats as "never".
    private static readonly uint s_taskbarCreated = RegisterTaskbarCreated();

    private static uint RegisterTaskbarCreated()
    {
        try { return RegisterWindowMessageW("TaskbarCreated"); }
        catch { return 0; }
    }

    // The handle the appbar was last registered against; Zero when nothing is reserved. It records what we
    // asked for, not what explorer remembers: after an explorer restart it is stale, which is why Reserve
    // re-sends ABM_NEW regardless.
    private IntPtr _registered;

    /// <summary>Windows has the AppBar API, so Docked mode is offered here.</summary>
    public bool IsSupported => true;

    public void Reserve(IntPtr handle, ReservedEdge edge, int thicknessPx,
                        int monitorX, int monitorY, int monitorW, int monitorH)
    {
        if (handle == IntPtr.Zero || thicknessPx <= 0) return;
        try
        {
            // Registering is per-handle. If the window handle changed (shouldn't in practice), drop the old
            // registration first so we never leak a reservation against a dead handle.
            if (_registered != IntPtr.Zero && _registered != handle) Release();

            var abd = new APPBARDATA
            {
                cbSize = Marshal.SizeOf<APPBARDATA>(),
                hWnd = handle,
                uCallbackMessage = CallbackMessage,
                uEdge = ToEdge(edge),
            };

            // ABM_NEW on every call. While explorer still knows this window it returns FALSE and changes
            // nothing. If explorer has restarted since and forgotten it, this registers it again; otherwise
            // the QUERYPOS/SETPOS below would go to an appbar explorer doesn't have, and do nothing. It costs
            // one message to the shell, and Reserve only runs when the column's geometry changes.
            SHAppBarMessage(ABM_NEW, ref abd);
            _registered = handle;

            // Propose the full-edge strip, let the shell nudge it around other appbars, then re-pin our
            // thickness on the edge-perpendicular axis and commit.
            abd.rc = ProposedRect(edge, thicknessPx, monitorX, monitorY, monitorW, monitorH);
            SHAppBarMessage(ABM_QUERYPOS, ref abd);
            RepinThickness(edge, thicknessPx, ref abd.rc);
            SHAppBarMessage(ABM_SETPOS, ref abd);
        }
        catch { /* best-effort: a failed reservation just means Docked mode floats without reserving */ }
    }

    public void Release()
    {
        if (_registered == IntPtr.Zero) return;
        try
        {
            var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = _registered };
            SHAppBarMessage(ABM_REMOVE, ref abd);
        }
        catch { /* best-effort */ }
        finally { _registered = IntPtr.Zero; }
    }

    public bool IsShellRestartMessage(uint windowMessage) =>
        s_taskbarCreated != 0 && windowMessage == s_taskbarCreated;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    // The taskbar's window class. Its process is the explorer that owns the desktop and the appbar list.
    private const string TrayClass = "Shell_TrayWnd";

    /// <summary>Ends the explorer.exe that owns the taskbar (only that one: folder windows can live in other
    /// explorer processes, and those are left alone), as a crash would. Windows normally starts a new shell by
    /// itself (Winlogon's <c>AutoRestartShell</c>). If no taskbar is back after a few seconds, this starts
    /// explorer.exe. It doesn't start one sooner, because a second explorer started while a shell exists just
    /// opens a File Explorer window. Runs on a worker thread and never throws.</summary>
    public void RestartShell() => Task.Run(() =>
    {
        try
        {
            IntPtr tray = FindWindowW(TrayClass, null);
            if (tray == IntPtr.Zero) { StartExplorer(); return; }   // no shell at all: just start one
            GetWindowThreadProcessId(tray, out uint pid);
            if (pid == 0) return;

            using (var shell = System.Diagnostics.Process.GetProcessById((int)pid))
            {
                shell.Kill();
                shell.WaitForExit(5000);
            }

            // Wait for Windows to bring the shell back. Its taskbar appearing is the same moment explorer
            // broadcasts TaskbarCreated.
            var deadline = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(250);
                if (FindWindowW(TrayClass, null) != IntPtr.Zero) return;
            }
            StartExplorer();
        }
        catch { /* debug aid: best-effort */ }
    });

    private static void StartExplorer()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = false });
    }

    private static uint ToEdge(ReservedEdge edge) => edge switch
    {
        ReservedEdge.Left   => ABE_LEFT,
        ReservedEdge.Top    => ABE_TOP,
        ReservedEdge.Bottom => ABE_BOTTOM,
        _                   => ABE_RIGHT,
    };

    private static RECT ProposedRect(ReservedEdge edge, int t, int mx, int my, int mw, int mh)
    {
        int right = mx + mw, bottom = my + mh;
        return edge switch
        {
            ReservedEdge.Left   => new RECT { left = mx,        top = my, right = mx + t, bottom = bottom },
            ReservedEdge.Right  => new RECT { left = right - t, top = my, right = right,  bottom = bottom },
            ReservedEdge.Top    => new RECT { left = mx, top = my,         right = right, bottom = my + t },
            _                   => new RECT { left = mx, top = bottom - t, right = right, bottom = bottom },
        };
    }

    // ABM_QUERYPOS only guarantees the edge position; re-pin the perpendicular extent to our thickness.
    private static void RepinThickness(ReservedEdge edge, int t, ref RECT rc)
    {
        switch (edge)
        {
            case ReservedEdge.Left:   rc.right  = rc.left + t;   break;
            case ReservedEdge.Right:  rc.left   = rc.right - t;  break;
            case ReservedEdge.Top:    rc.bottom = rc.top + t;    break;
            default:                  rc.top    = rc.bottom - t; break;
        }
    }
}
