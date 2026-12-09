using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Perch.Avalonia.Rendering;
using Perch.Avalonia.Theming;
using Perch.Avalonia.Windows;
using Perch.Data;
using Perch.Platform;

namespace Perch.Avalonia.Views;

/// <summary>
/// Docked mode: the overlay reserves a full-height screen-edge column via the OS (<see cref="IEdgeReservation"/>,
/// Windows AppBar) so maximized windows can't cover it. It's the persisted alternative to Floating
/// (<see cref="OverlayPresentationMode"/>); Ctrl+Shift+W (<see cref="ToggleDockedCollapsed"/>) toggles the
/// column between a narrow collapsed strip (status counts, reusing the dense-strip art) and the full 280px
/// panel. Only the side (left/right) is user-configurable for now; the width is fixed and the column spans
/// the monitor's work area. The collapsed column also shows a tile per session (<see cref="DrawDockTiles"/>),
/// which is how it surfaces attention without expanding. The richer per-element collapsed rendering is
/// future work — see docs/reserve-edge-plan.md.
/// </summary>
public sealed partial class OverlayCanvas
{
    // The narrow collapsed column width (DIP) — a touch wider than the dense strip so the status counts read
    // comfortably. Expanded uses the fixed panel width (FormWidth).
    private const double DockCollapsedWidth = 56;

    private bool _docked;
    private bool _dockCollapsed;
    private HAnchor _dockSide = HAnchor.Right;
    private PixelRect? _dockScreenBounds;   // the monitor to dock to; null = primary
    private OverlayPlacement? _dockedPlacement;

    // The bottom edge "pull-tab" toggle (a half-circle hugging the inner border) and its hover state —
    // shown in both docked states: collapse when expanded, expand when collapsed.
    private Rect _dockToggleRect;
    private bool _hoveredDockToggle;

    // The docked geometry we last sized to, as a loop-safe signature (bounds + vertical work area + scale; see
    // GeomSig). Detection re-derives only when a live OS read differs from this — so our own edge reservation
    // (which moves only the horizontal work area, excluded from the signature) never triggers a re-derive.
    private string _dockGeomSig = "";

    // Drag-to-redock state (dragging the header/strip moves the column to another monitor edge). Mirrors the
    // dense controller's drop-lane machinery, reusing DenseDropZoneWindow.
    internal bool _dockDragArmed;
    internal bool _dockWasDrag;
    internal PixelPoint _dockDragStartScreen;
    private readonly List<DenseDropZoneWindow> _dockDropZones = [];
    private DenseDropZoneWindow? _dockActiveZone;

    /// <summary>Whether the overlay is currently in Docked mode (reserving a screen-edge column).</summary>
    public bool IsDocked => _docked;

    // ── App-facing surface ───────────────────────────────────────────────────────
    /// <summary>Raised after the docked column's geometry has been (re)applied — enter, collapse/expand,
    /// re-dock, display changes — so a companion anchored to the panel's edge (desktop basketball's hoop)
    /// can re-derive its spot. Floating moves are already observable through the window's
    /// PositionChanged/Resized, but the docked writes can be swallowed mid-layout and re-applied from a
    /// posted callback (see ToggleDockedCollapsed), so an explicit post-apply signal is the reliable
    /// one.</summary>
    public event Action? DockedGeometryChanged;

    /// <summary>Switches the live overlay between Floating and Docked. Idempotent.</summary>
    public void SetOverlayMode(OverlayPresentationMode mode)
    {
        bool wantDocked = mode == OverlayPresentationMode.Docked;
        if (wantDocked == _docked) return;
        if (wantDocked) EnterDocked(); else ExitDocked();
    }

    /// <summary>Ctrl+Shift+W — collapse/expand the docked column. No-op unless docked.</summary>
    public void ToggleDockedCollapsed()
    {
        if (!_docked) return;
        _dockCollapsed = !_dockCollapsed;
        _hoveredRow = -1;
        // ApplyDockedGeometry re-queries the live work area and re-pins the height, so this doubles as a
        // fallback: if a display change ever slipped past OnScreensChanged and left the column the wrong
        // height (e.g. drooping under the taskbar), the next collapse/expand re-derives it correctly.
        ApplyDockedGeometry();
        UpdateTickTimer();
        InvalidateMeasure();
        InvalidateVisual();
        BringWindowToTop();
        // Re-assert once more after this layout pass settles: InvalidateMeasure above queues a measure, and on
        // Windows a size write can be swallowed while a layout/auto-fit is mid-flight. The posted re-apply lands
        // after the queue drains, guaranteeing the pinned height sticks. Guarded against a mode change in between.
        Dispatcher.UIThread.Post(() => { if (_docked) ApplyDockedGeometry(); }, DispatcherPriority.Loaded);
    }

