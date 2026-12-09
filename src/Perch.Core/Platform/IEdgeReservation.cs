namespace Perch.Platform;

/// <summary>Which screen edge an <see cref="IEdgeReservation"/> reserves space along.</summary>
public enum ReservedEdge { Left, Top, Right, Bottom }

/// <summary>
/// Reserves a strip of screen space along a monitor edge so <em>maximized</em> windows stop at its
/// boundary instead of covering it — the mechanism behind Perch's "Docked" overlay mode. On Windows this
/// is an application desktop toolbar (<c>SHAppBarMessage</c>), the same shell facility the taskbar uses:
/// committing a reservation shrinks the desktop work area, and the OS then keeps maximized windows clear
/// of the strip. macOS has no equivalent - public or private - so its implementation reports
/// <see cref="IsSupported"/> false and the app doesn't offer Docked mode at all there (see
/// <c>docs/macos-docked-mode-investigation.md</c>).
///
/// <para>Every method is best-effort and never throws; a zero handle is ignored. A single instance tracks
/// one reservation for one window — call <see cref="Reserve"/> again to move/resize it (edge, thickness or
/// monitor), and <see cref="Release"/> to give the space back. Fullscreen apps are unaffected by the
/// reservation (appbars never force themselves over a fullscreen window), which is the desired behaviour.</para>
/// </summary>
public interface IEdgeReservation
{
    /// <summary>Whether this platform can reserve screen edge space at all. False where the OS provides no
    /// mechanism (macOS/Linux) - Docked mode is then withheld entirely rather than shipped as a column that
    /// silently fails to hold its space, so this gates the setting, the hotkey and the placement editor's
    /// docked segment as well as the reservation itself.</summary>
    bool IsSupported { get; }

    /// <summary>Reserves (or updates) a strip <paramref name="thicknessPx"/> physical pixels deep along
    /// <paramref name="edge"/> of the monitor whose physical bounds are given. Ties the reservation to
    /// <paramref name="handle"/> (the overlay's native window handle); registering on the first call.
    /// Best-effort; a zero handle is ignored.</summary>
    void Reserve(IntPtr handle, ReservedEdge edge, int thicknessPx,
                 int monitorX, int monitorY, int monitorW, int monitorH);

    /// <summary>Releases the reservation, restoring the desktop work area. Safe to call when nothing is
    /// reserved. (Windows also auto-releases when the window handle is destroyed, so a crash self-heals.)</summary>
    void Release();

    /// <summary>Whether <paramref name="windowMessage"/>, delivered to a top-level window, means the OS shell
    /// that holds the reservation has restarted, so the reservation is gone and must be made again with
    /// <see cref="Reserve"/>. On Windows this is the <c>TaskbarCreated</c> broadcast: explorer.exe keeps the
    /// appbar list in its own process, so when it crashes or restarts every appbar is forgotten without notice.
    /// Always false where there is no such shell.</summary>
    bool IsShellRestartMessage(uint windowMessage);

    /// <summary>Debug aid: restarts the OS shell that holds the reservation, so the recovery after
    /// <see cref="IsShellRestartMessage"/> can be tested on demand. Windows: ends the explorer.exe that owns
    /// the desktop and starts a new one if Windows hasn't within a few seconds. Returns at once (the work
    /// runs in the background), never throws, and does nothing where there is no such shell. Only debug
    /// builds offer it.</summary>
    void RestartShell();
}