    /// <summary>Releases the edge reservation and any drag lanes (app shutdown / exit). Safe to call when
    /// not docked.</summary>
    public void ReleaseDocked()
    {
        HideDockDropZones();
        PlatformServices.EdgeReservation.Release();
    }

    // ── Placement seeding / live adoption (parallels the dense controller's) ──────
    // Seeds the docked side + monitor from the saved placement before the window is shown. Only the
    // horizontal anchor and monitor are meaningful; the offsets are ignored (the column is edge-locked and
    // full-height). Null keeps the default (right edge, primary).
    private void SeedDockedPlacement(OverlayPlacement? p)
    {
        _dockedPlacement = p;
        _dockSide = p is { HAnchor: HAnchor.Left } ? HAnchor.Left : HAnchor.Right;
        _dockScreenBounds = ScreenBoundsOf(p);
    }

    // Live adoption from the placement editor: re-derive the side/monitor and, when docked now, move + re-reserve.
    private void ApplyDockedPlacementLive(OverlayPlacement? p)
    {
        SeedDockedPlacement(p);
        if (_docked) { ApplyDockedGeometry(); InvalidateVisual(); }
    }

    private static PixelRect? ScreenBoundsOf(OverlayPlacement? p) =>
        p is { MonitorX: { } mx, MonitorY: { } my, MonitorW: { } mw, MonitorH: { } mh }
            ? new PixelRect(mx, my, mw, mh)
            : null;

    // The built-in default docked placement: right edge of the primary monitor.
    public static OverlayPlacement DefaultDockedPlacement() =>
        new() { HAnchor = HAnchor.Right, VAnchor = VAnchor.Top };

    // The DIP size of the docked mock the placement editor drags (a representative full-height column). The
    // width is the configured docked width (editable in the editor); the height is illustrative.
    public (double W, double H) DockedMockSizeDip() => (Math.Max(FormWidth, _configuredDockedWidth), 320);

    // ── Transitions ──────────────────────────────────────────────────────────────
    private void EnterDocked()
    {
        if (_docked) return;
        // Dense is a hover sub-state of Floating; Docked is the other top-level mode. If we're switching in
        // from dense (Floating + dense strip), tear that down first — otherwise _denseCtl stays live and the
        // pointer/relayout paths keep forwarding to it, so hovering the docked column snaps it to the dense
        // popup's geometry. Suspend clears dense without restoring the floating window (we own geometry next).
        _denseCtl.Suspend();
        _docked = true;
        _dockCollapsed = false;
        _hoveredRow = -1;
        SetWindowCorners(rounded: false);   // square the outer window so it sits flush to the screen edge
        ApplyDockedGeometry();              // display changes re-derive via the WM_DISPLAYCHANGE/WM_SETTINGCHANGE hook
        UpdateTickTimer();
        InvalidateMeasure();
        InvalidateVisual();
        BringWindowToTop();
    }

    private void ExitDocked()
    {
        if (!_docked) return;
        _docked = false;
        _dockCollapsed = false;
        _dockDragArmed = false;
        _dockWasDrag = false;
        _dockDisplayDebounce?.Stop();
        HideDockDropZones();
        PlatformServices.EdgeReservation.Release();
        SetWindowCorners(rounded: true);    // restore the OS rounded corners for the floating panel
        if (HostWindow is { } w) { w.MinHeight = 0; w.MaxHeight = double.PositiveInfinity; } // release the docked height pin
        SizeFloatingToContent();   // window was Manual/full-height; size back to content
        PlaceAtInitialFloating();  // restore the floating placement (or default) and re-capture it
        UpdateTickTimer();
        InvalidateMeasure();
        InvalidateVisual();
        BringWindowToTop();
    }

    private void SetWindowCorners(bool rounded)
    {
        if (HostWindow?.TryGetPlatformHandle() is { } h)
            PlatformServices.WindowChrome.SetWindowCornerPreference(h.Handle, rounded);
    }

    // ── Drag to re-dock (side / monitor) ─────────────────────────────────────────
    // While dragging the docked header/strip, put a left- and a right-edge drop lane on every monitor;
    // releasing over one re-docks the column there. The current dock's own lane is skipped. Reuses
    // DenseDropZoneWindow (the same translucent edge lane the dense strip uses).
    internal void ShowDockDropZones()
    {
        if (_dockDropZones.Count > 0 || HostWindow?.Screens is not { } screens) return;
        foreach (var s in screens.All)
            foreach (var side in (ReadOnlySpan<DenseSide>)[DenseSide.Left, DenseSide.Right])
            {
                bool isCurrent = s.Bounds == _dockScreenBounds && (side == DenseSide.Left) == (_dockSide == HAnchor.Left);
                if (isCurrent) continue;
                var zone = new DenseDropZoneWindow(s, side);
                _dockDropZones.Add(zone);
                zone.Show();
            }
    }

    internal void UpdateDockDropZone(PixelPoint screenPt)
    {
        DenseDropZoneWindow? hit = null;
        foreach (var z in _dockDropZones)
            if (z.ContainsScreenPoint(screenPt)) { hit = z; break; }

        if (hit == _dockActiveZone) return;
        _dockActiveZone?.SetActive(false);
        _dockActiveZone = hit;
        _dockActiveZone?.SetActive(true);
    }

    internal void HideDockDropZones()
    {
        foreach (var z in _dockDropZones) z.Close();
        _dockDropZones.Clear();
        _dockActiveZone = null;
    }

    // Re-docks the column to the monitor + edge whose lane the pointer was released over. Moving the same
    // appbar (via ApplyDockedGeometry → Reserve) frees the old edge and reserves the new one. No-op if the
    // release wasn't over a lane.
    internal void PinToDockDropZone()
    {
        if (_dockActiveZone is null) return;
        _dockScreenBounds = _dockActiveZone.TargetScreen.Bounds;
        _dockSide = _dockActiveZone.Side == DenseSide.Left ? HAnchor.Left : HAnchor.Right;
        ApplyDockedGeometry();
        InvalidateVisual();
        BringWindowToTop();
    }

    // ── Geometry + reservation ───────────────────────────────────────────────────
    // Sizes/positions the window as a full-work-area-height column flush to the docked edge (collapsed or
    // expanded width) and (re)reserves that column via the OS. Called on entry, on collapse/expand, on a
    // live placement change, and on a screen change.
    // reserve:false resizes/repositions the column window without re-reserving the OS AppBar — used during a
    // live resize drag so the desktop doesn't reflow on every mouse-move; the final reserve lands on release.
    private void ApplyDockedGeometry(bool reserve = true)
    {
        if (HostWindow is not { Screens: { } screens } w) return;
        var screen = DockedScreen(screens);   // identifies WHICH monitor (self-heals to primary if it vanished)

        // Resolve the target monitor's extents LIVE from the OS, keyed on a point at the centre of the resolved
        // monitor. Avalonia's cached Screens.WorkingArea can stay stale after a resolution change — which is the
        // whole bug: re-applying then reads the old, larger work area and the column keeps drooping under the
        // taskbar. The OS read is authoritative; fall back to Avalonia's screen only when it's unavailable
        // (the macOS stub returns null). A centre point also survives a re-dock (PinToDockDropZone sets
        // _dockScreenBounds → DockedScreen → the target monitor), so we read the target, not wherever the
        // window currently sits.
        var ab = screen.Bounds;
        var os = HostWindow.TryGetPlatformHandle() is { } h
            ? PlatformServices.WindowChrome.GetMonitorGeometryAt(ab.X + ab.Width / 2, ab.Y + ab.Height / 2)
            : null;

        int bx, bw, waY, waH; double osScale;
        if (os is { } g)
        {
            bx = g.BoundsX; bw = g.BoundsWidth;
            waY = g.WorkY; waH = g.WorkHeight;
            osScale = g.Scale <= 0 ? 1.0 : g.Scale;
            _dockScreenBounds = new PixelRect(g.BoundsX, g.BoundsY, g.BoundsWidth, g.BoundsHeight);
        }
        else
        {
            var wa = screen.WorkingArea;   // vertical extent (clears a top/bottom taskbar)
            bx = ab.X; bw = ab.Width;
            waY = wa.Y; waH = wa.Height;
            osScale = screen.Scaling <= 0 ? 1.0 : screen.Scaling;
            _dockScreenBounds = ab;        // pin the resolved monitor for later collapse/expand + screen changes
        }

        // Convert DIP<->physical for THIS window off the scale Avalonia will actually render it at
        // (RenderScaling), NOT the OS's GetDpiForMonitor value. The two normally agree, but they diverge
        // across a DPI change: Avalonia updates RenderScaling on its own WM_DPICHANGED schedule, not in
        // lockstep with the OS read (and a remote-desktop / Parsec virtual display can flip DPI repeatedly on
        // connect). Sizing off anything but RenderScaling makes the rendered column the wrong height — it
        // droops under the taskbar, or falls short. The OS read stays the authority on WHERE and HOW MUCH
        // space (work-area extent + bounds, which Avalonia's cache goes stale on); RenderScaling is the
        // authority on this window's DIP<->px. physW (window X + reservation thickness) uses it too, so the
        // reserved strip matches the column's real rendered width. The deferred re-apply in the debounce
        // catches the transient window where RenderScaling still lags the OS read.
        double renderScale = w.RenderScaling <= 0 ? osScale : w.RenderScaling;

        // Record the geometry we're sizing to, so the watchdog re-applies only when the live read differs.
        // Keyed on BOTH scales: a render-scale-only settle produces no OS-side change, so without renderScale
        // in the signature the watchdog would miss it and leave the column mis-sized.
        _dockGeomSig = GeomSig(_dockScreenBounds.Value, waY, waH, osScale, renderScale);

        double dipW = _dockCollapsed ? DockCollapsedWidth : DockExpandedWidth;
        double dipH = Math.Max(1, waH / renderScale);
        SetDockedPanelBudget(dipH);
        int physW = Math.Max(1, (int)(dipW * renderScale));
        int x = _dockSide == HAnchor.Left ? bx : bx + bw - physW;

        // Pin the height HARD via Min==Max, not just Height: the window is SizeToContent="Height" / CanResize
        // false, and a stray auto-fit or a stale write could otherwise leave it at its old (too-tall) size,
        // drooping under the taskbar after a resolution drop. Relax the clamp before shrinking so the move to a
        // smaller value isn't blocked by the previous, larger floor.
        w.SizeToContent = SizeToContent.Manual;
        w.MinHeight = 0;
        w.MaxHeight = double.PositiveInfinity;
        w.Width = dipW;
        w.Height = dipH;
        w.MinHeight = dipH;
        w.MaxHeight = dipH;
        w.Position = new PixelPoint(x, waY);

        if (reserve) ReserveDockedColumn(_dockScreenBounds.Value, physW);
        DockedGeometryChanged?.Invoke();
    }

    // ── Display-change detection: fully event-driven, zero idle cost ─────────────────────────────────
    // The Windows head hooks the raw window messages the OS delivers to every top-level window (ours is one):
    // WM_DISPLAYCHANGE (resolution / monitor add-remove / DPI) and WM_SETTINGCHANGE/SPI_SETWORKAREA (taskbar
    // resize or move). Between them they cover everything that changes the column's geometry — so there is NO
    // polling timer; nothing runs while the display is static. (Avalonia's own Screens.Changed proved
    // unreliable — a resolution change didn't raise it — which is why we hook the raw messages instead.)
    //
    // Learned from ../hypertree's monitor-layout spike: these messages fire MID-reshuffle and several times per
    // change, so we never act on the raw event — we debounce, then re-derive only if the live OS geometry
    // actually moved. The one-shot debounce timer exists only in the ~500ms window after an event and then
    // stops, so a docked-but-static overlay costs nothing.
    private DispatcherTimer? _dockDisplayDebounce;

    /// <summary>A display/work-area message arrived (wired by the Windows head). Debounce — the messages repeat
    /// mid-reshuffle — then re-derive the column if the live OS geometry actually moved. No-op unless docked.
    /// The debounce also naturally chains a late work-area settle: WM_SETTINGCHANGE re-arms it after the taskbar
    /// finishes reflowing, so the final geometry always lands.</summary>
    public void OnDisplayChanged()
    {
        if (!_docked) return;
        _dockDisplayDebounce ??= CreateDisplayDebounce();
        _dockDisplayDebounce.Stop();
        _dockDisplayDebounce.Start();
    }

    /// <summary>The OS shell restarted (wired by the Windows head on explorer's <c>TaskbarCreated</c>
    /// broadcast). Explorer keeps the appbar list in-process, so a crash or restart drops our edge reservation
    /// and maximized windows start covering the column. Re-reserve now, then once more after a short delay:
    /// the new explorer is still laying out its taskbar and work area when it broadcasts, and the display
    /// debounce won't re-reserve for it, because the work-area width it moves is left out of the
    /// signature on purpose. Re-reserving is idempotent, so the second pass is harmless. No-op unless docked.</summary>
    public void OnShellRestarted()
    {
        if (!_docked) return;
        ApplyDockedGeometry();
        BringWindowToTop();
        DispatcherTimer.RunOnce(() => { if (_docked) ApplyDockedGeometry(); }, TimeSpan.FromSeconds(2));
    }

    // A one-shot timer: ~500ms after the last display/work-area message it re-derives the docked geometry iff
    // the live OS signature changed, then stops. Re-applying only on a real change keeps it loop-safe — the
    // signature excludes the horizontal work area our own reservation moves.
    private DispatcherTimer CreateDisplayDebounce()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (_docked && CurrentDockGeomSig() is { } sig && sig != _dockGeomSig)
            {
                ApplyDockedGeometry();
                BringWindowToTop();
                // Re-apply after this layout pass settles — the same guard ToggleDockedCollapsed uses. On a
                // DPI change Avalonia updates the window's RenderScaling on its own schedule, which may still
                // be lagging when this fires; the posted re-derive runs after the queue drains (RenderScaling
                // settled), so the final height lands correctly instead of needing a manual collapse/expand.
                Dispatcher.UIThread.Post(() => { if (_docked) ApplyDockedGeometry(); }, DispatcherPriority.Loaded);
            }
        };
        return t;
    }

    // The docked monitor's geometry as a compact signature, read LIVE from the OS (bypassing Avalonia's cached
    // Screens). Keyed on a point at the centre of the currently-docked monitor. Null only when no monitor point
    // is resolvable yet; on the macOS stub (no OS read) it falls back to Avalonia's screen signature.
    private string? CurrentDockGeomSig()
    {
        if (HostWindow is not { Screens: { } screens } w) return null;
        double renderScale = w.RenderScaling <= 0 ? 1.0 : w.RenderScaling;
        var anchor = _dockScreenBounds ?? DockedScreen(screens).Bounds;
        var os = HostWindow.TryGetPlatformHandle() is { } h
            ? PlatformServices.WindowChrome.GetMonitorGeometryAt(anchor.X + anchor.Width / 2, anchor.Y + anchor.Height / 2)
            : null;
        if (os is { } g)
            return GeomSig(new PixelRect(g.BoundsX, g.BoundsY, g.BoundsWidth, g.BoundsHeight),
                g.WorkY, g.WorkHeight, g.Scale <= 0 ? 1.0 : g.Scale, renderScale);
        // No OS read (macOS stub): fall back to Avalonia's screen, in the SAME GeomSig format ApplyDockedGeometry
        // records — otherwise the watchdog would see a permanent mismatch and re-apply every tick.
        var s = DockedScreen(screens);
        return GeomSig(s.Bounds, s.WorkingArea.Y, s.WorkingArea.Height, s.Scaling <= 0 ? 1.0 : s.Scaling, renderScale);
    }

    // Bounds + the *vertical* work-area extent (Y/Height) + both scales (the OS's GetDpiForMonitor value and
    // the window's RenderScaling), as a string. Excludes the work area's X/Width on purpose: a left/right
    // reservation (ours, or a side taskbar) moves only those, and folding them in would make the watchdog
    // re-reserve on its own change — a loop. The vertical extent and the two scales are never touched by a
    // left/right reserve, so keying on them catches every real display/DPI change and nothing else.
    private static string GeomSig(PixelRect b, int workY, int workHeight, double osScale, double renderScale)
        => $"{b.X},{b.Y},{b.Width},{b.Height}/{workY},{workHeight}@{osScale}~{renderScale}";

    private void ReserveDockedColumn(PixelRect b, int physWidth)
    {
        if (HostWindow?.TryGetPlatformHandle() is not { } h) return;
        var edge = _dockSide == HAnchor.Left ? ReservedEdge.Left : ReservedEdge.Right;
        PlatformServices.EdgeReservation.Reserve(h.Handle, edge, physWidth, b.X, b.Y, b.Width, b.Height);
    }

    // Resolves the monitor to dock to by its remembered physical bounds; self-heals to primary if that
    // monitor is gone.
    private Screen DockedScreen(Screens screens)
    {
        if (_dockScreenBounds is { } bounds)
        {
            foreach (var s in screens.All)
                if (s.Bounds == bounds) return s;
            _dockScreenBounds = null;   // vanished — fall back to primary
        }
        return screens.Primary ?? screens.All[0];
    }

    // ── Painting (collapsed strip; the expanded panel reuses the main Draw path) ──
    // The collapsed docked column: a full-height flush background with the dense strip's status-count art at
    // the top, then one tile per session in the space below (DrawDockTiles).
    private double DrawDockedStrip(DrawingContext? ctx, double width)
    {
        double h = ctx != null ? Bounds.Height : _denseCtl.StripHeightDip();
        if (ctx != null)
        {
            var pr = new Rect(0.5, 0.5, width - 1, h - 1);
            if (_attentionFlash) { OverlayDraw.Panel(ctx, pr, BgBrush, null, 0); DrawChaseBorder(ctx, pr, ChaseColor); }
            else OverlayDraw.Panel(ctx, pr, BgBrush, BorderPen, 0);
            _denseCtl.PaintStrip(ctx, width);
            DrawDockTiles(ctx, width, h);
            DrawDockToggleHandle(ctx, width, h, expanded: false);
            DrawInstanceBorder(ctx, width, h);
        }
        return h;
    }

    // ── Session tiles (collapsed column) ─────────────────────────────────────────
    // The collapsed column is full height but only its top holds the status counts, so the rest shows one
    // tile per session: a rounded square ringed in the session's status colour, carrying a two-letter
    // monogram (SessionInitials). Tiles keep the panel's order and never re-sort on a status change. Sessions
    // that need you take a status-coloured wash and wear a corner badge (↩ done, ? input, ! api error). This is how a collapsed column surfaces attention:
    // TriggerAttention no longer expands it, since that re-reserves the edge and reflows every maximised
    // window. The wash breathes while the chase border runs (its timer drives the repaints) and holds steady
    // afterwards, so it needs no timer of its own. Click focuses the session, and hovering names it.
    // When there are more sessions than fit, the last slot becomes a "+N" tile that expands the column. It
    // takes the wash of any hidden session that needs you.
    private const double DockTileSize = 36, DockTilePitch = 44, DockTileRadius = 9;
    private const double DockToggleR = 16, DockToggleBottomPad = 12;

    // Captured at paint for hit-testing and the tooltip. Session is null for the "+N" overflow tile, and
    // Hidden is how many sessions it stands for.
    private readonly List<(Rect Rect, ClaudeSession? Session, int Hidden)> _dockTiles = [];
    private int _hoveredDockTile = -1;

    // Display name → monogram, so the paint path doesn't rebuild the same short strings every frame.
    private readonly Dictionary<string, string> _dockInitials = new(StringComparer.Ordinal);

    // The expanded panel's order (interactive sessions, then background ones, each by name), not by status.
    // A tile only moves when a session starts or ends, never because its status changed, so you can learn
    // where each project sits.
    private List<ClaudeSession> DockTileOrder() => _countedSessions
        .OrderBy(s => s.IsBackground)
        .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
        .ToList();

    private static bool NeedsYou(ClaudeSession s) =>
        s.Status is SessionStatus.NeedsAttention or SessionStatus.AwaitingInput or SessionStatus.ApiError;

    private static Color StatusColorOf(ClaudeSession s) => s.Status switch
    {
        SessionStatus.Running        => RunningColor,
        SessionStatus.NeedsAttention => AttentionColor,
        SessionStatus.AwaitingInput  => AwaitingColor,
        SessionStatus.ApiError       => ApiErrorColor,
        _                            => IdleColor,
    };

    private void DrawDockTiles(DrawingContext ctx, double width, double h)
    {
        _dockTiles.Clear();

        // Between the status counts (plus a hairline separator) and the expand handle at the bottom. The counts
        // only list statuses that have sessions, so the tiles start below room for all of them. Otherwise
        // every tile would shift whenever a status appeared or cleared.
        double top = _denseCtl.MaxStripHeightDip() + 10;
        double bottom = h - 2 * DockToggleR - DockToggleBottomPad - 12;
        int capacity = (int)Math.Floor((bottom - top) / DockTilePitch);
        if (capacity <= 0 || _countedSessions.Count == 0) return;

        ctx.DrawLine(BorderPen, new Point(10, top - 5), new Point(width - 10, top - 5));

        var ordered = DockTileOrder();
        int shown = ordered.Count <= capacity ? ordered.Count : capacity - 1;

        double cx = width / 2;
        double y = top;
        double pulse = _attentionFlash ? Pulse.Intensity() : 0.5;
        for (int i = 0; i < shown; i++, y += DockTilePitch)
        {
            var s = ordered[i];
            var rect = new Rect(cx - DockTileSize / 2, y, DockTileSize, DockTileSize);
            _dockTiles.Add((rect, s, 0));
            DrawDockTile(ctx, rect, s, hovered: _hoveredDockTile == _dockTiles.Count - 1, pulse);
        }

        if (shown < ordered.Count)
        {
            int hidden = ordered.Count - shown;
            var rect = new Rect(cx - DockTileSize / 2, y, DockTileSize, DockTileSize);
            _dockTiles.Add((rect, null, hidden));
            bool hovered = _hoveredDockTile == _dockTiles.Count - 1;

            // With a fixed order, a session that needs you can sit past the cut. The "+N" tile then takes its
            // wash and ring, so the attention is never hidden.
            var waiting = ordered.Skip(shown).FirstOrDefault(NeedsYou);
            OverlayDraw.Panel(ctx, rect, BgFillBrush, null, DockTileRadius);
            if (waiting is not null)
                OverlayDraw.Panel(ctx, rect, OverlayDraw.Brush(StatusColorOf(waiting), 0.15 + 0.25 * pulse), null, DockTileRadius);
            if (hovered) OverlayDraw.Panel(ctx, rect, RowHoverBrush, null, DockTileRadius);
            OverlayDraw.Panel(ctx, rect, null,
                waiting is null ? BorderPen : OverlayDraw.Pen(OverlayDraw.Brush(StatusColorOf(waiting)), 2), DockTileRadius);
            var more = OverlayDraw.Text($"+{hidden}", 12, waiting is null ? MutedBrush : FgBrush, FontWeight.Bold);
            OverlayDraw.TextLeftMid(ctx, more, rect.Center.X - more.Width / 2, rect.Center.Y);
        }
    }

    private void DrawDockTile(DrawingContext ctx, Rect rect, ClaudeSession s, bool hovered, double pulse)
    {
        var color = StatusColorOf(s);
        bool needsYou = NeedsYou(s);

        OverlayDraw.Panel(ctx, rect, BgFillBrush, null, DockTileRadius);
        if (needsYou) OverlayDraw.Panel(ctx, rect, OverlayDraw.Brush(color, 0.15 + 0.25 * pulse), null, DockTileRadius);
        if (hovered) OverlayDraw.Panel(ctx, rect, RowHoverBrush, null, DockTileRadius);
        // Only a session that needs you should pull the eye. Running is the normal, nothing-to-do state, so
        // its ring is a quiet green. Idle recedes further: a barely-there ring and dimmed initials.
        bool idle = s.Status == SessionStatus.Idle;
        var ring = needsYou                         ? OverlayDraw.Pen(OverlayDraw.Brush(color), 2)
                 : s.Status == SessionStatus.Running ? OverlayDraw.Pen(OverlayDraw.Brush(color, 0.6), 1.25)
                 :                                     OverlayDraw.Pen(OverlayDraw.Brush(color, 0.2), 1);
        OverlayDraw.Panel(ctx, rect, null, ring, DockTileRadius);

        string name = s.DisplayName ?? "";
        if (!_dockInitials.TryGetValue(name, out var initials))
            _dockInitials[name] = initials = SessionInitials.For(name);
        var label = OverlayDraw.Text(initials, 12,
            idle ? OverlayDraw.Brush(Palette.Muted, 0.55) : FgBrush, FontWeight.Bold);
        OverlayDraw.TextLeftMid(ctx, label, rect.Center.X - label.Width / 2, rect.Center.Y);

        string? badge = s.Status switch
        {
            SessionStatus.NeedsAttention => "↩",
            SessionStatus.AwaitingInput  => "?",
            SessionStatus.ApiError       => "!",
            _                            => null,
        };
        if (badge is null) return;
        const double br = 7;
        var c = new Point(rect.Right - 2, rect.Top + 2);
        var colorBrush = OverlayDraw.Brush(color);
        ctx.DrawEllipse(BgFillBrush, OverlayDraw.Pen(colorBrush, 1.5), c, br, br);
        var glyph = OverlayDraw.Text(badge, 9, colorBrush, FontWeight.Bold);
        OverlayDraw.TextLeftMid(ctx, glyph, c.X - glyph.Width / 2, c.Y);
    }

    private int HitTestDockTile(Point p)
    {
        for (int i = 0; i < _dockTiles.Count; i++)
            if (_dockTiles[i].Rect.Contains(p)) return i;
        return -1;
    }

    // Names the hovered tile's session and its status, opening toward the screen rather than off its edge.
    private void ShowDockTileTooltip(int index)
    {
        if (index < 0 || index >= _dockTiles.Count) return;
        var (rect, s, hidden) = _dockTiles[index];
        var lines = new List<OverlayTooltip.Line>();
        if (s is null)
        {
            lines.Add(new($"{hidden} more session{(hidden == 1 ? "" : "s")}", OverlayTooltip.FgColor, true));
            // The sessions behind "+N" are the tail of the order the tiles are painted in.
            var order = DockTileOrder();
            foreach (var w in order.Skip(order.Count - hidden).Where(NeedsYou))
                lines.Add(new($"{w.DisplayName}: needs you", StatusColorOf(w), false));
            lines.Add(new("Click to expand", OverlayTooltip.MutedColor, false));
        }
        else
        {
            string status = s.Status switch
            {
                SessionStatus.Running        => "running",
                SessionStatus.NeedsAttention => "done, your turn",
                SessionStatus.AwaitingInput  => "waiting on your input",
                SessionStatus.ApiError       => s.ApiFailure is { Status: > 0 } f ? $"api error {f.Status}" : "api error",
                _                            => "idle",
            };
            lines.Add(new(s.DisplayName ?? "", OverlayTooltip.FgColor, true));
            lines.Add(new(status, s.Status == SessionStatus.Idle ? OverlayTooltip.MutedColor : StatusColorOf(s), false));
            lines.Add(new("Click to focus", OverlayTooltip.MutedColor, false));
        }

        if (_dockSide == HAnchor.Left)
            Tooltip().ShowLines(lines, ToScreen(Bounds.Width + 6, rect.Top));
        else
            Tooltip().ShowLines(lines, ToScreen(0, rect.Top), placeLeft: true);
    }

    // The bottom toggle handle — a round button centred at the bottom of the column, above the taskbar. It
    // reads like a web-app nav's collapse/expand toggle: the chevron points toward the docked edge to collapse
    // (when expanded), or into the screen to expand (when collapsed). Centred (not edge-hugging) because a
    // window can't paint past its own border, so a clipped half-circle looked cut off; centring also gives the
    // collapsed strip a big, obvious click target. Drawn in both states from DrawDockedStrip / the Draw path.
    internal void DrawDockToggleHandle(DrawingContext ctx, double width, double h, bool expanded)
    {
        const double r = DockToggleR;
        double cx = width / 2;
        double cy = h - r - DockToggleBottomPad;
        _dockToggleRect = new Rect(cx - r - 4, cy - r - 4, 2 * r + 8, 2 * r + 8); // a little padding for easy clicking

        ctx.DrawEllipse(BgFillBrush, BorderPen, new Point(cx, cy), r, r);
        if (_hoveredDockToggle) ctx.DrawEllipse(RowHoverBrush, null, new Point(cx, cy), r, r);

        bool rightDock = _dockSide != HAnchor.Left;
        // expanded → collapse (toward the docked edge); collapsed → expand (into the screen).
        string glyph = expanded
            ? (rightDock ? "›" : "‹")
            : (rightDock ? "‹" : "›");
        var chev = OverlayDraw.Text(glyph, 18, _hoveredDockToggle ? FgBrush : MutedBrush, FontWeight.Bold);
        OverlayDraw.TextLeftMid(ctx, chev, cx - chev.Width / 2, cy);
    }
}
