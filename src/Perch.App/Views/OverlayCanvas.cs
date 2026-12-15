using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Perch.Avalonia.Rendering;
using Perch.Avalonia.Theming;
using Perch.Data;
using Perch.Data.Hypertree;

namespace Perch.Avalonia.Views;

/// <summary>
/// The owner-drawn overlay body — the Avalonia port of <c>OverlayForm</c>'s painting, replacing the
/// thin-vertical XAML <c>OverlayView</c>. A single <see cref="Draw"/> routine both measures (returns the
/// content height when given a null context) and paints (when given a real one), so the measured height
/// and painted layout can never drift — the same measure-or-paint discipline the WinForms dashboards use.
///
/// Built up over Phase 4 to full parity with <c>OverlayForm</c>: rounded panel (4.1); header/collapsed
/// bar (4.2); expanded session rows (4.3); sub-agents, teammates, and the collapsible "Autonomous"
/// section (4.4); per-row identity/health glyphs (4.5–4.7); usage, system-metrics, and quick-link strips
/// (4.8–4.10); hit-testing, hover, and dwell tooltips (4.11–4.12); the right-click menu (4.13); the
/// attention chase-border (4.14); the auto-close countdown (4.15); window drag/behaviors (4.16); and the
/// display-toggle gates driven from settings (4.17).
/// </summary>
public sealed partial class OverlayCanvas : Control, IDenseHost
{
    // ── Layout (mirrors OverlayForm's constants) ──────────────────────────────
    private const double FormWidth        = 280;   // the default and minimum floating panel width (DIPs)
    private const double ResizeGripWidth  = 6;      // left-edge hit zone for the drag-to-widen grip (floating)
    private const double HeaderHeight     = 44;
    private const double Corner           = 10;
    private const double HorizPad         = 12;
    private const double IconBoxW         = 16;
    private const double IconBoxH         = 16;
    private const double IconGap          = 6;
    private const double RowHeight        = 46;
    private const double SubRowHeight     = 24;
    private const double SectionRowHeight = 26;
    private const double NewSessionRowHeight = 26; // the "+ New session" launcher row atop the session rows
    private const double SubIndent        = 22;
    private const double BarRowHeight     = 18;
    private const double UsageStripPad    = 14; // padding around the usage bars; the strip's own height is
                                                // UsageStripHeight (bar count varies with scoped windows + orgs)
    private const double UsageHeaderHeight = 15; // the org-name heading above each per-org set of bars
    private const double UsageSetGap       = 6;  // gap below one org's set before the next org's heading
    // Condensed multi-org chips (the collapsed strip): a wrapping grid of tiny per-org tiles.
    private const double ChipMinWidth = 86;  // target minimum chip width; the row divides evenly at/above this
    private const double ChipGap      = 6;   // gap between chips (both axes)
    private const double ChipPadH     = 7;   // chip inner horizontal padding
    private const double ChipPadV     = 5;   // chip inner vertical padding
    private const double ChipNameH    = 13;  // the org-name line inside a chip
    private const double ChipBarH     = 3;   // one mini metric bar's height
    private const double ChipBarGap   = 3;   // gap between mini metric bars
    private const double SysMetricsStripHeight = 50; // system CPU + RAM bars + padding, shown only when expanded
    private const double MetricsBarWidth  = 28; // width reserved for a session row's CPU/RAM mini-bars
    private const double QuickLinksRowHeight = 24; // height of the quick-links icon strip below the usage bars
    private const double BotIconWidth     = 16;
    // The host app icon that stands in for the status dot is drawn at this size, centred on the dot's centre
    // (the plain dot is an 8px circle) — dot-scale so it aligns with the dots and doesn't crowd the row.
    private const double OriginIconSize   = 11;
    private const double RcIconWidth      = 14;
    private const double MailIconWidth    = 16;
    private const double ModeBadgeWidth   = 16;
    private const double WarnIconWidth    = 14;
    private const double ThermoIconWidth  = 12;
    private const double ArtifactIconWidth = 16;
    private const double NoteIconWidth    = 15; // the pinned-note glyph shown on a row that has a note
    private const double PrIconWidth      = 16; // the GitHub pull-request (merge) glyph on a row with a PR
    internal const double PrApprovedTickWidth = 8; // extra room the PR glyph takes for its approval tick
    private const double JiraIconWidth    = 15; // the Jira ticket (tag) glyph on a row whose branch has a key
    private const double MdIconWidth      = 18; // the Markdown glyph on a row whose session produced a .md file
    private const double WorktreeIconWidth = 14; // the tree glyph on a row working in a linked git worktree

    // Font sizes (px ~= the WinForms point sizes).
    private const double NameSize       = 11.5;
    private const double StatusSize     = 10;
    private const double ActivitySize   = 10;
    private const double SubNameSize    = 11;
    private const double SubStatusSize  = 9.5;
    private const double SectionChev    = 9;
    private const double HyperLabelSize = 9;    // the "Hypertree" caption above the branch lines
    private const double HyperRowSize   = 10.5; // a branch line's name
    private const double HyperMetaSize  = 9;    // a branch line's trailing desktop label

    // ── Palette ────────────────────────────────────────────────────────────────
    // Overlay chrome now resolves through the active Theme (Palette.Active) instead of literals: colours are
    // properties reading the theme, brushes/pens alias Palette's cached fills, so one Palette.Apply() swap
    // re-colours the overlay too. The Dev/Replay markers below deliberately stay fixed (they're branding).
    private static Color BgColor => Palette.Active.OverlaySurface.ToColor();
    private static Color FgColor => Palette.Active.TextPrimary.ToColor();
    private static readonly IBrush BgBrush   = Palette.OverlayScrimBrush;       // translucent panel scrim
    private static readonly IPen   BorderPen = new Pen(Palette.BorderBrush, 1);
    // Dev-instance marker: a hot-pink brand so an isolated dev build is unmistakable next to a running
    // installed Perch — a 2px border around the panel plus a "Perch - DEV" header label. Only ever used
    // when AppProfile.IsDev, so a normal build never pays for it.
    private static readonly Color  DevPinkColor   = Color.FromRgb(244, 114, 182);
    private static readonly IBrush DevPinkBrush   = new SolidColorBrush(DevPinkColor);
    private static readonly IPen   DevBorderPen   = new Pen(DevPinkBrush, 2);
    // Replay-instance marker: a light-blue brand + "Perch - Replay" header label so a replay is
    // unmistakable and can't be read as live sessions. Mirrors the dev marker and takes precedence over
    // it (a replay is always a dev `dotnet run` too). Only used when ReplayMode is set.
    private static readonly IBrush ReplayBlueBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248));
    private static readonly IPen   ReplayBorderPen = new Pen(ReplayBlueBrush, 2);

    /// <summary>True when this overlay is driving a replay recording. Swaps the dev/normal branding for
    /// a light-blue "Perch - Replay" header + border so a replay can't be mistaken for live sessions.
    /// Set once by <c>App</c> at startup when <c>perch replay</c> is active.</summary>
    public bool ReplayMode { get; set; }
    // "Jump to next session" landed here: a blue selection wash + left bar that holds then fades, so the
    // hotkey user can see which session they've cycled to. Blue reads as navigation, distinct from the
    // green/orange/yellow status hues.
    private static Color CycleColor => Palette.Active.Accent.ToColor();
    // Secondary/status text — the theme's TextMuted (140,140,160), ~5.8:1 on the overlay bg (the old
    // (110,110,130) was ~3.8:1, under WCAG AA) and identical to the settings surface's muted.
    private static readonly IBrush MutedBrush     = Palette.MutedBrush;
    private static readonly IBrush FgBrush        = Palette.FgBrush;
    private static Color RunningColor   => Palette.Active.StatusRunning.ToColor();
    private static Color AttentionColor => Palette.Active.StatusAttention.ToColor();
    // The attention chase's colour: the theme's attention hue, or the dev pink in a dev build so the chase
    // stands in for (and stays recognisable as) the dev instance border it replaces while it runs.
    private Color ChaseColor => AppProfile.IsDev && !ReplayMode ? DevPinkColor : AttentionColor;
    private static Color AwaitingColor  => Palette.Active.StatusAwaiting.ToColor();
    private static Color IdleColor      => Palette.Active.StatusIdle.ToColor();
    private static Color ApiErrorColor  => Palette.Active.StatusError.ToColor();   // red — a failed run, distinct from the orange "done"
    private static readonly IBrush AttentionBrush = Palette.AttentionBrush;
    private static readonly IBrush AwaitingBrush  = Palette.AwaitingBrush;
    private static readonly IBrush ApiErrorBrush  = Palette.ErrorBrush;
    private static readonly IPen   SepPen         = new Pen(Palette.SeparatorBrush, 1);
    private static Color SubAgentColor  => Palette.Active.SubAgent.ToColor();
    private static readonly IBrush SubAgentBrush  = Palette.SubAgentBrush;
    private static readonly IBrush BackgroundTaskBrush = Palette.BackgroundTaskBrush;
    private static readonly IPen   TreeLinePen    = new Pen(Palette.TreeLineBrush, 1);
    private static readonly IBrush BotBrush       = Palette.TeamGrayBrush;
    private static Color MailColor      => Palette.Active.Teal.ToColor();
    private static readonly IBrush MailBrush      = Palette.TealBrush;
    private static Color RemoteColor    => Palette.Active.Accent.ToColor();
    private static readonly IBrush RemoteBrush    = Palette.AccentBrush;
    private static Color WarnColor      => Palette.Active.StatusWarn.ToColor();
    private static readonly IBrush WarnBrush      = Palette.WarnBrush;
    private static readonly IBrush BgFillBrush    = Palette.OverlaySurfaceBrush;
    private static readonly IBrush BurnBrush      = Palette.BurnBrush;
    private static readonly IBrush GitAddBrush    = new SolidColorBrush(Color.FromRgb(34, 197, 94));
    private static readonly IBrush GitDelBrush    = new SolidColorBrush(Color.FromRgb(239, 68, 68));
    // Pull-request glyph colours, keyed to the PR's state (open green, draft grey, merged purple, closed
    // red) so the row reads the PR's status at a glance. Hover brightens to the lighter variant.
    private static readonly IBrush PrOpenBrush    = new SolidColorBrush(Color.FromRgb(34, 197, 94));
    private static readonly IBrush PrOpenHover    = new SolidColorBrush(Color.FromRgb(74, 222, 128));
    private static readonly IBrush PrDraftBrush   = new SolidColorBrush(Color.FromRgb(148, 163, 184));
    private static readonly IBrush PrDraftHover   = new SolidColorBrush(Color.FromRgb(203, 213, 225));
    // Merged = GitHub purple, Closed = red; the Color is the single source so the PR banner can tint itself
    // to match the glyph exactly (see ShowPrBanner). The review hues below are banner-only: approved green,
    // changes-requested amber, plain review blue.
    private static readonly Color PrMergedColor   = Color.FromRgb(168, 85, 247);
    private static readonly Color PrClosedColor   = Color.FromRgb(239, 68, 68);
    private static readonly Color PrApprovedColor = Color.FromRgb(34, 197, 94);
    private static readonly Color PrChangesColor  = Color.FromRgb(245, 158, 11);
    private static readonly Color PrReviewedColor = Color.FromRgb(96, 165, 250);
    private static readonly IBrush PrMergedBrush  = new SolidColorBrush(PrMergedColor);
    private static readonly IBrush PrMergedHover  = new SolidColorBrush(Color.FromRgb(192, 132, 252));
    private static readonly IBrush PrClosedBrush  = new SolidColorBrush(PrClosedColor);
    private static readonly IBrush PrClosedHover  = new SolidColorBrush(Color.FromRgb(248, 113, 113));
    // Aggregate CI-check dot tucked bottom-right of the PR glyph: green all-passing, red any-failure, blue
    // still-running. The *Color values (a touch brighter) double as the check-line text in the PR tooltip,
    // where they sit on the dark tooltip panel rather than the glyph strip.
    private static readonly Color  PrCheckPassColor    = Color.FromRgb(74, 222, 128);
    private static readonly Color  PrCheckFailColor    = Color.FromRgb(248, 113, 113);
    private static readonly Color  PrCheckPendingColor = Color.FromRgb(96, 165, 250);
    private static readonly IBrush PrCheckPassBrush    = new SolidColorBrush(Color.FromRgb(34, 197, 94));
    private static readonly IBrush PrCheckFailBrush    = new SolidColorBrush(Color.FromRgb(239, 68, 68));
    private static readonly IBrush PrCheckPendingBrush = new SolidColorBrush(Color.FromRgb(59, 130, 246));
    private static readonly IBrush RunningBrush   = Palette.RunningBrush;
    private static readonly IBrush ArtifactBrush  = new SolidColorBrush(Color.FromRgb(251, 191, 36));
    private static readonly IBrush ArtifactHover  = new SolidColorBrush(Color.FromRgb(255, 224, 140));
    // Pinned-note glyph: a sticky-note amber, so a note reads as a deliberate human annotation. The note's
    // text isn't previewed on the row (hover the glyph); this is just the glyph colour.
    private static readonly IBrush NoteBrush      = new SolidColorBrush(Color.FromRgb(244, 193, 79));
    // The Markdown glyph: a rose document mark, marking a session that produced a .md file. The hue is
    // deliberately clear of every other glyph — amber (artifact/note/warn), teal (mail), green (running),
    // red (error), blue (Jira/PR) and purple (sub-agent) — so it never reads as one of them on a shared
    // row. It's clickable (opens the Markdown window) but ambient, so it rests dimmed like a project note
    // and brightens to full rose on hover to signal it's interactive. A fixed literal, following the
    // artifact/note precedent rather than a themed Palette role.
    private static readonly IBrush MarkdownBrush    = new SolidColorBrush(Color.FromRgb(244, 114, 182));
    private static readonly IBrush MarkdownDimBrush = new SolidColorBrush(Color.FromArgb(150, 244, 114, 182));

    private static readonly IBrush ThermoGlassFill = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255));
    private static readonly IPen   ThermoOutline  = new Pen(new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)), 1);
    private static Color MutedColor => Palette.Active.TextMuted.ToColor();
    private static readonly IBrush UpdateBrush   = Palette.BrandBrush;       // perch-logo red-orange — the update badge
    private static readonly IBrush UpdateHover   = Palette.BrandHoverBrush;  // brightened while hovered
    private static Color SepColor          => Palette.Active.Separator.ToColor();
    private static readonly IBrush RowHoverBrush = Palette.OverlayRowHoverBrush;
    private static Color UsageTrackColor   => Palette.Active.Track.ToColor();
    private static Color ExpectedMarkColor => Palette.Active.ExpectedMark.ToColor();

    // Brand mark (the app icon), loaded once.
    private static readonly Bitmap? Brand = LoadBrand();

    // Owns dense mode (the slim edge strip that expands on hover) and its geometry/painting.
    private readonly DenseController _denseCtl;

    // The persisted initial floating placement (from the "Set initial placements…" editor), or null to
    // use the computed default top-right. Consumed by PlaceAtInitialFloating at window open; the dense
    // equivalent is seeded into the controller. See SetInitialPlacements.
    private OverlayPlacement? _floatingPlacement;

    // Where the floating window *currently* lives, remembered corner-relative (nearest corner + DIP edge
    // distances) so a display change can restore the same distance from the borders instead of leaving it
    // stranded. Unlike _floatingPlacement (the persisted editor value) this tracks reality — it's re-captured
    // after the initial placement and after every manual drag, so a dragged spot is honoured too. Runtime-only
    // by design: a drag is never written to AppSettings (the editor stays the on-disk source of truth). Screen
    // changes MUST NOT write here — restoring reads it, and a clamp-to-a-shrunken-screen would poison it.
    private OverlayPlacement? _effectiveFloating;

    // The last spot we placed the floating window at *ourselves*. The window's PositionChanged fires for
    // both our programmatic moves and the user's drags; a report equal to this is our own move and must be
    // ignored (else a screen-change re-heal or clamp would be recaptured as if the user had dragged there).
    // Anything else is a genuine drag — that's what refreshes _effectiveFloating. Null until first placed,
    // so a stray pre-placement move can't be mistaken for a drag. See OnWindowPositionChanged.
    private PixelPoint? _lastPlacedFloatingPos;

    // Overlay widths in DIPs. Two layers per presentation, mirroring how position works (_floatingPlacement vs
    // _effectiveFloating): the *configured* width is the persisted, editor-owned value (the placement editor is
    // the on-disk source of truth); the *runtime* width is what the panel is currently at, which a live resize
    // grip drags ephemerally (never written to disk). Reset restores the runtime to the configured (or factory)
    // width. Never below FormWidth — the classic layout is the floor. Every window-sizing site reads the Current*
    // property, so widening reflows the whole panel (the draw/hit-test pipeline is already width-parameterised).
    private double _floatingWidthDip = FormWidth;          // runtime floating width
    private double _configuredFloatingWidth = FormWidth;   // persisted floating width (editor value, or FormWidth)
    private double _dockedWidthDip = FormWidth;            // runtime docked (expanded) width
    private double _configuredDockedWidth = FormWidth;     // persisted docked width (editor value, or FormWidth)
    private double CurrentFloatingWidth => Math.Max(FormWidth, _floatingWidthDip);
    private double DockExpandedWidth => Math.Max(FormWidth, _dockedWidthDip);

    public OverlayCanvas()
    {
        // The brand mark and quick-link icons are 256px sources drawn at ~16–18px; the default sampler
        // aliases them badly. HighQuality makes Skia mipmap the downscale so they stay crisp at any DPI.
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        _denseCtl = new DenseController(this, RunningColor, AwaitingColor, AttentionColor, ApiErrorColor, IdleColor);
    }

    // Whether the full session body is currently on screen: the floating expand state, or — in dense
    // mode — whether the hover popup is open. Everything panel-related keys off this, not raw _expanded.
    private bool ShowFullPanel => _docked ? !_dockCollapsed : (_denseCtl.IsDense ? _denseCtl.IsOpen : _expanded);

    // ── Dense mode: public surface for the app (tray / hotkey / screen changes) ──
    public bool IsDense => _denseCtl.IsDense;

    // Toggling between the slim strip and the full panel is a deliberate user action and a natural moment
    // to self-correct: re-snap the floating window onto a live screen (dense docks itself) and re-assert
    // topmost, in case a display change (e.g. undocking) left it stranded or buried.
    public void ToggleDense()
    {
        // In Docked mode this expand/collapse gesture applies to the reserved column, not the float-over
        // strip: the dense hotkey (and the header/tray affordances that call this) collapse/expand the docked
        // column, same as the dedicated docked hotkey. Dense proper is a Floating-mode affordance.
        if (_docked) { ToggleDockedCollapsed(); return; }
        // In dense mode, if the list preview has popped open (e.g. a session needs attention surfaced it),
        // the hotkey dismisses that preview back to the slim strip rather than leaving dense mode. A second
        // press then exits dense as usual. (The header's side-collapse glyph still leaves dense directly.)
        // But not while the pointer is over the popup: there it's open *because* it's being hovered, so
        // collapsing it would only pop straight back open on the next mouse move — fall through to a normal
        // toggle (exit dense) instead.
        if (_denseCtl.IsDense && _denseCtl.IsOpen && !IsPointerOver) { _denseCtl.ClosePreview(); return; }

        _denseCtl.Toggle(); RestoreOrEnsureFloating(); BringWindowToTop();
    }

    // Monitors added/removed, or a resolution/work-area change. Dense self-heals to a live edge
    // (ApplyGeometry); the floating window re-derives its remembered corner-relative spot against the new
    // geometry — this both rescues it after an undock and restores the same distance from the borders when a
    // monitor grows back (a plain clamp would leave it drifted toward the centre). Re-lift topmost too, since
    // a display change can drop even a Topmost window behind others.
    public void OnScreensChanged()
    {
        // Docked owns the whole window geometry (full-height reserved column). This event is only a fast path:
        // when it does fire, re-derive immediately if the live OS geometry differs from what we applied. The
        // reliable backbone is the ~1s geometry watchdog (StartDockWatch), because Avalonia's Screens.Changed
        // proved unreliable — a resolution change didn't raise it at all. Both compare a signature that
        // excludes the horizontal work area, so our own reservation never triggers a re-derive (no loop).
        if (_docked)
        {
            if (CurrentDockGeomSig() is { } sig && sig != _dockGeomSig)
            {
                ApplyDockedGeometry();
                BringWindowToTop();
            }
            return;
        }
        RefreshPanelBudget();
        _denseCtl.OnScreensChanged(); RemeasurePanel(); RestoreOrEnsureFloating(); BringWindowToTop();
    }

    public void DisposeDense() => _denseCtl.Dispose();

    /// <summary>Seeds the user-defined initial placements (from the placement editor) before the window is
    /// shown: the floating one is applied by <see cref="PlaceAtInitialFloating"/> at open, the dense one is
    /// handed to the controller so its first entry docks where the user asked. Null on either keeps that
    /// mode's computed default.</summary>
    public void SetInitialPlacements(OverlayPlacement? floating, OverlayPlacement? dense, OverlayPlacement? docked)
    {
        _floatingPlacement = floating;
        _denseCtl.SeedPlacement(dense);
        SeedDockedPlacement(docked);
    }

    /// <summary>Seeds the floating panel's configured (persisted) width from AppSettings.FloatingWidthDip and
    /// resets the runtime width to match. Null — or any value at/below the default — keeps the built-in
    /// <see cref="FormWidth"/>. Called at startup and whenever the placement editor commits a new width. Safe
    /// before the window is shown (just records it) or after (re-fits the floating window live).</summary>
    public void SetFloatingWidth(double? dip)
    {
        double w = NormalizeWidth(dip);
        _configuredFloatingWidth = w;
        _floatingWidthDip = w;
        if (HostWindow is not null && !_denseCtl.IsDense && !_docked) SizeFloatingToContent();
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>Seeds the docked column's configured (persisted) expanded width from AppSettings.DockedWidthDip
    /// and resets the runtime width to match. Null / at-or-below the default keeps <see cref="FormWidth"/>.
    /// Re-reserves the column live when currently docked.</summary>
    public void SetDockedWidth(double? dip)
    {
        double w = NormalizeWidth(dip);
        _configuredDockedWidth = w;
        _dockedWidthDip = w;
        if (_docked) { ApplyDockedGeometry(); InvalidateMeasure(); InvalidateVisual(); }
    }

    private static double NormalizeWidth(double? dip) => dip is { } d && d > FormWidth ? d : FormWidth;

    // Whether the active presentation has a resettable width (the runtime differs from factory, or a custom
    // width is configured) — gates the header menu's "Reset size" entry.
    private bool CanResetWidth =>
        _docked
            ? Math.Abs(DockExpandedWidth - FormWidth) > 0.5 || Math.Abs(_configuredDockedWidth - FormWidth) > 0.5
            : Math.Abs(CurrentFloatingWidth - FormWidth) > 0.5 || Math.Abs(_configuredFloatingWidth - FormWidth) > 0.5;

    // The active presentation's configured width, and whether it differs from the factory default (i.e. whether
    // a "reset to initial vs default" choice is meaningful — if they're equal the menu offers one plain reset).
    private double ActiveConfiguredWidth => _docked ? _configuredDockedWidth : _configuredFloatingWidth;
    private bool ConfiguredDiffersFromDefault => Math.Abs(ActiveConfiguredWidth - FormWidth) > 0.5;

    /// <summary>Resets the active presentation's runtime width to the configured width (<paramref name="toFactory"/>
    /// false) or the built-in default (true), discarding any live-drag resize. Persists nothing — the configured
    /// width on disk is untouched.</summary>
    public void ResetOverlayWidth(bool toFactory)
    {
        if (_docked)
        {
            _dockedWidthDip = toFactory ? FormWidth : _configuredDockedWidth;
            ApplyDockedGeometry();
        }
        else
        {
            _floatingWidthDip = toFactory ? FormWidth : _configuredFloatingWidth;
            if (HostWindow is not null && !_denseCtl.IsDense) SizeFloatingToContent();
        }
        InvalidateMeasure();
        InvalidateVisual();
    }

    // The widest a panel may grow on its current monitor: the work-area width less the default side margins, so
    // a maximised grow can't push it off-screen. Falls back to a generous constant when the screen can't resolve.
    private double MaxFloatingWidthDip(Window w)
    {
        try
        {
            if (w.Screens?.ScreenFromWindow(w) is { } s)
            {
                double scale = s.Scaling <= 0 ? 1.0 : s.Scaling;
                // WorkingArea is screen space (physical px on Windows, points on macOS); back to DIP via the factor.
                return Math.Max(FormWidth, s.WorkingArea.Width / ScreenSpacePerDip(scale) - 2 * FloatRightMargin);
            }
        }
        catch { /* best-effort — fall through to the constant cap */ }
        return 2000;
    }

    /// <summary>Adopts new placements from the editor and applies them to the running overlay: the floating
    /// one re-positions the window now (when floating), the dense one moves the strip now (when dense) and
    /// otherwise takes effect on the next dense entry. Null on either resets that mode to its default.</summary>
    public void ApplyPlacementsLive(OverlayPlacement? floating, OverlayPlacement? dense, OverlayPlacement? docked)
    {
        _floatingPlacement = floating;
        _denseCtl.ApplyPlacement(dense);
        ApplyDockedPlacementLive(docked);
        if (!_denseCtl.IsDense && !_docked) PlaceAtInitialFloating();
    }

    // ── IDenseHost (geometry lives on the window) ──
    // The owning window, set by LiveOverlayWindow. VisualRoot resolves to an internal TopLevelHost (not
    // the Window), so we can't reach Position / Screens / BeginMoveDrag through it — hold a direct ref.
    internal Window? OwnerWindow { get; set; }
    private Window? HostWindow => OwnerWindow;

    Screens? IDenseHost.Screens => HostWindow?.Screens;

    PixelPoint IDenseHost.WindowPosition
    {
        get => HostWindow?.Position ?? default;
        set { if (HostWindow is { } w) w.Position = value; }
    }

    double IDenseHost.WindowScaling => HostWindow?.RenderScaling ?? 1.0;

    void IDenseHost.PlaceWindow(PixelPoint position, double dipWidth, double dipHeight)
    {
        if (HostWindow is not { } w) return;
        w.SizeToContent = SizeToContent.Manual;
        w.Width = dipWidth;
        w.Height = dipHeight;
        w.Position = position;
    }

    void IDenseHost.RestoreFloating(PixelPoint position)
    {
        if (HostWindow is not { } w) return;
        SizeFloatingToContent(); // back to floating: size the window to content by hand (dense left it Manual)
        SetFloatingPosition(w, position);
        RestoreOrEnsureFloating(); // prefer the remembered corner-relative spot; the raw position may be on a since-removed monitor
    }

    double IDenseHost.FullPanelWidthDip => CurrentFloatingWidth;
    double IDenseHost.FullPanelHeightDip => FullPanelHeight();
    // The dense strip's status dots must agree with the header pills, so it gets the same non-daemon view.
    IReadOnlyList<ClaudeSession> IDenseHost.Sessions => _countedSessions;
    Bitmap? IDenseHost.Icon => Brand;
    void IDenseHost.RelayoutWindow() => RelayoutWindow();
    void IDenseHost.UpdateTickTimer() => UpdateTickTimer();
    void IDenseHost.ClearRowHover() => _hoveredRow = -1;
    void IDenseHost.HideTooltips() { _dwellTimer?.Stop(); _tooltip?.HideTip(); _tipKind = TipKind.None; _tipRow = -1; }
    void IDenseHost.Invalidate() { InvalidateMeasure(); InvalidateVisual(); }

    // Owns the window's size/position. Floating auto-sizes to content at a fixed 280 width; in dense mode
    // the controller docks the strip/popup to its remembered edge and Y. Mirrors OverlayForm.RelayoutWindow.
    private void RelayoutWindow()
    {
        if (HostWindow is not { } w) return;
        RefreshPanelBudget();
        if (_denseCtl.IsDense) _denseCtl.ApplyGeometry();
        else SizeFloatingToContent();
        InvalidateMeasure();
        InvalidateVisual();
    }

    // The floating window's default auto-placement: this far below the work-area top (below any top-docked
    // bar) and this far in from the right edge. DIPs; scaled per screen. Mirrors LiveOverlayWindow's open.
    private const int FloatTopGap = 32;
    private const int FloatRightMargin = 16;

    // The floating window's intended physical footprint at a given scale, measured from content rather than
    // read off the live window. Right after leaving dense mode the window is still at its dense size
    // (SizeToContent.Height hasn't re-run yet), so w.Width/w.Height are stale; the corner-relative restore
    // needs the real floating size or a bottom/right-anchored spot recomputes against the wrong height and
    // jumps — the "toggle to dense and back reverts the position" bug on small screens. FormWidth is fixed;
    // the height is the measure pass's content height (honours the current collapsed/expanded state).
    private (int W, int H) FloatingPhysicalSize(double scale)
    {
        double f = ScreenSpacePerDip(scale);
        return (Math.Max(1, (int)(CurrentFloatingWidth * f)), Math.Max(1, (int)(Draw(null, CurrentFloatingWidth) * f)));
    }

    // DIP → screen-coordinate-space factor. Avalonia reports Window.Position and Screen.Bounds/WorkingArea in
    // *physical pixels* on Windows but in *logical points* (== DIPs) on macOS, while a Window's Width/Height are
    // always DIPs. All our placement/clamp math positions a DIP-sized window inside a screen-space rectangle, so
    // it must convert the window size into whatever unit that rectangle uses: multiply by the DPI scale on
    // Windows, but by 1.0 on macOS (points already are DIPs). Getting this wrong mixed points and pixels and
    // yanked the floating panel sideways on the first header toggle once RenderScaling settled to 2 — the
    // clamp bound came out as (workAreaWidthInPoints - windowWidthInPixels). See docs / the geom trace.
    private static double ScreenSpacePerDip(double scale) => OperatingSystem.IsMacOS() ? 1.0 : scale;

    // Every programmatic floating move routes through here so OnWindowPositionChanged can tell our own moves
    // from a user drag. (Dense geometry is exempt — dense moves are ignored wholesale while IsDense.)
    private void SetFloatingPosition(Window w, PixelPoint pos)
    {
        _lastPlacedFloatingPos = pos;
        w.Position = pos;
    }

    /// <summary>The owning window moved. Distinguishes a user drag (which we remember, corner-relative, in
    /// <see cref="_effectiveFloating"/>) from our own programmatic placement (ignored). The manual header drag
    /// sets <c>Position</c> as the pointer moves, so each drag step is reported through this event and the
    /// remembered spot stays current.</summary>
    internal void OnWindowPositionChanged()
    {
        if (_denseCtl.IsDense || _docked) return;              // dense/docked own their geometry
        if (_lastPlacedFloatingPos is not { } placed) return;   // not placed yet — nothing to compare against
        if (HostWindow is not { } w) return;
        if (placed == w.Position) return;                       // our own programmatic move, not a user drag
        CaptureFloatingPlacement();                             // a real drag — remember it corner-relative
    }

    // Screen-space top-left that puts the floating window at the top-right of the given screen's work area.
    // physWidth is already in screen space; the margins are DIP so convert them the same way (see ScreenSpacePerDip).
    private static PixelPoint DefaultFloatingPosition(Screen screen, int physWidth)
    {
        var wa = screen.WorkingArea;
        double f = ScreenSpacePerDip(screen.Scaling);
        return new PixelPoint(
            wa.X + wa.Width - physWidth - (int)(FloatRightMargin * f),
            wa.Y + (int)(FloatTopGap * f));
    }

    /// <summary>Places the owning floating window at the user-defined initial placement if one is set
    /// (resolved against its saved monitor, self-healing to primary if that monitor is gone), otherwise at
    /// the default top-right float. Called once from <c>LiveOverlayWindow.OnOpened</c>.</summary>
    public void PlaceAtInitialFloating()
    {
        if (_floatingPlacement is not { } p || !TryPlaceFloating(p)) PlaceAtDefaultFloating();
        // Lock the window to the (possibly widened) content width now — the XAML opens it at the default width
        // with only height auto-fitting, so a seeded FloatingWidthDip wouldn't otherwise apply until the first
        // content relayout. Positioning above already used CurrentFloatingWidth, so this keeps the right edge put.
        SizeFloatingToContent();
        CaptureFloatingPlacement(); // seed the runtime memory (even the default) so screen changes can restore it
    }

    // Positions the floating window from a persisted placement. Returns false (so the caller falls back to
    // the default) only when there's no window/screen to place onto — a vanished saved monitor self-heals
    // to the primary rather than failing.
    private bool TryPlaceFloating(OverlayPlacement p)
    {
        if (HostWindow is not { Screens: { } screens } w) return false;
        var screen = ResolveScreen(screens, p)
                     ?? screens.Primary ?? (screens.All.Count > 0 ? screens.All[0] : null);
        if (screen is null) return false;

        var wa = screen.WorkingArea;
        double scale = screen.Scaling;
        var (physW, physH) = FloatingPhysicalSize(scale);
        var (x, y) = PlacementMath.ToPosition(p, wa.X, wa.Y, wa.Width, wa.Height, ScreenSpacePerDip(scale), physW, physH);
        SetFloatingPosition(w, new PixelPoint(x, y));
        return true;
    }

    // Finds the screen matching a placement's saved physical bounds; null if it names no monitor or that
    // monitor is no longer connected (the caller then falls back to primary).
    private static Screen? ResolveScreen(Screens screens, OverlayPlacement p)
    {
        if (p.MonitorX is { } mx && p.MonitorY is { } my && p.MonitorW is { } mw && p.MonitorH is { } mh)
        {
            var bounds = new PixelRect(mx, my, mw, mh);
            foreach (var s in screens.All)
                if (s.Bounds == bounds) return s;
        }
        return null;
    }

    // ── Placement-editor support ────────────────────────────────────────────────
    // The real DIP size of each presentation's mock, so the editor's test window matches what will
    // actually appear (and thus its corner offsets mean the same thing when applied).
    // The built-in default / minimum overlay width (DIPs) — the floor the placement editor and resize grips
    // clamp to. Exposed so the editor (which lives in a different assembly namespace) can normalise widths.
    public static double MinOverlayWidthDip => FormWidth;

    public (double W, double H) FloatingMockSizeDip() => (Math.Max(FormWidth, _configuredFloatingWidth), FullPanelHeight());
    public (double W, double H) DenseMockSizeDip() => _denseCtl.StripSizeDip();

    // The built-in default placements, expressed as OverlayPlacements so "Reset to defaults" in the editor
    // can move the mock to exactly where each mode lands with no saved placement. Kept next to the concrete
    // defaults they mirror (DefaultFloatingPosition / DenseController's top-gap default).
    public static OverlayPlacement DefaultFloatingPlacement() =>
        new() { HAnchor = HAnchor.Right, VAnchor = VAnchor.Top, OffsetX = FloatRightMargin, OffsetY = FloatTopGap };
    public OverlayPlacement DefaultDensePlacement() => DenseController.DefaultPlacement();

    /// <summary>Places the owning floating window at its default top-right float on the primary screen.
    /// The fallback when no initial placement is set or the window's monitor has vanished.</summary>
    public void PlaceAtDefaultFloating()
    {
        if (HostWindow is not { Screens: { } screens } w) return;
        var home = screens.Primary ?? (screens.All.Count > 0 ? screens.All[0] : null);
        if (home is null) return;
        SetFloatingPosition(w, DefaultFloatingPosition(home, (int)(w.Width * ScreenSpacePerDip(home.Scaling))));
    }

    // Guarantees the floating window sits on a currently-connected screen. Its position is otherwise only
    // computed at open and when leaving dense mode, so unplugging the monitor it lived on — e.g. undocking a
    // laptop — can strand it off every screen, out of reach. If it still overlaps a live screen we clamp it
    // fully into that screen's work area; if it overlaps none (its monitor is gone) we re-snap to the primary
    // screen's default float. No-op in dense mode, which docks itself. Best-effort; swallows layout hiccups.
    private void EnsureFloatingOnScreen()
    {
        if (_denseCtl.IsDense || _docked) return;
        if (HostWindow is not { Screens: { } screens } w) return;

        try
        {
            double scale = w.RenderScaling <= 0 ? 1.0 : w.RenderScaling;
            var (physW, physH) = FloatingPhysicalSize(scale);
            var rect = new PixelRect(w.Position, new PixelSize(physW, physH));

            // The screen the window overlaps most; none → its monitor was disconnected.
            Screen? best = null;
            long bestArea = 0;
            foreach (var s in screens.All)
            {
                var i = s.Bounds.Intersect(rect);
                long area = (long)i.Width * i.Height;
                if (area > bestArea) { bestArea = area; best = s; }
            }

            if (best is null)
            {
                PlaceAtDefaultFloating();
                return;
            }

            // Still on a live screen — clamp fully inside its work area.
            var wa = best.WorkingArea;
            int x = Math.Clamp(w.Position.X, wa.X, Math.Max(wa.X, wa.X + wa.Width - physW));
            int y = Math.Clamp(w.Position.Y, wa.Y, Math.Max(wa.Y, wa.Y + wa.Height - physH));
            SetFloatingPosition(w, new PixelPoint(x, y));
        }
        catch { /* best-effort re-anchoring; never throw out of a toggle/screen-change */ }
    }

    // Records where the floating window currently sits as a corner-relative placement (nearest corner + DIP
    // edge distances), stamped with the monitor it's on. Called after the initial placement and, via
    // OnWindowPositionChanged, after every user drag — never on a screen-change re-heal, whose clamp-to-fit
    // would otherwise overwrite the real spot. No-op in dense mode (the controller owns geometry there) so a
    // dense session can't clobber the floating memory.
    private void CaptureFloatingPlacement()
    {
        if (_denseCtl.IsDense || _docked) return;
        if (HostWindow is not { Screens: { } screens } w) return;
        try
        {
            double wscale = w.RenderScaling <= 0 ? 1.0 : w.RenderScaling;
            var (physW, physH) = FloatingPhysicalSize(wscale);
            var screen = OverlappedScreen(screens, w.Position, physW, physH);
            if (screen is null) return;

            var wa = screen.WorkingArea;
            double scale = screen.Scaling;
            (physW, physH) = FloatingPhysicalSize(scale);
            var p = PlacementMath.FromPosition(
                w.Position.X, w.Position.Y, wa.X, wa.Y, wa.Width, wa.Height, ScreenSpacePerDip(scale), physW, physH);
            p.MonitorX = screen.Bounds.X; p.MonitorY = screen.Bounds.Y;
            p.MonitorW = screen.Bounds.Width; p.MonitorH = screen.Bounds.Height;
            _effectiveFloating = p;
        }
        catch { /* best-effort; a missed capture just means the next drag/placement re-seeds it */ }
    }

    // Restores the floating window to its remembered corner-relative spot against a live screen's *current*
    // work area, so it keeps the same distance from the borders across resolution/layout changes. Prefers the
    // monitor the placement was captured on (exact bounds), else the monitor the window physically overlaps
    // now (survives a resolution change), else primary. Returns false when there's nothing remembered or no
    // window/screen — the caller then falls back to the plain clamp. Never writes _effectiveFloating.
    private bool RestoreFloatingPlacement()
    {
        if (_effectiveFloating is not { } p) return false;
        if (_denseCtl.IsDense) return true; // dense owns geometry; floating restores when it exits
        if (HostWindow is not { Screens: { } screens } w) return false;

        double wscale = w.RenderScaling <= 0 ? 1.0 : w.RenderScaling;
        var (probeW, probeH) = FloatingPhysicalSize(wscale);
        var screen = ResolveScreen(screens, p)
                     ?? OverlappedScreen(screens, w.Position, probeW, probeH)
                     ?? screens.Primary ?? (screens.All.Count > 0 ? screens.All[0] : null);
        if (screen is null) return false;

        var wa = screen.WorkingArea;
        double scale = screen.Scaling;
        var (physW, physH) = FloatingPhysicalSize(scale);
        var (x, y) = PlacementMath.ToPosition(p, wa.X, wa.Y, wa.Width, wa.Height, ScreenSpacePerDip(scale), physW, physH);
        SetFloatingPosition(w, new PixelPoint(x, y));
        return true;
    }

    // Screen-change / dense-exit re-heal for the floating window: restore its remembered corner-relative spot
    // if we have one, otherwise fall back to the legacy clamp-onto-a-live-screen rescue.
    private void RestoreOrEnsureFloating() { if (!RestoreFloatingPlacement()) EnsureFloatingOnScreen(); }

    // The live screen a physical window rect belongs to, via PlacementMath.PickMostOverlapping (most overlap,
    // else nearest) — null only when there are no screens.
    private static Screen? OverlappedScreen(Screens screens, PixelPoint pos, int physW, int physH)
    {
        var all = screens.All;
        if (all.Count == 0) return null;
        var rects = new (int, int, int, int)[all.Count];
        for (int i = 0; i < all.Count; i++)
        {
            var b = all[i].Bounds;
            rects[i] = (b.X, b.Y, b.Width, b.Height);
        }
        int idx = PlacementMath.PickMostOverlapping(rects, pos.X, pos.Y, physW, physH);
        return idx >= 0 ? all[idx] : null;
    }

    // Re-asserts the overlay at the top of the always-on-top band without stealing focus. A display change
    // (undock) can drop even a Topmost window behind others, so every expand/dense toggle re-lifts it.
    private void BringWindowToTop()
    {
        if (HostWindow?.TryGetPlatformHandle() is { } h)
            PlatformServices.WindowChrome.BringToTopNoActivate(h.Handle);
    }

    // Re-applies the window footprint after a change that may alter the panel's content height. Floating sizes
    // the window to content by hand (see SizeFloatingToContent); the dense strip/popup is sized by the
    // controller, so we re-run its geometry so the window actually grows/shrinks to match (a bare remeasure
    // would repaint the new content but leave the window at its old size — an invisible region that keeps
    // eating clicks where rows used to be). Use this anywhere a toggle/update can change the panel height.
    private void RemeasurePanel()
    {
        // Docked owns a fixed full-height window, so content changes only repaint — never resize the window.
        if (_docked) { InvalidateMeasure(); InvalidateVisual(); return; }
        if (_denseCtl.IsDense) RelayoutWindow();
        else { InvalidateMeasure(); SizeFloatingToContent(); InvalidateVisual(); }
    }

    // Sizes the floating window to its measured content height, by hand. The window declares
    // SizeToContent="Height" so it fits itself on first open, but relying on that auto-fit to re-run on later
    // child InvalidateMeasure proved unreliable: on Windows a header drag runs through a non-blocking OS move
    // (BeginMoveDrag returns immediately and delivers no PointerReleased), and while/after the OS owns the
    // geometry the auto-fit never lands — the window stays stuck at its old height and clips the new rows. So
    // we own the height explicitly (the same deterministic Manual + explicit-Height mechanism dense mode uses).
    // No-op in dense mode, whose geometry the controller owns, or before the window exists.
    private void SizeFloatingToContent()
    {
        if (_denseCtl.IsDense || _docked || HostWindow is not { } w) return;
        RefreshPanelBudget();
        double targetW = CurrentFloatingWidth;
        double h = Draw(null, targetW); // content height in DIPs, honouring the current expand/collapse state
        if (w.SizeToContent != SizeToContent.Manual) w.SizeToContent = SizeToContent.Manual;
        if (Math.Abs(w.Width - targetW) > 0.5) w.Width = targetW;
        bool grew = double.IsNaN(w.Height) || h > w.Height + 0.5;
        if (double.IsNaN(w.Height) || Math.Abs(w.Height - h) > 0.5) w.Height = h;
        if (grew && !_headerDragged) KeepFloatingBottomOnScreen(w, h);
    }

    // Height of the full panel (header + optional strips + all session rows), computed as if expanded —
    // the size the dense popup and the floating expanded panel both use.
    private double FullPanelHeight() => BodyTop + PanelBodyHeight() + (ShowFooter ? FooterHeight : 0);

    // Everything the open panel shows below the header: the strips, one line per display row, then the
    // trailing mic/now-playing strips. An empty roster simply contributes no rows — the strips stand on
    // their own, since the limits, quick links and Hypertree branches say nothing about the session list.
    // Draw() reaches this through PanelBodyHeight (OverlayCanvas.Scroll.cs) for its own measure, so the measured
    // window height and the painted layout can never drift.
    private double LayoutSections()
    {
        // Walk the movable sections in the user's chosen order, recording each visible section's absolute top
        // so the paint pass and every hit-test read the same geometry. Returns the total body height (below
        // the header and any update progress strip, above any outage footer). See OverlayCanvas.Sections.cs.
        _sectionTop.Clear();
        double top = BodyTop;
        foreach (var s in _sectionOrder)
        {
            if (!SectionVisible(s)) continue;
            _sectionTop[s] = top;
            top += SectionHeight(s);
        }
        return top - BodyTop;
    }

    // "Waiting on you" ramp length (minutes to fully red); user-tunable later (SetWaitingTimerRedMinutes).
    private int _waitingTimerRedMinutes = 3;

    // Display gates + context thresholds (wired to Settings in 4.17; defaults mirror the WinForms app).
    private bool _hideInactiveTeamMembers;
    private bool _showModeBadges = true;
    private bool _showContextPressure = true;
    private bool _showContextGreenSegment;
    private bool _showTaskProgress = true;
    private bool _showBackgroundTasks = true;
    private bool _showBurnRate = true;
    private bool _showGitStats = true;
    private bool _showConfigDirLabels = true;
    private bool _showPullRequests;
    private bool _showJiraTickets;
    private bool _showWorktreeGlyph = true;
    private bool _showNoteLine = true;
    private bool _showStuckWarnings = true;
    private bool _showArtifacts = true;
    private bool _showMarkdown;   // off by default; the "Markdown files…" menu item is always available
    private bool _showIdeStatusIcons = true;  // host app icon in place of the status dot (IDE / Claude Desktop)
    private bool _showWaitingTimer = true;
    private float _ctxYellow = 0.60f, _ctxOrange = 0.75f, _ctxRed = 0.90f;

    // Rate-limit usage strip: one set of bars (5h + 7d + scoped + credits) per org currently in use, each
    // under the org's name. Shown between the header and the rows when expanded.
    private IReadOnlyList<OrgUsage> _orgUsages = [];
    // Per-set painted rects recorded during paint, so a hover shows only the org under the cursor (not all
    // of them). A full Rect (not just a Y band) so the condensed chip grid — many orgs across one row —
    // resolves the hovered org by column too; the stacked layout stores a full-width band, unchanged in feel.
    private readonly List<(Rect Rect, OrgUsage Set)> _usageSetBounds = new();
    // The click/hover target for collapsing/expanding an account — deliberately NARROWER than the tooltip
    // band: for an expanded account it's just the name (clicking the bars must not collapse it, and the hover
    // wash stays on the name); for a collapsed account it's the whole chip tile. Rebuilt each paint.
    private readonly List<(Rect Rect, OrgUsage Set)> _usageToggleRects = new();
    private bool _usageEnabled = true;
    private bool _showMonthlySpend;
    // Per-account collapse: each account is shown either as full stacked bars or a compact chip. The default
    // follows activity (active account → bars, known-but-idle account → chip); this map holds the user's
    // explicit per-account overrides (keyed by UsageKey), seeded from AppSettings.UsageAccountCollapsed.
    private Dictionary<string, bool> _usageCollapsed = new(StringComparer.Ordinal);
    // The account whose collapse/expand target (name, or chip) the cursor is over — for the scoped hover wash.
    private OrgUsage? _hoveredUsageSet;
    private static readonly IBrush ChipFillBrush  = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
    private static readonly IBrush ChipHoverBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));

    // Before the first poll (or when the account list is momentarily empty) show a single placeholder set for
    // the primary, so the strip reserves its space and the two windows render as "—" rather than vanishing.
    private IReadOnlyList<OrgUsage> UsageSets =>
        _orgUsages.Count > 0 ? _orgUsages
        : [new OrgUsage(ClaudeConfigSet.Instance.Primary, null, UsageInfo.Empty)];

    // The monthly extra-usage spend bar shows only when the user opted in AND that org's account has extra
    // usage switched on (the endpoint's is_enabled). It's independent of the rate-limit bars, so the whole
    // strip is visible when either the rate bars or any org's spend bar has something to draw.
    private bool SpendBarFor(OrgUsage u) => _showMonthlySpend && u.Usage.ExtraUsage is { Enabled: true };
    private bool UsageStripVisible => _usageEnabled || UsageSets.Any(SpendBarFor);

    // The bars one org's set contributes (2 windows + its scoped models when the rate bars are on, plus its
    // spend bar when enabled). Its heading adds one more row on top when the set draws anything.
    private int SetBarCount(OrgUsage u) => (_usageEnabled ? 2 + u.Usage.Scoped.Count : 0) + (SpendBarFor(u) ? 1 : 0);

    /// <summary>Feeds the latest per-org usage readings (on the UI thread) and repaints the strip.
    /// Internal because <see cref="OrgUsage"/> is a Core-internal type shared via InternalsVisibleTo.</summary>
    internal void UpdateUsage(IReadOnlyList<OrgUsage> usages)
    {
        // Sets appearing/disappearing (an org comes into use), a scoped window arriving, or an account's
        // extra-usage flipping all change the strip's height — that needs a relayout, not just a repaint, or
        // the strip paints past the panel. Relayout whenever the measured height changes; otherwise repaint
        // only when the strip is actually showing.
        double before = UsageStripHeight;
        _orgUsages = usages;
        if (UsageStripHeight != before) RemeasurePanel();
        else if (UsageStripVisible) InvalidateVisual();
    }

    /// <summary>Show/hide the whole usage strip. Toggling it changes the panel height, so relayout.</summary>
    public void SetShowUsage(bool enabled)
    {
        if (_usageEnabled == enabled) return;
        _usageEnabled = enabled;
        RemeasurePanel();
    }


    /// <summary>Show/hide the monthly extra-usage spend bar. Changes the bar (and possibly strip) count, so
    /// relayout rather than a bare repaint.</summary>
    public void SetShowMonthlySpend(bool show)
    {
        if (_showMonthlySpend == show) return;
        _showMonthlySpend = show;
        RemeasurePanel();
    }

    /// <summary>Raised when the user clicks an account to collapse/expand it — carries the account's stable
    /// key and the new collapsed state, which the app persists into <c>AppSettings.UsageAccountCollapsed</c>.</summary>
    public event Action<string, bool>? UsageAccountCollapseChanged;

    // The orgs that actually draw something (a set with no bars is skipped, exactly as the stacked layout does).
    private IEnumerable<OrgUsage> DrawableUsageSets => UsageSets.Where(s => SetBarCount(s) > 0);

    // A stable per-account key for the collapse map: the org UUID (survives dir moves + renames) when the
    // account is signed in, else the resolved config-dir path (the only identity an idle/unsigned dir has).
    private static string UsageKey(OrgUsage set) =>
        set.Org?.Uuid is { Length: > 0 } uuid ? uuid : set.Dir.RealRoot;

    // Whether an account renders as a chip. The user's explicit toggle wins; absent one, the default follows
    // activity — an active account shows full bars, a known-but-idle account shows a chip.
    private bool IsUsageCollapsed(OrgUsage set) =>
        _usageCollapsed.TryGetValue(UsageKey(set), out var v) ? v : !set.Active;

    private IEnumerable<OrgUsage> ExpandedUsageSets => DrawableUsageSets.Where(s => !IsUsageCollapsed(s));
    private IEnumerable<OrgUsage> CollapsedUsageSets => DrawableUsageSets.Where(IsUsageCollapsed);

    /// <summary>Seeds the per-account collapse overrides (from AppSettings) without raising the change event.
    /// Call once at wire-up.</summary>
    public void SetUsageCollapsedAccounts(IReadOnlyDictionary<string, bool>? overrides)
    {
        _usageCollapsed = overrides is null
            ? new(StringComparer.Ordinal)
            : new(overrides, StringComparer.Ordinal);
        if (UsageStripVisible) RemeasurePanel();
    }

    // Routed from RouteClick: clicking an account's bars collapses just it to a chip; clicking its chip
    // expands it back. Persisted per account so idle-by-default and the user's intent both survive a restart.
    private void ToggleUsageAccount(OrgUsage set)
    {
        string key = UsageKey(set);
        bool collapsed = !IsUsageCollapsed(set);
        _usageCollapsed[key] = collapsed;
        UsageAccountCollapseChanged?.Invoke(key, collapsed);
        RemeasurePanel();
    }

    // Resource metrics: the whole-machine strip (CPU + RAM, just under the header) and the per-row
    // mini-bars. _sysMetrics is the latest machine reading; _sessionMetrics is keyed by session pid.
    // Defaulted on for the port so a live launch shows them; 4.17 will drive these from Settings.
    private bool _showSystemMetrics = true;
    private bool _showSessionMetrics = true;
    private SystemMetrics _sysMetrics = SystemMetrics.Empty;
    private IReadOnlyDictionary<string, SessionMetrics> _sessionMetrics = new Dictionary<string, SessionMetrics>();

    /// <summary>Show/hide the whole-machine metrics strip. Changes the panel height, so relayout.</summary>
    public void SetShowSystemMetrics(bool show)
    {
        if (_showSystemMetrics == show) return;
        _showSystemMetrics = show;
        RemeasurePanel();
    }

    /// <summary>Show/hide the per-row CPU/RAM mini-bars (row height is unchanged; only the glyph cluster).</summary>
    public void SetShowSessionMetrics(bool show)
    {
        if (_showSessionMetrics == show) return;
        _showSessionMetrics = show;
        InvalidateVisual();
    }

    /// <summary>Feeds the latest whole-machine CPU/RAM reading (on the UI thread) and repaints the strip.</summary>
    internal void UpdateSystemMetrics(SystemMetrics metrics) => UpdateSystemMetrics(metrics, DateTime.UtcNow);

    /// <summary>As <see cref="UpdateSystemMetrics(SystemMetrics)"/>, for a reading taken at <paramref name="atUtc"/>
    /// (the render harness and preview feed timed sample history).</summary>
    internal void UpdateSystemMetrics(SystemMetrics metrics, DateTime atUtc)
    {
        _sysMetrics = metrics;
        RecordSystemMetrics(metrics, atUtc);
        if (_showSystemMetrics || _showSessionMetrics) InvalidateVisual();
    }

    /// <summary>Feeds the latest per-session CPU/RAM map (on the UI thread) and repaints the mini-bars.</summary>
    internal void UpdateSessionMetrics(IReadOnlyDictionary<string, SessionMetrics> metrics)
    {
        _sessionMetrics = metrics;
        if (_showSessionMetrics) InvalidateVisual();
    }

    // Quick-links strip: the enabled subset of the user's links, their decoded icons (null → draw
    // initials), and the hover index. Icons are resolved to PNG file paths by the app (off the platform
    // seam) and decoded here once per SetQuickLinks.
    private IReadOnlyList<QuickLink> _quickLinks = [];
    private List<Bitmap?> _quickLinkIcons = [];
    private int _hoveredQuickLink = -1;

    // Real host-app icons for the origin glyph — an IDE (keyed by the host's executable path) or Claude
    // Desktop (keyed by DesktopOriginKey) — rendered off the exe by the app (like quick links), converted to
    // greyscale so they sit quietly rather than pulling the eye. A null value means "resolved, no icon" —
    // draw the vector mark instead. Populated via SetOriginIcon as the app resolves them in the background.
    private readonly Dictionary<string, Bitmap?> _originIcons = new(StringComparer.OrdinalIgnoreCase);
    // Status-tinted variants of the source icons, keyed by "<hostKey>|<argb>" — a session's status colour
    // changes over time, so tints are produced on demand and memoised (a handful of hosts × few statuses).
    private readonly Dictionary<string, Bitmap?> _tintedIcons = new();

    /// <summary>Cache key for the Claude Desktop app icon (desktop sessions share one host, so one key).</summary>
    internal const string DesktopOriginKey = "claude-desktop";

    /// <summary>Cache key for the Perch mark on sessions a Perch session window drives (the brand bitmap).</summary>
    internal const string PerchOriginKey = "perch-session";

    // The global scratch-pad note button that leads the quick-links row: its hit-rect (captured at paint
    // time) and hover state. Clicking it opens the scratch pad (see RouteClick / ScratchPadRequested).
    private Rect _noteButtonRect;
    private bool _hoveredNoteButton;

    // The quick-links row is always shown with the panel now — it hosts the note button even when the user
    // has no quick links of their own.
    private bool HasQuickLinksRow => true;
    private double QuickLinksTop => _sectionTop.GetValueOrDefault(OverlaySection.QuickLinks);

    // ── Hypertree strip ───────────────────────────────────────────────────────
    // The optional integration with Hypertree (the virtual-desktop branch manager), as one line shaped like
    // the GitHub alerts strip: the Hypertree mark, the branch you're on, and the desktop on it at the right.
    // The whole band is one control — clicking it opens Hypertree's own map, where picking a desktop jumps
    // and closes the map. Null status means no Hypertree tray is running, and the section disappears.
    private HypertreeStatus? _hypertree;
    private bool _hoveredHypertree;
    private Rect _hypertreeRect;

    /// <summary>Raised when the strip is clicked. The app asks Hypertree to open its map
    /// (<c>HypertreeBridge.OpenMap</c>) off the UI thread.</summary>
    internal event Action? HypertreeMapRequested;

    private bool HypertreeStripVisible => _hypertree is not null;

    // Measured, never assumed: the line is sized from its own line height per the owner-drawn text rule, so
    // the strip can't clip its glyphs on a DPI change.
    //
    // Measured ONCE and cached, though. Building a FormattedText shapes the text, and this feeds RowsTop,
    // which every paint and — via HitTestRow — every pointer move reads. Recomputing it there made hovering
    // the overlay reshape text several times per mouse move. The inputs are compile-time font sizes and
    // FormattedText.Height is in DIPs (render scale doesn't enter into it), so the measurement is a constant
    // and caching it costs no correctness on a DPI change. (The Todo, daemon and GitHub strips share it.)
    private static double? _hyperLineH, _hyperCaptionH;

    private static double HypertreeLineHeight
        => _hyperLineH ??= OverlayDraw.Text("Xg", HyperRowSize, FgBrush).Height + 4;

    private static double HypertreeCaptionHeight
        => _hyperCaptionH ??= OverlayDraw.Text("Xg", HyperLabelSize, MutedBrush).Height + 4;

    // The same band height as the GitHub strip, so the two one-line strips read alike.
    private double HypertreeStripHeight => HypertreeStripVisible ? HypertreeLineHeight + 12 : 0;

    private double HypertreeTop => _sectionTop.GetValueOrDefault(OverlaySection.Hypertree);

    /// <summary>Replaces the Hypertree strip's contents; null clears it. Called on the UI thread by
    /// <c>HypertreeMonitorHost</c>. Showing or hiding the strip changes the panel height, so relayout.</summary>
    internal void SetHypertree(HypertreeStatus? status)
    {
        bool wasVisible = HypertreeStripVisible;
        _hypertree = status;
        if (HypertreeStripVisible != wasVisible) RemeasurePanel();
        else InvalidateVisual();
    }

    private bool HitTestHypertree(Point p) => ShowFullPanel && HypertreeStripVisible && _hypertreeRect.Contains(p);

    // Top of the first session row: below the header, whichever strips are showing (the Todo section sits
    // between Hypertree and the rows), and the "+ New session" launcher row that heads the Sessions section.
    // Mirrors the painted layout so hit-testing lines up (guarded by the expanded/rows check in HitTestRow).
    private double RowsTop => _sectionTop.GetValueOrDefault(OverlaySection.Sessions) + NewSessionRowHeight;


    // ── Daemon strip ──────────────────────────────────────────────────────────
    // The Claude Code background daemon's headless worker sessions (from ~/.claude/daemon/roster.json),
    // shown as their own captioned section *below* the normal rows. They run on a named-pipe PTY with no
    // window anywhere in their ancestry, so a focus click can never succeed — instead a click (either
    // button) opens an options menu of the session actions that need no window. Hidden entirely when the
    // roster is empty. Reuses the Hypertree strip's line metrics so the two narrow sections read alike.
    private IReadOnlyList<DaemonWorker> _daemonWorkers = [];
    // The workers the strip actually lists: spares are dropped as noise — a pre-warmed standby exists
    // whenever the daemon is alive, so showing it means a permanent do-nothing line. The full roster
    // (_daemonWorkers) still drives the normal-row dedupe, and the full-list window shows spares too.
    private IReadOnlyList<DaemonWorker> _stripDaemonWorkers = [];
    private int _hoveredDaemonRow = -1;
    // Display gate for the daemon strip (the "Daemon workers" setting). On by default; when off the strip is
    // hidden even if a roster is still in hand, so the setting reads live on the overlay (and in the Settings
    // preview) rather than only via the monitor dropping the roster.
    private bool _daemonEnabled = true;

    // At most this many workers on the strip itself; anything beyond collapses behind a "show +N more"
    // line that opens the full-list window (DaemonListRequested) — the overlay must stay a glance, not
    // scroll, when a busy daemon has a dozen workers.
    private const int MaxDaemonRows = 5;

    private bool DaemonStripVisible => _daemonEnabled && _stripDaemonWorkers.Count > 0;
    private int VisibleDaemonCount => Math.Min(_stripDaemonWorkers.Count, MaxDaemonRows);
    private bool DaemonOverflow => _stripDaemonWorkers.Count > MaxDaemonRows;
    // Lines the strip actually paints: the capped workers plus the "show +N more" line when it overflows.
    private int DaemonLineCount => VisibleDaemonCount + (DaemonOverflow ? 1 : 0);

    /// <summary>Raised when the user clicks the strip's "show +N more" overflow line; the app opens the
    /// centred window listing every daemon worker.</summary>
    public event Action? DaemonListRequested;

    private double DaemonStripHeight
        => !DaemonStripVisible
            ? 0
            : HypertreeCaptionHeight + (DaemonLineCount * HypertreeLineHeight) + 6;

    // The strip sits directly under the last display row (and above the mic/media strips).
    private double DaemonTop => RowsTop + RowsViewportHeight;

    /// <summary>Replaces the daemon strip's contents. Called on the UI thread by
    /// <c>DaemonMonitorHost</c>. Roster membership also decides which sessions render as normal rows
    /// (a daemon session must not show twice), so rebuild the render list — which relayouts.</summary>
    /// <summary>Show/hide the whole daemon-workers strip. Toggling it can change the panel height (when a
    /// roster is present), so relayout in that case; otherwise nothing visible changes.</summary>
    public void SetShowDaemonProcesses(bool enabled)
    {
        if (_daemonEnabled == enabled) return;
        bool before = DaemonStripVisible;
        _daemonEnabled = enabled;
        if (DaemonStripVisible != before) RemeasurePanel();
    }

    internal void SetDaemonWorkers(IReadOnlyList<DaemonWorker> workers)
    {
        _daemonWorkers = workers;
        _stripDaemonWorkers = workers.Any(w => w.IsSpare)
            ? workers.Where(w => !w.IsSpare).ToList()
            : workers;
        _hoveredDaemonRow = -1;
        Update(_sessions);
    }

    /// <summary>Raised when a quick-link icon is clicked, with true for a middle click; the app opens the
    /// link. Internal because <see cref="QuickLink"/> is a Core-internal type.</summary>
    internal event Action<QuickLink, bool>? QuickLinkActivated;

    /// <summary>Replaces the quick-links strip with the given (already enabled-filtered) links, their resolved
    /// icon file paths, and the drawn mark for each link with no icon (a file link's image/page/folder). A link
    /// with neither draws name-derived initials. Called on the UI thread on startup and whenever the list is
    /// edited. Changes the panel height, so relayout.</summary>
    internal void SetQuickLinks(IReadOnlyList<QuickLink> links, IReadOnlyList<string?> iconFiles,
        IReadOnlyList<QuickLinkGlyph>? glyphs = null)
    {
        _quickLinks = links;
        _quickLinkIcons = new List<Bitmap?>(links.Count);
        for (int i = 0; i < links.Count; i++)
            _quickLinkIcons.Add(DecodeQuickLinkIcon(i < iconFiles.Count ? iconFiles[i] : null));
        _quickLinkGlyphs = glyphs ?? [];
        _hoveredQuickLink = -1;
        RemeasurePanel();
    }

    private IReadOnlyList<QuickLinkGlyph> _quickLinkGlyphs = [];

    // Quick-link icons come from the shell cache, a downloaded favicon (vetted ≤1024px) or an imported icon
    // (stored at 64px), and are drawn at 16 DIP; decoding to a fixed small width keeps a large favicon cheap and
    // still sharp at high display scales.
    private const int QuickLinkDecodeWidth = 64;

    private static Bitmap? DecodeQuickLinkIcon(string? file)
    {
        if (string.IsNullOrEmpty(file)) return null;
        try
        {
            using var stream = File.OpenRead(file);
            return Bitmap.DecodeToWidth(stream, QuickLinkDecodeWidth);
        }
        catch { return null; }
    }

    private static Bitmap? DecodeIcon(string? file)
    {
        if (string.IsNullOrEmpty(file)) return null;
        try { return new Bitmap(file); }
        catch { return null; }
    }

    /// <summary>Supplies the resolved host-app icon for the origin/status-dot slot, keyed by the IDE host's
    /// executable path or <see cref="DesktopOriginKey"/> (<paramref name="pngFile"/> null → no icon, fall
    /// back to the vector mark). The app resolves these off-thread and posts them here; repaints when a new
    /// icon lands. Drawn in full colour — it stands in for the status dot, so the colour is the point.</summary>
    internal void SetOriginIcon(string key, string? pngFile)
    {
        if (string.IsNullOrEmpty(key)) return;
        // Already have a usable icon for this key — nothing to do (avoids re-decoding the same PNG).
        if (_originIcons.TryGetValue(key, out var existing) && existing is not null) return;
        var bmp = DecodeIcon(pngFile);
        _originIcons[key] = bmp;
        if (bmp is not null) InvalidateVisual();
    }

    // A status-colour-tinted copy of the host icon at `key`: the icon's alpha silhouette filled flat with
    // `color` (grey/green/orange/…), so it reads like the status dot in the shape of the app. Memoised per
    // (key, colour). Null when no source icon has resolved yet — the caller then draws the vector fallback.
    private Bitmap? TintedIcon(string key, Color color)
    {
        if (!_originIcons.TryGetValue(key, out var src) || src is null) return null;

        uint argb = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
        string ck = key + "|" + argb;
        if (_tintedIcons.TryGetValue(ck, out var cached)) return cached;

        Bitmap? tint = null;
        try
        {
            var size = src.PixelSize;
            var wb = new WriteableBitmap(size, src.Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var fb = wb.Lock())
            {
                int len = fb.RowBytes * size.Height;
                src.CopyPixels(new PixelRect(0, 0, size.Width, size.Height), fb.Address, len, fb.RowBytes);

                var bytes = new byte[len];
                System.Runtime.InteropServices.Marshal.Copy(fb.Address, bytes, 0, len);
                for (int i = 0; i + 3 < len; i += 4)
                {
                    // Keep only the source coverage (alpha at byte 3 — last in both BGRA and RGBA), and fill
                    // premultiplied with the status colour: a crisp, anti-aliased status-hued silhouette.
                    int a = bytes[i + 3];
                    bytes[i]     = (byte)(color.B * a / 255);
                    bytes[i + 1] = (byte)(color.G * a / 255);
                    bytes[i + 2] = (byte)(color.R * a / 255);
                }
                System.Runtime.InteropServices.Marshal.Copy(bytes, 0, fb.Address, len);
            }
            tint = wb;
        }
        catch { tint = null; }

        _tintedIcons[ck] = tint;
        return tint;
    }

    /// <summary>Show/hide the split-panes Roost button on the "+ New session" row (the Roost itself stays on
    /// the tray menu and its hotkey).</summary>
    public void SetShowRoostButton(bool show)
    {
        if (_showRoostButton == show) return;
        _showRoostButton = show;
        if (!show) { _roostRect = default; _hoveredRoost = false; }
        InvalidateVisual();
    }

    /// <summary>HeadlessRenderer hook: paint the Roost button in its hovered state (no pointer in a capture).</summary>
    internal void HoverRoostForRender(bool hovered) { _hoveredRoost = hovered; InvalidateVisual(); }

    /// <summary>Show/hide the clickable artifact glyph (the session still tracks its artifacts).</summary>
    public void SetShowArtifacts(bool show)
    {
        if (_showArtifacts == show) return;
        _showArtifacts = show;
        InvalidateVisual();
    }

    /// <summary>Show/hide the Markdown glyph on rows whose session produced a .md file (the session still
    /// tracks its Markdown files regardless — this only gates the glyph).</summary>
    public void SetShowMarkdown(bool show)
    {
        if (_showMarkdown == show) return;
        _showMarkdown = show;
        InvalidateVisual();
    }

    /// <summary>Show/hide the per-session config-directory label chip (only ever drawn when more than one
    /// config directory is in play). Off hides every dir chip regardless of the per-dir labels.</summary>
    public void SetShowConfigDirLabels(bool show)
    {
        if (_showConfigDirLabels == show) return;
        _showConfigDirLabels = show;
        InvalidateVisual();
    }

    /// <summary>Show/hide the host app icon (IDE / Claude Desktop) in place of the leftmost status dot. Off
    /// draws the plain coloured dot for those sessions instead; the host is still detected.</summary>
    public void SetShowIdeStatusIcons(bool show)
    {
        if (_showIdeStatusIcons == show) return;
        _showIdeStatusIcons = show;
        InvalidateVisual();
    }

    /// <summary>Show/hide the permission-mode badge on session rows.</summary>
    public void SetShowModeBadges(bool show)
    {
        if (_showModeBadges == show) return;
        _showModeBadges = show;
        InvalidateVisual();
    }

    /// <summary>When on, the context thermometer also shows below the yellow threshold (in green), so a
    /// low-but-known context is visible instead of blank.</summary>
    public void SetShowContextGreenSegment(bool show)
    {
        if (_showContextGreenSegment == show) return;
        _showContextGreenSegment = show;
        InvalidateVisual();
    }

    /// <summary>Show/hide the context-pressure thermometer. Display only; the fill is still tracked.</summary>
    public void SetShowContextPressure(bool show)
    {
        if (_showContextPressure == show) return;
        _showContextPressure = show;
        if (!show) HideActiveTip();
        InvalidateVisual();
    }

    /// <summary>Show/hide the stuck-detection warning glyph. Display only — when off (or when nothing is
    /// flagged) no glyph is drawn; hides any open tooltip on the way out.</summary>
    public void SetStuckDetectionEnabled(bool enabled)
    {
        if (_showStuckWarnings == enabled) return;
        _showStuckWarnings = enabled;
        if (!enabled) HideActiveTip();
        InvalidateVisual();
    }

    /// <summary>Show/hide the task-list "n/m" progress count. Display only — the checklist is still
    /// tracked; the name reclaims the freed width. Hides any open tooltip on the way out.</summary>
    public void SetShowTaskProgress(bool show)
    {
        if (_showTaskProgress == show) return;
        _showTaskProgress = show;
        if (!show) HideActiveTip();
        InvalidateVisual();
    }

    /// <summary>Show/hide the count of a session's running background shells/Monitors. Display only.</summary>
    public void SetShowBackgroundTasks(bool show)
    {
        if (_showBackgroundTasks == show) return;
        _showBackgroundTasks = show;
        if (!show) HideActiveTip();
        InvalidateVisual();
    }

    /// <summary>Show/hide the live token burn-rate label. Display only; the rate is still computed.</summary>
    public void SetShowBurnRate(bool show)
    {
        if (_showBurnRate == show) return;
        _showBurnRate = show;
        InvalidateVisual();
    }

    /// <summary>Show/hide the unstaged git line-churn chip ("+142 -37"). Display only.</summary>
    public void SetShowGitStats(bool show)
    {
        if (_showGitStats == show) return;
        _showGitStats = show;
        InvalidateVisual();
    }

    /// <summary>Show/hide the GitHub pull-request (merge) glyph on a session row. Display only — the data
    /// layer's gh lookup is gated separately (see <c>PrEnabled</c>), so both are set together.</summary>
    public void SetShowPullRequests(bool show)
    {
        if (_showPullRequests == show) return;
        _showPullRequests = show;
        InvalidateVisual();
    }

    /// <summary>Show/hide the Jira ticket (tag) glyph on a session row. Display only — the branch parse that
    /// resolves the ticket is gated separately in the data layer (see <c>JiraEnabled</c>), so both are set
    /// together.</summary>
    public void SetShowJiraTickets(bool show)
    {
        if (_showJiraTickets == show) return;
        _showJiraTickets = show;
        InvalidateVisual();
    }

    /// <summary>Show/hide the worktree (tree) glyph on a session row. Display only — the data layer's worktree
    /// lookup is gated separately (see <c>WorktreeGlyphEnabled</c>), so both are set together.</summary>
    public void SetShowWorktreeGlyph(bool show)
    {
        if (_showWorktreeGlyph == show) return;
        _showWorktreeGlyph = show;
        InvalidateVisual();
    }

    /// <summary>Show/hide the pinned-note glyph on a session row (session note and/or project note). Off ⇒
    /// the note is still stored and editable from the right-click menu, just no glyph. The note's text is
    /// never previewed inline — hover the glyph or open the editor — so this doesn't change row height.</summary>
    public void SetShowNoteLine(bool show)
    {
        if (_showNoteLine == show) return;
        _showNoteLine = show;
        RemeasurePanel();
    }

    /// <summary>Show/hide the "waiting on you" timer on awaiting-input rows. Display only — the row still
    /// shows its "input ↩" status, just without the elapsed-wait line.</summary>
    public void SetShowWaitingTimer(bool show)
    {
        if (_showWaitingTimer == show) return;
        _showWaitingTimer = show;
        UpdateTickTimer(); // an awaiting row now needs (or no longer needs) the per-second repaint
        InvalidateVisual();
    }

    /// <summary>How many minutes a blocked session takes to warm the waiting timer fully to red (min 1).</summary>
    public void SetWaitingTimerRedMinutes(int minutes)
    {
        minutes = Math.Max(1, minutes);
        if (_waitingTimerRedMinutes == minutes) return;
        _waitingTimerRedMinutes = minutes;
        InvalidateVisual();
    }

    /// <summary>Sets the context-pressure colour thresholds (whole percentages). The thermometer is
    /// hidden below <paramref name="yellow"/>, then warms yellow → orange → red.</summary>
    public void SetContextThresholds(int yellow, int orange, int red)
    {
        _ctxYellow = yellow / 100f;
        _ctxOrange = orange / 100f;
        _ctxRed    = red    / 100f;
        InvalidateVisual();
    }

    // Hides whatever dwell tooltip is showing (used when a gate that owns a tooltip target turns off).
    private void HideActiveTip()
    {
        _tipKind = TipKind.None;
        _tipRow = -1;
        _dwellTimer?.Stop();
        _tooltip?.HideTip();
    }

    private IReadOnlyList<ClaudeSession> _sessions = [];
    // _sessions minus any session the daemon roster claims. Daemon workers are headless background
    // machinery, not "instances" in the at-a-glance sense — so the header pills, the "no sessions"
    // label, the dense strip's dots and the attention-flash stop condition all read this view instead,
    // and a daemon worker can never inflate the running/done/input counts. Rebuilt by Update.
    private IReadOnlyList<ClaudeSession> _countedSessions = [];
    private List<DisplayRow> _rows = [];
    private bool _expanded = true;
    private bool _autonomousExpanded;

    // Sub-agent tree nodes the user has collapsed, by agent id. A node is expanded by default (absent
    // here); collapsing hides its subtree and rolls a "+N" hidden-count onto the row. In-memory only —
    // a collapse doesn't survive a restart, and ids for agents that have since finished simply go unused.
    private readonly HashSet<string> _collapsedAgents = new();

    // Hover state + click routing. _hoveredRow drives the row highlight; _hoveredArtifactRow the brighter
    // artifact glyph + hand cursor. The glyph hit-rects (artifact/thermo/warn/task/metrics) are captured
    // at paint time, keyed by row index, so a hit-test tracks exactly where each glyph landed — the
    // thermo/warn/task/metrics rects feed the tooltips wired in 4.12.
    private int _hoveredRow = -1;
    private int _hoveredArtifactRow = -1;
    private int _hoveredMarkdownRow = -1;
    private int _hoveredPrRow = -1;
    private int _hoveredWorktreeRow = -1;
    private bool _hoveredNewSession;     // the "+ New session" launcher row (session-control)
    private Rect _newSessionRect;         // captured at paint for hit-testing
    private bool _showRoostButton = true; // the split-panes Roost button at the right of that row
    private bool _hoveredRoost;
    private Rect _roostRect;              // captured at paint; empty when the button is gated off
    private readonly Dictionary<int, Rect> _artifactRects = new();
    private readonly Dictionary<int, Rect> _mdRects = new();
    private readonly Dictionary<int, Rect> _thermoRects = new();
    private readonly Dictionary<int, Rect> _warnRects = new();
    private readonly Dictionary<int, Rect> _taskRects = new();
    private readonly Dictionary<int, Rect> _bgTaskRects = new();
    private readonly Dictionary<int, Rect> _metricsRects = new();
    private readonly Dictionary<int, Rect> _noteRects = new();
    // The origin (IDE-host) glyph's hit-rect + the host's display name, captured at paint time so a dwell
    // tooltip can name the editor ("Visual Studio Code", "PyCharm", …). Only IDE-hosted rows get an entry.
    private readonly Dictionary<int, Rect> _originRects = new();
    private readonly Dictionary<int, string> _originLabels = new();
    private readonly Dictionary<int, Rect> _prRects = new();
    private readonly Dictionary<int, Rect> _jiraRects = new();
    private readonly Dictionary<int, Rect> _worktreeRects = new();
    private readonly Dictionary<int, Rect> _dirRects = new();

    // Layer-2 live-org lookup for the config-dir chip's hover tooltip. Cached (mtime-invalidated) so a
    // repaint/hover never re-parses .claude.json needlessly. Swappable for the render/preview harness.
    private IOrgProvider _orgProvider = new OrgProvider();
    internal void SetOrgProvider(IOrgProvider provider)
    {
        _orgProvider = provider;
        RecomputeMismatches();
    }

    // Account guardrails (Layer 2, M2): the user's "this directory must run on one of these accounts" rules.
    // A session under a rule's path but signed into a forbidden org gets the pulsing red mismatch outline.
    // Pushed in from AppSettings via OverlaySettingsGates. Empty ⇒ the whole feature is inert (no per-row work).
    private IReadOnlyList<AccountRule> _accountRules = System.Array.Empty<AccountRule>();
    public void SetAccountRules(IReadOnlyList<AccountRule>? rules)
    {
        _accountRules = rules ?? System.Array.Empty<AccountRule>();
        RecomputeMismatches();
        InvalidateVisual();
    }
    // Each config dir's expected account (org-discovery M3). A dir whose live login drifts from it turns its session
    // rows' config-dir chip red with a ⚠. Pushed in from AppSettings via OverlaySettingsGates. Empty ⇒ inert.
    private IReadOnlyList<ExpectedAccount> _expectedAccounts = System.Array.Empty<ExpectedAccount>();
    public void SetExpectedAccounts(IReadOnlyList<ExpectedAccount>? expected)
    {
        _expectedAccounts = expected ?? System.Array.Empty<ExpectedAccount>();
        RecomputeMismatches();
        InvalidateVisual();
    }
    // Set during paint whenever a mismatch row is drawn, so the pulse timer runs only while one is on screen.
    private bool _anyMismatchThisFrame;
    // The expand/collapse chevron on a sub-agent row that has children — captured at paint time so a
    // click can toggle that node (see RouteClick). Only rows with children get an entry.
    private readonly Dictionary<int, Rect> _subChevronRects = new();

    // The header's update badge (a perch-orange download disc), shown only while an update is pending. Its
    // hit-rect is captured at paint time; clicking it raises UpdateRequested for the app to apply.
    private bool _updateAvailable;
    private bool _hoveredUpdateIcon;
    private Rect _updateIconRect;

    /// <summary>Raised when the user clicks the header's update badge, asking the app to download and
    /// apply the pending update.</summary>
    public event Action? UpdateRequested;

    // A completely-secret easter egg: press and hold the brand mark for ~700ms to summon the little "Perch
    // Arcade" chooser (see ArcadeMenuWindow). The brand icon's hit-rect is captured in DrawHeader; the hold
    // is armed on press over that rect and cancelled the moment the pointer moves (it's becoming a drag) or
    // lifts early (an ordinary header click). Firing sets ArcadeUnlocked so the header's right-click menu can
    // offer a quick shortcut thereafter.
    private const int BrandHoldMs = 700;
    private Rect _brandRect;
    private DispatcherTimer? _brandHoldTimer;
    private Point _brandHoldOrigin;
    private bool _brandHoldFired;   // set when the hold completes, so the release doesn't also toggle the header

    /// <summary>Raised when the brand mark is long-pressed (or the header menu's shortcut is picked) to open
    /// the secret arcade. Shh.</summary>
    public event Action? EasterEggTriggered;

    /// <summary>Whether the secret arcade has been discovered. Once true, the header's right-click menu offers
    /// a "Perch Arcade" shortcut. Seeded from settings at startup; the setter only repaints (no event) so it's
    /// safe to call while loading.</summary>
    public bool ArcadeUnlocked { get; set; }

    /// <summary>Raised the first time the arcade is unlocked via the long-press, so the app can persist it.</summary>
    public event Action? ArcadeUnlockChanged;

    // Arms the long-press when a left press lands on the brand mark. Cancelled by BrandHoldCancel() on any
    // real movement or an early release.
    private void BrandHoldArm(Point origin)
    {
        _brandHoldFired = false;
        _brandHoldOrigin = origin;
        _brandHoldTimer ??= CreateBrandHoldTimer();
        _brandHoldTimer.Stop();
        _brandHoldTimer.Start();
    }

    private DispatcherTimer CreateBrandHoldTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(BrandHoldMs) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            _brandHoldFired = true;
            if (!ArcadeUnlocked) { ArcadeUnlocked = true; ArcadeUnlockChanged?.Invoke(); }
            EasterEggTriggered?.Invoke();
        };
        return t;
    }

    private void BrandHoldCancel() => _brandHoldTimer?.Stop();

    /// <summary>Shows or hides the header's update badge (repaint only — the badge lives in the header
    /// glyph cluster and is drawn each frame from this flag).</summary>
    public void SetUpdateAvailable(bool available)
    {
        if (_updateAvailable == available) return;
        _updateAvailable = available;
        InvalidateVisual();
    }

    // ── Service status footer ─────────────────────────────────────────────────
    // A slim banner pinned to the panel bottom, shown only when status.claude.com reports an issue.
    // Clicking it opens a menu of the unresolved incidents plus a link to the status page.
    private const double FooterHeight = 24;
    private StatusInfo _status = StatusInfo.Healthy;
    private bool _serviceStatusEnabled = true;
    private Rect _footerRect;
    private bool _hoveredFooter;

    private static readonly Color FooterMinorColor = Color.FromRgb(245, 158, 11); // amber (minor)
    private static readonly Color FooterMajorColor = Color.FromRgb(239, 68, 68);  // red (major / critical)
    private static readonly Color FooterMaintColor = Color.FromRgb(96, 165, 250); // blue (maintenance)

    // The footer is on screen only when the feature is enabled and there's actually an issue.
    private bool ShowFooter => _serviceStatusEnabled && _status.HasIssue;

    /// <summary>Feeds the latest service-status reading (on the UI thread). When the footer's visibility
    /// flips the panel height changes, so remeasure (the floating window auto-sizes to content); otherwise
    /// just repaint. Internal because <see cref="StatusInfo"/> is a Core-internal type shared via
    /// InternalsVisibleTo.</summary>
    internal void UpdateStatus(StatusInfo status)
    {
        bool before = ShowFooter;
        _status = status;
        if (ShowFooter != before) RemeasurePanel();
        else InvalidateVisual();
    }

    /// <summary>Show/hide the whole service-status footer feature. Changes the panel height when there's a
    /// live issue, so remeasure; hides any footer immediately when turned off.</summary>
    public void SetServiceStatusEnabled(bool enabled)
    {
        if (_serviceStatusEnabled == enabled) return;
        bool before = ShowFooter;
        _serviceStatusEnabled = enabled;
        if (ShowFooter != before) RemeasurePanel();
        else InvalidateVisual();
    }

    /// <summary>Raised when a session row is clicked (sub-agent rows resolve to their parent). The app
    /// focuses the session's terminal via the platform seam. Internal — <see cref="ClaudeSession"/> is
    /// a Core-internal type.</summary>
    internal event Action<ClaudeSession>? SessionActivated;

    /// <summary>Raised when the user clicks the "+ New session" launcher row atop the session list — the
    /// app opens a Perch-controlled session (the embedded terminal), so a session can be started from the
    /// overlay rather than a tray menu (session-control).</summary>
    internal event Action? NewSessionRequested;

    /// <summary>Raised when the user clicks the split-panes button at the right of the "+ New session" row —
    /// the app opens the Roost (every session side by side; docs/roost-plan.md).</summary>
    internal event Action? RoostRequested;

    /// <summary>Raised when the user picks an artifact from the artifact glyph's popover list; the app
    /// opens it. The list is always shown (even for a single artifact), so this is the only artifact path.</summary>
    internal event Action<Artifact, bool>? ArtifactChosen; // bool: open in a new browser window (middle-click)

    // ── Right-click context menu (4.13) ───────────────────────────────────────
    // External (ntfy) notifications are gated by a global setting that decides whether their per-session items
    // appear at all. The QR / history windows themselves are Phase 5; the menu wires only their triggers. (The
    // "Git graph…" item has no global toggle — it always shows on a repo row.)
    private bool _externalNotifyAvailable;
    private bool _gitKrakenAvailable;
    // The local wall-clock end of the current Quiet-mode window, or null when it's off. Drives the header
    // menu wording (and the arcade shortcut's visibility); set from AppSettings.QuietUntil via the gates.
    private DateTime? _quietUntil;

    /// <summary>Raised when the user picks "Exit Perch" from the header's right-click menu.</summary>
    public event Action? ExitRequested;

    /// <summary>Raised when the user picks "Set initial placements…" from the header's right-click menu;
    /// the app opens the placement editor.</summary>
    public event Action? SetPlacementsRequested;

    /// <summary>Raised when the user picks the floating/docked toggle from the header's right-click menu; the
    /// app flips <see cref="Perch.Data.OverlayPresentationMode"/>, persists it, and applies it live.</summary>
    public event Action? OverlayModeToggleRequested;

    /// <summary>Raised when the user picks a Quiet-mode duration (or "off") from the header's right-click menu.
    /// The app maps it to a deadline (<see cref="Perch.Data.QuietMode.DeadlineFor"/>), persists it on
    /// <c>AppSettings.QuietUntil</c>, and re-applies the effective settings so the playful features go
    /// quiet / return. Internal — <see cref="Perch.Data.QuietDuration"/> is a Core-internal type.</summary>
    internal event Action<Perch.Data.QuietDuration>? QuietModeRequested;

    /// <summary>Raised when the user picks "View history" for a session; carries the session id so the
    /// app can open the history viewer on it.</summary>
    public event Action<string>? HistoryRequested;

    /// <summary>Raised when the user toggles a session's external-notify opt-in; carries the session id
    /// for the app to flip its marker file.</summary>
    public event Action<string>? ExternalNotifyToggleRequested;

    /// <summary>Raised when the user picks which worktree a session's PR/Jira glyphs follow: the worktree root to
    /// pin, or null for "Automatic" (inferred from where the session last wrote a file).</summary>
    public event Action<ClaudeSession, string?>? WorktreePinRequested;

    /// <summary>Raised when the user marks a session unread (re-arm its "done" badge) or read (clear it without
    /// focusing it). Carries the session's pid and true for unread.</summary>
    public event Action<string, bool>? ReadStateRequested;

    /// <summary>Raised when the user picks "Add note…"/"Edit note…" for a session. The app opens the note
    /// editor on the row's project note (prefilled from <see cref="ClaudeSession.ProjectNote"/>) and writes
    /// the result via the monitor. Internal — <see cref="ClaudeSession"/> is a Core-internal type.</summary>
    internal event Action<ClaudeSession>? NoteEditRequested;

    /// <summary>Raised when the user picks "Markdown files…" for a session; the app opens the Markdown
    /// viewer/editor for the session's working directory (seeded with the files it produced/referenced).
    /// Internal — <see cref="ClaudeSession"/> is a Core-internal type.</summary>
    internal event Action<ClaudeSession>? MarkdownRequested;

    /// <summary>Raised when the user picks "Elevate to Perch (PoC)" on a session row (session-control M4):
    /// the app terminates the terminal-side process and resumes the same session id in the console window,
    /// so the conversation continues under Perch's full control. PoC affordance — see
    /// <c>docs/session-control-plan.md</c>.</summary>
    internal event Action<ClaudeSession>? ElevateToPerchRequested;

    /// <summary>Raised when the user picks "Clear note" for a session; carries the working directory
    /// (<see cref="ClaudeSession.Cwd"/>) for the app to delete its <c>project.note</c> sidecar.</summary>
    public event Action<string>? NoteClearRequested;

    /// <summary>Raised when the user picks "Terminate session…". The app confirms first (this is
    /// destructive and unrecoverable — the session's turn is lost), then kills the process tree. The
    /// escape hatch for a session that has outlived its terminal: still running, still burning context,
    /// with no window left to type Ctrl+C into.</summary>
    public event Action<ClaudeSession>? TerminateRequested;

    /// <summary>"End session" on a not-running Perch session's row (<see cref="ClaudeSession.IsDormant"/>): the app stops
    /// holding it, and the row goes.</summary>
    public event Action<ClaudeSession>? DormantEndRequested;

    /// <summary>"Resume in terminal" on a not-running Perch session's row: <c>claude --resume</c> in a terminal.</summary>
    public event Action<ClaudeSession>? DormantTerminalRequested;

    /// <summary>Raised when the user clicks the note button at the start of the quick-links row. The app
    /// opens the global scratch pad (prefilled from <c>AppSettings.ScratchText</c>) and persists it.</summary>
    public event Action? ScratchPadRequested;

    /// <summary>Raised when the user right-clicks the note button leading the quick-links row. The app opens
    /// a searchable picker of every known project so a note can be attached to one without a live session.</summary>
    public event Action? ProjectNotesRequested;

    /// <summary>Raised when the user toggles the whole-machine metrics strip from the right-click menu;
    /// carries the desired new enabled state for the app to persist and apply.</summary>
    public event Action<bool>? SystemMetricsToggleRequested;

    /// <summary>"Analyse resource usage…": open the resource monitor (docs/resource-diagnostics-plan.md).</summary>
    public event Action? ResourceAnalysisRequested;

    /// <summary>Raised when the user toggles the account-usage strip from the right-click menu; carries
    /// the desired new enabled state for the app to persist and apply.</summary>
    public event Action<bool>? UsageToggleRequested;

    /// <summary>Raised when the user picks "Show QR code" for a remote-controlled session. The QR window
    /// is Phase 5; this wires only the trigger. Internal — <see cref="ClaudeSession"/> is Core-internal.</summary>
    internal event Action<ClaudeSession>? QrRequested;

    /// <summary>Raised when the user picks "Git graph…" for a session. The app opens the git Tree window
    /// on the session's working directory. Shown on any repo row (a cheap repo check) — no global toggle.
    /// Internal — <see cref="ClaudeSession"/> is Core-internal.</summary>
    internal event Action<ClaudeSession>? ViewTreeRequested;

    /// <summary>Raised when the user picks "Open in GitKraken" for a session. The app opens the session's
    /// working directory in GitKraken (via its CLI) and brings the GitKraken window forward. Gated by
    /// <see cref="_gitKrakenAvailable"/> and a cheap repo check. Internal — <see cref="ClaudeSession"/> is
    /// Core-internal.</summary>
    internal event Action<ClaudeSession>? OpenInGitKrakenRequested;

#if DEBUG
    /// <summary>DEBUG-only: raised when the developer picks one of the PR-glyph right-click test items. The
    /// carried session already has its <see cref="ClaudeSession.PullRequest"/> forced to the state/reviews to
    /// preview, and the <see cref="NotificationKind"/> says which alert to drive, so the app can exercise the
    /// real PR notification + banner path on demand. Never present in a release build.</summary>
    internal event Action<ClaudeSession, NotificationKind>? DebugTestPrEventRequested;
#endif

    /// <summary>Whether external (ntfy) notifications are switched on globally — gates the right-click
    /// enable/disable item. (The per-row mail glyph reads the session's own state.)</summary>
    public void SetExternalNotificationsAvailable(bool available)
    {
        if (_externalNotifyAvailable == available) return;
        _externalNotifyAvailable = available;
        InvalidateVisual();
    }

    /// <summary>The current Quiet-mode deadline (or null when off), so the header menu can show the remaining
    /// time and toggle it off, and the arcade shortcut can hide while quiet. Set from <c>AppSettings.QuietUntil</c>
    /// through <see cref="Perch.Avalonia.Services.OverlaySettingsGates"/>.</summary>
    public void SetQuietUntil(DateTime? until)
    {
        if (_quietUntil == until) return;
        _quietUntil = until;
        InvalidateVisual();
    }

    /// <summary>Whether GitKraken's CLI was found on PATH — gates the right-click "Open in GitKraken" item
    /// (which also requires the session's cwd to be a git repo). Set once at startup; GitKraken installs
    /// its CLI onto PATH via Preferences → CLI.</summary>
    public void SetGitKrakenAvailable(bool available)
    {
        if (_gitKrakenAvailable == available) return;
        _gitKrakenAvailable = available;
        InvalidateVisual();
    }

    // Dwell tooltips: hovering an info glyph (thermometer / stuck-warning / task-count / metrics bars)
    // or the usage strip for ~750ms pops a hint. A single timer serves whichever the cursor last
    // settled on; moving to a different (or no) target restarts it and hides the current tip.
    private enum TipKind { None, Usage, Thermo, Warn, Task, BackgroundTasks, Metrics, Media, Mic, Pr, Jira, Worktree, Dir, Origin, NoteButton, SocialStatus, ReactionSummary, Game, Roost, Recent, Compact, GitHub, Remembar, Todos, FeedHead, FeedMore, SprigLine, SprigRow, Dnd, DockTile, Temperature }
    private TipKind _tipKind = TipKind.None;
    private int _tipRow = -1;
    private DispatcherTimer? _dwellTimer;
    private OverlayTooltip? _tooltip;

    // Which group header a row is, if any.
    private enum RowHeader { None, Autonomous }

    // A flat render row: a parent session, one of its sub-agents, or the "Autonomous" group header. Depth is the
    // sub-agent's nesting level (1 = a session's direct child, 2 = a sub-agent's own child, …), driving its indent in
    // the tree; 0 for session and header rows. SectionCount is a header's count.
    private readonly record struct DisplayRow(ClaudeSession? Session, SubAgent? Sub, int SectionCount = -1, int Depth = 0,
        RowHeader Header = RowHeader.None)
    {
        public bool IsSubAgent => Sub != null;
        public bool IsSectionHeader => Header != RowHeader.None;
    }

    /// <summary>When on, idle teammates are dropped from the roster (only working ones show). Wired to
    /// the Settings toggle in 4.17; a hidden teammate reappears the moment it starts working again.</summary>
    public void SetHideInactiveTeamMembers(bool hide)
    {
        if (_hideInactiveTeamMembers == hide) return;
        _hideInactiveTeamMembers = hide;
        Update(_sessions); // rebuild the render list under the new gate
    }

    /// <summary>Feeds the latest session list (on the UI thread) and rebuilds the render list.</summary>
    public void Update(IReadOnlyList<ClaudeSession> sessions)
    {
        _sessions = sessions;
        RelinkSprigSessions();

        // A session the daemon roster claims belongs to the "daemon" strip below the rows, not here —
        // its hooks may still write an ordinary session file, and rendering it twice would be worse
        // than either place alone.
        var daemonIds = _daemonWorkers.Count == 0
            ? null
            : _daemonWorkers.Select(w => w.SessionId).ToHashSet();

        // A not-running Perch session keeps its row but isn't a running session: the header tally and the dense strip
        // count only what has a process.
        _countedSessions = daemonIds is null && !sessions.Any(s => s.IsDormant)
            ? sessions
            : sessions.Where(s => !s.IsDormant && daemonIds?.Contains(s.SessionId) != true).ToList();

        // Interactive sessions render at the top (terminal *and* Claude Desktop sessions — both have a
        // human driving them); only background/SDK-driven ones group under the collapsible "Autonomous"
        // section. Each partition sorted by display name.
        var interactive = sessions.Where(s => !s.IsBackground && daemonIds?.Contains(s.SessionId) != true)
            .OrderBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        var background = sessions.Where(s => s.IsBackground && daemonIds?.Contains(s.SessionId) != true)
            .OrderBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();

        var rows = new List<DisplayRow>();
        foreach (var s in interactive) AddSessionRows(rows, s);

        if (background.Count > 0)
        {
            rows.Add(new DisplayRow(null, null, background.Count, Header: RowHeader.Autonomous));
            if (_autonomousExpanded)
                foreach (var s in background) AddSessionRows(rows, s);
        }
        else _autonomousExpanded = false;

        _rows = rows;
        // Deliberately *not* collapsing when the session list empties. The panel keeps its strips at zero
        // sessions (see Draw), so an empty roster is still worth having open — and clearing _expanded would
        // throw away the user's expand state every time the last session ended.

        // Stop the attention flash once nothing needs attention, is awaiting input, or has an API error.
        // Daemon sessions are excluded: no visible row shows their state, so one mustn't hold the flash.
        if (_attentionFlash && _countedSessions.All(s =>
                s.Status is not (SessionStatus.NeedsAttention or SessionStatus.AwaitingInput or SessionStatus.ApiError)))
            StopAttention();

        RecomputeMismatches();
        UpdateTickTimer();
        RemeasurePanel();
    }

    // A session's row plus its running sub-agent / teammate subtree, walked depth-first in draw order so
    // each parent is immediately followed by its (indented) children.
    private void AddSessionRows(List<DisplayRow> rows, ClaudeSession session)
    {
        rows.Add(new DisplayRow(session, null));
        AddSubTree(rows, session, session.SubAgents, 1);
        // PR checks are surfaced only in the glyph's aggregate dot, hover tooltip, and click flyout — never
        // as overlay child rows.
    }

    // Appends one level of the sub-agent tree, then recurses into each node's children unless the node is
    // collapsed. Ordering per level matches the flat layout it replaces: teammates first, working before
    // idle, then by name.
    private void AddSubTree(List<DisplayRow> rows, ClaudeSession session, IReadOnlyList<SubAgent> subs, int depth)
    {
        var ordered = subs
            .Where(s => !_hideInactiveTeamMembers || !(s.IsTeammate && s.IsIdle))
            .OrderByDescending(s => s.IsTeammate)
            .ThenBy(s => s.IsTeammate && s.IsIdle)
            .ThenBy(s => s.Name ?? s.Description, StringComparer.OrdinalIgnoreCase);
        foreach (var sub in ordered)
        {
            rows.Add(new DisplayRow(session, sub, Depth: depth));
            if (sub.Children.Count > 0 && !_collapsedAgents.Contains(sub.AgentId))
                AddSubTree(rows, session, sub.Children, depth + 1);
        }
    }

    // How many descendants a node hides when collapsed — the "+N" badge on its row. Counts the whole
    // subtree, honouring the same idle-teammate gate as the visible rows so the number matches.
    private int HiddenDescendantCount(SubAgent sub)
    {
        int n = 0;
        foreach (var c in sub.Children)
        {
            if (_hideInactiveTeamMembers && c.IsTeammate && c.IsIdle) continue;
            n += 1 + HiddenDescendantCount(c);
        }
        return n;
    }

    private double HeightOf(DisplayRow row) =>
        row.IsSectionHeader ? SectionRowHeight :
        row.IsSubAgent ? SubRowHeight :
        SessionRowHeight(row.Session!);

    // A session row is a fixed RowHeight: the name plus one optional sub-line (activity/elapsed). A note is
    // shown only as a glyph (hover for the text), so it no longer adds a line or grows the row. Compact rows have
    // no sub-line, so they're one line high.
    private double SessionRowHeight(ClaudeSession s) => _compactRows ? CompactRowHeight : RowHeight;

    // The live second-line content (activity phrase + elapsed timer) for a session, or (null, null) when
    // it has none. Single source of truth so the measured row height and the painted layout can't drift.
    private (string? activity, string? elapsed) SecondLineContent(ClaudeSession session)
    {
        bool running  = session.Status == SessionStatus.Running;
        bool awaiting = session.Status == SessionStatus.AwaitingInput && _showWaitingTimer;
        string? activity = running
            ? (session.CurrentTask?.ActiveForm is { Length: > 0 } af ? af : session.Activity)
            : awaiting ? "waiting on you" : null;
        string? elapsed  = running ? session.RunningElapsedLabel()
                         : awaiting ? session.AwaitingElapsedLabel() : null;
        return (activity, elapsed);
    }

    // The closed dense strip: the rounded panel + border (or attention chase), then the controller's
    // icon-and-status-dots strip. Mirrors the OverlayForm.OnPaint closed-strip branch.
    private double DrawStrip(DrawingContext? ctx, double width)
    {
        double h = ctx != null ? Bounds.Height : _denseCtl.StripHeightDip();
        if (ctx != null)
        {
            var pr = new Rect(0.5, 0.5, width - 1, h - 1);
            if (_attentionFlash) { OverlayDraw.Panel(ctx, pr, BgBrush, null, Corner); DrawChaseBorder(ctx, pr, ChaseColor); }
            else OverlayDraw.Panel(ctx, pr, BgBrush, BorderPen, Corner);
            _denseCtl.PaintStrip(ctx, width);
            DrawInstanceBorder(ctx, width, h);
        }
        return h;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // In dense mode the window's size is set explicitly (SizeToContent off), so the content is
        // measured to the window client size the controller placed — return that. Floating auto-sizes.
        if ((_denseCtl.IsDense || _docked) && double.IsFinite(availableSize.Width) && double.IsFinite(availableSize.Height)
            && availableSize is { Width: > 0, Height: > 0 })
            return availableSize;
        return new(CurrentFloatingWidth, Draw(null, CurrentFloatingWidth));
    }

    public override void Render(DrawingContext ctx)
    {
        _anyMismatchThisFrame = false;
        _anySpinnerThisFrame = false;
        _anyHeatThisFrame = false;
        Draw(ctx, Bounds.Width);
        UpdatePulseTimer();
        UpdateTickTimer();
    }

    // Measure-or-paint: returns the content height; paints only when ctx is non-null.
    private double Draw(DrawingContext? ctx, double width)
    {
        // Remember the width this measure/paint pass lays out at, so width-dependent section heights (the
        // condensed usage chip grid) measure at the same width they paint at — Draw is the one entry both
        // the measure (ctx null) and the paint go through.
        _layoutWidth = width;

        // Docked collapsed: a narrow full-height reserved strip showing status counts (dense-strip art).
        if (_docked && _dockCollapsed) return DrawDockedStrip(ctx, width);
        if (_denseCtl.IsClosedStrip) return DrawStrip(ctx, width);

        // The open panel shows its strips whether or not any sessions are running — an empty roster just
        // contributes no session rows, so the panel reads as "here are your limits, links and branches;
        // no Claude is working right now".
        bool showBody = ShowFullPanel;

        // The update progress strip rides under the header even when the panel is collapsed to it.
        double height = BodyTop;
        if (showBody) height += PanelBodyHeight();
        // The outage footer sits below everything; shown only when enabled and there's an issue. Reached
        // only past the closed-strip early-return, so the header is always present to anchor it to.
        bool showFooter = ShowFooter;
        if (showFooter) height += FooterHeight;

        if (ctx != null)
        {
            // Docked mode paints a full-height, square-cornered column flush to the edge; floating paints a
            // content-height rounded panel. The content lays out from the top identically either way.
            double panelH = _docked ? Bounds.Height : height;
            double corner = _docked ? 0 : Corner;

            // While attention is flashing, the 1px border is replaced by the animated chase (drawn under
            // the content, so the header/rows paint over its inward bloom).
            var panelRect = new Rect(0.5, 0.5, width - 1, panelH - 1);
            if (_attentionFlash)
            {
                OverlayDraw.Panel(ctx, panelRect, BgBrush, null, corner);
                DrawChaseBorder(ctx, panelRect, ChaseColor);
            }
            else
            {
                OverlayDraw.Panel(ctx, panelRect, BgBrush, BorderPen, corner);
            }
            DrawHeader(ctx, width);
            if (_autoCloseActive) DrawAutoCloseBar(ctx, width);
            if (UpdateInProgress) DrawUpdateStrip(ctx, width);

            if (showBody)
            {
                // Clip the body to the panel's rounded rect so the bottom-most element (a hovered last row
                // with no strip beneath it, or a daemon/mic/media strip) follows the rounded corners instead
                // of squaring off past them. Same trick the outage footer uses for its bottom corners.
                using var _bodyClip = ctx.PushClip(new RoundedRect(panelRect, corner));

                // Glyph hit-rects are rebuilt from scratch each paint; DrawSessionRow repopulates them
                // for any row that actually shows the glyph.
                _artifactRects.Clear();
                _mdRects.Clear();
                _thermoRects.Clear();
                _warnRects.Clear();
                _taskRects.Clear();
                _bgTaskRects.Clear();
                _metricsRects.Clear();
                _noteRects.Clear();
                _originRects.Clear();
                _originLabels.Clear();
                _prRects.Clear();
                _jiraRects.Clear();
                _worktreeRects.Clear();
                _sprigRowRects.Clear();
                _dirRects.Clear();
                _subChevronRects.Clear();

                // Paint every visible section at the top recorded by the preceding measure pass, in the user's
                // chosen order. _sectionTop was populated by PanelBodyHeight() above. See OverlayCanvas.Sections.cs.
                foreach (var s in _sectionOrder)
                    if (_sectionTop.TryGetValue(s, out var sectionTop))
                        PaintSection(ctx, width, s, sectionTop);

                // Rearrange mode (Settings preview only): draw the grips and the drop-insertion indicator.
                if (RearrangeMode) DrawRearrangeAffordances(ctx, width);
            }

            // Drop stale hit-rects for any section that wasn't painted this pass (its glyphs are gone, so a
            // click must not still land on where it used to be).
            if (!showBody || !SectionVisible(OverlaySection.QuickLinks)) _noteButtonRect = default;
            if (!showBody || !SectionVisible(OverlaySection.Hypertree)) _hypertreeRect = default;
            if (!showBody || !SectionVisible(OverlaySection.Sprig)) ClearSprigHitRects();
            if (!showBody || !MicStripVisible) ClearMicHitRects();
            if (!showBody || !MediaStripVisible) ClearMediaHitRects();
            if (!showBody || !FeedStripVisible) ClearSocialRegionHitRects();
            if (!showBody || !SocialSignInStripVisible) ClearSocialHitRect();

            if (showFooter) DrawStatusFooter(ctx, width, height);
            else _footerRect = default;

            // Docked expanded: a bottom edge pull-tab to collapse the column (mirrors the collapsed strip's
            // expand tab, in the same spot). Drawn outside the body clip so it rides over the content edge.
            if (_docked) DrawDockToggleHandle(ctx, width, panelH, expanded: true);

            // A faint grip hint on whichever edge the pointer is over, so the drag-to-resize affordance is
            // discoverable. Painted last so body content can't cover it.
            if (_hoverResizeEdge != ResizeEdge.None) DrawResizeGripHint(ctx, width, panelH);

            DrawInstanceBorder(ctx, width, panelH);
        }

        return height;
    }

    // Three small dots stacked at the hovered edge — the standard "grab to resize" motif — shown only while the
    // pointer is over a grip zone. Uses the muted glyph fill so it reads as chrome, not content.
    private void DrawResizeGripHint(DrawingContext ctx, double width, double panelH)
    {
        bool rightEdge = _hoverResizeEdge == ResizeEdge.FloatingRight
                         || (_hoverResizeEdge == ResizeEdge.Docked && _dockSide == HAnchor.Left);
        double cx = rightEdge ? width - ResizeGripWidth / 2.0 : ResizeGripWidth / 2.0;
        double cy = panelH / 2.0;
        for (int i = -1; i <= 1; i++)
            ctx.DrawEllipse(MutedBrush, null, new Point(cx, cy + i * 5), 1.1, 1.1);
    }

    // A 2px marker border hugging the panel so an isolated instance can't be confused with a running
    // installed Perch: light blue under replay (takes precedence), else hot pink for a dev build, else
    // none. Inset a touch so the stroke sits fully inside the window bounds, and painted last so it rides
    // over the content edges.
    private void DrawInstanceBorder(DrawingContext ctx, double width, double height)
    {
        var pen = ReplayMode ? ReplayBorderPen : AppProfile.IsDev ? DevBorderPen : null;
        if (pen == null) return;
        // A dev build's pink border sits on top of the attention chase and hid it, so while the chase runs the
        // chase itself is drawn pink instead (see ChaseColor) and this static border steps aside.
        if (_attentionFlash && !ReplayMode) return;
        var r = new Rect(1, 1, width - 2, height - 2);
        if (r.Width <= 0 || r.Height <= 0) return;
        OverlayDraw.Panel(ctx, r, null, pen, _docked ? 0 : Corner - 1);
    }

    private void DrawHeader(DrawingContext ctx, double width)
    {
        double midY = HeaderHeight / 2;

        double brandRight = HorizPad;
        const double iconSize = 18;
        if (QuietActive)
        {
            // Quiet mode: the bird's asleep — swap the logo for a 💤 glyph, centred in the same box (the brand
            // hit-rect stays put so the long-press-to-arcade gesture still lands where the logo was).
            _brandRect = new Rect(HorizPad, midY - iconSize / 2, iconSize, iconSize);
            var zzz = OverlayDraw.Emoji("\U0001F4A4", 14, MutedBrush);
            OverlayDraw.EmojiCentered(ctx, zzz, _brandRect.Center.X, _brandRect.Center.Y, 14);
            brandRight = HorizPad + iconSize + 5;
        }
        else if (Brand is { })
        {
            _brandRect = new Rect(HorizPad, midY - iconSize / 2, iconSize, iconSize);
            ctx.DrawImage(Brand, _brandRect);
            brandRight = HorizPad + iconSize + 5;
        }

        var label = ReplayMode
            ? OverlayDraw.Text("Perch - Replay", 11, ReplayBlueBrush)
            : AppProfile.IsDev
                ? OverlayDraw.Text("Perch - DEV", 11, DevPinkBrush)
                : OverlayDraw.Text("Perch", 11, MutedBrush);
        OverlayDraw.TextLeftMid(ctx, label, brandRight, midY);
        brandRight += label.Width;

        double sepX = brandRight + 4;
        ctx.DrawEllipse(MutedBrush, null, new Point(sepX + 2, midY), 2, 2);
        double x = sepX + 10;

        // Counted over the non-daemon view: a headless background worker isn't an "instance" up here.
        if (_countedSessions.Count == 0)
        {
            OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text("no sessions", 11, MutedBrush), x, midY);
        }
        else
        {
            int running   = _countedSessions.Count(s => s.Status == SessionStatus.Running);
            int attention = _countedSessions.Count(s => s.Status == SessionStatus.NeedsAttention);
            int awaiting  = _countedSessions.Count(s => s.Status == SessionStatus.AwaitingInput);
            int apiError  = _countedSessions.Count(s => s.Status == SessionStatus.ApiError);
            int idle      = _countedSessions.Count(s => s.Status == SessionStatus.Idle);

            x = DrawStatusPill(ctx, x, midY, apiError,  ApiErrorColor,  ApiErrorColor);
            x = DrawStatusPill(ctx, x, midY, awaiting,  AwaitingColor,  AwaitingColor);
            x = DrawStatusPill(ctx, x, midY, running,   RunningColor,   FgColor);
            x = DrawStatusPill(ctx, x, midY, attention, AttentionColor, AttentionColor);
            if (running == 0 && attention == 0 && awaiting == 0 && apiError == 0)
                DrawStatusPill(ctx, x, midY, idle, IdleColor, IdleColor);
        }

        // Right cluster. Docked shows a single collapse chevron pointing toward the docked edge — the dense
        // toggle glyph has no meaning here (dense is a Floating-mode affordance), and a header click collapses
        // the column. Floating keeps the dense toggle glyph + (floating only) the expand chevron: the glyph
        // points along the docked edge; clicking it enters dense from floating, or leaves it from the popup.
        double clusterLeft = width - HorizPad - IconBoxW;
        if (_docked)
        {
            var rect = SideIconRect(width);
            var chev = OverlayDraw.Text(_dockSide == HAnchor.Left ? "‹" : "›", 14, MutedBrush);
            OverlayDraw.TextLeftMid(ctx, chev, rect.Left + (rect.Width - chev.Width) / 2, midY);
            clusterLeft = rect.Left;
        }
        else
        {
            DrawSideCollapseIcon(ctx, SideIconRect(width), reversed: _denseCtl.IsDense ^ (_denseCtl.Side == DenseSide.Left));

            // Shown regardless of the session count: the panel below has content (limits, quick links,
            // Hypertree) even with an empty roster, so the expand affordance has to be reachable at zero
            // sessions too — otherwise a collapse there could never be undone.
            if (!_denseCtl.IsDense)
            {
                var chevron = OverlayDraw.Text(_expanded ? "▲" : "▼", 9, MutedBrush);
                double chevX = clusterLeft - IconGap - chevron.Width;
                OverlayDraw.TextLeftMid(ctx, chevron, chevX, midY);
                clusterLeft = chevX;
            }
        }

        // Update badge — only while an update is pending. Drawn in the perch-logo colour so it stands out
        // from the muted glyphs; clicking it (see RouteClick) applies the update. Greyed out while that update
        // is already running (the progress strip under the header shows how far along it is).
        if (_updateAvailable)
        {
            double ux = clusterLeft - IconGap - IconBoxW;
            double uy = (HeaderHeight - IconBoxH) / 2;
            _updateIconRect = new Rect(ux, uy, IconBoxW, IconBoxH);
            DrawUpdateIcon(ctx, _updateIconRect, _hoveredUpdateIcon, disabled: UpdateInProgress);
            clusterLeft = ux;
        }
        else
        {
            _updateIconRect = default;
        }

        // Do Not Disturb button (opt-in): the cluster's leftmost glyph, so it never shifts the fixed ones.
        DrawDndButton(ctx, clusterLeft);
    }

    // The update badge: a filled perch-orange disc with a white "download" arrow (a down arrow over a
    // short tray line), brightened a touch while hovered and faded to grey while disabled. Mirrors the
    // WinForms OverlayForm badge.
    private static void DrawUpdateIcon(DrawingContext ctx, Rect r, bool hovered, bool disabled)
    {
        var fill = disabled ? OverlayDraw.Brush(MutedColor, 0.45) : hovered ? UpdateHover : UpdateBrush;
        ctx.DrawEllipse(fill, null, r.Center, r.Width / 2, r.Height / 2);

        var pen = OverlayDraw.Pen(disabled ? OverlayDraw.Brush(Colors.White, 0.6) : Brushes.White, 1.5,
            lineCap: PenLineCap.Round);
        double cx = r.Left + r.Width / 2;
        double midY = r.Top + r.Height / 2;
        double top = midY - 4, bot = midY + 2;
        ctx.DrawLine(pen, new Point(cx, top), new Point(cx, bot));                     // arrow shaft
        ctx.DrawLine(pen, new Point(cx - 3, bot - 3), new Point(cx, bot));             // arrowhead
        ctx.DrawLine(pen, new Point(cx + 3, bot - 3), new Point(cx, bot));
        ctx.DrawLine(pen, new Point(cx - 3, midY + 4), new Point(cx + 3, midY + 4));   // tray line
    }

    private Rect SideIconRect(double width)
    {
        double top = (HeaderHeight - IconBoxH) / 2;
        return new Rect(width - HorizPad - IconBoxW, top, IconBoxW, IconBoxH);
    }

    private static double DrawStatusPill(DrawingContext ctx, double x, double midY, int count,
                                         Color dotColor, Color textColor)
    {
        if (count == 0) return x;
        ctx.DrawEllipse(OverlayDraw.Brush(dotColor), null, new Point(x + 4, midY), 4, 4);
        x += 12;
        var label = OverlayDraw.Text(count.ToString(), 12, OverlayDraw.Brush(textColor), FontWeight.Bold);
        OverlayDraw.TextLeftMid(ctx, label, x, midY);
        return x + label.Width + 8;
    }

    private static void DrawSideCollapseIcon(DrawingContext ctx, Rect r, bool reversed)
    {
        var pen = OverlayDraw.Pen(MutedBrush, 1.6, lineCap: PenLineCap.Round);
        double midY = r.Top + r.Height / 2;
        double pad = 3, left = r.Left + pad, right = r.Right - pad, headLen = 4;

        if (!reversed)
        {
            double pipeX = right, shaftEnd = pipeX - 2;
            ctx.DrawLine(pen, new Point(left, midY), new Point(shaftEnd, midY));
            ctx.DrawLine(pen, new Point(shaftEnd - headLen, midY - headLen), new Point(shaftEnd, midY));
            ctx.DrawLine(pen, new Point(shaftEnd - headLen, midY + headLen), new Point(shaftEnd, midY));
            ctx.DrawLine(pen, new Point(pipeX, r.Top + pad), new Point(pipeX, r.Bottom - pad));
        }
        else
        {
            double pipeX = left, shaftEnd = pipeX + 2;
            ctx.DrawLine(pen, new Point(right, midY), new Point(shaftEnd, midY));
            ctx.DrawLine(pen, new Point(shaftEnd + headLen, midY - headLen), new Point(shaftEnd, midY));
            ctx.DrawLine(pen, new Point(shaftEnd + headLen, midY + headLen), new Point(shaftEnd, midY));
            ctx.DrawLine(pen, new Point(pipeX, r.Top + pad), new Point(pipeX, r.Bottom - pad));
        }
    }

    // ── System metrics strip ─────────────────────────────────────────────────
    // Two bars just under the header: whole-machine CPU and physical-RAM load, drawn with the same
    // shared renderer as the usage bars so the two strips read alike. The percentage doubles as the
    // fill and is coloured by load (green → red). Shows em-dashes until the first real sample lands
    // (CPU needs two samples to produce a reading).
    private void DrawSystemMetricsStrip(DrawingContext ctx, double width)
    {
        bool has = _sysMetrics.HasData;
        double top = SystemInfoTop + 2;
        if (_sysTimeline)
        {
            DrawSysTimeline(ctx, width, top,            "CPU", has ? _sysMetrics.CpuPercent : null, _cpuTimeline);
            DrawSysTimeline(ctx, width, top + TempRowH, "RAM", has ? _sysMetrics.RamPercent : null, _ramTimeline);
        }
        else
        {
            double barsRight = SysBarsRight(width);
            DrawSysBar(ctx, barsRight, top,                "CPU", has ? _sysMetrics.CpuPercent : null);
            DrawSysBar(ctx, barsRight, top + BarRowHeight, "RAM", has ? _sysMetrics.RamPercent : null);
        }
        DrawTemperatureChip(ctx, width);

        // A thin grey rule separating the system strip from the usage strip below — only when the usage strip
        // sits directly beneath it (they may no longer be neighbours once sections are reordered). Floated a
        // few px above the boundary so the clearance reads even.
        if (NextVisibleSection(OverlaySection.SystemInfo) == OverlaySection.ClaudeMetrics)
        {
            double sepY = SystemInfoTop + SysMetricsHeight - 4;
            ctx.DrawLine(OverlayDraw.Pen(OverlayDraw.Brush(SepColor), 1),
                new Point(HorizPad, sepY), new Point(width - HorizPad, sepY));
        }
    }

    private void DrawSysBar(DrawingContext ctx, double right, double rowTop, string caption, double? percent) =>
        UsageBarRenderer.Draw(ctx, HorizPad, right, rowTop + BarRowHeight / 2,
            caption, percent, expectedPct: null, stale: false, 10, 10,
            MutedColor, UsageTrackColor, ExpectedMarkColor, BgColor,
            captionW: 46, pctW: 34, trackH: 7);

    // ── Usage bars ─────────────────────────────────────────────────────────────
    // Bars below the header (or the metrics strip, when shown) when expanded: the 5-hour ("Session") and
    // 7-day ("Weekly") rate-limit windows, plus one per model-scoped weekly window the endpoint reports
    // (e.g. Fable). Dimmed when the reading is stale/unavailable.
    // Section tops now come from the ordered layout (PanelBodyHeight populates _sectionTop), not a fixed chain,
    // so a reordered section paints and hit-tests where it actually sits. 0 when the section isn't laid out
    // (not visible) — callers all guard on the matching *Visible check before trusting the value.
    private double SystemInfoTop => _sectionTop.GetValueOrDefault(OverlaySection.SystemInfo);
    private double UsageStripTop => _sectionTop.GetValueOrDefault(OverlaySection.ClaudeMetrics);

    // Height = the expanded (full-bars) accounts stacked, then the collapsed accounts as a chip grid. Each
    // expanded set contributes its heading row + bars (5h + 7d, one per scoped window, plus a credits bar
    // when enabled) + a trailing gap; the chip grid adds rows × chip height. UpdateUsage / a collapse toggle
    // relayout when this changes.
    private double UsageStripHeight
    {
        get
        {
            double h = UsageStripPad;
            foreach (var set in ExpandedUsageSets)
                h += UsageHeaderHeight + SetBarCount(set) * BarRowHeight + UsageSetGap;

            var collapsed = CollapsedUsageSets.ToList();
            if (collapsed.Count > 0)
            {
                var g = ComputeChipGrid(PanelContentWidth, collapsed);
                h += g.Rows * g.ChipH + Math.Max(0, g.Rows - 1) * ChipGap;
                // A little breathing room between the stacked bars above and the chips (only when both show).
                if (ExpandedUsageSets.Any()) h += ChipGap;
            }
            return h;
        }
    }

    // The chip grid geometry for a set of collapsed accounts — computed once and shared by the height getter
    // and the paint so the measured height and the painted layout can't drift. The column WIDTH is fixed by
    // how many ChipMinWidth-or-wider tiles fit the content width — so a single chip stays that compact width
    // (e.g. ~half the panel), it doesn't stretch to fill the row. Every chip is sized to the tallest set's
    // bar count so the rows line up.
    private readonly record struct ChipGrid(int Cols, int Rows, double ChipW, double ChipH, double Left);
    private ChipGrid ComputeChipGrid(double width, IReadOnlyList<OrgUsage> sets)
    {
        int count = Math.Max(1, sets.Count);
        double avail = Math.Max(ChipMinWidth, width - 2 * HorizPad);
        // Column count is how many tiles fit the width — NOT clamped to the chip count, so one lone chip keeps
        // the same compact column width the grid would give it rather than expanding across the whole strip.
        int cols = Math.Max(1, (int)((avail + ChipGap) / (ChipMinWidth + ChipGap)));
        int rows = (count + cols - 1) / cols;
        double chipW = (avail - (cols - 1) * ChipGap) / cols;

        int maxBars = 0;
        foreach (var set in sets) maxBars = Math.Max(maxBars, SetBarCount(set));
        double barsH = maxBars > 0 ? maxBars * ChipBarH + (maxBars - 1) * ChipBarGap : 0;
        double chipH = ChipPadV * 2 + ChipNameH + barsH;

        return new ChipGrid(cols, rows, chipW, chipH, HorizPad);
    }

    // The width the current Draw pass is laying out at (stashed at the top of Draw). Used to measure the
    // chip grid so its height matches the paint. Falls back to the control bounds before the first Draw.
    private double _layoutWidth;
    private double PanelContentWidth => _layoutWidth > 0 ? _layoutWidth : Math.Max(0, Bounds.Width);

    private void DrawUsageBars(DrawingContext ctx, double width)
    {
        var now = DateTime.Now;
        _usageSetBounds.Clear();
        _usageToggleRects.Clear();
        _loginButtonRects.Clear();
        double rowTop = UsageStripTop + 2;

        // 1. Expanded accounts: the full stacked bars, one block per account (active accounts by default).
        foreach (var set in ExpandedUsageSets)
        {
            var u = set.Usage;
            bool stale = u.IsStale(now);
            double setTop = rowTop;

            // Any sign-in alert takes the heading row's right; the name gives way to it.
            double chipsLeft = DrawAuthChips(ctx, u.Auth, width - HorizPad, rowTop + UsageHeaderHeight / 2, now);
            double nameMaxW = Math.Max(12, chipsLeft - HorizPad - (chipsLeft < width - HorizPad ? AuthChipGap : 0));

            // The org's name heads its set of bars. It — and only it — is the collapse target: a pill-sized
            // hit box around the name, so clicking the bars never collapses the account and the hover wash
            // stays on the name rather than washing the whole band.
            var nameFt = OverlayDraw.Text(OverlayDraw.Truncate(set.Header, 10.5, nameMaxW, FontWeight.SemiBold),
                10.5, FgBrush, FontWeight.SemiBold);
            var nameRect = new Rect(HorizPad - 4, setTop,
                Math.Min(width - 2 * (HorizPad - 4), nameFt.Width + 8), UsageHeaderHeight);
            if (ReferenceEquals(_hoveredUsageSet, set))
                OverlayDraw.Panel(ctx, new Rect(nameRect.X, nameRect.Y + 1, nameRect.Width, nameRect.Height - 2),
                    ChipHoverBrush, null, 5);
            OverlayDraw.TextLeftMid(ctx, nameFt, HorizPad, rowTop + UsageHeaderHeight / 2);
            _usageToggleRects.Add((nameRect, set));
            rowTop += UsageHeaderHeight;
            double barsTop = rowTop;

            if (_usageEnabled)
            {
                // Expected-rate is always on — the pace marker + pace-relative colouring are core to the bar.
                double? sessionExpected = UsageBarRenderer.ElapsedPercent(u.FiveHourResetsAt, TimeSpan.FromHours(5));
                double? weeklyExpected  = UsageBarRenderer.ElapsedPercent(u.SevenDayResetsAt, TimeSpan.FromDays(7));
                DrawUsageBar(ctx, width, rowTop,                "5h", u.FiveHourPercent, sessionExpected, stale);
                DrawUsageBar(ctx, width, rowTop + BarRowHeight, "7d", u.SevenDayPercent, weeklyExpected,  stale);
                rowTop += BarRowHeight * 2;

                foreach (var s in u.Scoped)
                {
                    double? expected = UsageBarRenderer.ElapsedPercent(s.ResetsAt, TimeSpan.FromDays(7));
                    DrawUsageBar(ctx, width, rowTop, UsageLabels.Short(s.Label), s.Percent, expected, stale);
                    rowTop += BarRowHeight;
                }
            }

            // The monthly extra-usage spend bar sits at the foot of the set: fill = spent/limit, dollars on
            // the right instead of a percentage, and no pace marker (the window has no reported reset).
            if (SpendBarFor(set))
            {
                var e = u.ExtraUsage!;
                UsageBarRenderer.Draw(ctx, HorizPad, width - HorizPad, rowTop + BarRowHeight / 2,
                    "$", e.Percent, expectedPct: null, stale, 10, 10,
                    MutedColor, UsageTrackColor, ExpectedMarkColor, BgColor,
                    captionW: 24, pctW: 90, trackH: 7, valueText: e.Compact);
                rowTop += BarRowHeight;
            }

            if (rowTop > barsTop)
                DrawSignInOverlay(ctx, new Rect(HorizPad, barsTop, width - 2 * HorizPad, rowTop - barsTop), set, now, compact: false);

            rowTop += UsageSetGap;
            // A full-width band from this set's heading to the next — the hover/click resolves by Y here.
            _usageSetBounds.Add((new Rect(0, setTop, width, rowTop - setTop), set));
        }

        // 2. Collapsed accounts (idle-by-default, or ones the user collapsed): a wrapping chip grid below.
        var collapsed = CollapsedUsageSets.ToList();
        if (collapsed.Count > 0)
        {
            if (rowTop > UsageStripTop + 2) rowTop += ChipGap;   // breathing room after the stacked bars
            DrawUsageChips(ctx, width, now, collapsed, rowTop);
        }
    }

    // The collapsed view: one tiny chip per account, laid out in a wrapping grid. Each chip is the org's name
    // over its metric bars drawn miniature (no captions, no percentages) but keeping the severity colour and
    // the expected-pace tick — the whole idle estate at a glance. Clicking a chip expands that account.
    private void DrawUsageChips(DrawingContext ctx, double width, DateTime now, IReadOnlyList<OrgUsage> sets, double top)
    {
        var g = ComputeChipGrid(width, sets);
        int col = 0;
        double x = g.Left, y = top;

        foreach (var set in sets)
        {
            var chip = new Rect(x, y, g.ChipW, g.ChipH);
            DrawUsageChip(ctx, chip, set, now);
            _usageSetBounds.Add((chip, set));
            _usageToggleRects.Add((chip, set));   // the whole compact tile expands the account

            if (++col >= g.Cols) { col = 0; x = g.Left; y += g.ChipH + ChipGap; }
            else x += g.ChipW + ChipGap;
        }
    }

    private void DrawUsageChip(DrawingContext ctx, Rect chip, OrgUsage set, DateTime now)
    {
        var u = set.Usage;
        bool stale = u.IsStale(now);
        bool hovered = ReferenceEquals(_hoveredUsageSet, set);

        // A faint tile, brightened on hover so the click-to-expand affordance reads.
        OverlayDraw.Panel(ctx, chip, hovered ? ChipHoverBrush : ChipFillBrush, null, 5);

        double innerL = chip.X + ChipPadH, innerR = chip.Right - ChipPadH;
        double barW = Math.Max(6, innerR - innerL);

        // Org name (truncated to the chip), dimmed when the reading is stale; any sign-in alert sits at the right of
        // the name row.
        double nameMidY = chip.Y + ChipPadV + ChipNameH / 2;
        double chipsLeft = DrawAuthChips(ctx, u.Auth, innerR, nameMidY, now);
        double nameW = chipsLeft < innerR ? Math.Max(6, chipsLeft - AuthChipGap - innerL) : barW;
        var nameBrush = stale ? MutedBrush : FgBrush;
        var nameFt = OverlayDraw.Text(OverlayDraw.Truncate(set.Header, 10, nameW, FontWeight.SemiBold),
            10, nameBrush, FontWeight.SemiBold);
        OverlayDraw.TextLeftMid(ctx, nameFt, innerL, chip.Y + ChipPadV + ChipNameH / 2);

        // The metric bars, tiny and label-free: 5h, 7d, each scoped window, then the credits spend bar.
        double barY = chip.Y + ChipPadV + ChipNameH;
        if (_usageEnabled)
        {
            double? sessionExp = UsageBarRenderer.ElapsedPercent(u.FiveHourResetsAt, TimeSpan.FromHours(5));
            double? weeklyExp  = UsageBarRenderer.ElapsedPercent(u.SevenDayResetsAt, TimeSpan.FromDays(7));
            DrawMiniBar(ctx, innerL, barY, barW, u.FiveHourPercent, sessionExp, stale); barY += ChipBarH + ChipBarGap;
            DrawMiniBar(ctx, innerL, barY, barW, u.SevenDayPercent, weeklyExp,  stale); barY += ChipBarH + ChipBarGap;
            foreach (var s in u.Scoped)
            {
                double? exp = UsageBarRenderer.ElapsedPercent(s.ResetsAt, TimeSpan.FromDays(7));
                DrawMiniBar(ctx, innerL, barY, barW, s.Percent, exp, stale); barY += ChipBarH + ChipBarGap;
            }
        }
        if (SpendBarFor(set))
            DrawMiniBar(ctx, innerL, barY, barW, u.ExtraUsage!.Percent, null, stale);

        double barsTop = chip.Y + ChipPadV + ChipNameH;
        if (chip.Bottom - ChipPadV > barsTop)
            DrawSignInOverlay(ctx, new Rect(innerL, barsTop, barW, chip.Bottom - ChipPadV - barsTop), set, now, compact: true);
    }

    // One label-free metric bar for a chip: a pill track, a fill coloured like the full bar (pace-relative
    // when an expected mark exists, else absolute), and a neutral expected-rate tick — the miniature of
    // UsageBarRenderer.Draw, sharing its colour rules.
    private void DrawMiniBar(DrawingContext ctx, double x, double y, double w, double? percent,
                             double? expectedPct, bool stale)
    {
        Color track = stale ? Palette.Blend(UsageTrackColor, BgColor, 0.4f) : UsageTrackColor;
        OverlayDraw.Pill(ctx, OverlayDraw.Brush(track), new Rect(x, y, w, ChipBarH));

        if (percent is { } p)
        {
            double clamped = Math.Clamp(p, 0, 100);
            Color fill = expectedPct is { } paceExp
                ? Palette.PaceColor(clamped, paceExp)
                : Palette.UsageColor(clamped);
            if (stale) fill = Palette.Blend(fill, BgColor, 0.5f);
            double fw = Math.Round(w * clamped / 100.0);
            if (fw > 0) OverlayDraw.Pill(ctx, OverlayDraw.Brush(fill), new Rect(x, y, fw, ChipBarH));
        }

        if (expectedPct is { } ep && w > 0)
        {
            double markX = x + Math.Round(w * ep / 100.0);
            Color mark = stale ? Palette.Blend(ExpectedMarkColor, BgColor, 0.5f) : ExpectedMarkColor;
            ctx.DrawRectangle(OverlayDraw.Brush(mark), null,
                new Rect(markX - 0.5, y - 1, 1.5, ChipBarH + 2));
        }
    }

    // The set (org) whose painted rect contains the point, or -1 (over strip padding / no data). A full
    // Rect test so the condensed chip grid resolves by column as well as row; the stacked band spans the
    // full width, so there it's effectively a Y test as before.
    private int UsageSetIndexAt(Point p)
    {
        for (int i = 0; i < _usageSetBounds.Count; i++)
            if (_usageSetBounds[i].Rect.Contains(p))
                return i;
        return -1;
    }

    // The account whose collapse/expand target (an expanded account's name, or a collapsed account's chip)
    // the point is over, or null. Narrower than UsageSetIndexAt (which spans the whole set for the tooltip):
    // clicking or hovering an expanded account's bars is deliberately not a toggle.
    private OrgUsage? UsageToggleAt(Point p)
    {
        foreach (var (rect, set) in _usageToggleRects)
            if (rect.Contains(p))
                return set;
        return null;
    }

    // The overlay's compact bar: a HorizPad inset on both sides, narrow caption/pct columns, the
    // overlay's own muted/track/bg shades. Caption/pct at 10px (the WinForms 7.5pt at 96→72).
    private void DrawUsageBar(DrawingContext ctx, double width, double rowTop, string caption,
                              double? percent, double? expectedPct, bool stale) =>
        UsageBarRenderer.Draw(ctx, HorizPad, width - HorizPad, rowTop + BarRowHeight / 2,
            caption, percent, expectedPct, stale, 10, 10,
            MutedColor, UsageTrackColor, ExpectedMarkColor, BgColor,
            captionW: 24, pctW: 34, trackH: 7);

    // ── Quick-links row ────────────────────────────────────────────────────────
    // The enabled quick-link icons side-by-side, centred horizontally. Each slot shows its pre-decoded
    // icon, or drawn initials over a name-derived colour when no icon resolved.
    private void DrawQuickLinksRow(DrawingContext ctx, double width)
    {
        const double IconSize = 16, IconGap = 14, HitPad = 4;
        double rowTop = QuickLinksTop;
        double centerY = rowTop + QuickLinksRowHeight / 2;

        // The note button leads the row (slot 0); the user's quick links follow (slots 1..count).
        int count = _quickLinks.Count;
        int slots = count + 1;
        double totalW = slots * IconSize + (slots - 1) * IconGap;
        double startX = (width - totalW) / 2;

        double noteX = startX;
        double iconY0 = centerY - IconSize / 2;
        if (_hoveredNoteButton)
            ctx.FillRectangle(OverlayDraw.Brush(Color.FromArgb(28, 255, 255, 255)),
                new Rect(noteX - HitPad, iconY0 - HitPad, IconSize + HitPad * 2, IconSize + HitPad * 2));
        DrawNoteIcon(ctx, noteX + (IconSize - 10) / 2, centerY);
        _noteButtonRect = new Rect(noteX - HitPad, iconY0 - HitPad, IconSize + HitPad * 2, IconSize + HitPad * 2);

        for (int i = 0; i < count; i++)
        {
            double iconX = startX + (i + 1) * (IconSize + IconGap);
            double iconY = centerY - IconSize / 2;

            if (_hoveredQuickLink == i)
                ctx.FillRectangle(OverlayDraw.Brush(Color.FromArgb(28, 255, 255, 255)),
                    new Rect(iconX - HitPad, iconY - HitPad, IconSize + HitPad * 2, IconSize + HitPad * 2));

            var icon = i < _quickLinkIcons.Count ? _quickLinkIcons[i] : null;
            var iconRect = new Rect(iconX, iconY, IconSize, IconSize);

            var glyph = i < _quickLinkGlyphs.Count ? _quickLinkGlyphs[i] : QuickLinkGlyph.None;
            if (icon != null)
            {
                ctx.DrawImage(icon, iconRect);
            }
            else if (glyph != QuickLinkGlyph.None)
            {
                DrawFileGlyph(ctx, glyph, iconRect.Center, _hoveredQuickLink == i ? Palette.FgBrush : MutedBrush);
            }
            else
            {
                var initials = Initials(_quickLinks[i].Name);
                var ft = OverlayDraw.Text(initials, 9.5, OverlayDraw.Brush(FallbackColor(_quickLinks[i].Name)),
                    FontWeight.Bold);
                ctx.DrawText(ft, new Point(iconX + (IconSize - ft.Width) / 2, iconY + (IconSize - ft.Height) / 2));
            }
        }
    }

    // A file link's mark, ~14px around `c`, stroked in a neutral shade so it can't be mistaken for the amber note
    // button leading the row: a picture (frame, sun, hills), a page with a folded corner and three text lines, or a
    // folder. Shapes are cached and drawn under a translation, like every overlay glyph.
    private static void DrawFileGlyph(DrawingContext ctx, QuickLinkGlyph glyph, Point c, IBrush brush)
    {
        var pen = OverlayDraw.Pen(brush, 1.2, null, PenLineCap.Round, PenLineJoin.Round);
        using (At(ctx, c.X, c.Y))
        {
            switch (glyph)
            {
                case QuickLinkGlyph.Image:
                    ctx.DrawRectangle(null, pen, new RoundedRect(new Rect(-6.5, -5.5, 13, 11), 1.5));
                    ctx.DrawEllipse(brush, null, new Point(-2.8, -2.2), 1.4, 1.4);
                    ctx.DrawGeometry(null, pen, ImageHills);
                    break;
                case QuickLinkGlyph.Folder:
                    ctx.DrawGeometry(null, pen, FolderShape);
                    break;
                default:
                    ctx.DrawGeometry(null, pen, PageShape);
                    ctx.DrawGeometry(null, pen, PageFold);
                    ctx.DrawLine(pen, new Point(-2.5, -0.5), new Point(2.5, -0.5));
                    ctx.DrawLine(pen, new Point(-2.5, 2), new Point(2.5, 2));
                    ctx.DrawLine(pen, new Point(-2.5, 4.5), new Point(1, 4.5));
                    break;
            }
        }
    }

    private const double FilePageW = 11, FilePageH = 14, FilePageFold = 3.5;

    private static readonly Geometry PageShape = GlyphShape(gc =>
    {
        double l = -FilePageW / 2, t = -FilePageH / 2, r = l + FilePageW, b = t + FilePageH;
        gc.BeginFigure(new Point(l, t), isFilled: false);
        gc.LineTo(new Point(r - FilePageFold, t));
        gc.LineTo(new Point(r, t + FilePageFold));
        gc.LineTo(new Point(r, b));
        gc.LineTo(new Point(l, b));
        gc.EndFigure(true);
    });

    private static readonly Geometry PageFold = GlyphShape(gc =>
    {
        double t = -FilePageH / 2, r = FilePageW / 2;
        gc.BeginFigure(new Point(r - FilePageFold, t), isFilled: false);
        gc.LineTo(new Point(r - FilePageFold, t + FilePageFold));
        gc.LineTo(new Point(r, t + FilePageFold));
        gc.EndFigure(false);
    });

    // Two hills along the picture's bottom edge.
    private static readonly Geometry ImageHills = GlyphShape(gc =>
    {
        gc.BeginFigure(new Point(-6.5, 4), isFilled: false);
        gc.LineTo(new Point(-2.5, 0));
        gc.LineTo(new Point(0.5, 3));
        gc.LineTo(new Point(2.5, 1));
        gc.LineTo(new Point(6.5, 5));
        gc.EndFigure(false);
    });

    // A folder: the tab on the back's top-left, then the body.
    private static readonly Geometry FolderShape = GlyphShape(gc =>
    {
        gc.BeginFigure(new Point(-7, -5), isFilled: false);
        gc.LineTo(new Point(-2.5, -5));
        gc.LineTo(new Point(-1, -3.5));
        gc.LineTo(new Point(7, -3.5));
        gc.LineTo(new Point(7, 5.5));
        gc.LineTo(new Point(-7, 5.5));
        gc.EndFigure(true);
    });

    // Returns the index into _quickLinks under point p, or -1 if none (or the strip isn't shown).
    private int HitTestQuickLink(Point p)
    {
        if (!(ShowFullPanel && HasQuickLinksRow)) return -1;
        double rowTop = QuickLinksTop;
        if (p.Y < rowTop || p.Y >= rowTop + QuickLinksRowHeight) return -1;

        const double IconSize = 16, IconGap = 14, HitPad = 4;
        int count = _quickLinks.Count;
        int slots = count + 1;                          // slot 0 is the note button (not a quick link)
        double totalW = slots * IconSize + (slots - 1) * IconGap;
        double startX = (Bounds.Width - totalW) / 2;

        for (int i = 0; i < count; i++)
        {
            double iconX = startX + (i + 1) * (IconSize + IconGap);
            if (p.X >= iconX - HitPad && p.X < iconX + IconSize + HitPad) return i;
        }
        return -1;
    }

    /// <summary>
    /// Paints the Hypertree strip, laid out like the GitHub alerts strip: the Hypertree mark, the branch you're
    /// on, and the desktop on it right-aligned. The band is one control (hover wash, hand cursor, click opens the
    /// map). The desktop label gives up width first, then the branch name — the branch is the headline.
    /// </summary>
    private void DrawHypertreeStrip(DrawingContext ctx, double width)
    {
        var status = _hypertree;
        if (status is null) return;

        double top = HypertreeTop;
        double h = HypertreeStripHeight;
        double midY = top + h / 2;
        var band = new Rect(HorizPad - 4, top + 3, Math.Max(0, width - 2 * (HorizPad - 4)), h - 6);
        _hypertreeRect = new Rect(0, top, width, h);
        if (_hoveredHypertree) OverlayDraw.Panel(ctx, band, FeedHoverBrush, null, 6);

        DrawHypertreeMark(ctx, HorizPad + 7, midY, 14);

        double textX = HorizPad + 22;
        double right = width - HorizPad;

        var row = status.Current.Row >= 0 && status.Current.Row < status.Rows.Count ? status.Rows[status.Current.Row] : null;
        string branch = row?.Name is { Length: > 0 } name ? name : "Hypertree";
        int desk = status.Current.Desktop;
        string desktop = row is not null && desk >= 0 && desk < row.Desktops.Count ? row.Desktops[desk].Label : "";

        // The desktop label is capped so a long one can't squeeze the branch name out of the line.
        double avail = right - textX;
        if (desktop.Length > 0) desktop = OverlayDraw.Truncate(desktop, HyperMetaSize, Math.Max(0, avail * 0.45));
        var deskFt = desktop.Length > 0
            ? OverlayDraw.Text(desktop, HyperMetaSize, _hoveredHypertree ? FgBrush : MutedBrush)
            : null;
        double deskW = deskFt is null ? 0 : deskFt.Width + 12;

        var branchFt = OverlayDraw.Text(OverlayDraw.Truncate(branch, HyperRowSize, Math.Max(20, avail - deskW), FontWeight.SemiBold),
            HyperRowSize, FgBrush, FontWeight.SemiBold);
        OverlayDraw.TextLeftMid(ctx, branchFt, textX, midY);

        if (deskFt is not null && avail - branchFt.Width > deskW)
            OverlayDraw.TextLeftMid(ctx, deskFt, right - deskFt.Width, midY);
    }

    // Hypertree's own mark (its hypertree.svg path, verbatim), parsed once. The source is a 256-unit square;
    // the drawing scales it into whatever box the caller asks for.
    private static Geometry? _hypertreeMark;
    private const string HypertreeMarkPath =
        "m 118.58883,234.05605 c -1.16497,-0.28462 -2.18841,-1.12468 -2.75472,-2.26111 l -0.53079,-1.06515 v -16.55416 c 0,-10.91919 -0.069,-16.55416 -0.20269,-16.55416 -0.11148,0 -3.32149,1.59957 -7.13335,3.55459 -9.732287,4.9915 -9.460217,4.65059 -9.460217,11.85357 0,3.91111 -0.0456,4.53026 -0.40424,5.48881 -0.50397,1.347 -0.75968,1.58867 -5.971661,5.64408 -2.33809,1.81925 -5.68791,4.44603 -7.44406,5.83728 -4.07149,3.22553 -4.49982,3.47399 -6.18824,3.58968 -2.06369,0.1414 -2.86774,-0.3966 -5.81854,-3.89322 -1.31497,-1.55821 -3.28503,-3.85555 -4.37791,-5.10519 -1.09289,-1.24965 -2.16365,-2.66115 -2.37947,-3.13666 -0.86828,-1.91299 -0.21319,-4.61345 1.40468,-5.79044 0.40671,-0.29588 2.97958,-2.29706 5.71747,-4.44707 4.14673,-3.25633 4.99866,-4.01244 5.10175,-4.52791 0.0681,-0.34034 0.12465,-2.72466 0.12574,-5.29848 0.002,-4.47635 0.0225,-4.72365 0.47416,-5.69151 0.62987,-1.34974 1.86782,-2.42302 3.85492,-3.34215 2.80223,-1.29616 19.712208,-9.48038 22.482248,-10.88113 2.43413,-1.23088 2.78273,-1.4826 4.66449,-3.36819 1.80003,-1.80369 2.15445,-2.28208 3.08403,-4.16272 1.65574,-3.34974 1.69664,-3.72486 1.61238,-14.78825 -0.0691,-9.07619 -0.0871,-9.44553 -0.53035,-10.90651 -1.01327,-3.3397 -2.92039,-6.13602 -5.70347,-8.36276 -0.90297,-0.72247 -5.20874,-3.44881 -9.568367,-6.05855 -4.359621,-2.60973 -13.071711,-7.8406 -19.360191,-11.62416 -18.17994,-10.93824 -17.60972,-10.61522 -20.00914,-11.33486 -0.99518,-0.29849 -2.72484,-0.35557 -13.78575,-0.45494 l -12.64779,-0.11363 -1.113,-0.62856 c -0.77392,-0.43707 -1.29796,-0.92535 -1.7201,-1.60272 l -0.60709,-0.97416 -0.0622,-8.211962 c -0.0426,-5.62261 0.009,-8.455224 0.16366,-8.983422 0.28089,-0.959517 1.42912,-2.25371 2.51544,-2.835178 0.8097,-0.433408 0.99075,-0.441643 10.99208,-0.500021 l 10.16882,-0.05936 v -5.820293 -5.820293 l -5.3915,-5.351586 c -3.53898,-3.512773 -5.51914,-5.629718 -5.76295,-6.161045 -0.4813,-1.048861 -0.48265,-2.790668 -0.003,-3.846514 0.54706,-1.204212 10.93722,-11.799952 12.15023,-12.390641 1.18073,-0.574973 2.8247,-0.599277 4.01417,-0.05935 0.52674,0.239103 2.0932,1.586323 4.0537,3.486345 1.75737,1.703161 4.96808,4.770895 7.13492,6.817187 4.53618,4.283834 4.92624,4.692771 5.52319,5.790605 0.43428,0.798649 0.44169,0.972938 0.55549,13.052516 0.12667,13.446833 0.0967,13.111994 1.43392,16.02099 0.76943,1.67383 1.07749,1.963 4.21813,3.95941 1.39126,0.88437 4.25978,2.7303 6.37449,4.102062 10.331911,6.70201 23.133288,14.8731 24.825698,15.84616 1.25416,0.72109 1.53758,0.68987 1.94734,-0.21457 0.30421,-0.67145 0.34373,-1.64462 0.34302,-8.44872 -8.5e-4,-8.331282 -0.0834,-9.121412 -1.20944,-11.582432 -0.71308,-1.55843 -1.33999,-2.28821 -3.82973,-4.458184 -1.23484,-1.07624 -4.06644,-3.73149 -6.29245,-5.900556 -2.22601,-2.169066 -5.413247,-5.275338 -7.082757,-6.902827 -3.229851,-3.148556 -10.420741,-10.006389 -14.800961,-14.115439 -2.33304,-2.188597 -2.7326,-2.661407 -3.33479,-3.946109 l -0.68416,-1.459585 -0.0594,-13.254881 c -0.0425,-9.490368 0.006,-13.493035 0.17206,-14.093423 0.29713,-1.076571 1.21822,-2.189005 2.28469,-2.759302 0.82815,-0.442855 0.95921,-0.449448 8.93506,-0.449448 7.900361,0 8.114001,0.01045 8.904041,0.435627 1.04008,0.559739 1.59424,1.163456 2.10782,2.296295 0.395057,0.871412 0.413037,1.290492 0.417287,9.728196 l 0.004,8.817555 1.77069,1.694873 c 0.97388,0.93218 3.593,3.475361 5.82028,5.651513 2.22727,2.176152 4.66749,4.548557 5.42269,5.27201 l 1.37311,1.31537 -0.0308,-21.956558 c -0.0237,-16.890113 0.0261,-22.080084 0.21576,-22.491887 0.31421,-0.68211 1.13294,-1.287619 2.14173,-1.583964 0.55878,-0.164149 3.46551,-0.213945 9.89752,-0.169559 8.95228,0.06178 9.1184,0.07031 9.81468,0.504184 0.38956,0.242739 0.87604,0.726332 1.08109,1.074652 0.35643,0.605484 0.37169,1.599666 0.34738,22.62822 l -0.0254,21.994912 3.09282,-3.035104 c 1.70105,-1.669307 4.89133,-4.810164 7.08952,-6.979681 l 3.9967,-3.944577 0.001,-8.602392 c 6.7e-4,-5.138436 0.083,-8.897182 0.20448,-9.334473 0.29251,-1.053077 0.98678,-1.995307 1.98988,-2.700598 l 0.87414,-0.614614 7.72336,-0.06085 c 5.18296,-0.04083 8.0229,0.01312 8.63401,0.164034 1.31333,0.324327 2.28947,1.077896 2.95729,2.283003 l 0.58409,1.05401 v 13.254882 13.254881 l -0.62386,1.31537 c -0.65318,1.377221 -1.71844,2.470031 -16.37068,16.794222 -10.76444,10.523431 -15.62489,15.394152 -16.71506,16.750392 -1.56523,1.94723 -2.48911,3.643 -3.05798,5.61294 -0.45156,1.563692 -0.46751,1.879322 -0.46751,9.252492 0,7.62099 7.5e-4,7.63432 0.45025,8.08389 0.65874,0.65883 -1.0193,1.63069 16.75074,-9.70142 14.28705,-9.110992 16.23362,-10.419222 17.80206,-11.964252 1.80498,-1.77806 2.58949,-2.94427 3.31377,-4.926116 l 0.53719,-1.469923 0.10747,-11.838329 c 0.0996,-10.966986 0.13565,-11.912802 0.49026,-12.850151 0.30853,-0.815572 0.85564,-1.463201 2.82074,-3.339016 1.34089,-1.279956 4.86568,-4.671628 7.83288,-7.537049 5.69991,-5.504388 6.37791,-6.008715 8.08901,-6.016934 2.11855,-0.01018 2.35122,0.165951 8.3292,6.305239 3.03503,3.116922 5.69717,6.000228 5.91587,6.407346 0.566,1.053623 0.54524,3.088809 -0.0429,4.207141 -0.26486,0.50361 -2.57586,2.915793 -5.81049,6.064889 l -5.37073,5.228704 v 5.82403 5.824031 l 9.66291,0.0022 c 5.3146,0.0012 10.00605,0.05894 10.42545,0.128255 1.36627,0.225812 2.81003,1.261482 3.48712,2.501465 l 0.60709,1.111798 v 8.20102 8.201022 l -0.51696,1.0047 c -0.64709,1.2576 -1.88553,2.21962 -3.22804,2.50754 -0.67703,0.14519 -5.03562,0.22148 -12.70708,0.22242 -10.8137,10e-4 -11.79623,0.0301 -13.29551,0.38989 -2.79038,0.66957 -1.40637,-0.0987 -18.61755,10.3349 -11.70852,7.09784 -18.79765,11.37963 -23.9802,14.48388 -6.47202,3.87662 -9.179,6.35384 -11.03957,10.10253 -1.7431,3.51202 -1.77954,3.78955 -1.86368,14.19379 -0.0702,8.68005 -0.053,9.22253 0.34538,10.89991 0.84677,3.56534 3.20717,6.85669 6.59875,9.20128 1.47065,1.01667 10.22323,5.41226 21.64238,10.86892 5.54182,2.64817 6.25269,3.12417 7.03436,4.7102 0.4255,0.86335 0.4593,1.24755 0.55431,6.30087 l 0.10118,5.38146 5.1603,4.00854 c 2.83816,2.20469 5.46741,4.29071 5.84276,4.63559 0.87229,0.80145 1.64053,2.42074 1.64162,3.46015 0.002,1.90869 -0.16789,2.15613 -6.73911,9.81468 -3.11626,3.63191 -3.25622,3.76607 -4.29994,4.1217 -2.22677,0.75874 -3.4041,0.38366 -6.56356,-2.09101 -1.05736,-0.82818 -4.01694,-3.1423 -6.57685,-5.1425 -6.95625,-5.43528 -7.32651,-5.73937 -7.85476,-6.45094 -0.81662,-1.10003 -0.94802,-1.84606 -0.94964,-5.39183 -0.002,-3.90125 -0.24693,-6.41635 -0.7133,-7.31822 -0.70932,-1.37166 -1.94921,-2.26868 -5.7728,-4.17643 -2.05248,-1.02406 -5.01922,-2.54001 -6.59276,-3.36876 -1.57354,-0.82876 -3.05079,-1.56707 -3.28277,-1.6407 l -0.42178,-0.13387 -0.0563,16.65633 c -0.0561,16.612 -0.0574,16.65849 -0.49187,17.46579 -0.50482,0.93804 -1.09887,1.51978 -2.09393,2.05057 -0.64993,0.34668 -1.30843,0.38066 -7.9934,0.41239 -4.00682,0.019 -7.5824,-0.038 -7.94573,-0.12681 z";

    // The Hypertree mark centred on (cx, cy), fitted into a size×size box, in Hypertree's brand green.
    internal static void DrawHypertreeMark(DrawingContext ctx, double cx, double cy, double size)
    {
        var mark = _hypertreeMark ??= Geometry.Parse(HypertreeMarkPath);
        var b = mark.Bounds;
        double scale = size / Math.Max(b.Width, b.Height);
        var m = Matrix.CreateTranslation(-(b.X + b.Width / 2), -(b.Y + b.Height / 2))
              * Matrix.CreateScale(scale, scale)
              * Matrix.CreateTranslation(cx, cy);
        using (ctx.PushTransform(m))
            ctx.DrawGeometry(Palette.HypertreeBrush, null, mark);
    }

    /// <summary>
    /// Paints the daemon section: a "daemon" caption, then one narrow line per dispatched background
    /// worker (pre-warmed spares are hidden as noise — see <c>_stripDaemonWorkers</c>). Each line leads
    /// with a status dot (enriched from the live session list when the worker's hooks have written a
    /// session file; a roster-only worker sits idle-grey), then the worker's task name or project, with
    /// a trailing muted label saying where it runs. The whole line is one click target — it opens the
    /// options menu, since there is no window to focus.
    /// </summary>
    private void DrawDaemonStrip(DrawingContext ctx, double width, double top)
    {
        double y = top;
        double captionH = HypertreeCaptionHeight;

        var caption = OverlayDraw.Text("daemon", HyperLabelSize, MutedBrush, FontWeight.SemiBold);
        OverlayDraw.TextLeftMid(ctx, caption, HorizPad, y + captionH / 2);
        y += captionH;

        double lineH = HypertreeLineHeight;
        const double DotR = 3, MetaMaxW = 96;
        double nameX = HorizPad + DotR * 2 + 6;

        for (int i = 0; i < VisibleDaemonCount; i++)
        {
            var w = _stripDaemonWorkers[i];
            double midY = y + lineH / 2;

            if (_hoveredDaemonRow == i)
                ctx.FillRectangle(OverlayDraw.Brush(Color.FromArgb(28, 255, 255, 255)),
                    new Rect(4, y, Math.Max(0, width - 8), lineH));

            var match = MatchingSession(w);
            var dotColor = match?.Status switch
            {
                SessionStatus.Running        => RunningColor,
                SessionStatus.NeedsAttention => AttentionColor,
                SessionStatus.AwaitingInput  => AwaitingColor,
                SessionStatus.ApiError       => ApiErrorColor,
                _                            => IdleColor,
            };
            ctx.DrawEllipse(OverlayDraw.Brush(dotColor), null, new Point(HorizPad + DotR, midY), DotR, DotR);

            // Trailing label: a named task shows its project so the line still says where the work runs;
            // an unnamed worker (project as its name) shows its id. (Spares never reach the strip.)
            string meta = w.Name != null && w.ProjectName.Length > 0 ? w.ProjectName : w.ShortId;
            meta = OverlayDraw.Truncate(meta, HyperMetaSize, MetaMaxW);
            double metaReserve = meta.Length > 0 ? OverlayDraw.MeasureWidth(meta, HyperMetaSize) + 8 : 0;

            double nameMax = Math.Max(20, width - HorizPad - nameX - metaReserve);
            var nameFt = OverlayDraw.Text(OverlayDraw.Truncate(w.DisplayName, HyperRowSize, nameMax),
                HyperRowSize, _hoveredDaemonRow == i ? FgBrush : BotBrush);
            OverlayDraw.TextLeftMid(ctx, nameFt, nameX, midY);

            if (meta.Length > 0)
            {
                var metaFt = OverlayDraw.Text(meta, HyperMetaSize, MutedBrush);
                OverlayDraw.TextLeftMid(ctx, metaFt, width - HorizPad - metaFt.Width, midY);
            }

            y += lineH;
        }

        // Overflow line: how many workers the cap hid, clickable to open the full-list window. Hovered
        // it brightens like a row, so it reads as the control it is.
        if (DaemonOverflow)
        {
            bool hot = _hoveredDaemonRow == VisibleDaemonCount;
            if (hot)
                ctx.FillRectangle(OverlayDraw.Brush(Color.FromArgb(28, 255, 255, 255)),
                    new Rect(4, y, Math.Max(0, width - 8), lineH));
            var moreFt = OverlayDraw.Text($"show +{_stripDaemonWorkers.Count - VisibleDaemonCount} more",
                HyperRowSize, hot ? FgBrush : MutedBrush);
            OverlayDraw.TextLeftMid(ctx, moreFt, nameX, y + lineH / 2);
        }
    }

    // The live session this worker corresponds to, when its hooks have produced a session file — the
    // source of the strip's status dot. Null for a roster-only worker (a spare never runs hooks).
    private ClaudeSession? MatchingSession(DaemonWorker w)
        => _sessions.FirstOrDefault(s => s.SessionId == w.SessionId);

    // Returns the daemon strip line under p, or -1 if none (or the strip isn't shown). An index of
    // VisibleDaemonCount is the "show +N more" overflow line; anything lower is a worker.
    private int HitTestDaemonRow(Point p)
    {
        if (!(ShowFullPanel && DaemonStripVisible)) return -1;

        double top = DaemonTop + HypertreeCaptionHeight;
        double lineH = HypertreeLineHeight;
        int count = DaemonLineCount;
        if (p.Y < top || p.Y >= top + count * lineH) return -1;

        int index = (int)((p.Y - top) / lineH);
        return index >= 0 && index < count ? index : -1;
    }

    // Returns the display-row index under p, or -1 (only while the panel is expanded with rows).
    private int HitTestRow(Point p)
    {
        if (!InRowsViewport(p)) return -1;
        double y = RowsTop - _rowsScroll;
        for (int i = 0; i < _rows.Count; i++)
        {
            double h = HeightOf(_rows[i]);
            if (p.Y >= y && p.Y < y + h) return i;
            y += h;
        }
        return -1;
    }

    // The glyph hit-tests read the rects captured at paint time, so they track exactly where each glyph
    // was drawn. Artifact routes clicks + the hand cursor; the rest feed the 4.12 tooltips.
    private int HitTestArtifactIcon(Point p) => HitRect(_artifactRects, p);
    private int HitTestMarkdownIcon(Point p) => HitRect(_mdRects, p);
    private int HitTestThermoIcon(Point p)   => HitRect(_thermoRects, p);
    private int HitTestWarnIcon(Point p)     => HitRect(_warnRects, p);
    private int HitTestTaskCount(Point p)    => HitRect(_taskRects, p);
    private int HitTestMetrics(Point p)      => HitRect(_metricsRects, p);
    private int HitTestNoteIcon(Point p)     => HitRect(_noteRects, p);
    private int HitTestOriginIcon(Point p)   => HitRect(_originRects, p);

    private static int HitRect(Dictionary<int, Rect> rects, Point p)
    {
        foreach (var (row, rect) in rects)
            if (rect.Contains(p)) return row;
        return -1;
    }

    // Up to two letters for the icon-less fallback glyph: the initials of the first two words, or the
    // first two characters of a single word. Falls back to "?" for an empty name.
    internal static string Initials(string name)
    {
        var words = name.Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "?";
        if (words.Length == 1)
            return new string(words[0].Take(2).ToArray()).ToUpperInvariant();
        return string.Concat(char.ToUpperInvariant(words[0][0]), char.ToUpperInvariant(words[1][0]));
    }

    // A stable, reasonably saturated colour derived from the name, so two icon-less links are visually
    // distinguishable without any per-link configuration.
    internal static Color FallbackColor(string name)
    {
        int hash = 0;
        foreach (char c in name) hash = hash * 31 + c;
        int hue = ((hash % 360) + 360) % 360;
        return ColorFromHsv(hue, 0.55, 0.85);
    }

    private static Color ColorFromHsv(double h, double s, double v)
    {
        int hi = (int)(h / 60) % 6;
        double f = h / 60 - Math.Floor(h / 60);
        double p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
        (double r, double g, double b) = hi switch
        {
            0 => (v, t, p),
            1 => (q, v, p),
            2 => (p, v, t),
            3 => (p, q, v),
            4 => (t, p, v),
            _ => (v, p, q),
        };
        return Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
    }

    // ── Session row (core) ────────────────────────────────────────────────────
    // How faded a not-running Perch session's row is (ClaudeSession.IsDormant).
    private const double DormantRowOpacity = 0.55;

    private void DrawSessionRow(DrawingContext ctx, int rowIndex, ClaudeSession session, double top, double width)
    {
        double rowH = SessionRowHeight(session);
        double left = HorizPad;
        ctx.DrawLine(SepPen, new Point(left, top), new Point(width - HorizPad, top));

        // Account guardrail (Layer 2, M2): is this session signed into an org its directory rule forbids?
        // Computed up front so a wrong-account row can wear a faint red wash under its content (here) and a
        // pulsing red outline over everything (at the end of the method).
        var (mismatch, mismatchText) = AccountMismatch(session);
        if (mismatch)
        {
            _anyMismatchThisFrame = true;
            var d = MismatchColor;
            ctx.FillRectangle(OverlayDraw.Brush(Color.FromArgb(38, d.R, d.G, d.B)),
                new Rect(1, top + 1, width - 2, rowH - 1));
        }

        if (rowIndex == _hoveredRow)
            ctx.FillRectangle(RowHoverBrush, new Rect(1, top + 1, width - 2, rowH - 1));

        // "Jump to next session" landing highlight: a blue wash + bright left bar, fading over time.
        if (session.SessionId == _cycleHighlightId && CycleHighlightOpacity() is > 0 and var op)
        {
            var rowRect = new Rect(1, top + 1, width - 2, rowH - 1);
            ctx.FillRectangle(OverlayDraw.Brush(Color.FromArgb((byte)(46 * op), CycleColor.R, CycleColor.G, CycleColor.B)), rowRect);
            ctx.FillRectangle(OverlayDraw.Brush(Color.FromArgb((byte)(255 * op), CycleColor.R, CycleColor.G, CycleColor.B)),
                new Rect(1, top + 1, 3, rowH - 1));
        }

        // A Perch session with no process behind it (Perch closed, or lost it) keeps its row, faded: the hover wash
        // above stays full strength so it still reads as clickable.
        using var dim = ctx.PushOpacity(session.IsDormant ? DormantRowOpacity : 1);

        bool running = session.Status == SessionStatus.Running;
        // When the waiting timer is off, an awaiting row keeps its "input ↩" status but drops the "waiting
        // on you" activity + elapsed line (see SecondLineContent), so it renders single-line.
        var (activity, elapsed) = SecondLineContent(session);
        // A mismatch commandeers the second line: the wrong-account warning is the headline, not the activity.
        if (mismatch) { activity = mismatchText; elapsed = ""; }
        // Compact rows are one line; a mismatch still shows through the row's red wash and outline.
        if (_compactRows) activity = elapsed = null;
        bool activityLine = !string.IsNullOrEmpty(activity) || !string.IsNullOrEmpty(elapsed);
        bool awaiting = session.Status == SessionStatus.AwaitingInput && _showWaitingTimer;
        // The "Session notes" indicator toggle (off by default) gates the note glyph on the row. The note's
        // full text isn't previewed inline (it's multi-line — hover the glyph, or open the editor); off ⇒
        // the note is still stored and editable from the right-click menu, just no glyph.
        bool showNote = session.HasProjectNote && _showNoteLine;

        // The activity/elapsed line sits under the name; the name centres in a single-line row and rides
        // high once an activity line sits beneath it.
        double firstLineY = top + 32;                                  // the activity/elapsed slot
        double nameMidY   = activityLine ? top + 15 : top + rowH / 2;

        IBrush secondLine = mismatch
            ? OverlayDraw.Brush(MismatchColor)
            : awaiting
                ? OverlayDraw.Brush(WarmWaitingColor(session.AwaitingElapsed() ?? TimeSpan.Zero))
                : MutedBrush;

        var dotColor = session.Status switch
        {
            SessionStatus.Running        => RunningColor,
            SessionStatus.NeedsAttention => AttentionColor,
            SessionStatus.AwaitingInput  => AwaitingColor,
            SessionStatus.ApiError       => ApiErrorColor,
            _                            => IdleColor,
        };
        // Leftmost indicator. For a session hosted by an app — an IDE (VS Code, Cursor, …) or Claude Desktop
        // — the status dot is replaced by that app's own icon, recoloured to the row's status colour (grey/
        // green/orange/…). So it carries the same status-at-a-glance the dot did, plus the host, in the same
        // space, and is a bit of fun. The real icon's silhouette is tinted once resolved; until then (or when
        // it can't be resolved) a brand vector mark / monitor glyph stands in, in the same status colour.
        // Plain terminal and background/SDK sessions keep the plain coloured dot.
        string? hostKey = session.IsPerchControlled ? PerchOriginKey
                        : session.IsDesktop ? DesktopOriginKey
                        : session.IsIde     ? session.IdeHost!.Executable
                        : null;
        double dotCx = left + 4;   // the status-dot centre — host icons line up on it
        // A Perch-driven session always wears the Perch mark (it's how you tell it apart from a terminal
        // session, and where a click will land), independent of the IDE-icon preference.
        if (session.IsPerchControlled && !_originIcons.ContainsKey(PerchOriginKey)) _originIcons[PerchOriginKey] = Brand;
        if (session.IsPerchControlled || (_showIdeStatusIcons && (session.IsDesktop || session.IsIde)))
        {
            var hostBrush = OverlayDraw.Brush(dotColor);
            var tinted = hostKey is not null ? TintedIcon(hostKey, dotColor) : null;
            if (tinted is not null)
            {
                DrawOriginBitmap(ctx, dotCx, nameMidY, tinted);
            }
            else
            {
                // Vector fallback — authored at ~12px with a left origin; scale to dot-scale and centre it on
                // the dot so it matches the real-icon path and the plain dots.
                const double native = 12;
                double s = OriginIconSize / native;
                var m = Matrix.CreateTranslation(-dotCx, -nameMidY)
                      * Matrix.CreateScale(s, s)
                      * Matrix.CreateTranslation(dotCx, nameMidY);
                using (ctx.PushTransform(m))
                {
                    if (session.IsPerchControlled)  ctx.DrawEllipse(hostBrush, null, new Point(dotCx, nameMidY), 4, 4);
                    else if (session.IsDesktop)     DrawDesktopIcon(ctx, dotCx - native / 2, nameMidY, hostBrush);
                    else                            DrawIdeIcon(ctx, dotCx - native / 2, nameMidY, session.IdeHost!.Kind, hostBrush);
                }
            }
            _originRects[rowIndex]  = new Rect(dotCx - 8, nameMidY - 8, 16, 16);
            _originLabels[rowIndex] = session.IsPerchControlled ? "Perch session" : session.IsDesktop ? "Claude Desktop" : session.IdeHost!.DisplayName;
        }
        else
        {
            ctx.DrawEllipse(OverlayDraw.Brush(dotColor), null, new Point(dotCx, nameMidY), 4, 4);
        }

        string statusText = session.IsDormant ? "not running" : session.Status switch
        {
            SessionStatus.Running        => "running",
            SessionStatus.NeedsAttention => "done ↩",
            SessionStatus.AwaitingInput  => "input ↩",
            // Show the HTTP code when known ("api 529") so the failure is self-explaining at a glance.
            SessionStatus.ApiError       => session.ApiFailure is { Status: > 0 } f ? $"api {f.Status}" : "api error",
            _                            => "idle",
        };
        IBrush statusBrush = session.Status switch
        {
            SessionStatus.NeedsAttention => AttentionBrush,
            SessionStatus.AwaitingInput  => AwaitingBrush,
            SessionStatus.ApiError       => ApiErrorBrush,
            _                            => MutedBrush,
        };

        double statusW = OverlayDraw.MeasureWidth(statusText, StatusSize);

        // Left-of-name glyph cluster: warn, artifact, mail, remote-control, origin (bot | desktop).
        bool stuck = _showStuckWarnings && session.IsStuck;
        double warnW = stuck ? WarnIconWidth : 0;
        bool hasArtifacts = _showArtifacts && session.HasArtifacts;
        double artW = hasArtifacts ? ArtifactIconWidth : 0;
        double mailW = session.ExternalNotify ? MailIconWidth : 0;
        double rcW   = session.RemoteControlled ? RcIconWidth : 0;
        // Origin glyph: only background / SDK runs still get a cluster glyph (the bot). IDE- and
        // Claude-Desktop-hosted sessions now show their host's icon in the status-dot slot instead (see the
        // leftmost-indicator block above), so they no longer reserve a cluster slot — the name reclaims it.
        double originW  = session.IsBackground ? BotIconWidth : 0;
        double noteW = showNote ? NoteIconWidth : 0;
        // Leads the branch glyphs, since the PR and Jira ticket beside it are read from that worktree's branch.
        bool showWorktree = _showWorktreeGlyph && session.LinkedWorktree is not null;
        double wtW = showWorktree ? WorktreeIconWidth : 0;
        // The sprig workspace the session is working in, between the worktree and the PR it belongs with.
        var sprigWs = SprigFor(session);
        double sprigW = sprigWs is not null ? SprigRowIconWidth : 0;
        bool showPr = _showPullRequests && session.PullRequest is not null;
        bool prApproved = showPr && session.PullRequest!.Value.IsApproved;
        double prW  = showPr ? PrIconWidth + (prApproved ? PrApprovedTickWidth : 0) : 0;
        bool showJira = _showJiraTickets && session.JiraTicket is not null;
        double jiraW  = showJira ? JiraIconWidth : 0;
        bool showMd = _showMarkdown && session.HasProducedMarkdown;
        double mdW  = showMd ? MdIconWidth : 0;

        // Right-side cluster (right→left from the status text): thermometer, mode badge, task count,
        // metrics bars (4.9), burn rate.
        bool showBadge = session.Mode != PermissionMode.Normal && _showModeBadges;
        double badgeW = showBadge ? ModeBadgeWidth : 0;

        float ctxFill = session.ContextFill ?? 0f;
        bool showThermo = _showContextPressure
            && (ctxFill >= _ctxYellow || (_showContextGreenSegment && session.ContextFill.HasValue));
        double thermoW = showThermo ? ThermoIconWidth + 2 : 0;

        bool hasTasks = _showTaskProgress && session.HasTasks;
        string taskLabel = hasTasks ? $"{session.CompletedTaskCount}/{session.Tasks.Count}" : "";
        double taskW = hasTasks ? OverlayDraw.MeasureWidth(taskLabel, StatusSize) + 8 : 0;

        // Background shells/Monitors still running (docs/background-tasks-plan.md): "❯ 2" in the theme's blue
        // BackgroundTask hue (agents are purple). It never holds the done alert, so on an idle row it's the only sign.
        int bgCount = _showBackgroundTasks ? session.BackgroundShellCount : 0;
        string bgLabel = bgCount > 0 ? BackgroundTaskLabel(bgCount) : "";
        double bgW = bgCount > 0 ? OverlayDraw.MeasureWidth(bgLabel, StatusSize) + 8 : 0;

        _sessionMetrics.TryGetValue(session.Pid, out var sessMetrics);
        bool showMetrics = _showSessionMetrics && sessMetrics.ProcessCount > 0;
        double metricsW = showMetrics ? MetricsBarWidth : 0;

        bool showBurn = _showBurnRate && running && session.BurnRate is > 0;
        string burnLabel = showBurn ? StatsFormat.Tokens((long)session.BurnRate!.Value) + "/m" : "";
        double burnW = showBurn ? OverlayDraw.MeasureWidth(burnLabel, StatusSize) + 8 : 0;

        var gitStats = _showGitStats ? session.GitStats : null;
        bool showGit = gitStats is { IsEmpty: false };
        string gitAdd = showGit ? $"+{gitStats!.Value.Added}" : "";
        string gitDel = showGit ? $"-{gitStats!.Value.Deleted}" : "";
        double gitAddW = showGit ? OverlayDraw.MeasureWidth(gitAdd, StatusSize) : 0;
        double gitDelW = showGit ? OverlayDraw.MeasureWidth(gitDel, StatusSize) : 0;
        const double GitGap = 4;
        double gitW = showGit ? gitAddW + GitGap + gitDelW + 8 : 0;

        // Config-dir chip (Layer 1): the directory a session is attributed to, shown only when more than
        // one config dir is in play — otherwise every session shares the primary and the label is noise.
        // Org-free: it labels by directory (slug / dir name), never an org. See ClaudeSession.AttributedConfigDir.
        string? dirLabel = _showConfigDirLabels && ClaudeConfigSet.Instance.IsMulti && session.AttributedConfigDir is { DisplayLabel: { Length: > 0 } l } ? l : null;
        // A dir whose login has drifted from its expected account always gets its chip (chips on), red with a ⚠ — even
        // the unlabelled primary or a lone dir, whose chip is otherwise left off as noise.
        bool dirAlert = _showConfigDirLabels && DirDrift(session) is not null;
        if (dirAlert)
        {
            var driftDir = session.AttributedConfigDir ?? ClaudeConfigSet.Instance.Primary;
            dirLabel = "⚠ " + (dirLabel ?? (driftDir.DisplayLabel is { Length: > 0 } dl ? dl : driftDir.Label));
        }
        bool showDir = dirLabel is not null;
        double dirW = showDir ? OverlayDraw.MeasureWidth(dirLabel!, StatusSize) + 14 : 0;

        double nameMax = width - HorizPad * 3 - 8 - statusW - badgeW - rcW - originW - mailW
                         - artW - warnW - thermoW - taskW - bgW - metricsW - burnW - gitW - noteW - wtW - sprigW - prW - jiraW - mdW - dirW;
        string nameTrunc = OverlayDraw.Truncate(session.DisplayName, NameSize, nameMax);
        double nameW = OverlayDraw.MeasureWidth(nameTrunc, NameSize);

        // Left glyphs, in draw order. Warn + artifact capture generous hit-rects for hover/tooltip.
        if (stuck)
        {
            DrawWarnIcon(ctx, left + 14, nameMidY);
            _warnRects[rowIndex] = new Rect(left + 12, nameMidY - 9, WarnIconWidth + 2, 18);
        }
        if (hasArtifacts)
        {
            DrawArtifactIcon(ctx, left + 14 + warnW, nameMidY, hovered: _hoveredArtifactRow == rowIndex);
            _artifactRects[rowIndex] = new Rect(left + 12 + warnW, nameMidY - 9, ArtifactIconWidth + 2, 18);
        }
        if (mailW > 0)    DrawMailIcon(ctx, left + 14 + warnW + artW, nameMidY);
        if (rcW > 0)   DrawRemoteIcon(ctx, left + 16 + warnW + artW + mailW, nameMidY);
        if (originW > 0)
        {
            double originX = left + 14 + warnW + artW + mailW + rcW;
            DrawBotIcon(ctx, originX, nameMidY);
        }
        if (noteW > 0)
        {
            double noteGlyphX = left + 14 +warnW + artW + mailW + rcW + originW;
            DrawNoteIcon(ctx, noteGlyphX, nameMidY, NoteBrush);
            _noteRects[rowIndex] = new Rect(noteGlyphX - 2, nameMidY - 9, NoteIconWidth + 2, 18);
        }
        if (showWorktree)
        {
            double wtGlyphX = left + 14 + warnW + artW + mailW + rcW + originW + noteW;
            DrawWorktreeIcon(ctx, wtGlyphX, nameMidY, _hoveredWorktreeRow == rowIndex ? FgBrush : MutedBrush);
            _worktreeRects[rowIndex] = new Rect(wtGlyphX - 2, nameMidY - 9, WorktreeIconWidth + 2, 18);
        }
        if (sprigWs is not null)
            DrawSprigRowIcon(ctx, left + 14 + warnW + artW + mailW + rcW + originW + noteW + wtW, nameMidY, sprigWs, rowIndex);
        if (showPr)
        {
            double prGlyphX = left + 14 +warnW + artW + mailW + rcW + originW + noteW + wtW + sprigW;
            DrawPrIcon(ctx, prGlyphX, nameMidY, session.PullRequest!.Value.State,
                session.PullRequest!.Value.ChecksRollup, hovered: _hoveredPrRow == rowIndex, approved: prApproved);
            _prRects[rowIndex] = new Rect(prGlyphX - 2, nameMidY - 9, prW + 2, 18);
        }
        if (showJira)
        {
            double jiraGlyphX = left + 14 +warnW + artW + mailW + rcW + originW + noteW + wtW + sprigW + prW;
            DrawJiraIcon(ctx, jiraGlyphX, nameMidY);
            _jiraRects[rowIndex] = new Rect(jiraGlyphX - 2, nameMidY - 9, JiraIconWidth + 2, 18);
        }
        if (showMd)
        {
            double mdGlyphX = left + 14 +warnW + artW + mailW + rcW + originW + noteW + wtW + sprigW + prW + jiraW;
            DrawMdIcon(ctx, mdGlyphX, nameMidY, hovered: _hoveredMarkdownRow == rowIndex);
            _mdRects[rowIndex] = new Rect(mdGlyphX - 2, nameMidY - 9, MdIconWidth + 2, 18);
        }

        double nameX = left + 14 +warnW + artW + mailW + rcW + originW + noteW + wtW + sprigW + prW + jiraW + mdW;
        OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(nameTrunc, NameSize, FgBrush), nameX, nameMidY);

        // Git churn immediately right of the name: "+added" green, "-deleted" red.
        if (showGit)
        {
            double gitX = nameX + nameW + 6;
            OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(gitAdd, StatusSize, GitAddBrush), gitX, nameMidY);
            OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(gitDel, StatusSize, GitDelBrush),
                gitX + gitAddW + GitGap, nameMidY);
        }

        double statusX = width - HorizPad - statusW;
        OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(statusText, StatusSize, statusBrush), statusX, nameMidY);

        if (showThermo)
        {
            DrawThermoIcon(ctx, ctxFill, statusX - thermoW, nameMidY);
            _thermoRects[rowIndex] = new Rect(statusX - thermoW, nameMidY - 9, thermoW, 18);
        }
        if (showBadge)
        {
            int alpha = session.Status == SessionStatus.Idle ? 110 : 255;
            DrawModeBadge(ctx, session.Mode, statusX - thermoW - badgeW, nameMidY, alpha);
        }
        if (hasTasks)
        {
            double taskX = statusX - thermoW - badgeW - taskW;
            bool allDone = session.CompletedTaskCount == session.Tasks.Count;
            OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(taskLabel, StatusSize, allDone ? RunningBrush : MutedBrush),
                taskX, nameMidY);
            _taskRects[rowIndex] = new Rect(taskX, nameMidY - 9, taskW, 18);
        }
        if (bgCount > 0)
        {
            double bgX = statusX - thermoW - badgeW - taskW - bgW;
            OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(bgLabel, StatusSize, BackgroundTaskBrush), bgX, nameMidY);
            _bgTaskRects[rowIndex] = new Rect(bgX, nameMidY - 9, bgW, 18);
        }
        if (showMetrics)
        {
            double metricsX = statusX - thermoW - badgeW - taskW - bgW - metricsW;
            DrawMetricsBars(ctx, sessMetrics, metricsX, nameMidY);
            _metricsRects[rowIndex] = new Rect(metricsX, nameMidY - 9, metricsW, 18);
        }
        if (showBurn)
        {
            double burnX = statusX - thermoW - badgeW - taskW - bgW - metricsW - burnW;
            OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(burnLabel, StatusSize, BurnBrush), burnX, nameMidY);
        }
        if (showDir)
        {
            double dirX = statusX - thermoW - badgeW - taskW - bgW - metricsW - burnW - dirW;
            DrawDirChip(ctx, dirX, nameMidY, dirLabel!, dirW, dirAlert);
            _dirRects[rowIndex] = new Rect(dirX, nameMidY - 9, Math.Max(0, dirW - 4), 18);
        }

        double lineLeft = left + 14;
        if (activityLine)
        {
            double elapsedW = 0;
            if (!string.IsNullOrEmpty(elapsed))
            {
                elapsedW = OverlayDraw.MeasureWidth(elapsed, ActivitySize);
                OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(elapsed, ActivitySize, secondLine),
                    width - HorizPad - elapsedW, firstLineY);
            }
            if (!string.IsNullOrEmpty(activity))
            {
                double activityMax = width - lineLeft - HorizPad - (elapsedW > 0 ? elapsedW + 6 : 0);
                string actTrunc = OverlayDraw.Truncate(activity, ActivitySize, activityMax);
                OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(actTrunc, ActivitySize, secondLine),
                    lineLeft, firstLineY);
            }
        }

        // PR state-change banner: drawn last so it covers the WHOLE row (dot, name, glyphs, status) with a
        // solid colour block + label, holding then fading to draw maximum focus. See ShowPrBanner.
        if (session.SessionId == _prBannerId && PrBannerOpacity() is > 0 and var prOp)
            DrawPrBanner(ctx, top, rowH, width, prOp);

        // The wrong-account alarm: a thick, pulsing red outline framing the whole row, drawn after everything
        // (even the PR banner) so nothing can hide it. The wash went down under the content up top. Under the
        // OS reduce-motion preference it holds steady at full strength and a touch thicker instead.
        if (mismatch)
        {
            var d = MismatchColor;
            bool still = Pulse.ReduceMotion;
            byte a = (byte)(140 + 115 * Pulse.Intensity());   // alpha breathes 140..255 (255 when still)
            var pen = OverlayDraw.Pen(OverlayDraw.Brush(Color.FromArgb(a, d.R, d.G, d.B)), still ? 3.5 : 2.5);
            ctx.DrawRectangle(null, pen, new RoundedRect(new Rect(2.5, top + 2.5, width - 5, rowH - 4), 5));
        }
    }

    // ── Account guardrail mismatch (Layer 2, M2) ───────────────────────────────
    // The fixed destructive red (theme-independent by design — see Palette/FixedColors).
    private static Color MismatchColor => Palette.Danger;

    // Each session's wrong-account state, worked out off the paint path (review fixes CP23): the live-org lookup
    // stats .claude.json, and paint used to do it per governed row per frame. Recomputed when the sessions, the
    // rules or the provider change, and on the tick/pulse timers so a /login is noticed (the provider only
    // re-stats every couple of seconds). Keyed by the session object: rows paint the same instances.
    private Dictionary<ClaudeSession, string> _mismatches = new(ReferenceEqualityComparer.Instance);

    // Each drifted config dir's warning, keyed by real path — the expected-account twin of _mismatches, worked out
    // alongside it (same triggers, same no-IO-in-paint rule). Only dirs with a session on screen are checked.
    private Dictionary<string, string> _dirDrift = new(ClaudeConfigDir.PathComparer);

    private void RecomputeMismatches()
    {
        var next = new Dictionary<ClaudeSession, string>(ReferenceEqualityComparer.Instance);
        if (_accountRules.Count > 0)
            foreach (var s in _sessions)
                if (EvaluateMismatch(s) is { Mismatch: true } m)
                    next[s] = m.Text;

        var drift = new Dictionary<string, string>(ClaudeConfigDir.PathComparer);
        if (_expectedAccounts.Count > 0)
            foreach (var s in _sessions)
            {
                var dir = s.AttributedConfigDir ?? ClaudeConfigSet.Instance.Primary;
                if (drift.ContainsKey(dir.RealRoot) || ExpectedAccounts.For(dir, _expectedAccounts) is not { } expected) continue;
                var live = _orgProvider.GetLive(dir);
                var verdict = ExpectedAccounts.Evaluate(expected, live);
                if (verdict != AccountDrift.None) drift[dir.RealRoot] = ExpectedAccounts.Describe(verdict, expected, live);
            }

        bool same = next.Count == _mismatches.Count
            && next.All(kv => _mismatches.TryGetValue(kv.Key, out var t) && t == kv.Value)
            && drift.Count == _dirDrift.Count
            && drift.All(kv => _dirDrift.TryGetValue(kv.Key, out var t) && t == kv.Value);
        if (same) return;
        _mismatches = next;
        _dirDrift = drift;
        InvalidateVisual();
    }

    // The paint path's read of a session's config-dir drift: the cached warning, or null.
    private string? DirDrift(ClaudeSession session) =>
        _dirDrift.Count > 0 && _dirDrift.TryGetValue((session.AttributedConfigDir ?? ClaudeConfigSet.Instance.Primary).RealRoot, out var w)
            ? w : null;

    // The paint path's read: the cached state, no IO.
    private (bool Mismatch, string Text) AccountMismatch(ClaudeSession session) =>
        _mismatches.TryGetValue(session, out var text) ? (true, text) : (false, "");

    // Does an account rule govern this session's directory, and if so is it on a forbidden org? Returns the
    // wrong-account state and the red second-line text ("⚠ Acme ≠ Contoso"). Cheap when no rules are set.
    private (bool Mismatch, string Text) EvaluateMismatch(ClaudeSession session)
    {
        if (_accountRules.Count == 0) return (false, "");
        var rule = AccountGuard.RuleFor(session.Cwd, _accountRules);
        if (rule is null) return (false, "");
        var dir = session.AttributedConfigDir ?? ClaudeConfigSet.Instance.Primary;
        var live = _orgProvider.GetLive(dir);
        if (AccountGuard.Evaluate(rule, live?.Uuid) != AccountVerdict.Mismatch) return (false, "");
        string on = live?.DisplayName ?? "another account";
        return (true, $"⚠ {MismatchExpectedLabel(rule)} ≠ {on}");
    }

    // The allowed account(s) a rule expects, condensed for the row: one name, or "Acme +2" for several.
    private static string MismatchExpectedLabel(AccountRule rule)
    {
        var names = rule.Allowed
            .Select(a => string.IsNullOrWhiteSpace(a.Name) ? a.Email : a.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToList();
        if (names.Count == 0) return "the allowed account";
        return names.Count == 1 ? names[0]! : $"{names[0]} +{names.Count - 1}";
    }

    // Runs a ~17fps repaint only while a mismatch outline or a sprig spinner is on screen (see _anyMismatchThisFrame,
    // _anySpinnerThisFrame) and motion is allowed, so the pulse animates without spinning a timer when nothing is
    // wrong (or when both hold still under reduced motion). Mirrors UpdateTickTimer. When only the temperature row's
    // fire or throttling wash wants frames (_anyHeatThisFrame), it ticks at the slower HeatFrameMs instead.
    //
    // It also stops once the overlay can't be seen (hidden, minimised, detached): no frame is painted then, so
    // _anyMismatchThisFrame never gets cleared and the timer used to invalidate forever (CP23). The next paint
    // after the overlay reappears restarts it. (Avalonia re-renders a control whole, so the pulse can't
    // invalidate just the outline; the text caches keep those repaints cheap instead.)
    private DispatcherTimer? _pulseTimer;
    private const int PulseFrameMs = 60;
    private void UpdatePulseTimer()
    {
        _pulseTimer ??= CreatePulseTimer();
        bool fast = _anyMismatchThisFrame || _anySpinnerThisFrame;
        bool animate = (fast || _anyHeatThisFrame) && !Pulse.ReduceMotion;
        var interval = TimeSpan.FromMilliseconds(fast ? PulseFrameMs : HeatFrameMs);
        if (_pulseTimer.Interval != interval) _pulseTimer.Interval = interval;
        if (animate && !_pulseTimer.IsEnabled) _pulseTimer.Start();
        else if (!animate && _pulseTimer.IsEnabled) _pulseTimer.Stop();
    }

    private DispatcherTimer CreatePulseTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PulseFrameMs) };
        t.Tick += (_, _) =>
        {
            if (!OnScreen())
            {
                t.Stop();
                return;
            }
            if (_anyMismatchThisFrame) RecomputeMismatches();
            InvalidateVisual();
        };
        return t;
    }

    // Whether a repaint could reach the screen: this control is effectively visible in a shown, non-minimised
    // window.
    private bool OnScreen() =>
        IsEffectivelyVisible
        && TopLevel.GetTopLevel(this) is { IsVisible: true } top
        && (top as Window)?.WindowState != WindowState.Minimized;

    private Color WarmWaitingColor(TimeSpan waited)
    {
        double fullMinutes = Math.Max(1, _waitingTimerRedMinutes);
        double t = Math.Clamp(waited.TotalMinutes / fullMinutes, 0.0, 1.0);
        var to = Color.FromRgb(239, 68, 68);
        byte Lerp(byte a, byte b) => (byte)Math.Round(a + (b - a) * t);
        return Color.FromRgb(Lerp(AwaitingColor.R, to.R), Lerp(AwaitingColor.G, to.G), Lerp(AwaitingColor.B, to.B));
    }

    // ── "Autonomous" section header ───────────────────────────────────────────
    // The shared collapsible-section style, matching the Friends header: a chevron + caption on
    // the left, a right-hand count, a hover wash over the whole band, and a click on the band toggles
    // collapse (see RouteClick). The bot glyph rides next to the count (mirroring Friends' "N active" dot),
    // keeping the caption left-aligned with the other section captions.
    private Rect _autonomousHeaderRect;
    private bool _hoveredAutonomousHeader;

    private void DrawSectionHeaderRow(DrawingContext ctx, DisplayRow row, double top, double width)
    {
        double midY = top + SectionRowHeight / 2;
        _autonomousHeaderRect = new Rect(0, top, width, SectionRowHeight);

        if (_hoveredAutonomousHeader)
            OverlayDraw.Panel(ctx, new Rect(HorizPad - 4, top + 3, width - 2 * (HorizPad - 4), SectionRowHeight - 6),
                FeedHoverBrush, null, 6);

        DrawChevron(ctx, HorizPad + 4, midY, _autonomousExpanded);
        var capFt = OverlayDraw.Text("Autonomous", FeedCaptionSize, MutedBrush, FontWeight.SemiBold);
        OverlayDraw.TextLeftMid(ctx, capFt, HorizPad + 14, midY);

        // Far right: the bot glyph + session count, so a collapsed section still says how many are running.
        var nFt = OverlayDraw.Text(row.SectionCount.ToString(), FeedCaptionSize, MutedBrush);
        double nx = width - HorizPad - nFt.Width;
        OverlayDraw.TextLeftMid(ctx, nFt, nx, midY);
        DrawBotIcon(ctx, nx - BotIconWidth - 2, midY);
    }

    // ── Sub-agent / teammate rows ─────────────────────────────────────────────
    private void DrawSubAgentRow(DrawingContext ctx, int rowIndex, DisplayRow row, double top, double width)
    {
        var sub = row.Sub!;
        int depth = Math.Max(1, row.Depth);
        double midY = top + SubRowHeight / 2;

        // Tree connector: one SubIndent step of indent per nesting level, with the branch dropping from
        // the row above at the parent's marker column and turning in to this node's marker.
        double branchX = HorizPad + SubIndent * (depth - 1) + 4;
        double markerX = HorizPad + SubIndent * depth;
        ctx.DrawLine(TreeLinePen, new Point(branchX, top - SubRowHeight / 2), new Point(branchX, midY));

        bool hasChildren = sub.Children.Count > 0;
        bool collapsed = hasChildren && _collapsedAgents.Contains(sub.AgentId);
        if (hasChildren)
        {
            // A node with children carries an expand/collapse chevron on the branch, in place of the
            // horizontal stub; clicking it toggles the subtree (see RouteClick).
            var chevron = OverlayDraw.Text(collapsed ? "▸" : "▾", SectionChev, MutedBrush);
            OverlayDraw.TextLeftMid(ctx, chevron, markerX - 11, midY);
            _subChevronRects[rowIndex] = new Rect(branchX - 2, top, markerX - branchX + 8, SubRowHeight);
        }
        else
        {
            ctx.DrawLine(TreeLinePen, new Point(branchX, midY), new Point(markerX - 2, midY));
        }

        int hidden = collapsed ? HiddenDescendantCount(sub) : 0;
        if (sub.IsTeammate) DrawTeammateRow(ctx, sub, markerX, midY, width, hidden);
        else DrawPlainSubAgentRow(ctx, sub, markerX, midY, width, hidden);
    }

    // The "+N" muted hidden-count badge on a collapsed node, drawn just left of the row's status text.
    // Returns the width it reserves (badge + gap, or 0) so the label can shrink to avoid overrunning it.
    private double DrawHiddenBadge(DrawingContext ctx, int hidden, double statusW, double midY, double width)
    {
        if (hidden <= 0) return 0;
        string badge = "+" + hidden;
        double badgeW = OverlayDraw.MeasureWidth(badge, SubStatusSize) + 8;
        OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(badge, SubStatusSize, MutedBrush),
            width - HorizPad - statusW - badgeW + 2, midY);
        return badgeW;
    }

    private void DrawPlainSubAgentRow(DrawingContext ctx, SubAgent sub, double dotX, double midY, double width, int hidden)
    {
        ctx.DrawEllipse(SubAgentBrush, null, new Point(dotX + 3, midY), 3, 3);

        const string statusText = "running";
        double statusW = OverlayDraw.MeasureWidth(statusText, SubStatusSize);
        double badgeW = DrawHiddenBadge(ctx, hidden, statusW, midY, width);
        double labelX = dotX + 12;
        double labelMaxW = width - labelX - HorizPad - statusW - badgeW - 6;

        string type = sub.AgentType?.Trim() ?? "";
        string desc = sub.Description?.Trim() ?? "";
        if (string.Equals(desc, type, StringComparison.Ordinal)) desc = "";
        if (type.Length == 0 && desc.Length == 0) desc = "sub-agent";

        double x = labelX;
        if (type.Length > 0)
        {
            string typeTrunc = OverlayDraw.Truncate(type, SubNameSize, labelMaxW / 2);
            OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(typeTrunc, SubNameSize, MutedBrush), x, midY);
            x += OverlayDraw.MeasureWidth(typeTrunc, SubNameSize) + 8;
        }
        if (desc.Length > 0)
        {
            string descTrunc = OverlayDraw.Truncate(desc, SubNameSize, labelMaxW - (x - labelX));
            OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(descTrunc, SubNameSize, FgBrush), x, midY);
        }

        OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(statusText, SubStatusSize, SubAgentBrush),
            width - HorizPad - statusW, midY);
    }

    private void DrawTeammateRow(DrawingContext ctx, SubAgent sub, double glyphX, double midY, double width, int hidden)
    {
        bool idle = sub.IsIdle;
        Color teamColor = Palette.TeamColor(sub.Color);
        Color nameColor = idle ? Palette.Blend(teamColor, BgColor, 0.55f) : teamColor;
        Color textColor = idle ? Palette.Blend(FgColor, BgColor, 0.55f) : FgColor;
        var nameBrush = OverlayDraw.Brush(nameColor);
        var textBrush = OverlayDraw.Brush(textColor);

        DrawTeammateGlyph(ctx, glyphX, midY, nameColor);

        string stateText = idle ? "idle" : "working";
        double stateW = OverlayDraw.MeasureWidth(stateText, SubStatusSize);
        double badgeW = DrawHiddenBadge(ctx, hidden, stateW, midY, width);
        double labelX = glyphX + 16;
        double labelMaxW = width - labelX - HorizPad - stateW - badgeW - 6;

        string handle = "@" + (string.IsNullOrWhiteSpace(sub.Name) ? "teammate" : sub.Name!.Trim());
        string handleTrunc = OverlayDraw.Truncate(handle, SubNameSize, labelMaxW);
        OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(handleTrunc, SubNameSize, nameBrush), labelX, midY);
        double x = labelX + OverlayDraw.MeasureWidth(handleTrunc, SubNameSize) + 8;

        string activity = idle ? "" : sub.Activity?.Trim() ?? "";
        if (activity.Length > 0)
        {
            double remaining = labelMaxW - (x - labelX);
            if (remaining > 24)
            {
                string actTrunc = OverlayDraw.Truncate(activity, SubNameSize, remaining);
                OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(actTrunc, SubNameSize, textBrush), x, midY);
            }
        }

        OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(stateText, SubStatusSize, idle ? textBrush : nameBrush),
            width - HorizPad - stateW, midY);
    }

    // Glyph shapes are built once, around the point their painter translates to (usually (x, midY)), and drawn under
    // that translation, as OverlayCanvas.Dnd does. Building a StreamGeometry per glyph per row on every paint was a
    // steady allocation on every overlay frame (perf review PF18).
    internal static Geometry GlyphShape(Action<StreamGeometryContext> figures)
    {
        var g = new StreamGeometry();
        using (var gc = g.Open()) figures(gc);
        return g;
    }

    private static DrawingContext.PushedState At(DrawingContext ctx, double x, double y) =>
        ctx.PushTransform(Matrix.CreateTranslation(x, y));

    private const double TeammateHeadD = 5;

    // The teammate's shoulders: the top half of a small ellipse below the head.
    private static readonly Geometry TeammateShoulders = GlyphShape(gc =>
    {
        var r = new Rect(-1, 1, TeammateHeadD + 3, TeammateHeadD + 2);
        gc.BeginFigure(new Point(r.Left, r.Center.Y), isFilled: true);
        gc.ArcTo(new Point(r.Right, r.Center.Y), new Size(r.Width / 2, r.Height / 2), 0, false, SweepDirection.CounterClockwise);
        gc.EndFigure(true);
    });

    // A small "person" mark — a head circle above a shoulders dome — in the given colour, centred on (x, midY).
    private static void DrawTeammateGlyph(DrawingContext ctx, double x, double midY, Color color)
    {
        var brush = OverlayDraw.Brush(color);
        ctx.DrawEllipse(brush, null, new Point(x + TeammateHeadD / 2, midY - 5 + TeammateHeadD / 2), TeammateHeadD / 2, TeammateHeadD / 2);
        using (At(ctx, x, midY)) ctx.DrawGeometry(brush, null, TeammateShoulders);
    }

    // The background-session robot glyph: antenna + rounded-square face + two dot eyes.
    private static void DrawBotIcon(DrawingContext ctx, double x, double midY)
    {
        var pen = OverlayDraw.Pen(BotBrush, 1.3, lineCap: PenLineCap.Round);
        const double w = 11, h = 9;
        double left = x, top = midY - h / 2 + 1;
        double cx = left + w / 2;

        ctx.DrawLine(pen, new Point(cx, top - 3), new Point(cx, top));          // antenna
        ctx.DrawEllipse(BotBrush, null, new Point(cx, top - 3.5), 1.5, 1.5);    // antenna cap
        ctx.DrawRectangle(null, pen, new RoundedRect(new Rect(left, top, w, h), 2)); // face
        ctx.DrawEllipse(BotBrush, null, new Point(left + 3.5, top + 4), 1, 1);  // eyes
        ctx.DrawEllipse(BotBrush, null, new Point(left + w - 3.5, top + 4), 1, 1);
    }

    // The Claude Desktop glyph: a little monitor (screen + stand). The fallback for a Claude Desktop session
    // (in the status-dot slot) until its real app icon resolves; drawn in the row's status colour.
    private static void DrawDesktopIcon(DrawingContext ctx, double x, double midY, IBrush brush)
    {
        var pen = OverlayDraw.Pen(brush, 1.3, null, PenLineCap.Round, PenLineJoin.Round);
        const double w = 11, h = 7.5;
        double left = x, top = midY - h / 2 - 1;
        double cx = left + w / 2, bottom = top + h;

        ctx.DrawRectangle(null, pen, new RoundedRect(new Rect(left, top, w, h), 1.5)); // screen
        ctx.DrawLine(pen, new Point(cx, bottom), new Point(cx, bottom + 2.5));          // stand
        ctx.DrawLine(pen, new Point(cx - 3, bottom + 2.5), new Point(cx + 3, bottom + 2.5)); // base
    }

    // The IDE-host vector mark: a simplified brand silhouette, the fallback in the status-dot slot until the
    // editor's real app icon resolves. Drawn in the given brush (the row's status colour), so it reads as a
    // status indicator in the shape of the editor. Kept small and simplified — brand *marks* at glyph size,
    // not pixel-faithful logos.
    private static void DrawIdeIcon(DrawingContext ctx, double x, double midY, IdeHostKind kind, IBrush brush)
    {
        switch (kind)
        {
            case IdeHostKind.VsCode:    DrawVsCodeIcon(ctx, x, midY, brush);    break;
            case IdeHostKind.Cursor:    DrawCursorIcon(ctx, x, midY, brush);    break;
            case IdeHostKind.Windsurf:  DrawWindsurfIcon(ctx, x, midY, brush);  break;
            case IdeHostKind.JetBrains: DrawJetBrainsIcon(ctx, x, midY, brush); break;
            default:                    DrawGenericIdeIcon(ctx, x, midY, brush); break;
        }
    }

    // Draws the host-app icon (rendered from its executable) fit into a dot-scale box centred on (cx, cy) —
    // the status-dot centre — so it lines up with the plain dots on other rows.
    private static void DrawOriginBitmap(DrawingContext ctx, double cx, double cy, Bitmap icon)
    {
        var src = icon.Size;
        double scale = Math.Min(OriginIconSize / src.Width, OriginIconSize / src.Height);
        double w = src.Width * scale, h = src.Height * scale;
        ctx.DrawImage(icon, new Rect(src), new Rect(cx - w / 2, cy - h / 2, w, h));
    }

    // VS Code: the blue folded-ribbon silhouette — a vertical spine on the left, with the two ribbon tips
    // and the central fold-notch opening to the right.
    private static readonly Geometry VsCodeRibbon = GlyphShape(gc =>
    {
        const double w = 12, h = 13, left = 0, top = -h / 2;
        gc.BeginFigure(new Point(left, top), isFilled: true);        // spine top
        gc.LineTo(new Point(left, top + h));                          // spine (full-height left edge)
        gc.LineTo(new Point(left + w, top + 0.72 * h));               // lower-right tip
        gc.LineTo(new Point(left + 0.58 * w, top + 0.50 * h));        // fold crease
        gc.LineTo(new Point(left + w, top + 0.28 * h));               // upper-right tip
        gc.EndFigure(true);
    });

    private static void DrawVsCodeIcon(DrawingContext ctx, double x, double midY, IBrush brush)
    {
        using (At(ctx, x, midY)) ctx.DrawGeometry(brush, null, VsCodeRibbon);
    }

    private static readonly Geometry CursorHex = GlyphShape(gc =>
    {
        const double w = 12, h = 13, left = 0, top = -h / 2, cx = left + w / 2;
        gc.BeginFigure(new Point(cx, top), isFilled: false);
        gc.LineTo(new Point(left + w, top + 0.25 * h)); gc.LineTo(new Point(left + w, top + 0.75 * h));
        gc.LineTo(new Point(cx, top + h)); gc.LineTo(new Point(left, top + 0.75 * h)); gc.LineTo(new Point(left, top + 0.25 * h));
        gc.EndFigure(true);
    });

    // Cursor: an isometric cube (three rhombic faces).
    private static void DrawCursorIcon(DrawingContext ctx, double x, double midY, IBrush brush)
    {
        const double w = 12, h = 13;
        double left = x, top = midY - h / 2, cx = left + w / 2, cy = midY;
        var pen = OverlayDraw.Pen(brush, 1.2, null, PenLineCap.Round, PenLineJoin.Round);
        var apex   = new Point(cx, top);
        var lR     = new Point(left + w, top + 0.75 * h);
        var lL     = new Point(left, top + 0.75 * h);
        var centre = new Point(cx, cy);

        using (At(ctx, x, midY)) ctx.DrawGeometry(null, pen, CursorHex);
        ctx.DrawLine(pen, centre, apex);   // three spokes → the cube's visible edges
        ctx.DrawLine(pen, centre, lL);
        ctx.DrawLine(pen, centre, lR);
    }

    private static readonly Geometry WindsurfSail = GlyphShape(gc =>
    {
        const double w = 12, h = 13, left = 0, top = -h / 2, mastX = left + 3;
        gc.BeginFigure(new Point(mastX, top + 1), isFilled: true);
        gc.LineTo(new Point(left + w - 1, top + 0.42 * h));
        gc.LineTo(new Point(mastX, top + 0.64 * h));
        gc.EndFigure(true);
    });

    // Windsurf: a sail (filled triangle) on a mast, over a short board.
    private static void DrawWindsurfIcon(DrawingContext ctx, double x, double midY, IBrush brush)
    {
        const double w = 12, h = 13;
        double left = x, top = midY - h / 2;
        double mastX = left + 3;
        var pen = OverlayDraw.Pen(brush, 1.2, null, PenLineCap.Round, PenLineJoin.Round);

        using (At(ctx, x, midY)) ctx.DrawGeometry(brush, null, WindsurfSail);
        ctx.DrawLine(pen, new Point(mastX, top + 1), new Point(mastX, top + h - 2));           // mast
        ctx.DrawLine(pen, new Point(left + 1, top + h - 2), new Point(left + w - 1, top + h - 2)); // board
    }

    // JetBrains: the brand's rounded square, with a small square punched out of a corner (a nod to the
    // segmented product marks). One glyph covers every JetBrains IDE; the tooltip names the product.
    private static void DrawJetBrainsIcon(DrawingContext ctx, double x, double midY, IBrush brush)
    {
        const double s = 12;
        double left = x, top = midY - s / 2;
        ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(left, top, s, s), 2.5));
        // Punch a small square in the surface tone at the lower-left, echoing the logo's inner element.
        double n = s * 0.3;
        ctx.DrawRectangle(BgFillBrush, null, new Rect(left + s * 0.18, top + s * 0.52, n, n));
    }

    // Generic editor fallback (Zed, Visual Studio, an unmatched host): the "</>" code mark.
    private static readonly Geometry GenericIdeChevrons = GlyphShape(gc =>
    {
        const double w = 12, h = 12, left = 0, top = -h / 2, midY = 0;
        gc.BeginFigure(new Point(left + 3.5, top + 2), isFilled: false);   // "<"
        gc.LineTo(new Point(left + 0.5, midY));
        gc.LineTo(new Point(left + 3.5, top + h - 2));
        gc.EndFigure(false);
        gc.BeginFigure(new Point(left + w - 3.5, top + 2), isFilled: false); // ">"
        gc.LineTo(new Point(left + w - 0.5, midY));
        gc.LineTo(new Point(left + w - 3.5, top + h - 2));
        gc.EndFigure(false);
    });

    private static void DrawGenericIdeIcon(DrawingContext ctx, double x, double midY, IBrush brush)
    {
        const double w = 12, h = 12;
        double left = x, top = midY - h / 2;
        var pen = OverlayDraw.Pen(brush, 1.2, null, PenLineCap.Round, PenLineJoin.Round);

        using (At(ctx, x, midY)) ctx.DrawGeometry(null, pen, GenericIdeChevrons);
        ctx.DrawLine(pen, new Point(left + w * 0.62, top + 1.5), new Point(left + w * 0.38, top + h - 1.5)); // "/"
    }

    // The remote-control "broadcast" glyph: a source dot with two quarter-arc waves rising up-right.
    // internal so the composer toolbar's RemoteGlyph can paint the exact same mark (see Views.RemoteGlyph).
    internal static void DrawRemoteIcon(DrawingContext ctx, double originX, double midY)
    {
        var pen = OverlayDraw.Pen(RemoteBrush, 2.25, lineCap: PenLineCap.Round);
        double oy = midY + 4;
        ctx.DrawEllipse(RemoteBrush, null, new Point(originX, oy), 2, 2);
        OverlayDraw.Arc(ctx, pen, originX, oy, 5, 270, 90);
        OverlayDraw.Arc(ctx, pen, originX, oy, 9, 270, 90);
    }

    // The external-notify glyph: an envelope outline with a "V" flap.
    // internal so the composer toolbar's MailGlyph can paint the exact same mark (see Views.MailGlyph).
    internal static void DrawMailIcon(DrawingContext ctx, double x, double midY)
    {
        var pen = OverlayDraw.Pen(MailBrush, 1.3, null, PenLineCap.Round, PenLineJoin.Round);
        const double w = 11, h = 8;
        double top = midY - h / 2;
        ctx.DrawRectangle(null, pen, new Rect(x, top, w, h));
        using (At(ctx, x, midY)) ctx.DrawGeometry(null, pen, MailFlap);
    }

    private static readonly Geometry MailFlap = GlyphShape(gc =>
    {
        const double w = 11, h = 8, x = 0, top = -h / 2;
        gc.BeginFigure(new Point(x, top), isFilled: false);
        gc.LineTo(new Point(x + w / 2, top + h / 2));
        gc.LineTo(new Point(x + w, top));
        gc.EndFigure(false);
    });

    // The pinned-note glyph: a small dog-eared page (folded top-right corner) with two short "text"
    // lines, in the sticky-note amber. Marks a row that carries a note; hovering it pops the full text.
    internal static void DrawNoteIcon(DrawingContext ctx, double x, double midY, IBrush? brush = null)
    {
        var pen = OverlayDraw.Pen(brush ?? NoteBrush, 1.3, null, PenLineCap.Round, PenLineJoin.Round);
        const double w = 10, h = 12;
        double left = x, top = midY - h / 2, right = left + w;

        using (At(ctx, x, midY))
        {
            ctx.DrawGeometry(null, pen, NotePage);
            ctx.DrawGeometry(null, pen, NoteFold);   // the folded corner
        }
        // Two text lines.
        ctx.DrawLine(pen, new Point(left + 2.5, top + 6), new Point(right - 2.5, top + 6));
        ctx.DrawLine(pen, new Point(left + 2.5, top + 9), new Point(right - 3.5, top + 9));
    }

    private const double NoteW = 10, NoteH = 12, NoteFoldSize = 3.5;

    private static readonly Geometry NotePage = GlyphShape(gc =>
    {
        double left = 0, top = -NoteH / 2, right = left + NoteW, bottom = top + NoteH;
        gc.BeginFigure(new Point(left, top), isFilled: false);
        gc.LineTo(new Point(right - NoteFoldSize, top));
        gc.LineTo(new Point(right, top + NoteFoldSize));
        gc.LineTo(new Point(right, bottom));
        gc.LineTo(new Point(left, bottom));
        gc.EndFigure(true);
    });

    private static readonly Geometry NoteFold = GlyphShape(gc =>
    {
        double top = -NoteH / 2, right = NoteW;
        gc.BeginFigure(new Point(right - NoteFoldSize, top), isFilled: false);
        gc.LineTo(new Point(right - NoteFoldSize, top + NoteFoldSize));
        gc.LineTo(new Point(right, top + NoteFoldSize));
        gc.EndFigure(false);
    });

    // The artifact glyph: two staggered rounded-square outlines in amber (brighter when hovered).
    // Clickable — hit-testing + hover wiring land in 4.11.
    private static void DrawArtifactIcon(DrawingContext ctx, double x, double midY, bool hovered) =>
        DrawArtifactIcon(ctx, x, midY, hovered ? ArtifactHover : ArtifactBrush);

    /// <summary>The artifact glyph tinted with an explicit brush — lets the composer toolbar draw the exact
    /// same mark as the overlay row (see <see cref="Views.ArtifactGlyph"/>). Defaults to the ambient amber.</summary>
    internal static void DrawArtifactIcon(DrawingContext ctx, double x, double midY, IBrush? brush)
    {
        var pen = OverlayDraw.Pen(brush ?? ArtifactBrush, 1.4, null, PenLineCap.Flat, PenLineJoin.Round);
        const double side = 8, offset = 3, radius = 2;
        double top = midY - (side + offset) / 2;
        ctx.DrawRectangle(null, pen, new RoundedRect(new Rect(x, top, side, side), radius));
        ctx.DrawRectangle(null, pen, new RoundedRect(new Rect(x + offset, top + offset, side, side), radius));
    }

    // The Markdown glyph: the canonical Markdown mark — a rounded-rect badge holding an "M" and a
    // down-arrow — marking a session that produced a .md file. Clickable (opens the Markdown window); rests
    // dimmed so it stays ambient and brightens on hover.
    private static void DrawMdIcon(DrawingContext ctx, double x, double midY, bool hovered) =>
        DrawMdIcon(ctx, x, midY, hovered ? MarkdownBrush : MarkdownDimBrush);

    /// <summary>The Markdown glyph tinted with an explicit brush — lets the composer toolbar draw the exact
    /// same mark as the overlay row (see <see cref="Views.MarkdownGlyph"/>). Defaults to the full-strength pink.</summary>
    internal static void DrawMdIcon(DrawingContext ctx, double x, double midY, IBrush? brush)
    {
        var pen = OverlayDraw.Pen(brush ?? MarkdownBrush, 1.3, null, PenLineCap.Round, PenLineJoin.Round);
        const double w = 16, h = 11, radius = 2.5;
        double left = x, top = midY - h / 2;
        ctx.DrawRectangle(null, pen, new RoundedRect(new Rect(left, top, w, h), radius));

        double iTop = top + 3, iBot = top + h - 3;   // inner glyph band the M/arrow sit within

        // Down-arrow on the right half: a stem topped nothing, with a chevron head at the foot.
        double ax = left + 11.5;
        ctx.DrawLine(pen, new Point(ax, iTop), new Point(ax, iBot));
        using (At(ctx, x, midY))
        {
            ctx.DrawGeometry(null, pen, MdM);
            ctx.DrawGeometry(null, pen, MdArrowHead);
        }
    }

    private const double MdH = 11;

    // "M": a down-up-down polyline on the left half.
    private static readonly Geometry MdM = GlyphShape(gc =>
    {
        double left = 0, top = -MdH / 2, iTop = top + 3, iBot = top + MdH - 3;
        gc.BeginFigure(new Point(left + 3, iBot), isFilled: false);
        gc.LineTo(new Point(left + 3, iTop));
        gc.LineTo(new Point(left + 5.5, iTop + 2.6));
        gc.LineTo(new Point(left + 8, iTop));
        gc.LineTo(new Point(left + 8, iBot));
        gc.EndFigure(false);
    });

    private static readonly Geometry MdArrowHead = GlyphShape(gc =>
    {
        double iBot = -MdH / 2 + MdH - 3, ax = 11.5;
        gc.BeginFigure(new Point(ax - 2, iBot - 2.6), isFilled: false);
        gc.LineTo(new Point(ax, iBot));
        gc.LineTo(new Point(ax + 2, iBot - 2.6));
        gc.EndFigure(false);
    });

    // GitHub pull-request glyph: the git-merge octicon — a left "base" branch (two nodes joined by a
    // vertical line) with a "source" node on the right curving down to merge into it. Coloured by the PR's
    // state (open/draft/merged/closed); hover brightens. The nodes are filled dots, the lines stroked.
    // internal so the composer toolbar's PrGlyph can paint the exact same state-coloured mark (see Views.PrGlyph).
    internal static void DrawPrIcon(DrawingContext ctx, double x, double midY, PrState state, PrChecksRollup checks, bool hovered,
        bool approved = false)
    {
        IBrush brush = state switch
        {
            PrState.Merged => hovered ? PrMergedHover : PrMergedBrush,
            PrState.Closed => hovered ? PrClosedHover : PrClosedBrush,
            PrState.Draft  => hovered ? PrDraftHover  : PrDraftBrush,
            _              => hovered ? PrOpenHover   : PrOpenBrush,
        };
        var pen = OverlayDraw.Pen(brush, 1.4, null, PenLineCap.Round, PenLineJoin.Round);

        const double node = 1.9;
        double lx = x + 3;             // left (base) branch column
        double rx = x + 11;            // right (source) node column
        double top = midY - 5;
        double bot = midY + 5;

        // Base branch: a vertical line between a top and bottom node.
        ctx.DrawLine(pen, new Point(lx, top + node), new Point(lx, bot - node));
        ctx.DrawEllipse(brush, null, new Point(lx, top + node), node, node);
        ctx.DrawEllipse(brush, null, new Point(lx, bot - node), node, node);

        // Source node up on the right, curving down-left to merge into the base branch's midpoint.
        ctx.DrawEllipse(brush, null, new Point(rx, top + node), node, node);
        using (At(ctx, x, midY)) ctx.DrawGeometry(null, pen, PrMergeCurve);

        // Aggregate CI-check dot, bottom-right of the glyph — a subtle hint at the checks' state (green
        // passing / red failing / blue running). Nothing is drawn when the PR reports no checks. A ring in
        // the panel background sets the dot off from the merge strokes it overlaps.
        IBrush? dotBrush = checks switch
        {
            PrChecksRollup.Passing => PrCheckPassBrush,
            PrChecksRollup.Failing => PrCheckFailBrush,
            PrChecksRollup.Pending => PrCheckPendingBrush,
            _                      => null,
        };
        if (dotBrush != null)
        {
            var dot = new Point(rx + 1.5, bot + 0.5);
            ctx.DrawEllipse(BgFillBrush, null, dot, 3.1, 3.1);
            ctx.DrawEllipse(dotBrush, null, dot, 2.1, 2.1);
        }

        // Approval tick just right of the checks dot, in the glyph's extra PrApprovedTickWidth. Kept apart from
        // the dot rather than replacing it so "approved" and "CI green" stay independently readable.
        if (approved)
        {
            var tickPen = OverlayDraw.Pen(PrCheckPassBrush, 1.5, null, PenLineCap.Round, PenLineJoin.Round);
            using (At(ctx, x, midY)) ctx.DrawGeometry(null, tickPen, PrApprovedTick);
        }
    }

    private static readonly Geometry PrMergeCurve = GlyphShape(gc =>
    {
        const double node = 1.9, lx = 3, rx = 11, top = -5, midY = 0;
        gc.BeginFigure(new Point(rx, top + node * 2), isFilled: false);
        gc.CubicBezierTo(new Point(rx, midY), new Point(lx, midY - node), new Point(lx, midY + 1));
        gc.EndFigure(false);
    });

    private static readonly Geometry PrApprovedTick = GlyphShape(gc =>
    {
        gc.BeginFigure(new Point(16.4, 4.4), isFilled: false);
        gc.LineTo(new Point(18.0, 6.0));
        gc.LineTo(new Point(21.0, 2.4));
        gc.EndFigure(false);
    });

    // Jira ticket glyph: a small luggage-tag pointing left, drawn in Jira's brand blue so it reads as a
    // deep-link rather than a status. The click affordance is the hand cursor + the dwell tooltip (which
    // names the key); the glyph itself doesn't change on hover, matching the other single-action markers.
    // internal so the composer toolbar's JiraGlyph can paint the exact same tag (see Views.JiraGlyph).
    internal static void DrawJiraIcon(DrawingContext ctx, double x, double midY)
    {
        var brush = Palette.JiraBrush;
        var pen = OverlayDraw.Pen(brush, 1.4, null, PenLineCap.Round, PenLineJoin.Round);

        using (At(ctx, x, midY)) ctx.DrawGeometry(null, pen, JiraTag);

        // The tag's eyelet, a small ring near the tip.
        ctx.DrawEllipse(null, pen, new Point(x + 6 + 0.5, midY), 1.0, 1.0);
    }

    // A two-tier pine outline on a short trunk. A tree rather than git's branch mark, which reads too close to the
    // PR glyph's merge mark beside it.
    private static void DrawWorktreeIcon(DrawingContext ctx, double x, double midY, IBrush brush)
    {
        var pen = OverlayDraw.Pen(brush, 1.3, null, PenLineCap.Round, PenLineJoin.Round);
        using (At(ctx, x, midY)) ctx.DrawGeometry(null, pen, WorktreePine);
        ctx.DrawLine(pen, new Point(x + 6, midY + 3), new Point(x + 6, midY + 6));
    }

    private static readonly Geometry WorktreePine = GlyphShape(gc =>
    {
        gc.BeginFigure(new Point(6, -6), isFilled: false);
        gc.LineTo(new Point(9.5, -1.5));
        gc.LineTo(new Point(8, -1.5));
        gc.LineTo(new Point(11, 3));
        gc.LineTo(new Point(1, 3));
        gc.LineTo(new Point(4, -1.5));
        gc.LineTo(new Point(2.5, -1.5));
        gc.EndFigure(true);
    });

    private static readonly Geometry JiraTag = GlyphShape(gc =>
    {
        const double midY = 0, top = midY - 4.5, bot = midY + 4.5, tipX = 2, bodyX = 6, rightX = 13;
        gc.BeginFigure(new Point(tipX, midY), isFilled: false); // the pointed tip on the left
        gc.LineTo(new Point(bodyX, top));
        gc.LineTo(new Point(rightX, top));
        gc.LineTo(new Point(rightX, bot));
        gc.LineTo(new Point(bodyX, bot));
        gc.EndFigure(true);                                     // close the body back to the tip
    });

    private static readonly Geometry WarnTriangle = GlyphShape(gc =>
    {
        const double w = 12, h = 11, x = 0, top = -h / 2, cx = x + w / 2;
        gc.BeginFigure(new Point(cx, top), isFilled: true);
        gc.LineTo(new Point(x, top + h));
        gc.LineTo(new Point(x + w, top + h));
        gc.EndFigure(true);
    });

    // Stuck-detection warning: an amber triangle with an exclamation mark punched out of the panel bg.
    private static void DrawWarnIcon(DrawingContext ctx, double x, double midY)
    {
        const double w = 12, h = 11;
        double top = midY - h / 2;
        double cx = x + w / 2;

        using (At(ctx, x, midY)) ctx.DrawGeometry(WarnBrush, null, WarnTriangle);

        // Exclamation: a short stem above a square dot, in the panel background colour.
        ctx.DrawRectangle(BgFillBrush, null, new Rect(cx - 1, top + 3, 2, 4));
        ctx.DrawRectangle(BgFillBrush, null, new Rect(cx - 1, top + 8, 2, 2));
    }

    // Context-pressure thermometer: glass tube + bulb with mercury rising; colour steps green→yellow→
    // orange→red at the configured thresholds. Painted through the shared static below so the session
    // window's ThermoGlyph wears exactly this glyph, in exactly these colours.
    private void DrawThermoIcon(DrawingContext ctx, float fill, double x, double midY)
        => DrawThermo(ctx, fill, _ctxYellow, _ctxOrange, _ctxRed, x, midY);

    /// <summary>The thermometer's variant colour for a given <paramref name="fill"/> (0..1) and the
    /// yellow/orange/red fraction thresholds — green below yellow, then warming through the bands. Shared
    /// so a text readout beside the glyph can be tinted to match it.</summary>
    internal static Color ThermoColor(float fill, float yellow, float orange, float red) =>
        fill >= red    ? Color.FromRgb(239, 68, 68)
      : fill >= orange ? Color.FromRgb(249, 115, 22)
      : fill >= yellow ? Color.FromRgb(234, 179, 8)
                       : Color.FromRgb(34, 197, 94);

    /// <summary>Paints the context-pressure thermometer (glass tube + bulb + rising mercury), left edge at
    /// <paramref name="x"/>, centred on <paramref name="midY"/>, coloured by the given fraction thresholds.
    /// Static + threshold-parameterised so the session window (<see cref="ThermoGlyph"/>) shares the glyph.</summary>
    internal static void DrawThermo(DrawingContext ctx, float fill, float yellow, float orange, float red, double x, double midY)
    {
        var colBrush = OverlayDraw.Brush(ThermoColor(fill, yellow, orange, red));

        double cx = x + 5;
        var tube = new Rect(cx - 2, midY - 7, 4, 9);
        var bulb = new Rect(cx - 4, midY, 8, 8);

        // Glass background.
        ctx.DrawRectangle(ThermoGlassFill, null, new RoundedRect(tube, 2));
        ctx.DrawEllipse(ThermoGlassFill, null, bulb.Center, bulb.Width / 2, bulb.Height / 2);

        // Mercury rising in the tube.
        double innerH = tube.Height - 2;
        double fillPx = Math.Clamp(fill * innerH, 0, innerH);
        if (fillPx > 0)
            ctx.DrawRectangle(colBrush, null,
                new Rect(tube.X + 1, tube.Bottom - 1 - fillPx, tube.Width - 2, fillPx));

        // Bulb is always full when visible.
        var innerBulb = new Rect(bulb.X + 1, bulb.Y + 1, bulb.Width - 2, bulb.Height - 2);
        ctx.DrawEllipse(colBrush, null, innerBulb.Center, innerBulb.Width / 2, innerBulb.Height / 2);

        // Glass outline.
        ctx.DrawRectangle(null, ThermoOutline, new RoundedRect(tube, 2));
        ctx.DrawEllipse(null, ThermoOutline, bulb.Center, bulb.Width / 2, bulb.Height / 2);
    }

    // The permission-mode badge: two fast-forward chevrons in the mode's colour, faded when idle.
    // A small rounded pill labelling which config directory a session is attributed to (config-dir
    // discovery, Layer 1), drawn only in the multi-config-dir case. Height is derived from the font's
    // measured line height (never a magic pixel value), so the label can't clip on a DPI change — per the
    // owner-drawn text rule. x is the pill's left edge; w is the width the row layout reserved for it.
    private void DrawDirChip(DrawingContext ctx, double x, double midY, string label, double w, bool alert = false)
    {
        var d = MismatchColor;
        var ft = OverlayDraw.Text(label, StatusSize, alert ? OverlayDraw.Brush(d) : MutedBrush);
        double h = ft.Height + 4;
        var fill = alert ? OverlayDraw.Brush(Color.FromArgb(46, d.R, d.G, d.B)) : FeedHoverBrush;
        OverlayDraw.Pill(ctx, fill, new Rect(x, midY - h / 2, Math.Max(0, w - 4), h));
        OverlayDraw.TextLeftMid(ctx, ft, x + 6, midY);
    }

    private static void DrawModeBadge(DrawingContext ctx, PermissionMode mode, double x, double midY, int alpha)
    {
        Color c = Palette.ModeColor(mode);
        if (alpha < 255) c = Color.FromArgb((byte)alpha, c.R, c.G, c.B);
        DrawModeChevrons(ctx, OverlayDraw.Brush(c), x, midY);
    }

    /// <summary>The mode badge's glyph — two fast-forward chevrons (~11×8 DIPs, left edge at <paramref name="x"/>,
    /// centred on <paramref name="midY"/>) — shared with the session window so its mode pill and menu wear
    /// exactly the badge the overlay rows do.</summary>
    internal static void DrawModeChevrons(DrawingContext ctx, IBrush brush, double x, double midY)
    {
        using (At(ctx, x, midY)) ctx.DrawGeometry(brush, null, ModeChevrons);
    }

    private static readonly Geometry ModeChevrons = GlyphShape(gc =>
    {
        const double hh = 4, w = 5;
        foreach (double x in new[] { 0, w + 1 })
        {
            gc.BeginFigure(new Point(x, -hh), isFilled: true);
            gc.LineTo(new Point(x + w, 0));
            gc.LineTo(new Point(x, hh));
            gc.EndFigure(true);
        }
    });

    // A session's rolled-up resource use as two stacked micro-bars — CPU on top, RAM below — each filled
    // proportionally and coloured by load (green → red via Palette.UsageColor). CPU is a percentage of
    // the whole machine; RAM is drawn against total physical RAM (the same denominator as the strip's
    // RAM bar), so a row's bars are directly comparable to the machine total. x is the left edge of the
    // reserved MetricsBarWidth; midY is the row's name-line centre.
    private void DrawMetricsBars(DrawingContext ctx, SessionMetrics m, double x, double midY)
    {
        const double barH = 3;
        double barW = MetricsBarWidth - 4; // small inset within the reserved width
        double cpuY = midY - 4;            // top bar just above centre  (WinForms: midY − gap/2 − barH)
        double ramY = midY + 1;            // bottom bar just below       (WinForms: midY + (gap+1)/2)

        double cpuPct = Math.Clamp(m.CpuPercent, 0, 100);
        double ramPct = _sysMetrics.TotalRamBytes > 0
            ? Math.Clamp(100.0 * m.RamBytes / _sysMetrics.TotalRamBytes, 0, 100)
            : 0;

        DrawMiniBar(ctx, x, cpuY, barW, barH, cpuPct);
        DrawMiniBar(ctx, x, ramY, barW, barH, ramPct);
    }

    private static void DrawMiniBar(DrawingContext ctx, double x, double y, double w, double h, double pct)
    {
        OverlayDraw.Pill(ctx, OverlayDraw.Brush(UsageTrackColor), new Rect(x, y, w, h));
        double fillW = Math.Round(w * pct / 100.0);
        if (fillW > 0)
            OverlayDraw.Pill(ctx, OverlayDraw.Brush(Palette.UsageColor(pct)), new Rect(x, y, fillW, h));
    }

    // ── Pointer interaction ──────────────────────────────────────────────────
    // Hover highlight + hand cursors; the header doubles as a drag handle (manual reposition, so a click
    // still toggles expand/collapse — drag vs click is told apart by a small movement threshold, as in
    // the WinForms form). Click routing runs on release (when it wasn't a drag): artifact-open, row-focus,
    // quick-link launch, section toggle, header expand. Right-click opens the context menu.
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly Cursor ResizeCursor = new(StandardCursorType.SizeWestEast);

    // Which edge (if any) a point is over for a resize drag. Floating is resizable from *either* side; the
    // docked column only from its open (inner) side — the outer edge is locked flush to the screen. Grips live
    // in the body only (below the header) so they can't collide with header icons / the drag-to-move gesture,
    // and never in dense mode or the collapsed docked strip (those own their own geometry).
    private enum ResizeEdge { None, FloatingLeft, FloatingRight, Docked }
    private ResizeEdge HitResizeEdge(Point p)
    {
        if (_denseCtl.IsDense || OwnerWindow is null) return ResizeEdge.None;
        if (p.Y < HeaderHeight || p.Y > Bounds.Height) return ResizeEdge.None;
        double w = Bounds.Width;
        if (_docked)
        {
            if (_dockCollapsed) return ResizeEdge.None;
            bool innerLeft = _dockSide != HAnchor.Left;   // right-docked → the open edge is on the left
            bool hit = innerLeft ? p.X <= ResizeGripWidth : p.X >= w - ResizeGripWidth;
            return hit ? ResizeEdge.Docked : ResizeEdge.None;
        }
        if (p.X <= ResizeGripWidth) return ResizeEdge.FloatingLeft;
        if (p.X >= w - ResizeGripWidth) return ResizeEdge.FloatingRight;
        return ResizeEdge.None;
    }

    // Arms an edge-resize drag: records the grabbed edge, the cursor's start screen X, and the start width.
    // Floating also captures the physical X of the *held* (opposite) edge and locks the window to manual sizing
    // so the per-move Width/Position writes hold (the first frames may still be on the XAML SizeToContent auto-fit).
    private void ArmResize(ResizeEdge edge, Point p, Window w)
    {
        double scale = w.RenderScaling <= 0 ? 1.0 : w.RenderScaling;
        _resizeEdge = edge;
        _resized = false;
        _resizeStartCursorX = this.PointToScreen(p).X;
        if (edge == ResizeEdge.Docked)
        {
            _resizeStartWidth = DockExpandedWidth;
            return;
        }
        if (w.SizeToContent != SizeToContent.Manual)
        {
            w.SizeToContent = SizeToContent.Manual;
            w.Height = Draw(null, CurrentFloatingWidth);
            w.Width = CurrentFloatingWidth;
        }
        _resizeStartWidth = CurrentFloatingWidth;
        int physW = Math.Max(1, (int)(CurrentFloatingWidth * scale));
        _resizeFixedEdgeX = edge == ResizeEdge.FloatingLeft ? w.Position.X + physW : w.Position.X;
    }

    // Drag state. A left press in the header arms a potential drag; once the pointer moves past a small
    // threshold we move the window ourselves (manual drag, see OnPointerMoved). A press that never moves is a
    // click, routed on release (header toggle, row focus, artifact / quick-link open).
    private bool _leftPressed;
    private bool _headerArmed;
    private bool _headerDragged;
    // The floating header drag is manual (we move the window ourselves on pointer-move), mirroring the dense
    // drag below. It used to hand off to the OS via BeginMoveDrag, but on Windows that returns immediately,
    // delivers no PointerReleased, and streams moves only through the window's PositionChanged — so the drag
    // never cleanly ended: _headerDragged leaked true and the window was never re-fitted after a session
    // arrived mid-drag (it clipped). Owning the move keeps pointer capture, so a real mouse-up ends it.
    private PixelPoint _headerDragStartScreen; // cursor screen pos at press (physical px)
    private PixelPoint _headerStartWindowPos;  // window top-left at press (physical px)

    // Edge resize drag. Floating grows from whichever edge is grabbed, holding the *opposite* edge fixed; the
    // docked column grows from its open edge, holding the screen-flush edge fixed (ApplyDockedGeometry owns the
    // reposition + re-reservation). We record the cursor's screen X, the fixed edge's physical X (floating), and
    // the start width, so the move tracks the cursor's horizontal displacement. Runtime-only — never persisted.
    private ResizeEdge _resizeEdge;    // None = no drag armed
    private bool _resized;
    private int _resizeStartCursorX;   // cursor screen X at press (physical px)
    private int _resizeFixedEdgeX;     // floating: the opposite (held) edge in physical px
    private double _resizeStartWidth;  // panel width at press (DIP)
    private ResizeEdge _hoverResizeEdge; // which edge the grip hint highlights (None = no hint)

    // Dense-mode drag is manual (constrained to the docked edge, vertical, with drop lanes) — the OS move
    // loop can't do that, so it can't use BeginMoveDrag. The closed strip drags from anywhere; the open
    // popup drags from its header.
    private bool _denseArmed;
    private bool _denseWasDrag;
    private PixelPoint _denseDragStartScreen;
    private int _denseStartY;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (RearrangeMode) { HandleRearrangeMoved(e); return; }

        var p = e.GetPosition(this);

        if (_thumbDragging) { DragThumbTo(p); base.OnPointerMoved(e); return; }

        // A brand long-press only counts while the pointer stays put — the first real movement means it's
        // becoming a header drag, so cancel the pending arcade summon.
        if (_brandHoldTimer is { IsEnabled: true } &&
            (Math.Abs(p.X - _brandHoldOrigin.X) > 4 || Math.Abs(p.Y - _brandHoldOrigin.Y) > 4))
            BrandHoldCancel();

        // Docked drag-to-redock: once past the threshold, show the edge drop lanes on every monitor and
        // highlight the one under the cursor. The column stays put (edge-locked) until release.
        if (_dockDragArmed)
        {
            var cur = this.PointToScreen(p);
            int dx = cur.X - _dockDragStartScreen.X, dy = cur.Y - _dockDragStartScreen.Y;
            if (!_dockWasDrag && (Math.Abs(dx) > 4 || Math.Abs(dy) > 4)) { _dockWasDrag = true; ShowDockDropZones(); }
            if (_dockWasDrag) UpdateDockDropZone(cur);
            base.OnPointerMoved(e);
            return;
        }

        // Docked collapsed: the rows aren't shown. Only the bottom expand button and the session tiles are
        // interactive, so skip all the row/glyph hit-testing (which would otherwise leave stale hover/tooltip
        // artifacts and clickable dead rows over the column).
        if (_docked && _dockCollapsed)
        {
            bool overToggle = _dockToggleRect.Contains(p);
            if (overToggle != _hoveredDockToggle) { _hoveredDockToggle = overToggle; InvalidateVisual(); }
            int tile = HitTestDockTile(p);
            if (tile != _hoveredDockTile) { _hoveredDockTile = tile; InvalidateVisual(); }
            Cursor = overToggle || tile >= 0 ? HandCursor : Cursor.Default;
            ArmDwell(tile >= 0 ? TipKind.DockTile : TipKind.None, tile);
            base.OnPointerMoved(e);
            return;
        }

        // Expanded docked: track the bottom collapse handle's hover (the rest of the panel stays interactive).
        if (_docked)
        {
            bool overToggle = _dockToggleRect.Contains(p);
            if (overToggle != _hoveredDockToggle) { _hoveredDockToggle = overToggle; InvalidateVisual(); }
        }

        // Dense drag: manual, constrained to the docked edge (vertical), with drop lanes for re-docking.
        if (_denseArmed)
        {
            var cur = this.PointToScreen(p);
            int dx = cur.X - _denseDragStartScreen.X, dy = cur.Y - _denseDragStartScreen.Y;
            if (!_denseWasDrag && (Math.Abs(dx) > 4 || Math.Abs(dy) > 4))
            {
                _denseWasDrag = true;
                _denseCtl.ShowDropZones();
            }
            if (_denseWasDrag) _denseCtl.DragVertical(_denseStartY + dy, cur);
            base.OnPointerMoved(e);
            return;
        }

        // Edge resize drag: widen/narrow the panel. Floating holds the opposite edge fixed (grows into the
        // screen from whichever edge was grabbed); the docked column grows from its open edge with the
        // screen-flush edge held by ApplyDockedGeometry. Clamped to [FormWidth, work-area width]. Runtime-only.
        if (_resizeEdge != ResizeEdge.None && OwnerWindow is { } rzw)
        {
            var cur = this.PointToScreen(p);
            int dx = cur.X - _resizeStartCursorX;
            if (!_resized && Math.Abs(dx) > 4) _resized = true;
            if (_resized)
            {
                double scale = rzw.RenderScaling <= 0 ? 1.0 : rzw.RenderScaling;
                double max = MaxFloatingWidthDip(rzw);
                if (_resizeEdge == ResizeEdge.Docked)
                {
                    // Right-docked → open edge is the left, so dragging left (dx<0) widens; left-docked is mirrored.
                    double deltaDip = (_dockSide == HAnchor.Left ? dx : -dx) / scale;
                    _dockedWidthDip = Math.Clamp(_resizeStartWidth + deltaDip, FormWidth, max);
                    ApplyDockedGeometry(reserve: false);   // live resize; the OS re-reserve lands on release
                }
                else
                {
                    // Floating: left edge held right fixed (dx<0 widens); right edge held left fixed (dx>0 widens).
                    double deltaDip = (_resizeEdge == ResizeEdge.FloatingLeft ? -dx : dx) / scale;
                    double newWidth = Math.Clamp(_resizeStartWidth + deltaDip, FormWidth, max);
                    _floatingWidthDip = newWidth;
                    int newPhysW = Math.Max(1, (int)(newWidth * scale));
                    rzw.Width = newWidth;
                    // Left-edge drag moves the window (right edge is the fixed one); right-edge drag leaves the
                    // top-left where it is. Route through SetFloatingPosition so PositionChanged reads it as ours.
                    int newX = _resizeEdge == ResizeEdge.FloatingLeft ? _resizeFixedEdgeX - newPhysW : _resizeFixedEdgeX;
                    SetFloatingPosition(rzw, new PixelPoint(newX, rzw.Position.Y));
                }
                InvalidateMeasure();
                InvalidateVisual();
            }
            base.OnPointerMoved(e);
            return;
        }

        // Floating header drag: manual, so we keep pointer capture and a real mouse-up ends it (see the field
        // comment on _headerDragStartScreen for why the old OS BeginMoveDrag path was abandoned). We move the
        // window by the cursor's total screen displacement since the press — PointToScreen recovers the true
        // cursor position regardless of how far the window has already moved, so there's no drift.
        if (_headerArmed)
        {
            var cur = this.PointToScreen(p);
            int dx = cur.X - _headerDragStartScreen.X, dy = cur.Y - _headerDragStartScreen.Y;
            if (!_headerDragged && (Math.Abs(dx) > 4 || Math.Abs(dy) > 4)) _headerDragged = true;
            if (_headerDragged && OwnerWindow is { } w)
                w.Position = new PixelPoint(_headerStartWindowPos.X + dx, _headerStartWindowPos.Y + dy);
            base.OnPointerMoved(e);
            return;
        }

        int row = HitTestRow(p);
        if (row != _hoveredRow) { _hoveredRow = row; InvalidateVisual(); }

        // The "+ New session" launcher band (guard on ShowFullPanel — its rect is stale in dense mode).
        bool overNewSession = ShowFullPanel && _newSessionRect.Width > 0 && _newSessionRect.Contains(p);
        if (overNewSession != _hoveredNewSession) { _hoveredNewSession = overNewSession; InvalidateVisual(); }
        bool overRoost = ShowFullPanel && _roostRect.Width > 0 && _roostRect.Contains(p);
        if (overRoost != _hoveredRoost) { _hoveredRoost = overRoost; InvalidateVisual(); }
        bool overRecent = OverRecentButton(p);
        if (overRecent != _hoveredRecent) { _hoveredRecent = overRecent; InvalidateVisual(); }
        bool overCompact = OverCompactToggle(p);
        if (overCompact != _hoveredCompactToggle) { _hoveredCompactToggle = overCompact; InvalidateVisual(); }
        bool overScroll = UpdateScrollHover(p);

        int ql = HitTestQuickLink(p);
        if (ql != _hoveredQuickLink) { _hoveredQuickLink = ql; InvalidateVisual(); }

        // The Hypertree strip is one control, like the GitHub strip: the whole band opens the map.
        bool overHypertree = HitTestHypertree(p);
        if (overHypertree != _hoveredHypertree) { _hoveredHypertree = overHypertree; InvalidateVisual(); }

        int daemon = HitTestDaemonRow(p);
        if (daemon != _hoveredDaemonRow) { _hoveredDaemonRow = daemon; InvalidateVisual(); }

        // The Todo strip is one control too: the whole band opens the Todos window.
        bool overTodos = HitTestTodos(p);
        if (overTodos != _hoveredTodos) { _hoveredTodos = overTodos; InvalidateVisual(); }

        bool autoHeader = _autonomousHeaderRect.Width > 0 && _autonomousHeaderRect.Contains(p);
        if (autoHeader != _hoveredAutonomousHeader) { _hoveredAutonomousHeader = autoHeader; InvalidateVisual(); }


        int art = HitTestArtifactIcon(p);
        if (art != _hoveredArtifactRow) { _hoveredArtifactRow = art; InvalidateVisual(); }

        int mdIcon = HitTestMarkdownIcon(p);
        if (mdIcon != _hoveredMarkdownRow) { _hoveredMarkdownRow = mdIcon; InvalidateVisual(); }

        int prIcon = HitRect(_prRects, p);
        if (prIcon != _hoveredPrRow) { _hoveredPrRow = prIcon; InvalidateVisual(); }

        // The Jira glyph doesn't change on hover, so it needs no repaint — just the hand cursor + tooltip.
        int jiraIcon = HitRect(_jiraRects, p);

        int wtIcon = HitRect(_worktreeRects, p);
        if (wtIcon != _hoveredWorktreeRow) { _hoveredWorktreeRow = wtIcon; InvalidateVisual(); }

        int sprigIcon = HitRect(_sprigRowRects, p);
        if (sprigIcon != _hoveredSprigRow) { _hoveredSprigRow = sprigIcon; InvalidateVisual(); }

        bool overUpdate = _updateAvailable && !UpdateInProgress && _updateIconRect.Width > 0 && _updateIconRect.Contains(p);
        if (overUpdate != _hoveredUpdateIcon) { _hoveredUpdateIcon = overUpdate; InvalidateVisual(); }

        bool overDnd = OverDndButton(p);
        if (overDnd != _hoveredDnd) { _hoveredDnd = overDnd; InvalidateVisual(); }

        bool overFooter = ShowFooter && _footerRect.Width > 0 && _footerRect.Contains(p);
        if (overFooter != _hoveredFooter) { _hoveredFooter = overFooter; InvalidateVisual(); }

        bool overNote = _noteButtonRect.Width > 0 && _noteButtonRect.Contains(p);
        if (overNote != _hoveredNoteButton) { _hoveredNoteButton = overNote; InvalidateVisual(); }

        // A row's note glyph is clickable (opens its scratch pad), so it earns the hand cursor too.
        bool overRowNote = HitTestNoteIcon(p) >= 0;

        // The media transport buttons highlight on hover and take the hand cursor like the other controls.
        int media = HitTestMedia(p);
        if (media != _hoveredMediaButton) { _hoveredMediaButton = media; InvalidateVisual(); }

        // The mic strip's app name is itself the jump-to-app control, so it brightens on hover and takes the
        // hand cursor like any other clickable text.
        bool overMicLabel = HitTestMicLabel(p);
        if (overMicLabel != _hoveredMicLabel) { _hoveredMicLabel = overMicLabel; InvalidateVisual(); }

        // The GitHub alerts strip is one control: the whole band opens the alerts window.
        bool overGitHub = HitTestGitHub(p);
        if (overGitHub != _hoveredGitHub) { _hoveredGitHub = overGitHub; InvalidateVisual(); }

        // The temperature chip opens the Resource monitor.
        bool overTempChip = HitTestTempChip(p);
        if (overTempChip != _hoveredTempChip) { _hoveredTempChip = overTempChip; InvalidateVisual(); }

        // The Remembar strip: the note, the plus and the counters are separate controls.
        bool overRemembar = UpdateRemembarHover(p);

        // The feeds row: each head, the "+N" chip and the "+" are separate controls.
        bool overFeeds = UpdateFeedsHover(p);

        // The Sprig section: the header toggles it, each workspace line opens it in sprig.
        bool overSprig = UpdateSprigHover(p);

        // The Social sign-in strip highlights on hover and takes the hand cursor like any other control.
        bool overSocial = _socialSignInRect.Contains(p);
        if (overSocial != _hoveredSocial) { _hoveredSocial = overSocial; InvalidateVisual(); }

        if (UpdateSocialRegionHover(p)) InvalidateVisual();
        bool overRegion = _hoveredSocialHeader || _hoveredSocialCompose || _hoveredSocialAdd || _hoveredReactAdd >= 0
                          || _reactChipRects.Any(c => c.Rect.Contains(p)) || _socialMoreRect.Contains(p);

        // The resize grips: a faint handle hint on the hovered edge (painted in Draw) + the horizontal-resize
        // cursor, which takes priority over the hand/default below.
        ResizeEdge overResizeEdge = _hoveredThumb ? ResizeEdge.None : HitResizeEdge(p);
        if (overResizeEdge != _hoverResizeEdge) { _hoverResizeEdge = overResizeEdge; InvalidateVisual(); }
        bool overResize = overResizeEdge != ResizeEdge.None;

        // Hand cursor over clickable glyphs (quick links + Hypertree branch lines + daemon worker lines +
        // artifacts + the update badge + outage footer + the scratch-pad note button + a row's note glyph +
        // the media buttons + the mic strip's app name + the social region's controls); rows show only the highlight.
        // Clickable only over an account's collapse/expand target — its name (expanded) or its chip (collapsed).
        bool overUsageToggle = InUsageStrip(p) && UsageToggleAt(p) is not null;
        bool overLogin = UpdateLoginButtonHover(p);
        Cursor = overResize ? ResizeCursor
            : (ql >= 0 || overHypertree || daemon >= 0 || art >= 0 || mdIcon >= 0 || prIcon >= 0 || jiraIcon >= 0 || wtIcon >= 0 || sprigIcon >= 0 || overUpdate || overDnd
               || overFooter || overNote || overRowNote || media >= 0 || overMicLabel || overSocial || overRegion || overNewSession
               || overRoost || overRecent || overCompact || overScroll || overUsageToggle || overLogin || overGitHub || overTempChip || overTodos || overFeeds || overSprig || overRemembar)
            ? HandCursor : Cursor.Default;

        UpdateDwell(p);
        base.OnPointerMoved(e);
    }

    // Picks whichever info glyph (or the usage strip) the cursor is over and (re)arms the dwell timer.
    private void UpdateDwell(Point p)
    {
        // Usage hover wash (independent of the dwell tooltip): highlight only the collapse/expand target the
        // cursor is over — an expanded account's name, or a collapsed account's chip — not the whole band.
        OrgUsage? hoverUsage = InUsageStrip(p) ? UsageToggleAt(p) : null;
        if (!ReferenceEquals(hoverUsage, _hoveredUsageSet)) { _hoveredUsageSet = hoverUsage; InvalidateVisual(); }

        (TipKind kind, int row) =
            HitTestThermoIcon(p) is var th && th >= 0 ? (TipKind.Thermo, th) :
            HitTestWarnIcon(p)   is var wa && wa >= 0 ? (TipKind.Warn, wa) :
            HitTestTaskCount(p)  is var ta && ta >= 0 ? (TipKind.Task, ta) :
            HitRect(_bgTaskRects, p) is var bt && bt >= 0 ? (TipKind.BackgroundTasks, bt) :
            HitTestMetrics(p)    is var me && me >= 0 ? (TipKind.Metrics, me) :
            HitRect(_prRects, p) is var pr && pr >= 0 ? (TipKind.Pr, pr) :
            HitRect(_jiraRects, p) is var jr && jr >= 0 ? (TipKind.Jira, jr) :
            HitRect(_worktreeRects, p) is var wt && wt >= 0 ? (TipKind.Worktree, wt) :
            HitRect(_sprigRowRects, p) is var sr && sr >= 0 ? (TipKind.SprigRow, sr) :
            HitRect(_dirRects, p) is var di && di >= 0 ? (TipKind.Dir, di) :
            HitTestOriginIcon(p) is var oi && oi >= 0 ? (TipKind.Origin, oi) :
            _mediaTitleRect.Contains(p)               ? (TipKind.Media, -1) :
            _micLabelRect.Contains(p)                 ? (TipKind.Mic, -1) :
            _noteButtonRect.Width > 0
                && _noteButtonRect.Contains(p)        ? (TipKind.NoteButton, -1) :
            OverDndButton(p)                          ? (TipKind.Dnd, -1) :
            ShowFullPanel && _roostRect.Width > 0
                && _roostRect.Contains(p)             ? (TipKind.Roost, -1) :
            OverRecentButton(p)                       ? (TipKind.Recent, -1) :
            OverCompactToggle(p)                      ? (TipKind.Compact, -1) :
            HitTestGitHub(p)                          ? (TipKind.GitHub, -1) :
            HitTestTempChip(p)                        ? (TipKind.Temperature, -1) :
            HitTestRemembar(p) is var rb && rb != RemembarPart.None ? (TipKind.Remembar, (int)rb) :
            HitTestTodos(p)                           ? (TipKind.Todos, -1) :
            HitTestFeedHead(p) is var fh && fh >= 0   ? (TipKind.FeedHead, fh) :
            HitTestFeedMore(p)                        ? (TipKind.FeedMore, -1) :
            HitTestSprigLine(p) is var sl && sl >= 0  ? (TipKind.SprigLine, sl) :
            HitTestGameIcon(p) is var gi && gi >= 0 ? (TipKind.Game, gi) :
            HitTestReactionSummary(p) is var rs && rs >= 0 ? (TipKind.ReactionSummary, rs) :
            HitTestSocialStatus(p) is var ss && ss >= 0 ? (TipKind.SocialStatus, ss) :
            InUsageStrip(p)                           ? (TipKind.Usage, UsageSetIndexAt(p)) :
                                                        (TipKind.None, -1);

        ArmDwell(kind, row);
    }

    // (Re)arms the dwell timer for a tooltip target, or hides the current tip when the target changed.
    // A no-op while the cursor stays on the same target.
    private void ArmDwell(TipKind kind, int row)
    {
        if (_openFlyout is not null) (kind, row) = (TipKind.None, -1);   // no tooltips over an open menu
        if (kind == _tipKind && row == _tipRow) return;
        _tipKind = kind;
        _tipRow = row;
        _dwellTimer?.Stop();
        _tooltip?.HideTip();
        if (kind == TipKind.None) return;

        _dwellTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        _dwellTimer.Tick -= OnDwellTick;
        _dwellTimer.Tick += OnDwellTick;
        _dwellTimer.Start();
    }

    private void OnDwellTick(object? sender, EventArgs e)
    {
        _dwellTimer?.Stop();
        if (_openFlyout is not null) return;
        switch (_tipKind)
        {
            case TipKind.Usage:   ShowUsageTooltip(_tipRow);   break;
            case TipKind.Thermo:  ShowThermoTooltip(_tipRow);  break;
            case TipKind.Warn:    ShowWarnTooltip(_tipRow);    break;
            case TipKind.Task:    ShowTaskTooltip(_tipRow);    break;
            case TipKind.BackgroundTasks: ShowBackgroundTasksTooltip(_tipRow); break;
            case TipKind.Metrics: ShowMetricsTooltip(_tipRow); break;
            case TipKind.Media:   ShowMediaTooltip();          break;
            case TipKind.Mic:     ShowMicTooltip();            break;
            case TipKind.Pr:      ShowPrTooltip(_tipRow);      break;
            case TipKind.Jira:    ShowJiraTooltip(_tipRow);    break;
            case TipKind.Worktree: ShowWorktreeTooltip(_tipRow); break;
            case TipKind.SprigRow: ShowSprigRowTooltip(_tipRow); break;
            case TipKind.Dir:     ShowDirTooltip(_tipRow);     break;
            case TipKind.Origin:  ShowOriginTooltip(_tipRow);  break;
            case TipKind.NoteButton: ShowNoteButtonTooltip();  break;
            case TipKind.Roost:   ShowRoostTooltip();          break;
            case TipKind.Recent:  ShowRecentTooltip();         break;
            case TipKind.Compact: ShowCompactToggleTooltip();  break;
            case TipKind.GitHub:  ShowGitHubTooltip();         break;
            case TipKind.Temperature: ShowTemperatureTooltip(); break;
            case TipKind.Remembar: ShowRemembarTooltip();      break;
            case TipKind.Todos:   ShowTodosTooltip();          break;
            case TipKind.FeedHead: ShowFeedHeadTooltip(_tipRow); break;
            case TipKind.FeedMore: ShowFeedMoreTooltip();       break;
            case TipKind.SprigLine: ShowSprigLineTooltip(_tipRow); break;
            case TipKind.SocialStatus: ShowSocialStatusTooltip(_tipRow); break;
            case TipKind.ReactionSummary: ShowReactionSummaryTooltip(_tipRow); break;
            case TipKind.Game: ShowGameTooltip(_tipRow); break;
            case TipKind.Dnd:  ShowDndTooltip();          break;
            case TipKind.DockTile: ShowDockTileTooltip(_tipRow); break;
        }
    }

    // The note button leading the quick-links row carries two actions; a dwell tooltip surfaces the
    // right-click one (the searchable project-note picker), which is otherwise unadvertised.
    private void ShowNoteButtonTooltip()
    {
        if (_noteButtonRect.Width <= 0) return;
        var lines = new List<OverlayTooltip.Line>
        {
            new("Notes", OverlayTooltip.FgColor, true),
            new("Click: scratch pad", OverlayTooltip.MutedColor, false),
            new("Right-click: note a project", OverlayTooltip.MutedColor, false),
        };
        Tooltip().ShowLines(lines, ToScreen(_noteButtonRect.Left, _noteButtonRect.Bottom + 4));
    }

    // The Roost button: what it opens, plus how many sessions are waiting when the badge is lit.
    private void ShowRoostTooltip()
    {
        if (_roostRect.Width <= 0) return;
        int waiting = _sessions.Count(s => !s.IsBackground && s.Status is SessionStatus.AwaitingInput or SessionStatus.ApiError);
        var lines = new List<OverlayTooltip.Line>
        {
            new("Roost", OverlayTooltip.FgColor, true),
            new("Every session, side by side", OverlayTooltip.MutedColor, false),
        };
        if (waiting > 0) lines.Add(new($"{waiting} need{(waiting == 1 ? "s" : "")} you", Palette.Yellow, false));
        Tooltip().ShowLines(lines, ToScreen(_roostRect.Left - 60, _roostRect.Bottom + 4));
    }

    private bool InUsageStrip(Point p) =>
        ShowFullPanel && UsageStripVisible
        && p.Y >= UsageStripTop && p.Y < UsageStripTop + UsageStripHeight;

    protected override void OnPointerExited(PointerEventArgs e)
    {
        bool changed = _hoveredRow != -1 || _hoveredNewSession || _hoveredQuickLink != -1 || _hoveredHypertree ||_hoveredDaemonRow != -1 || _hoveredTodos || _hoveredAutonomousHeader || _hoveredArtifactRow != -1 || _hoveredMarkdownRow != -1 || _hoveredPrRow != -1 || _hoveredWorktreeRow != -1 || _hoveredSprigRow != -1 || _hoveredUpdateIcon || _hoveredDnd || _hoveredFooter || _hoveredNoteButton || _hoveredMediaButton != -1 || _hoveredMicLabel || _hoveredSocial;
        changed |= ClearSocialRegionHover();
        changed |= ClearFeedsHover();
        changed |= ClearSprigHover();
        if (_hoveredUsageSet is not null) { _hoveredUsageSet = null; changed = true; }
        changed |= ClearLoginButtonHover();
        _hoveredSocial = false;
        if (_hoveredRoost) { _hoveredRoost = false; changed = true; }
        if (_hoveredRecent) { _hoveredRecent = false; changed = true; }
        changed |= ClearScrollHover();
        _hoveredNewSession = false;
        _hoveredTodos = _hoveredHypertree = _hoveredAutonomousHeader = false;
        _hoveredRow = _hoveredQuickLink = _hoveredDaemonRow = _hoveredArtifactRow = _hoveredMarkdownRow = _hoveredPrRow = _hoveredWorktreeRow = _hoveredSprigRow = -1;
        _hoveredUpdateIcon = false;
        _hoveredDnd = false;
        _hoveredFooter = false;
        _hoveredNoteButton = false;
        _hoveredMediaButton = -1;
        _hoveredMicLabel = false;
        _hoveredGitHub = false;
        _hoveredTempChip = false;
        if (_hoveredRemembar != RemembarPart.None) { _hoveredRemembar = RemembarPart.None; changed = true; }
        if (_hoveredDockTile != -1) { _hoveredDockTile = -1; changed = true; }
        if (_hoverResizeEdge != ResizeEdge.None) { _hoverResizeEdge = ResizeEdge.None; changed = true; }
        Cursor = Cursor.Default;
        _tipKind = TipKind.None;
        _tipRow = -1;
        _dwellTimer?.Stop();
        _tooltip?.HideTip();
        if (changed) InvalidateVisual();

        // Leaving the open dense popup starts the countdown to collapse it back to the strip — but not
        // mid-drag, where the pointer legitimately roams to another monitor's drop lane.
        if (_denseCtl.IsDense && _denseCtl.IsOpen && !_denseWasDrag)
            _denseCtl.SchedulePopupClose();

        base.OnPointerExited(e);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (RearrangeMode) { HandleRearrangePressed(e); return; }

        var props = e.GetCurrentPoint(this).Properties;

        // Any press that reaches the canvas while a menu is open is a click *outside* that menu — presses
        // on the menu itself land on its own popup window and never arrive here. Dismiss it. (The overlay
        // is a no-activate tool window so it never deactivates, which is what Avalonia's built-in light
        // dismiss waits for; hence we close menus ourselves.) A left press only dismisses — swallowed so it
        // doesn't also act on whatever's underneath; a right press falls through to open a fresh menu at
        // the new spot.
        if (_openFlyout is { } open)
        {
            _openFlyout = null;
            open.Hide();
            if (!props.IsRightButtonPressed) { e.Handled = true; return; }
        }

        if (props.IsRightButtonPressed)
        {
            ShowContextMenuAt(e.GetPosition(this));
            e.Handled = true;
            return;
        }

        // Middle-click the Jira glyph, or a quick link, to open it in a fresh browser window (mirrors the
        // middle-click "open in new window" the URL menu items offer). A non-web quick link treats it as a click.
        if (props.IsMiddleButtonPressed)
        {
            int jiraMid = HitRect(_jiraRects, e.GetPosition(this));
            if (jiraMid >= 0 && _rows[jiraMid].Session is { JiraTicket: { } jira })
            {
                PlatformServices.UrlOpener.OpenInNewWindow(jira.Url);
                e.Handled = true;
                return;
            }
            int qlMid = HitTestQuickLink(e.GetPosition(this));
            if (qlMid >= 0 && qlMid < _quickLinks.Count)
            {
                QuickLinkActivated?.Invoke(_quickLinks[qlMid], true);
                e.Handled = true;
                return;
            }
            base.OnPointerPressed(e);
            return;
        }

        if (!props.IsLeftButtonPressed) { base.OnPointerPressed(e); return; }

        var p = e.GetPosition(this);

        // The session list's scroll thumb, which rides over the rows and the right-hand resize grip.
        if (TryBeginThumbDrag(p))
        {
            e.Pointer.Capture(this);
            e.Handled = true;
            base.OnPointerPressed(e);
            return;
        }

        _leftPressed = true;
        _headerArmed = false;
        _headerDragged = false;
        _brandHoldFired = false;   // clear any stale long-press result before this fresh press
        _denseArmed = false;
        _denseWasDrag = false;
        _dockDragArmed = false;
        _dockWasDrag = false;
        _resizeEdge = ResizeEdge.None;
        _resized = false;

        // Docked: dragging the header (expanded) or the strip's top band (collapsed) re-docks the column to
        // another monitor edge; a press that never moves falls through to RouteClick (collapse/expand) on
        // release. The column itself is edge-locked, so we don't move the window during the drag — only the
        // drop lanes track the cursor.
        if (_docked)
        {
            // A press on the column's open (inner) edge resizes it (re-reserving the AppBar); tested before the
            // header redock-drag so the inner edge widens rather than starting a monitor drag.
            if (HitResizeEdge(p) == ResizeEdge.Docked && OwnerWindow is { } dcw)
            {
                ArmResize(ResizeEdge.Docked, p, dcw);
                e.Pointer.Capture(this);
                e.Handled = true;
                base.OnPointerPressed(e);
                return;
            }
            if (p.Y < HeaderHeight)
            {
                _dockDragArmed = true;
                _dockDragStartScreen = this.PointToScreen(p);
                if (_brandRect.Contains(p)) BrandHoldArm(p);   // shh — long-press the brand to open the arcade
            }
            e.Pointer.Capture(this);
            e.Handled = true;
            base.OnPointerPressed(e);
            return;
        }

        if (_denseCtl.IsDense)
        {
            // The closed strip is a drag handle anywhere; the open popup drags from its header. Dense drag
            // is manual (see OnPointerMoved) — arm it here, recording the window's start Y in physical px.
            if ((_denseCtl.IsClosedStrip || p.Y < HeaderHeight) && HostWindow is { } dw)
            {
                _denseArmed = true;
                _denseDragStartScreen = this.PointToScreen(p);
                _denseStartY = dw.Position.Y;
            }
            e.Pointer.Capture(this);
            e.Handled = true;
            base.OnPointerPressed(e);
            return;
        }

        // Floating: a press on either side's resize grip (body only) starts a manual widen/narrow, holding the
        // opposite edge fixed. Tested before the header-drag arm.
        if (HitResizeEdge(p) is var fe && fe != ResizeEdge.None && OwnerWindow is { } rw)
        {
            ArmResize(fe, p, rw);
            e.Pointer.Capture(this);
            e.Handled = true;
            base.OnPointerPressed(e);
            return;
        }

        // Floating: the header is the drag handle — arm a manual move (started in OnPointerMoved once the
        // pointer passes the threshold). Record the cursor's screen position and the window's top-left so the
        // move tracks the cursor's total displacement. A press that never moves falls through to RouteClick on
        // release (header toggle).
        // Docked column is edge-locked (its geometry is owned by the reservation), so the header is not a
        // drag handle — a header click toggles collapse/expand instead (routed on release).
        if (p.Y < HeaderHeight && OwnerWindow is { } fw && !_docked)
        {
            _headerArmed = true;
            _headerDragStartScreen = this.PointToScreen(p);
            _headerStartWindowPos = fw.Position;
            if (_brandRect.Contains(p)) BrandHoldArm(p);   // shh — long-press the brand to open the arcade
        }

        e.Pointer.Capture(this);
        e.Handled = true;
        base.OnPointerPressed(e);
    }

    // Entering the overlay while dense pops the full panel open (any re-entry also cancels a pending
    // auto-close inside the controller).
    protected override void OnPointerEntered(PointerEventArgs e)
    {
        if (_denseCtl.IsDense) _denseCtl.OnPointerEntered();
        base.OnPointerEntered(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (RearrangeMode) { HandleRearrangeReleased(e); return; }

        if (_thumbDragging)
        {
            EndThumbDrag();
            e.Pointer.Capture(null);
            base.OnPointerReleased(e);
            return;
        }

        if (!_leftPressed) { base.OnPointerReleased(e); return; }
        _leftPressed = false;

        e.Pointer.Capture(null);

        // A brand long-press that completed already summoned the arcade — swallow this release so it doesn't
        // also toggle the header. A release before the hold fires just cancels the pending timer (an ordinary
        // click, routed normally below). The hold is only ever armed on a motionless press, so no drag was
        // in flight here.
        BrandHoldCancel();
        if (_brandHoldFired)
        {
            _brandHoldFired = false;
            _headerArmed = _headerDragged = false;
            _dockDragArmed = _dockWasDrag = false;
            base.OnPointerReleased(e);
            return;
        }

        // Dense drag: released over another monitor's drop lane re-pins the strip there; a plain click
        // (no move) falls through to RouteClick (the dense toggle glyph, or rows in the open popup).
        if (_denseArmed)
        {
            bool wasDrag = _denseWasDrag;
            _denseArmed = false;
            _denseWasDrag = false;
            if (wasDrag) _denseCtl.PinToActiveDropZone(this.PointToScreen(e.GetPosition(this)));
            _denseCtl.HideDropZones();
            if (!wasDrag) RouteClick(e.GetPosition(this));
            base.OnPointerReleased(e);
            return;
        }

        // Docked drag: released over another monitor's edge lane re-docks the column there; a plain click
        // (no move) falls through to RouteClick (collapse/expand).
        if (_dockDragArmed)
        {
            bool wasDrag = _dockWasDrag;
            _dockDragArmed = false;
            _dockWasDrag = false;
            if (wasDrag) { PinToDockDropZone(); HideDockDropZones(); }
            else RouteClick(e.GetPosition(this));
            base.OnPointerReleased(e);
            return;
        }

        // Edge resize drag: on mouse-up settle the size. Floating re-fits its height and re-captures the
        // corner-relative spot (so a later screen change preserves the new width + pinned edge); docked is
        // already settled by ApplyDockedGeometry each move. The width is runtime-only — nothing is persisted.
        // A grip press that never moved falls through to a normal click.
        if (_resizeEdge != ResizeEdge.None)
        {
            bool didResize = _resized;
            bool wasDocked = _resizeEdge == ResizeEdge.Docked;
            _resizeEdge = ResizeEdge.None;
            _resized = false;
            if (didResize)
            {
                if (wasDocked) ApplyDockedGeometry();   // settle: re-reserve the AppBar at the final width
                else { SizeFloatingToContent(); CaptureFloatingPlacement(); }
            }
            else RouteClick(e.GetPosition(this));
            base.OnPointerReleased(e);
            return;
        }

        bool dragged = _headerDragged;
        _headerArmed = false;
        _headerDragged = false;

        if (!dragged) RouteClick(e.GetPosition(this)); // a plain click (never moved) — header toggle etc.
        // The manual drag ended with a real mouse-up: re-fit the window now, in case a session grew the roster
        // mid-drag (the panel couldn't be resized while the drag was in flight).
        else SizeFloatingToContent();

        base.OnPointerReleased(e);
    }

    // Routes a (non-drag) left click to whatever's under the point, in priority order: the artifact glyph
    // (inside a row, so checked first), a session/section row, a quick-link icon, then the header (toggle
    // expand/collapse). Mirrors the WinForms MouseUp click chain.
    private void RouteClick(Point p)
    {
        // Docked collapsed: the bottom toggle handle (or the top icon band) re-expands the column, and a
        // session tile focuses its session (the "+N" overflow tile expands). Nothing else is clickable.
        if (_docked && _dockCollapsed)
        {
            if (_dockToggleRect.Contains(p) || p.Y < HeaderHeight) ToggleDockedCollapsed();
            else if (HitTestDockTile(p) is var tile && tile >= 0)
            {
                if (_dockTiles[tile].Session is { } s) SessionActivated?.Invoke(s);
                else ToggleDockedCollapsed();
            }
            return;
        }

        // Expanded docked: the bottom collapse handle (mirrors the header chevron).
        if (_docked && _dockToggleRect.Contains(p)) { ToggleDockedCollapsed(); return; }

        // The dense toggle glyph in the header (floating only; visible whenever the header shows, i.e. not the
        // closed strip): enter dense from floating, or leave it from the open popup. Docked's header chevron
        // shares the same rect but collapses the column instead — handled by the header-click block below.
        if (!_docked && !_denseCtl.IsClosedStrip && p.Y < HeaderHeight && SideIconRect(Bounds.Width).Contains(p))
        {
            _denseCtl.Toggle();
            return;
        }

        // Update badge (header, floating): apply the pending update. Checked before the header-toggle
        // fallback below, since the badge sits inside the header band. A click while the update is already
        // running is swallowed rather than toggling the header.
        if (_updateAvailable && _updateIconRect.Width > 0 && _updateIconRect.Contains(p))
        {
            if (!UpdateInProgress) UpdateRequested?.Invoke();
            return;
        }

        // Do Not Disturb button (header): ask the app to flip the OS state. Shown optimistically straight away;
        // the app's poll corrects it if the OS didn't follow.
        if (OverDndButton(p))
        {
            SetDndActive(!_dndOn);
            DndToggleRequested?.Invoke(_dndOn);
            return;
        }

        // Outage footer: open the incident menu (with the "open status.claude.com" link).
        if (ShowFooter && _footerRect.Width > 0 && _footerRect.Contains(p))
        {
            ShowStatusMenu();
            return;
        }

        // Media transport buttons (the now-playing strip): each raises its request for the App to relay to
        // the media controller. A disabled button has a zero-size hit-rect, so it simply can't be clicked.
        if (_mediaPrevRect.Contains(p)) { MediaPreviousRequested?.Invoke(); return; }
        if (_mediaPlayRect.Contains(p)) { MediaPlayPauseRequested?.Invoke(); return; }
        if (_mediaNextRect.Contains(p)) { MediaNextRequested?.Invoke(); return; }

        // The mic strip: the mute button (in the call app when Perch has a link to it, otherwise on the
        // capture device — the App decides which), and the app's name, which jumps to that app's window.
        // Mute is tested first: its rect sits inside the strip but outside the label's, so order only matters
        // if the two ever overlap.
        if (HitTestMicLabel(p)) { MicJumpRequested?.Invoke(); return; }

        // The Social sign-in strip: the whole band is clickable (sign in, or open Settings to finish setup).
        if (_socialSignInRect.Contains(p)) { OnSocialStripClicked(); return; }

        // The Social region (roster): header toggle, reaction chips/+, compose row, "manage friends" overflow.
        if (RouteSocialRegionClick(p)) return;

        // The "N above / below" cues ride over the rows, so they're tested before anything on a row.
        if (RouteCueClick(p)) return;

        int art = HitTestArtifactIcon(p);
        if (art >= 0 && _rows[art].Session is { } artSession)
        {
            // Always pop the picker list — even for a single artifact — so the interaction is consistent
            // (a click never silently opens a link; you always see and choose from the list).
            var arts = artSession.Artifacts;
            if (arts.Count > 0) ShowArtifactPicker(arts);
            return;
        }

        // The Markdown glyph opens the Markdown viewer/editor for that session — the same window the
        // "Markdown files…" menu item opens.
        int mdRow = HitTestMarkdownIcon(p);
        if (mdRow >= 0 && _rows[mdRow].Session is { } mdSession)
        {
            MarkdownRequested?.Invoke(mdSession);
            return;
        }

        // The PR glyph pops a one-item flyout (title · state · #number) that opens the PR in a browser —
        // the same click-then-choose shape as the artifact picker, so a click never silently navigates.
        int prRow = HitRect(_prRects, p);
        if (prRow >= 0 && _rows[prRow].Session is { PullRequest: { } pr })
        {
            ShowPrFlyout(pr);
            return;
        }

        // The worktree glyph opens the git graph, which lays the repo out by worktree.
        int wtRow = HitRect(_worktreeRects, p);
        if (wtRow >= 0 && _rows[wtRow].Session is { LinkedWorktree: not null } wtSession)
        {
            ViewTreeRequested?.Invoke(wtSession);
            return;
        }

        // The sprig glyph opens sprig on the workspace the session is working in.
        if (SprigAtRow(HitRect(_sprigRowRects, p)) is { } sprigWs)
        {
            SprigOpenRequested?.Invoke(sprigWs);
            return;
        }

        // The Jira glyph is a single deterministic deep-link (unlike the PR/artifact pickers), so a left
        // click opens it directly — the dwell tooltip has already shown which key that is. Middle-click for
        // a fresh browser window is handled in OnPointerPressed.
        int jiraRow = HitRect(_jiraRects, p);
        if (jiraRow >= 0 && _rows[jiraRow].Session is { JiraTicket: { } jira })
        {
            PlatformServices.UrlOpener.Open(jira.Url);
            return;
        }

        // The note glyph opens that session's scratch pad for editing.
        int note = HitTestNoteIcon(p);
        if (note >= 0 && _rows[note].Session is { } noteSession)
        {
            NoteEditRequested?.Invoke(noteSession);
            return;
        }

        // A sub-agent's expand/collapse chevron (only present on a node that has children).
        int chev = HitRect(_subChevronRects, p);
        if (chev >= 0 && _rows[chev].Sub is { } chevSub)
        {
            if (!_collapsedAgents.Remove(chevSub.AgentId))
                _collapsedAgents.Add(chevSub.AgentId);
            Update(_sessions); // rebuild the render list under the new collapse state
            return;
        }

        // The Roost button at the right of the "+ New session" row (never drawn in Rearrange preview).
        if (!RearrangeMode && ShowFullPanel && _roostRect.Width > 0 && _roostRect.Contains(p))
        {
            RoostRequested?.Invoke();
            return;
        }

        // The Recent button beside it: the flyout of sessions that ended lately.
        if (OverRecentButton(p))
        {
            ShowRecentFlyout();
            return;
        }

        // The row-density toggle at the far right: roomy ⇄ compact rows.
        if (OverCompactToggle(p))
        {
            ToggleCompactRows();
            return;
        }

        // The "+ New session" launcher band atop the rows (not in Rearrange preview, where it's inert chrome).
        if (!RearrangeMode && ShowFullPanel && _newSessionRect.Width > 0 && _newSessionRect.Contains(p))
        {
            NewSessionRequested?.Invoke();
            return;
        }

        int row = HitTestRow(p);
        if (row >= 0)
        {
            if (_rows[row].IsSectionHeader)
            {
                _autonomousExpanded = !_autonomousExpanded;
                Update(_sessions); // rebuild the render list under the new section state
            }
            else
            {
                // Sub-agent rows resolve to their parent session (they share its process/terminal).
                SessionActivated?.Invoke(_rows[row].Session!);
            }
            return;
        }

        // A daemon worker line: there is no window to focus, so a left click opens the same options
        // menu a right click does. The trailing "show +N more" overflow line opens the full-list window.
        int daemonRow = HitTestDaemonRow(p);
        if (daemonRow >= 0)
        {
            if (DaemonOverflow && daemonRow == VisibleDaemonCount) DaemonListRequested?.Invoke();
            else ShowDaemonMenu(daemonRow);
            return;
        }

        // The GitHub alerts strip: anywhere on the line opens the alerts window.
        if (HitTestGitHub(p)) { GitHubAlertsRequested?.Invoke(); return; }

        // The temperature chip: opens the Resource monitor.
        if (HitTestTempChip(p)) { ResourceAnalysisRequested?.Invoke(); return; }

        // The Remembar strip: the note, the plus, or the counters (which open Remembar's Tasks).
        if (RouteRemembarClick(p)) return;

        // The feeds row: a head plays its story, "+N" plays the next unread, "+" adds a feed.
        if (RouteFeedsClick(p)) return;

        // The Sprig section: the header toggles it, a workspace line opens it in sprig.
        if (RouteSprigClick(p)) return;

        // The Todo strip: anywhere on the line opens the Todos window.
        if (HitTestTodos(p)) { TodosRequested?.Invoke(); return; }

        // A "Login required" button over an account's bars (or chip) wins over the chip's expand toggle beneath it.
        if (RouteLoginButtonClick(p)) return;

        // The usage strip: clicking an account's NAME collapses just it to a chip; clicking its chip expands
        // it back (per-account, persisted). Clicking the bars themselves (or the strip padding) does nothing.
        if (InUsageStrip(p) && UsageToggleAt(p) is { } usageSet)
        {
            ToggleUsageAccount(usageSet);
            return;
        }

        // The note button leading the quick-links row opens the global scratch pad.
        if (_noteButtonRect.Width > 0 && _noteButtonRect.Contains(p))
        {
            ScratchPadRequested?.Invoke();
            return;
        }

        int ql = HitTestQuickLink(p);
        if (ql >= 0 && ql < _quickLinks.Count)
        {
            QuickLinkActivated?.Invoke(_quickLinks[ql], false);
            return;
        }

        // Anywhere on the Hypertree strip opens Hypertree's map.
        if (HitTestHypertree(p)) { HypertreeMapRequested?.Invoke(); return; }

        // Docked: a header click collapses/expands the reserved column (the same thing Ctrl+Shift+W does).
        // (The brand mark's own secret — long-press to open the arcade — is handled on press/release, not here.)
        if (_docked && p.Y < HeaderHeight)
        {
            ToggleDockedCollapsed();
            return;
        }

        if (!_denseCtl.IsDense && p.Y < HeaderHeight)
        {
            // Header click toggles expand/collapse (floating only); size the window to match by hand.
            _expanded = !_expanded;
            UpdateTickTimer();
            InvalidateMeasure();
            SizeFloatingToContent();
            InvalidateVisual();
            // Expanding can push the panel's bottom off-screen; re-anchor and re-lift on this deliberate toggle.
            EnsureFloatingOnScreen();
            BringWindowToTop();
        }
    }

    // ── Context menu ─────────────────────────────────────────────────────────
    // Opens a right-click menu at the clicked point, with each item scoped to what's under the cursor:
    // per-session actions on a session row, strip toggles over a strip, and the header menu (the one
    // place that can bring a hidden strip back, plus Exit) over the header. No applicable item → no menu.
    private void ShowContextMenuAt(Point p)
    {
        // The outage footer has one menu regardless of button — a right-click there opens the same incident
        // menu a left-click does, rather than the per-row context menu.
        if (ShowFooter && _footerRect.Width > 0 && _footerRect.Contains(p))
        {
            ShowStatusMenu();
            return;
        }

        // A daemon worker line has a single options menu regardless of button (its left click opens the
        // same one — there is no window to focus, so the menu *is* the row's interaction). The overflow
        // line likewise opens the full-list window from either button.
        int daemonRow = HitTestDaemonRow(p);
        if (daemonRow >= 0)
        {
            if (DaemonOverflow && daemonRow == VisibleDaemonCount) DaemonListRequested?.Invoke();
            else ShowDaemonMenu(daemonRow);
            return;
        }

        // The note button leading the quick-links row: a right-click opens the searchable project-note
        // picker (its left-click still opens the global scratch pad). Tested before the generic menu so the
        // button gets its own action rather than a strip/header menu.
        if (_noteButtonRect.Width > 0 && _noteButtonRect.Contains(p))
        {
            ProjectNotesRequested?.Invoke();
            return;
        }

        // The feeds row has its own menu (per head, or the row's).
        if (ShowFeedsMenu(p)) return;

        // The Sprig section has its own menu (per workspace line, or "Open sprig").
        if (ShowSprigMenu(p)) return;

        // A row's sprig glyph: that workspace's menu, the same one its line in the Sprig section has.
        if (SprigAtRow(HitRect(_sprigRowRects, p)) is { } rowSprig)
        {
            ShowFlyout(SprigWorkspaceMenu(rowSprig));
            return;
        }

        // Right-click within the social region (or its sign-in strip): the Social actions live here now — a
        // right-click on the overlay header no longer carries them.
        if (SocialEnabled && HitTestSocialArea(p))
        {
            ShowSocialMenu(p);
            return;
        }

        // Right-clicking the PR glyph swaps which worktree it follows, right where the PR shows. Its own early-return
        // menu (like the artifact/daemon branches); with nothing to offer it falls through to the row menu.
        int prGlyphRow = HitRect(_prRects, p);
        if (prGlyphRow >= 0 && _rows[prGlyphRow].Session is { PullRequest: { } dpr } prSession)
        {
            var glyphItems = new List<Control>();
            if (WorktreeMenuItems(prSession) is { } worktrees)
            {
                glyphItems.Add(new MenuItem { Header = "PR from worktree", IsEnabled = false });
                glyphItems.AddRange(worktrees);
            }
#if DEBUG
            // Fires each PR alert (finished / approved / reviewed) for this session's PR, with the state/reviews
            // synthesised, so the notification + banner path can be exercised without a real merge/review.
            // DEBUG-only — it never ships in a release build.
            ClaudeSession WithState(PrState st) => prSession with { PullRequest = dpr with { State = st } };
            ClaudeSession WithReview(PrReviewState st) =>
                prSession with { PullRequest = dpr with { LatestReviews = [new PrReview("octocat", st, DateTime.Now)] } };
            if (glyphItems.Count > 0) glyphItems.Add(new Separator());
            glyphItems.AddRange(
            [
                MenuItem("Debug: test 'PR merged' alert",
                    () => DebugTestPrEventRequested?.Invoke(WithState(PrState.Merged), NotificationKind.PrFinished)),
                MenuItem("Debug: test 'PR closed' alert",
                    () => DebugTestPrEventRequested?.Invoke(WithState(PrState.Closed), NotificationKind.PrFinished)),
                MenuItem("Debug: test 'PR approved' alert",
                    () => DebugTestPrEventRequested?.Invoke(WithReview(PrReviewState.Approved), NotificationKind.PrApproved)),
                MenuItem("Debug: test 'changes requested' alert",
                    () => DebugTestPrEventRequested?.Invoke(WithReview(PrReviewState.ChangesRequested), NotificationKind.PrReviewed)),
                MenuItem("Debug: test 'PR reviewed' alert",
                    () => DebugTestPrEventRequested?.Invoke(WithReview(PrReviewState.Commented), NotificationKind.PrReviewed)),
            ]);
#endif
            if (glyphItems.Count > 0)
            {
                ShowFlyout(glyphItems);
                return;
            }
        }

        var items = new List<Control>();

        int row = HitTestRow(p);

        // The "Autonomous" divider carries no session, so none of the per-session items apply to it.
        bool sessionRow = row >= 0 && !_rows[row].IsSectionHeader;
        bool subRow = sessionRow && _rows[row].IsSubAgent;

        if (sessionRow && _rows[row].Session is { IsDormant: true } dormant)
        {
            // A not-running Perch session: there's no process to act on, so it's open (the click), pick it up in a
            // terminal, or end it — which is the only thing that takes the row away.
            AddMenuGroups(items,
                [
                    MenuItem("Open", () => SessionActivated?.Invoke(dormant)),
                    MenuItem("View history", () => HistoryRequested?.Invoke(dormant.SessionId)),
                ],
                [MenuItem("Resume in terminal", () => DormantTerminalRequested?.Invoke(dormant))],
                [MenuItem("End session", () => DormantEndRequested?.Invoke(dormant))],
                [MenuItem("Copy session ID", () => CopyToClipboard(dormant.SessionId))]);
        }
        else if (sessionRow && _rows[row].Session is { } s)
        {
            // The menu is grouped by everyday use, most-used first, with the technical (copy id / transcript)
            // items tucked at the bottom. Groups are separated only when non-empty (AddMenuGroups), so a
            // sub-agent row — which has no note/terminate/git-history items — collapses cleanly.

            // 1. Primary view. History works on any row (a sub-agent resolves to its parent). QR for a
            //    remote-controlled session.
            var view = new List<Control> { MenuItem("View history", () => HistoryRequested?.Invoke(s.SessionId)) };
            if (s.RemoteControlled)
                view.Add(MenuItem("Show QR code", () => QrRequested?.Invoke(s)));
            // Read state: an idle session can be flagged "done" again to come back to later; a done one can be
            // cleared without focusing it.
            if (!subRow && s.Status == SessionStatus.Idle)
                view.Add(MenuItem("Mark as unread", () => ReadStateRequested?.Invoke(s.Pid, true)));
            else if (!subRow && s.Status == SessionStatus.NeedsAttention)
                view.Add(MenuItem("Mark as read", () => ReadStateRequested?.Invoke(s.Pid, false)));

            // 2. Session actions on a real row: git history, note (only when the notes feature is on),
            //    external notifications. Each gated by its global switch / a cheap repo check.
            var actions = new List<Control>();
            bool isRepo = !subRow && GitRepoService.IsRepo(s.Cwd);
            if (isRepo && _gitKrakenAvailable)
                actions.Add(MenuItem("Open in GitKraken", () => OpenInGitKrakenRequested?.Invoke(s)));
            if (isRepo && (_showPullRequests || _showJiraTickets) && WorktreeSubmenu(s) is { } worktreeMenu)
                actions.Add(worktreeMenu);
            if (!subRow && _showNoteLine)
            {
                actions.Add(MenuItem(s.HasProjectNote ? "Edit note…" : "Add note…", () => NoteEditRequested?.Invoke(s)));
                if (s.HasProjectNote)
                    actions.Add(MenuItem("Clear note", () => NoteClearRequested?.Invoke(s.Cwd)));
            }
            if (!subRow && _externalNotifyAvailable)
            {
                string label = s.ExternalNotify ? "Disable external notifications" : "Enable external notifications";
                actions.Add(MenuItem(label, () => ExternalNotifyToggleRequested?.Invoke(s.SessionId)));
            }
            // Markdown viewer/editor: always available on a real row (its window doubles as the project's
            // .md browser), independent of the glyph toggle — not just rows that produced Markdown.
            if (!subRow)
                actions.Add(MenuItem("Markdown files…", () => MarkdownRequested?.Invoke(s)));

            // The todo list is global (not tied to this session), but the row menu is a handy place to
            // reach it — the same window the tray's "Todos…" and the overlay strip open.
            actions.Add(MenuItem("Todos…", () => TodosRequested?.Invoke()));

            // The git graph leads the group.
            if (isRepo)
                actions.Insert(0, MenuItem("Git graph…", () => ViewTreeRequested?.Invoke(s)));

            // Elevate to Perch (PoC, session-control M4): take over this terminal session over
            // stream-json. Only a real interactive CLI session can be elevated (not sub-agents, desktop,
            // or one Perch already owns).
            if (!subRow && s.Entrypoint == "cli" && !Perch.Data.Control.ControlledSessions.Owns(s.SessionId))
                actions.Add(MenuItem("Elevate to Perch (PoC)…", () => ElevateToPerchRequested?.Invoke(s)));

            // 3. Terminate — the one destructive item, isolated in its own group. Sub-agent rows have no
            //    process of their own, so nothing to kill.
            var danger = new List<Control>();
            if (!subRow)
                danger.Add(MenuItem("Terminate session…", () => TerminateRequested?.Invoke(s)));

            // 4. Technical actions, out of the way at the bottom.
            var tech = new List<Control>
            {
                MenuItem("Copy session ID", () => CopyToClipboard(s.SessionId)),
                MenuItem("Open transcript in VS Code", () => OpenTranscriptInVsCode(s)),
            };

            AddMenuGroups(items, view, actions, danger, tech);
        }

        // Right-clicking a strip toggles just that strip off (only when it's actually showing); the
        // header menu below can turn either back on.
        bool overSystemStrip = ShowFullPanel && _showSystemMetrics
                               && p.Y >= SystemInfoTop && p.Y < SystemInfoTop + SysMetricsHeight;
        if (overSystemStrip)
        {
            items.Add(MenuItem("Analyse resource usage…", () => ResourceAnalysisRequested?.Invoke()));
            items.Add(new Separator());
            AddSysModeMenuItems(items);
            AddTemperatureMenuItems(items);
            items.Add(new Separator());
            items.Add(MenuItem("Hide system metrics", () => SystemMetricsToggleRequested?.Invoke(false)));
        }
        if (InUsageStrip(p))
            items.Add(MenuItem("Hide usage", () => UsageToggleRequested?.Invoke(false)));

        if (p.Y >= 0 && p.Y < HeaderHeight)
        {
            // Both strip toggles regardless of state, so the header is the one place that can bring a
            // hidden strip back. Wording flips with the current state.
            items.Add(MenuItem(_showSystemMetrics ? "Hide system metrics" : "Show system metrics",
                () => SystemMetricsToggleRequested?.Invoke(!_showSystemMetrics)));
            items.Add(MenuItem(_usageEnabled ? "Hide usage" : "Show usage",
                () => UsageToggleRequested?.Invoke(!_usageEnabled)));
            // Also here so it's reachable while the system strip is hidden.
            items.Add(MenuItem("Analyse resource usage…", () => ResourceAnalysisRequested?.Invoke()));
            items.Add(new Separator());
            // Only where the OS can actually reserve the edge (Windows) — see App.DockedModeAvailable.
            if (App.DockedModeAvailable)
                items.Add(MenuItem(_docked ? "Switch to floating overlay" : "Dock to screen edge",
                    () => OverlayModeToggleRequested?.Invoke()));
            items.Add(MenuItem("Set initial placements…", () => SetPlacementsRequested?.Invoke()));
            if (CanResetWidth) items.Add(ResetSizeMenuItem());

            // Quiet mode: silence the fun/social/silly features for a while (or turn it back off).
            items.Add(new Separator());
            items.Add(QuietModeMenuItem());

            // Social actions are deliberately NOT here — they live on the social region's own right-click menu
            // (see HitTestSocialArea / ShowSocialMenu), so the header stays about the overlay itself.

            // Once the arcade has been discovered (by long-pressing the brand), offer it a quick way back in
            // so it needn't be rediscovered by feel. Stays hidden until then — and hidden while quiet, since
            // the arcade is one of the "silly" things Quiet mode is meant to put away.
            if (ArcadeUnlocked && !QuietActive)
            {
                items.Add(new Separator());
                items.Add(MenuItem("Perch Arcade", () => EasterEggTriggered?.Invoke()));
            }

            items.Add(new Separator());
            items.Add(MenuItem("Exit Perch", () => ExitRequested?.Invoke()));
        }

        if (items.Count == 0) return;
        ShowFlyout(items);
    }

    // The row menu's worktree picker, as a submenu. Null when there's nothing to choose (see WorktreeMenuItems).
    private MenuItem? WorktreeSubmenu(ClaudeSession s) =>
        WorktreeMenuItems(s) is { } entries
            ? new MenuItem { Header = _showPullRequests ? "Pull request worktree" : "Jira ticket worktree", ItemsSource = entries }
            : null;

    // Which of the repo's worktrees the PR/Jira glyphs follow: "Automatic" (Claude Code's cwd never moves into a
    // worktree a session made itself, so it follows the last file write), then one radio item per worktree to pin.
    // Shared by the row's submenu and the PR glyph's own right-click. Null when the repo has no linked worktrees.
    // The worktree list is a few small reads under the repo's git dir, on the menu's open only.
    private List<Control>? WorktreeMenuItems(ClaudeSession s)
    {
        if (SessionWorktree.WorktreesFor(s.Cwd) is not { } trees) return null;

        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        static string Leaf(string path) => System.IO.Path.GetFileName(path.TrimEnd('\\', '/'));
        // A menu header treats "_" as an access-key mnemonic, so double it to keep a literal underscore.
        static string Escape(string text) => text.Replace("_", "__");

        bool pinned = s.Worktree is { Pinned: true };
        string auto = s.Worktree is { Pinned: false } inferred ? $"Automatic (last edits: {Leaf(inferred.Dir)})" : "Automatic";
        var automatic = new MenuItem { Header = Escape(auto), ToggleType = MenuItemToggleType.Radio, IsChecked = !pinned };
        automatic.Click += (_, _) => WorktreePinRequested?.Invoke(s, null);
        var entries = new List<Control> { automatic, new Separator() };

        foreach (var tree in trees)
        {
            var path = tree.Path;
            var item = new MenuItem
            {
                Header = Escape($"{Leaf(path)} · {tree.Branch ?? "detached"}"),
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = pinned && string.Equals(s.Worktree!.Value.Dir.TrimEnd('\\', '/'), path.TrimEnd('\\', '/'), cmp),
            };
            item.Click += (_, _) => WorktreePinRequested?.Invoke(s, path);
            entries.Add(item);
        }
        return entries;
    }

    private MenuItem MenuItem(string header, Action onClick, Action? onMiddleClick = null)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => onClick();
        if (onMiddleClick is not null) WireMiddleClick(item, onMiddleClick);
        return item;
    }

    // The header menu's "Reset size" entry: discards a live resize-grip drag on the active presentation. When a
    // custom width is configured in the placement editor (different from the factory default), it offers a
    // choice — reset to that initial width or all the way to the default; otherwise a single plain reset. The
    // width is runtime-only, so this changes nothing on disk. Gated by CanResetWidth (there's something to undo).
    private Control ResetSizeMenuItem()
    {
        if (!ConfiguredDiffersFromDefault)
            return MenuItem("Reset size", () => ResetOverlayWidth(toFactory: true));

        return new MenuItem
        {
            Header = "Reset size",
            ItemsSource = new List<Control>
            {
                MenuItem($"To initial ({ActiveConfiguredWidth:0} px)", () => ResetOverlayWidth(toFactory: false)),
                MenuItem($"To default ({FormWidth:0} px)", () => ResetOverlayWidth(toFactory: true)),
            },
        };
    }

    /// <summary>Whether a Quiet-mode window is currently active (used to word the menu and hide the arcade).</summary>
    private bool QuietActive => Perch.Data.QuietMode.IsActive(_quietUntil, DateTime.Now);

    // The header menu's Quiet-mode entry: while active, a single "turn off" item showing the remaining time;
    // otherwise a submenu of durations. Each choice raises QuietModeRequested for the app to apply + persist.
    private MenuItem QuietModeMenuItem()
    {
        if (QuietActive)
            return MenuItem($"Quiet mode: on — turn off ({QuietRemainingText()} left)",
                () => QuietModeRequested?.Invoke(Perch.Data.QuietDuration.Off));

        var durations = new List<Control>();
#if DEBUG
        // A quick 1-minute window (debug builds only) so the "playful features come back online" path can be
        // exercised without waiting out a real preset.
        durations.Add(MenuItem("For 1 minute (dev)", () => QuietModeRequested?.Invoke(Perch.Data.QuietDuration.Minute1)));
#endif
        durations.Add(MenuItem("For 30 minutes",         () => QuietModeRequested?.Invoke(Perch.Data.QuietDuration.Minutes30)));
        durations.Add(MenuItem("For 1 hour",             () => QuietModeRequested?.Invoke(Perch.Data.QuietDuration.Hour1)));
        durations.Add(MenuItem("For 2 hours",            () => QuietModeRequested?.Invoke(Perch.Data.QuietDuration.Hours2)));
        durations.Add(MenuItem("Until tomorrow morning", () => QuietModeRequested?.Invoke(Perch.Data.QuietDuration.UntilMorning)));
        return new MenuItem { Header = "Quiet mode", ItemsSource = durations };
    }

    // "1h 5m" / "42m" / "<1m" — the time left in the current quiet window, for the menu label.
    private string QuietRemainingText()
    {
        var left = (_quietUntil ?? DateTime.Now) - DateTime.Now;
        if (left <= TimeSpan.Zero) return "<1m";
        int mins = (int)Math.Ceiling(left.TotalMinutes);
        return mins >= 60 ? $"{mins / 60}h {mins % 60}m" : $"{mins}m";
    }

    // Appends each non-empty group to the menu, inserting a separator before a group only when something is
    // already there — so empty groups (e.g. a sub-agent row's note/terminate) never leave stray separators.
    private static void AddMenuGroups(List<Control> items, params IReadOnlyList<Control>[] groups)
    {
        foreach (var g in groups)
        {
            if (g.Count == 0) continue;
            if (items.Count > 0) items.Add(new Separator());
            items.AddRange(g);
        }
    }

    // A flyout item that opens a URL: left-click uses the running browser (fast, reuses a tab); middle-click
    // forces a fresh default-browser window, which the OS creates on the current virtual desktop instead of
    // yanking focus to an existing window somewhere else.
    private MenuItem UrlMenuItem(string header, string url) =>
        MenuItem(header,
            () => PlatformServices.UrlOpener.Open(url),
            () => PlatformServices.UrlOpener.OpenInNewWindow(url));

    // Avalonia's MenuItem only raises Click for the left button, and a MenuFlyout stays open on any other
    // button — so a middle click is ours to handle. Catch it on the tunnel (before MenuItem's own release
    // handling), dismiss the flyout as a left click would, then run the action.
    private void WireMiddleClick(MenuItem item, Action onMiddleClick)
    {
        item.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Middle) return;
            _openFlyout?.Hide();
            onMiddleClick();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    // The one place every context/flyout menu is shown. Tracks the open menu in _openFlyout so a press
    // elsewhere on the overlay can close it (see OnPointerPressed) — the overlay's no-activate tool window
    // defeats Avalonia's built-in light dismiss. Opening a menu first closes any still-open one.
    private PopupFlyoutBase? _openFlyout;

    private void ShowFlyout(IEnumerable<Control> items) =>
        ShowFlyout(new MenuFlyout { ItemsSource = items });

    // …and a flyout with its own content (the Recent list), shown the same way.
    private void ShowFlyout(PopupFlyoutBase flyout)
    {
        _openFlyout?.Hide();
        // The menu opens at the pointer, which is still over the glyph that armed a dwell tooltip; left alone the tip
        // pops up over the menu and swallows its clicks. ArmDwell/OnDwellTick hold off until the menu closes.
        HideActiveTip();
        flyout.Placement = PlacementMode.Pointer;
        flyout.Closed += (_, _) => { if (ReferenceEquals(_openFlyout, flyout)) _openFlyout = null; };
        _openFlyout = flyout;
        flyout.ShowAt(this, showAtPointer: true);
    }

    // Pops a small menu of a session's artifacts at the cursor; picking one opens it. Always used for the
    // artifact glyph (a single artifact shows as a one-item list), so the click behaviour is consistent.
    private void ShowArtifactPicker(IReadOnlyList<Artifact> artifacts)
    {
        var items = new List<Control>(artifacts.Count);
        foreach (var a in artifacts)
        {
            var artifact = a; // captured per item — the click fires long after this loop
            items.Add(MenuItem(string.IsNullOrWhiteSpace(artifact.Title) ? artifact.Url : artifact.Title,
                () => ArtifactChosen?.Invoke(artifact, false),
                () => ArtifactChosen?.Invoke(artifact, true)));
        }
        ShowFlyout(items);
    }

    // Hover tooltip for the PR glyph: a bold header (#number · state · title) with each CI check listed
    // beneath it as an indented, status-coloured child — the same parent/children shape the sub-agent rows
    // use, but in the reusable multi-line tooltip. Reads the checks straight off the session's PR.
    private void ShowPrTooltip(int row)
    {
        if (row < 0 || row >= _rows.Count || _rows[row].Session?.PullRequest is not { } pr) return;
        if (!_prRects.TryGetValue(row, out var r)) return;

        string stateWord = pr.State switch
        {
            PrState.Merged => "Merged",
            PrState.Closed => "Closed",
            PrState.Draft  => "Draft",
            _              => "Open",
        };
        string title = string.IsNullOrWhiteSpace(pr.Title) ? "(untitled)" : pr.Title;
        title = TextFit.Truncate(title, 60, s => s.Length);

        var lines = new List<OverlayTooltip.Line>
        {
            new($"#{pr.Number} · {stateWord} · {title}", OverlayTooltip.FgColor, true),
        };
        if (pr.IsApproved)
            lines.Add(new(pr.NewestApproval?.Author is { Length: > 0 } by ? $"✓  Approved by {by}" : "✓  Approved",
                PrCheckPassColor, false));
        // Says so when the PR isn't the session folder's own, so a glyph that differs from the cwd's branch reads
        // as deliberate rather than wrong.
        if (_rows[row].Session?.Worktree is { } wt)
            lines.Add(new($"From worktree {System.IO.Path.GetFileName(wt.Dir.TrimEnd('\\', '/'))}{(wt.Pinned ? " (pinned)" : "")}",
                OverlayTooltip.MutedColor, false));

        if (pr.Checks.Count == 0)
        {
            lines.Add(new("No checks reported", OverlayTooltip.MutedColor, false));
        }
        else
        {
            foreach (var chk in pr.Checks)
            {
                (char glyph, Color color) = chk.State switch
                {
                    PrCheckState.Success => ('✓', PrCheckPassColor),
                    PrCheckState.Failure => ('✗', PrCheckFailColor),
                    _                    => ('•', PrCheckPendingColor),
                };
                string name = chk.Name.Length > 0 ? chk.Name : "(unnamed check)";
                name = TextFit.Truncate(name, 48, s => s.Length);
                lines.Add(new($"    {glyph}  {name}", color, false));
            }
        }

        Tooltip().ShowLines(lines, ToScreen(r.Left, r.Bottom + 4));
    }

    // Hover tooltip for the Jira glyph: the ticket key on a bold line with a "click to open" hint beneath,
    // so the destination is confirmed before a click ever navigates.
    private void ShowJiraTooltip(int row)
    {
        if (row < 0 || row >= _rows.Count || _rows[row].Session?.JiraTicket is not { } jira) return;
        if (!_jiraRects.TryGetValue(row, out var r)) return;

        var lines = new List<OverlayTooltip.Line>
        {
            new(jira.Key, OverlayTooltip.FgColor, true),
            new("Click to open in Jira", OverlayTooltip.MutedColor, false),
        };
        Tooltip().ShowLines(lines, ToScreen(r.Left, r.Bottom + 4));
    }

    // Hover tooltip for the worktree glyph: the worktree's folder and branch, and how Perch knows the session is
    // there. A pin is Perch's own choice of which PR to show and never moves Claude, so it's worded as the PR's.
    private void ShowWorktreeTooltip(int row)
    {
        if (row < 0 || row >= _rows.Count || _rows[row].Session?.LinkedWorktree is not { } wt) return;
        if (!_worktreeRects.TryGetValue(row, out var r)) return;

        string how = wt.Source switch
        {
            WorktreeSource.Pinned        => "PR pinned to this worktree",
            WorktreeSource.FollowedEdits => "Followed from the session's latest edits",
            _                            => "The session's own folder",
        };
        var lines = new List<OverlayTooltip.Line>
        {
            new($"Worktree {wt.Name}", OverlayTooltip.FgColor, true),
            new(wt.Branch is { } b ? $"Branch {b}" : "Detached HEAD", OverlayTooltip.FgColor, false),
            new(how, OverlayTooltip.MutedColor, false),
            new("Click to open the git graph", OverlayTooltip.MutedColor, false),
        };
        Tooltip().ShowLines(lines, ToScreen(r.Left, r.Bottom + 4));
    }

    // Hover tooltip for the config-dir chip (Layer 2): the dir's label on a bold line, and beneath it the
    // org that dir's credential is signed into *right now* (read best-effort from .claude.json). The chip
    // itself stays org-free (it labels by directory); the live org is revealed on demand here, so a crowded
    // row gains no permanent org text.
    private void ShowDirTooltip(int row)
    {
        if (row < 0 || row >= _rows.Count || _rows[row].Session is not { } session) return;
        var dir = session.AttributedConfigDir ?? ClaudeConfigSet.Instance.Primary;
        if (!_dirRects.TryGetValue(row, out var r)) return;

        var label = dir.DisplayLabel is { Length: > 0 } dl ? dl : dir.Label;
        var lines = new List<OverlayTooltip.Line> { new(label, OverlayTooltip.FgColor, true) };
        // Use the cached provider for the common (org-bound) case; fall back to a direct sign-in read only
        // when there's no org, so a personal/signed-out dir still reads accurately. One phrasing source
        // (OrgDisplay) keeps this in step with the settings page.
        var org = _orgProvider.GetLive(dir);
        string signIn = org is not null
            ? Perch.Avalonia.Services.OrgDisplay.SignInText(new ClaudeSignIn(SignInState.Org, org, org.AccountEmail))
            : Perch.Avalonia.Services.OrgDisplay.SignInText(ClaudeJsonReader.ReadSignIn(dir));
        lines.Add(new(signIn, OverlayTooltip.MutedColor, false));
        if (DirDrift(session) is { } drift)
            lines.Add(new($"⚠ {drift} — the login may be broken", MismatchColor, false));
        Tooltip().ShowLines(lines, ToScreen(r.Left, r.Bottom + 4));
    }

    private void ShowPrFlyout(PullRequestInfo pr)
    {
        string stateWord = pr.State switch
        {
            PrState.Merged => "Merged",
            PrState.Closed => "Closed",
            PrState.Draft  => "Draft",
            _              => "Open",
        };
        string title = string.IsNullOrWhiteSpace(pr.Title) ? "(untitled)" : pr.Title;
        // A menu header treats "_" as an access-key mnemonic, so double it to keep a literal underscore.
        string label = $"#{pr.Number} - {stateWord}: {title}".Replace("_", "__");

        var items = new List<Control>
        {
            UrlMenuItem(label, pr.Url),
        };

        // The same checks the hover tooltip lists, each as a status-coloured item that opens its own
        // logs/detail page (falling back to the PR itself when gh reports no URL).
        if (pr.Checks.Count > 0)
        {
            items.Add(new Separator());
            foreach (var chk in pr.Checks)
                items.Add(PrCheckMenuItem(chk, pr.Url));
        }
        ShowFlyout(items);
    }

    // One PR-check flyout item: a status glyph + name in the check's colour (green passed / red failed /
    // blue running), opening the check's detail URL — or the PR when it has none. Mirrors the tooltip's
    // children; the glyph keeps it legible without relying on colour alone.
    private MenuItem PrCheckMenuItem(PrCheck chk, string prUrl)
    {
        (char glyph, IBrush brush) = chk.State switch
        {
            PrCheckState.Success => ('✓', PrCheckPassBrush),
            PrCheckState.Failure => ('✗', PrCheckFailBrush),
            _                    => ('•', PrCheckPendingBrush),
        };
        string name = chk.Name.Length > 0 ? chk.Name : "(unnamed check)";
        var item = new MenuItem { Header = new TextBlock { Text = $"{glyph}  {name}", Foreground = brush } };
        string target = string.IsNullOrEmpty(chk.Url) ? prUrl : chk.Url;
        if (!string.IsNullOrEmpty(target))
        {
            item.Click += (_, _) => PlatformServices.UrlOpener.Open(target);
            WireMiddleClick(item, () => PlatformServices.UrlOpener.OpenInNewWindow(target));
        }
        return item;
    }


    /// <summary>
    /// The options menu for a daemon worker line — reached from either mouse button, since focusing a
    /// headless session is impossible and a silent no-op click would read as Perch being broken. First
    /// pass: the session-data actions that need no window; each is best-effort (a spare worker may not
    /// have a transcript yet).
    /// </summary>
    private void ShowDaemonMenu(int index)
    {
        if (index < 0 || index >= _stripDaemonWorkers.Count) return;
        var w = _stripDaemonWorkers[index];

        var items = new List<Control>
        {
            MenuItem("View history", () => HistoryRequested?.Invoke(w.SessionId)),
            MenuItem("Open transcript in VS Code", () => OpenTranscriptInVsCode(w.SessionId, w.Cwd)),
            MenuItem("Copy session ID", () => CopyToClipboard(w.SessionId)),
            MenuItem("Copy resume command", () => CopyToClipboard(ClaudeCli.ResumeCommand(w.SessionId))),
        };
        ShowFlyout(items);
    }

    private void CopyToClipboard(string text) => TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text);

    private static void OpenTranscriptInVsCode(ClaudeSession s) => OpenTranscriptInVsCode(s.SessionId, s.Cwd);

    private static void OpenTranscriptInVsCode(string sessionId, string cwd)
    {
        var path = TranscriptLocator.Resolve(sessionId, cwd);
        if (path == null) return;
        // Through the revealer, never a shell-executed `code.cmd`: cmd would expand a % in the path (CP12).
        PlatformServices.FileRevealer.OpenInEditor(path);
    }

    // ── Attention chase-border animation (4.14) ───────────────────────────────
    // While active, the panel's 1px border is replaced by an animated neon "chase": a bright comet head
    // with a fading tail travels the rounded-rect perimeter over a faint always-lit outline, clipped to
    // the panel so the bloom only spills inward. _chasePhase is the head's position (0..1, wrapping),
    // advanced ~30×/s by _chaseTimer; _chaseStopTimer ends the flash after 10s.
    private bool _attentionFlash;
    private double _chasePhase;
    private const double ChaseStep = 0.02; // head advance per tick → ~1.7s per lap at 33ms
    private DispatcherTimer? _chaseTimer;
    private DispatcherTimer? _chaseStopTimer;

    // How the collapsed dense strip announces a status change: Expand pops the hover panel (the original
    // behaviour); Bubble floats a fading speech bubble off the logo and leaves the strip collapsed. Pushed
    // from AppSettings via OverlaySettingsGates.
    private DenseStatusChangeStyle _denseStatusStyle = DenseStatusChangeStyle.Expand;
    public void SetDenseStatusChangeStyle(DenseStatusChangeStyle style) => _denseStatusStyle = style;

    /// <summary>Flashes the attention chase-border and, if collapsed, expands the panel so the session
    /// that needs attention is visible. Called on the UI thread when a session finishes or blocks. The
    /// flash self-stops after ~10s, or as soon as nothing needs attention (see <see cref="Update"/>).
    /// <paramref name="status"/> is the change that fired it — it picks the dense bubble's colour and label
    /// when the strip is in bubble mode.</summary>
    public void TriggerAttention(SessionStatus status = SessionStatus.NeedsAttention)
    {
        // In dense "bubble" mode a collapsed strip floats a fading bubble off the logo instead of expanding
        // (and skips the chase, which needs the panel). Otherwise: surface the session — pop the dense hover
        // panel open, or expand a collapsed float.
        bool bubble = _denseCtl.IsDense && _denseStatusStyle == DenseStatusChangeStyle.Bubble
                      && _denseCtl.IsClosedStrip;
        if (bubble)
        {
            _denseCtl.ShowBubble(status);
            return;
        }

        // Docked is deliberately left alone: expanding a collapsed column re-reserves the screen edge and
        // reflows every maximised window. The collapsed column surfaces the session itself instead, as a
        // highlighted tile (DrawDockTiles), under the same chase border.
        if (_denseCtl.IsDense) _denseCtl.OpenPopup();
        else if (_docked) { }
        else if (!_expanded && _rows.Count > 0)
        {
            _expanded = true;
            UpdateTickTimer();
            InvalidateMeasure();
            SizeFloatingToContent();
        }

        _attentionFlash = true;

        (_chaseTimer ??= CreateChaseTimer()).Start();

        _chaseStopTimer ??= CreateChaseStopTimer();
        _chaseStopTimer.Stop();
        _chaseStopTimer.Start();

        InvalidateVisual();
    }

    private DispatcherTimer CreateChaseTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        t.Tick += (_, _) => { _chasePhase += ChaseStep; InvalidateVisual(); };
        return t;
    }

    private DispatcherTimer CreateChaseStopTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        t.Tick += (_, _) => StopAttention();
        return t;
    }

    private void StopAttention()
    {
        _chaseTimer?.Stop();
        _chaseStopTimer?.Stop();
        if (!_attentionFlash) return;
        _attentionFlash = false;
        InvalidateVisual();
    }

    // ── "Jump to next session" landing highlight ───────────────────────────────
    // The session the cycle hotkey last jumped to, plus when it landed. The row is washed blue with a
    // bright left bar that holds full then fades, so the user can see where the cycle put them. Reset on
    // each press, so rapid cycling keeps a stable marker on the current target that lingers, then fades.
    private string? _cycleHighlightId;
    private DateTime _cycleHighlightStart;
    private DispatcherTimer? _cycleTimer;
    private const double CycleHoldMs = 2200;
    private const double CycleFadeMs = 900;

    /// <summary>Marks <paramref name="sessionId"/> as the session the "jump to next session" hotkey just
    /// focused, briefly highlighting its row. Surfaces the panel first (pops the dense popup or expands a
    /// collapsed float) so the highlight is actually visible. Called on the UI thread from the App.</summary>
    public void HighlightCycledSession(string sessionId)
    {
        if (_denseCtl.IsDense) _denseCtl.OpenPopup();
        else if (!_expanded && _rows.Count > 0)
        {
            _expanded = true;
            UpdateTickTimer();
            InvalidateMeasure();
            SizeFloatingToContent();
        }

        _cycleHighlightId = sessionId;
        ScrollSessionIntoView(sessionId);
        _cycleHighlightStart = DateTime.Now;
        (_cycleTimer ??= CreateCycleTimer()).Stop();
        _cycleTimer.Start();
        InvalidateVisual();
    }

    private DispatcherTimer CreateCycleTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        t.Tick += (_, _) =>
        {
            if ((DateTime.Now - _cycleHighlightStart).TotalMilliseconds >= CycleHoldMs + CycleFadeMs)
            {
                _cycleHighlightId = null;
                _cycleTimer?.Stop();
            }
            InvalidateVisual();
        };
        return t;
    }

    // Opacity (0..1) of the landing highlight: full through the hold window, then a linear fade out.
    private double CycleHighlightOpacity()
    {
        if (_cycleHighlightId is null) return 0;
        double elapsed = (DateTime.Now - _cycleHighlightStart).TotalMilliseconds;
        if (elapsed <= CycleHoldMs) return 1;
        return Math.Clamp(1 - (elapsed - CycleHoldMs) / CycleFadeMs, 0, 1);
    }

    // ── PR state-change banner (the "front and centre" indicator) ──────────────
    // A transient banner flashed over a session's WHOLE row on a PR state change (merged / closed / reviewed
    // / approved): a solid colour block covering the row's content with a bold label (e.g. "Approved by
    // alice"), held then fading. The overlay-side twin of the PR toasts — gated by its own setting
    // (AppSettings.PrFinishedOverlayBanner), which the App checks before calling in. Mirrors the
    // cycle-highlight machinery below.
    private string? _prBannerId;
    private string _prBannerText = "";
    private Color _prBannerColor;
    private DateTime _prBannerStart;
    private DispatcherTimer? _prBannerTimer;
    private const double PrBannerHoldMs = 3500;
    private const double PrBannerFadeMs = 900;

    /// <summary>The kind of PR state change a banner announces — drives its colour (label text is supplied by
    /// the caller so it can name the reviewer/approver).</summary>
    public enum PrBannerKind { Merged, Closed, Approved, ChangesRequested, Reviewed }

    /// <summary>Flashes a full-row PR banner on <paramref name="sessionId"/>'s row for a few seconds, then
    /// fades it. Surfaces the panel first (pops the dense popup / expands a collapsed float) so it's visible.
    /// <paramref name="text"/> is the label (e.g. "Merged", "Approved by alice"); <paramref name="kind"/>
    /// picks the colour. Called on the UI thread from the App when a PR changes state and the banner setting
    /// is on.</summary>
    public void ShowPrBanner(string sessionId, string text, PrBannerKind kind)
    {
        if (_denseCtl.IsDense) _denseCtl.OpenPopup();
        else if (!_expanded && _rows.Count > 0)
        {
            _expanded = true;
            UpdateTickTimer();
            InvalidateMeasure();
            SizeFloatingToContent();
        }

        _prBannerId = sessionId;
        ScrollSessionIntoView(sessionId);
        _prBannerText = text;
        _prBannerColor = kind switch
        {
            PrBannerKind.Merged           => PrMergedColor,
            PrBannerKind.Closed           => PrClosedColor,
            PrBannerKind.Approved         => PrApprovedColor,
            PrBannerKind.ChangesRequested => PrChangesColor,
            _                             => PrReviewedColor,
        };
        _prBannerStart = DateTime.Now;
        (_prBannerTimer ??= CreatePrBannerTimer()).Stop();
        _prBannerTimer.Start();
        InvalidateVisual();
    }

    private DispatcherTimer CreatePrBannerTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        t.Tick += (_, _) =>
        {
            if ((DateTime.Now - _prBannerStart).TotalMilliseconds >= PrBannerHoldMs + PrBannerFadeMs)
            {
                _prBannerId = null;
                _prBannerTimer?.Stop();
            }
            InvalidateVisual();
        };
        return t;
    }

    // Opacity (0..1) of the banner: full through the hold window, then a linear fade out.
    private double PrBannerOpacity()
    {
        if (_prBannerId is null) return 0;
        double elapsed = (DateTime.Now - _prBannerStart).TotalMilliseconds;
        if (elapsed <= PrBannerHoldMs) return 1;
        return Math.Clamp(1 - (elapsed - PrBannerHoldMs) / PrBannerFadeMs, 0, 1);
    }

    // Draws the banner over the ENTIRE row: a solid colour block covering all the row's content, a slightly
    // brighter left accent bar, and the bold label centred vertically and left-aligned where the name sits.
    // Drawn last (after the row content) so it fully hides the text beneath while it holds; the fade reveals
    // the row again as the alpha drops.
    private void DrawPrBanner(DrawingContext ctx, double top, double rowH, double width, double op)
    {
        var c = _prBannerColor;
        var rowRect = new Rect(1, top + 1, width - 2, rowH - 1);
        // A dark base first, so at partial (fading) alpha the colour reads true rather than letting the row's
        // text bleed through the tint.
        ctx.FillRectangle(OverlayDraw.Brush(Color.FromArgb((byte)(255 * op), BgColor.R, BgColor.G, BgColor.B)), rowRect);
        ctx.FillRectangle(OverlayDraw.Brush(Color.FromArgb((byte)(235 * op), c.R, c.G, c.B)), rowRect);
        ctx.FillRectangle(OverlayDraw.Brush(Color.FromArgb((byte)(255 * op), c.R, c.G, c.B)),
            new Rect(1, top + 1, 4, rowH - 1));

        double midY = top + rowH / 2;
        var label = OverlayDraw.Text(_prBannerText, NameSize,
            OverlayDraw.Brush(Color.FromArgb((byte)(255 * op), 255, 255, 255)), FontWeight.SemiBold);
        OverlayDraw.TextLeftMid(ctx, label, HorizPad + 14, midY);
    }

    // Stop the animation timers if the canvas leaves the visual tree (belt-and-braces; the overlay
    // normally lives for the whole app session).
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _chaseTimer?.Stop();
        _chaseStopTimer?.Stop();
        _cycleTimer?.Stop();
        _prBannerTimer?.Stop();
        _dwellTimer?.Stop();
        _tickTimer?.Stop();
        _autoCloseBarTimer?.Stop();
        _pulseTimer?.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    // ── Auto-close countdown + per-second tick (4.15) ──────────────────────────
    // A per-second repaint keeps the running-elapsed / waiting-on-you labels current between scans; it
    // runs only while the panel is expanded with a session that actually shows a live label.
    private DispatcherTimer? _tickTimer;

    // Auto-close: an auto-started tray whose last session ended shows a quietly depleting bar over the
    // header edge for the grace period, then the app exits. _autoCloseEnds is when the bar empties.
    private DispatcherTimer? _autoCloseBarTimer;
    private bool _autoCloseActive;
    private DateTime _autoCloseEnds;
    private int _autoCloseDurationMs;

    /// <summary>Begins the auto-close countdown indicator: a depleting bar due <paramref name="durationMs"/>
    /// from now. Idempotent — the app arms it once when sessions hit zero, so it won't reset mid-count.</summary>
    public void StartAutoCloseCountdown(int durationMs)
    {
        _autoCloseActive = true;
        _autoCloseDurationMs = durationMs;
        _autoCloseEnds = DateTime.Now.AddMilliseconds(durationMs);
        _autoCloseBarTimer ??= CreateAutoCloseBarTimer();
        if (!_autoCloseBarTimer.IsEnabled) _autoCloseBarTimer.Start();
        InvalidateVisual();
    }

    /// <summary>Hides the countdown bar (a session reappeared, or the conditions no longer hold).</summary>
    public void CancelAutoCloseCountdown()
    {
        if (!_autoCloseActive && (_autoCloseBarTimer is null || !_autoCloseBarTimer.IsEnabled)) return;
        _autoCloseActive = false;
        _autoCloseBarTimer?.Stop();
        InvalidateVisual();
    }

    // Repaints the bar every 50ms while active; stops itself once the deadline passes (the app's grace
    // timer fires the exit at that point and tears the window down).
    private DispatcherTimer CreateAutoCloseBarTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        t.Tick += (_, _) =>
        {
            if (!_autoCloseActive || DateTime.Now >= _autoCloseEnds) _autoCloseBarTimer?.Stop();
            InvalidateVisual();
        };
        return t;
    }

    // Starts/stops the per-second label tick to match what's on screen: a running session's elapsed run
    // time or a blocked session's "waiting on you" timer, and only while the panel is expanded with roomy
    // rows (compact rows drop the line those labels live on).
    private void UpdateTickTimer()
    {
        bool need = ShowFullPanel && !_compactRows && _sessions.Any(s =>
            s.Status == SessionStatus.Running
            || (_showWaitingTimer && s.Status == SessionStatus.AwaitingInput));
        _tickTimer ??= CreateTickTimer();
        if (need && !_tickTimer.IsEnabled) _tickTimer.Start();
        else if (!need && _tickTimer.IsEnabled) _tickTimer.Stop();
    }

    // Like the pulse, it stops itself once the overlay can't be seen; Render restarts it on the next paint.
    private DispatcherTimer CreateTickTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += (_, _) =>
        {
            if (!OnScreen())
            {
                t.Stop();
                return;
            }
            RecomputeMismatches();   // a /login flipping a row's account (see RecomputeMismatches)
            InvalidateVisual();
        };
        return t;
    }

    // A thin bar hugging the top edge that shrinks from full to empty over the grace period, quietly
    // hinting when the window will close itself. Drawn in the muted idle grey so it stays unobtrusive;
    // harmless once the deadline has passed (renders empty) until the window is torn down.
    private void DrawAutoCloseBar(DrawingContext ctx, double width)
    {
        double remaining = (_autoCloseEnds - DateTime.Now).TotalMilliseconds;
        double frac = _autoCloseDurationMs > 0 ? Math.Clamp(remaining / _autoCloseDurationMs, 0, 1) : 0;

        const double TrackH = 3, Y = 4;
        double left = HorizPad, right = width - HorizPad;
        double fillW = Math.Round((right - left) * frac);
        if (fillW > 0)
            OverlayDraw.Pill(ctx, OverlayDraw.Brush(IdleColor), new Rect(left, Y, fillW, TrackH));
    }

    // ── Service status footer ─────────────────────────────────────────────────
    // A slim severity-tinted band across the panel bottom (rounded to match the panel's bottom corners),
    // with a status dot, the status-page description, and a chevron hinting it's clickable. Its hit-rect
    // is captured for the click → incident menu (see RouteClick / ShowStatusMenu).
    private void DrawStatusFooter(DrawingContext ctx, double width, double panelHeight)
    {
        double top = panelHeight - FooterHeight;
        _footerRect = new Rect(0, top, width, FooterHeight);

        var color = StatusColor(_status.Level);

        // Severity-tinted fill (brighter on hover). Clipped to the panel's rounded rect so the band's
        // bottom corners follow the panel edge instead of squaring off past it.
        var panelRect = new Rect(0.5, 0.5, width - 1, panelHeight - 1);
        using (ctx.PushClip(new RoundedRect(panelRect, Corner)))
            ctx.FillRectangle(OverlayDraw.Brush(color, _hoveredFooter ? 0.30 : 0.18),
                new Rect(1, top, width - 2, FooterHeight));

        // Hairline rule separating the band from whatever's above it.
        ctx.DrawLine(SepPen, new Point(HorizPad, top), new Point(width - HorizPad, top));

        double midY = top + FooterHeight / 2;
        double x = HorizPad;
        ctx.DrawEllipse(OverlayDraw.Brush(color), null, new Point(x + 3, midY), 3, 3);
        x += 12;

        // Chevron on the right hints the click target; reserve its width so the text truncates before it.
        var chevron = OverlayDraw.Text("›", 12, OverlayDraw.Brush(color), FontWeight.Bold);
        double chevX = width - HorizPad - chevron.Width;

        string text = string.IsNullOrWhiteSpace(_status.Description) ? "Service issue" : _status.Description;
        var label = OverlayDraw.Text(OverlayDraw.Truncate(text, StatusSize, chevX - x - 6, FontWeight.Bold),
            StatusSize, OverlayDraw.Brush(color), FontWeight.Bold);
        OverlayDraw.TextLeftMid(ctx, label, x, midY);
        OverlayDraw.TextLeftMid(ctx, chevron, chevX, midY);
    }

    private static Color StatusColor(StatusLevel level) => level switch
    {
        StatusLevel.Minor       => FooterMinorColor,
        StatusLevel.Maintenance => FooterMaintColor,
        StatusLevel.None        => MutedColor,
        _                       => FooterMajorColor, // Major / Critical
    };

    // Pops the outage menu at the footer: the overall description (as a disabled header), one entry per
    // unresolved incident (opening its status-page link), then a final "Open status.claude.com". Mirrors
    // the artifact picker's flyout.
    private void ShowStatusMenu()
    {
        var items = new List<Control>();

        if (!string.IsNullOrWhiteSpace(_status.Description))
            items.Add(new MenuItem { Header = _status.Description, IsEnabled = false });

        foreach (var inc in _status.Incidents)
        {
            string header = inc.Impact is "minor" or "major" or "critical"
                ? $"{char.ToUpperInvariant(inc.Impact[0])}{inc.Impact[1..]} — {inc.Name}"
                : inc.Name;
            if (header.Length > 72) header = header[..71].TrimEnd() + "…";
            string url = inc.Url;
            items.Add(UrlMenuItem(header, url));
        }

        if (items.Count > 0) items.Add(new Separator());
        items.Add(UrlMenuItem("Open status.claude.com", _status.PageUrl));

        ShowFlyout(items);
    }

    // Draws the attention border as an animated neon "chase": a bright comet head with a trailing tail
    // travels the rounded-rect perimeter over a faintly-lit base outline, with a few progressively wider/
    // fainter passes for a soft glow. Everything is clipped to the panel so the bloom only spills inward —
    // the crisp outer edge stays the filled rounded-rect boundary. Mirrors the WinForms DrawChaseBorder.
    // The chase's perimeter samples and clip depend only on the panel's rect and corner, so they're kept until those
    // change rather than rebuilt on every 30 fps frame; so are the per-sample intensity and colour buffers (PF18).
    private (Rect Rect, double Radius) _chaseFor;
    private Point[] _chasePts = [];
    private Geometry? _chaseClip;
    private double[] _chaseIntensity = [];
    private Color[] _chaseColor = [];

    private void DrawChaseBorder(DrawingContext ctx, Rect rect, Color color)
    {
        double radius = _docked ? 0 : Math.Min(Corner, Math.Min(rect.Width, rect.Height) / 2);
        if (_chaseClip is null || _chaseFor != (rect, radius))
        {
            _chasePts = RoundedRectSamples(rect, radius, out var built);
            _chaseClip = built;
            _chaseFor = (rect, radius);
            _chaseIntensity = new double[_chasePts.Length];
            _chaseColor = new Color[_chasePts.Length];
        }
        var pts = _chasePts;
        var clip = _chaseClip;
        int samples = pts.Length;
        if (samples < 2)
        {
            ctx.DrawRectangle(null, OverlayDraw.Pen(new ImmutableSolidColorBrush(color), 1.5), new RoundedRect(rect, radius));
            return;
        }

        double head = _chasePhase - Math.Floor(_chasePhase); // 0..1 travelling comet head
        const double TailLen = 0.55;                         // comet tail, as a fraction of the loop
        const double BaseA   = 42;                           // faint always-lit outline
        const double PeakA   = 213;                          // extra brightness at the head

        // Comet intensity at an arc fraction p: brightest at the head, fading along the tail behind it.
        double Intensity(double p)
        {
            double dd = head - p;
            dd -= Math.Floor(dd);        // distance behind the head, 0..1 (wrapped)
            double t = 1 - dd / TailLen; // 1 at the head → 0 at the tail's end
            return t <= 0 ? 0 : t * t;
        }

        // Each sample's intensity and colour are the same for every pass, so they're worked out once per frame.
        for (int k = 0; k < samples; k++)
        {
            double inten = Intensity((k + 0.5) / samples);
            _chaseIntensity[k] = inten;
            // Heat the colour toward white near the head for the neon "hot core" look.
            _chaseColor[k] = inten > 0.05 ? Palette.Blend(color, Colors.White, (float)(inten * 0.5)) : color;
        }

        // Clip to the panel so the wide bloom passes glow inward only.
        using (ctx.PushGeometryClip(clip))
        {
            // Widest & faintest first so a bright, near-white core sits on a soft coloured halo.
            foreach (var (w, aMul) in ChasePasses)
            {
                for (int k = 0; k < samples; k++)
                {
                    int a = (int)Math.Clamp((BaseA + _chaseIntensity[k] * PeakA) * aMul, 0, 255);
                    if (a <= 1) continue;
                    var c = _chaseColor[k];
                    var pen = OverlayDraw.SolidPen(Color.FromArgb((byte)a, c.R, c.G, c.B), w,
                        PenLineCap.Round, PenLineJoin.Round);
                    ctx.DrawLine(pen, pts[k], pts[(k + 1) % samples]);
                }
            }
        }
    }

    private static readonly (double W, double AMul)[] ChasePasses = [(7, 0.10), (4, 0.22), (2.2, 0.5), (1.4, 1.0)];

    // Resamples the rounded-rect perimeter into evenly-spaced points (constant-rate motion everywhere,
    // corners and sides alike) and hands back a closed geometry of the same outline for clipping. Builds
    // a dense polyline (straight edges + ~1px-resolution corner arcs), then walks its cumulative arc
    // length to place uniform samples — the DrawingContext analogue of WinForms' Flatten + resample.
    private static Point[] RoundedRectSamples(Rect r, double radius, out Geometry clip)
    {
        double x = r.X, y = r.Y, w = r.Width, h = r.Height, rad = radius;
        var dense = new List<Point>();

        void Arc(double cx, double cy, double startDeg, double endDeg)
        {
            int steps = Math.Max(2, (int)Math.Ceiling(rad));
            for (int i = 0; i <= steps; i++)
            {
                double deg = startDeg + (endDeg - startDeg) * i / steps;
                double a = deg * Math.PI / 180.0;
                dense.Add(new Point(cx + rad * Math.Cos(a), cy + rad * Math.Sin(a)));
            }
        }

        // Clockwise from the top edge (y-down screen space): top → TR → right → BR → bottom → BL → left → TL.
        dense.Add(new Point(x + rad, y));
        dense.Add(new Point(x + w - rad, y));
        Arc(x + w - rad, y + rad, -90, 0);
        dense.Add(new Point(x + w, y + rad));
        dense.Add(new Point(x + w, y + h - rad));
        Arc(x + w - rad, y + h - rad, 0, 90);
        dense.Add(new Point(x + w - rad, y + h));
        dense.Add(new Point(x + rad, y + h));
        Arc(x + rad, y + h - rad, 90, 180);
        dense.Add(new Point(x, y + h - rad));
        dense.Add(new Point(x, y + rad));
        Arc(x + rad, y + rad, 180, 270);

        // Closed geometry over the same outline, for clipping.
        var geo = new StreamGeometry();
        using (var gc = geo.Open())
        {
            gc.BeginFigure(dense[0], isFilled: true);
            for (int i = 1; i < dense.Count; i++) gc.LineTo(dense[i]);
            gc.EndFigure(true);
        }
        clip = geo;

        int m = dense.Count;
        var cum = new double[m + 1];
        for (int i = 0; i < m; i++)
        {
            var a = dense[i];
            var b = dense[(i + 1) % m];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            cum[i + 1] = cum[i] + Math.Sqrt(dx * dx + dy * dy);
        }
        double total = cum[m];
        if (total <= 0) return [];

        int samples = Math.Clamp((int)(total / 3.0), 96, 1024);
        var pts = new Point[samples];
        int seg = 0;
        for (int k = 0; k < samples; k++)
        {
            double target = total * k / samples;
            while (seg < m && cum[seg + 1] < target) seg++;
            var a = dense[seg % m];
            var b = dense[(seg + 1) % m];
            double segLen = cum[seg + 1] - cum[seg];
            double t = segLen > 0 ? (target - cum[seg]) / segLen : 0;
            pts[k] = new Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
        }
        return pts;
    }

    // ── Tooltip content ────────────────────────────────────────────────────────
    private OverlayTooltip Tooltip() => _tooltip ??= new OverlayTooltip();
    private PixelPoint ToScreen(double x, double y) => this.PointToScreen(new Point(x, y));

    private void ShowThermoTooltip(int row)
    {
        if (row < 0 || row >= _rows.Count || _rows[row].Session is not { } s) return;
        if (!_thermoRects.TryGetValue(row, out var r)) return;
        float fill = s.ContextFill ?? 0f;
        int pct = (int)Math.Round(fill * 100f);
        long window = s.ContextWindow;
        long used = (long)Math.Round(fill * window);

        // Second line names the model and how its window was worked out. The window is inferred from
        // several imperfect signals (see ModelContext.Resolve) — a model that reads with the wrong window
        // is the failure to expect, so make it diagnosable on hover rather than in a debugger.
        var text = $"{FormatTokens(used)}/{FormatTokens(window)} ({pct}%)";
        var model = string.IsNullOrWhiteSpace(s.Model) ? "unknown model" : s.Model;
        text += $"\n{model} · {ModelContext.SourceLabel(s.ContextSource)}";

        Tooltip().ShowText(text, ToScreen(r.Left, r.Bottom + 4));
    }

    private void ShowWarnTooltip(int row)
    {
        if (row < 0 || row >= _rows.Count || _rows[row].Session?.Stuck is not { } stuck) return;
        if (!_warnRects.TryGetValue(row, out var r)) return;
        Tooltip().ShowText(stuck.Reason, ToScreen(r.Left, r.Bottom + 4));
    }

    // Names the host editor/IDE behind the origin glyph ("Visual Studio Code", "PyCharm", …).
    private void ShowOriginTooltip(int row)
    {
        if (!_originRects.TryGetValue(row, out var r)) return;
        if (!_originLabels.TryGetValue(row, out var label)) return;
        Tooltip().ShowText(label, ToScreen(r.Left, r.Bottom + 4));
    }

    private void ShowTaskTooltip(int row)
    {
        if (row < 0 || row >= _rows.Count || _rows[row].Session is not { } s) return;
        if (!_taskRects.TryGetValue(row, out var r) || s.Tasks.Count == 0) return;

        // One line per task, prefixed by a status glyph: ✓ done, ▸ in progress, ○ pending. The active
        // task reads better as its gerund; the rest by subject. Long labels are clipped.
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < s.Tasks.Count; i++)
        {
            if (i > 0) sb.Append('\n');
            var t = s.Tasks[i];
            char glyph = t.State switch
            {
                TaskState.Completed  => '✓',
                TaskState.InProgress => '▸',
                _                    => '○',
            };
            string label = t.State == TaskState.InProgress && t.ActiveForm.Length > 0 ? t.ActiveForm : t.Subject;
            if (label.Length > 64) label = label[..63].TrimEnd() + "…";
            sb.Append(glyph).Append(' ').Append(label);
        }
        Tooltip().ShowText(sb.ToString(), ToScreen(r.Left, r.Bottom + 4));
    }

    // The overlay row's background-task label, cached per count so a paint allocates no string.
    private static readonly string[] BackgroundLabels = Enumerable.Range(0, 10).Select(n => $"❯ {n}").ToArray();
    private static string BackgroundTaskLabel(int n) => n < BackgroundLabels.Length ? BackgroundLabels[n] : $"❯ {n}";

    // One line per running background shell/Monitor: its glyph, name and how long it has been running.
    private void ShowBackgroundTasksTooltip(int row)
    {
        if (row < 0 || row >= _rows.Count || _rows[row].Session is not { } s) return;
        if (!_bgTaskRects.TryGetValue(row, out var r)) return;
        var now = DateTime.UtcNow;
        var lines = new List<string> { s.BackgroundShellCount == 1 ? "1 running in the background" : $"{s.BackgroundShellCount} running in the background" };
        foreach (var t in s.BackgroundTasks.Where(t => t.Kind != BackgroundTaskKind.Agent))
        {
            var name = t.Description is { Length: > 0 } d ? d : t.TaskId;
            if (name.Length > 56) name = name[..55].TrimEnd() + "…";
            var glyph = t.Kind == BackgroundTaskKind.Monitor ? "◉" : "❯";
            var took = t.StartedUtc is { } at ? "  ·  " + BackgroundTaskText.Elapsed(now - at) : "";
            lines.Add($"{glyph} {name}{took}");
        }
        Tooltip().ShowText(string.Join('\n', lines), ToScreen(r.Left, r.Bottom + 4));
    }

    private void ShowMetricsTooltip(int row)
    {
        if (row < 0 || row >= _rows.Count || _rows[row].Session is not { } s) return;
        if (!_metricsRects.TryGetValue(row, out var r)) return;
        if (!_sessionMetrics.TryGetValue(s.Pid, out var m)) return;

        string text = $"CPU {m.CpuPercent:0}%   ·   RAM {FormatBytes(m.RamBytes)}";
        if (m.ProcessCount > 1) text += $"   ·   {m.ProcessCount} procs";
        Tooltip().ShowText(text, ToScreen(r.Left, r.Bottom + 4));
    }

    private void ShowUsageTooltip(int setIndex)
    {
        var now = DateTime.Now;

        // Hovering a set shows only that org; over the strip's padding (index -1) falls back to all of them.
        List<OrgUsage> shown = setIndex >= 0 && setIndex < _usageSetBounds.Count
            ? [_usageSetBounds[setIndex].Set]
            : UsageSets.Where(s => SetBarCount(s) > 0).ToList();

        var lines = new List<OverlayTooltip.Line>();
        if (shown.Count != 1)
            lines.Add(new("Plan usage", OverlayTooltip.FgColor, true));  // multi-org: an overall title over the sub-headers

        foreach (var set in shown)
        {
            var u = set.Usage;
            lines.Add(new(set.Header, OverlayTooltip.FgColor, true));  // org heading (the title when only one shows)

            if (_usageEnabled)
            {
                lines.Add(new(UsageLine("Session", u.FiveHourPercent, u.FiveHourResetsAt, now), OverlayTooltip.FgColor, false));
                lines.Add(new(UsageLine("Weekly",  u.SevenDayPercent, u.SevenDayResetsAt, now), OverlayTooltip.FgColor, false));
                foreach (var s in u.Scoped)
                    lines.Add(new(UsageLine(s.Label, s.Percent, s.ResetsAt, now), OverlayTooltip.FgColor, false));
            }
            if (SpendBarFor(set))
                lines.Add(new($"Monthly spend  {u.ExtraUsage!.Detailed}", OverlayTooltip.FgColor, false));

            // Why the reading is stale — unless it's the lapsed access token, which the sign-in line below already
            // says (with what it means for usage), so the two never repeat each other.
            if (u.IsStale(now) && !AuthLinesExplainStale(u.Auth, now))
            {
                var reason = u.Error;
                if (string.IsNullOrEmpty(reason))
                    reason = u.LastUpdated == DateTime.MinValue
                        ? "No usage data yet"
                        : $"Updated {Ago(now - u.LastUpdated)} ago — couldn't refresh";
                lines.Add(new(reason, OverlayTooltip.MutedColor, false));
            }
            AddAuthTooltipLines(lines, u.Auth, now);
            AddLoginRequiredTooltipLines(lines, set, now);
        }
        // Open to the left of the overlay's left edge so it never covers the strip — or, against the screen's left
        // edge, past its right edge.
        Tooltip().ShowLines(lines, ToScreen(0, UsageStripTop), placeLeft: true, rightEdge: ToScreen(Bounds.Width, 0).X);
    }

    private static string UsageLine(string label, double? percent, DateTime? resetsAt, DateTime now)
    {
        string pct = percent is { } p ? $"{(int)Math.Round(p)}%" : "—";
        string s = $"{label}  {pct}";
        if (resetsAt is { } r && r > now) s += $"  · resets in {Until(r - now)}";
        return s;
    }

    private static string Until(TimeSpan t) =>
        t.TotalDays >= 1  ? $"{(int)t.TotalDays}d {t.Hours}h"
      : t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m"
                          : $"{Math.Max(1, (int)t.TotalMinutes)}m";

    private static string Ago(TimeSpan t) =>
        t.TotalHours >= 1   ? $"{(int)t.TotalHours}h"
      : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m"
                            : $"{(int)t.TotalSeconds}s";

    // Compact token count for the thermometer tooltip: 34631 → "34.6k", 1000000 → "1M".
    private static string FormatTokens(long n) =>
        n >= 1_000_000 ? $"{n / 1_000_000.0:0.##}M"
      : n >= 1_000     ? $"{n / 1_000.0:0.#}k"
                       : n.ToString();

    // Compact byte count for the metrics tooltip: 536870912 → "512 MB", 1610612736 → "1.5 GB".
    private static string FormatBytes(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB"
      : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0} MB"
      : bytes >= 1L << 10 ? $"{bytes / (double)(1L << 10):0} KB"
                          : $"{bytes} B";

    private static Bitmap? LoadBrand()
    {
        try { return new Bitmap(AssetLoader.Open(new Uri("avares://perch/Assets/icon.png"))); }
        catch { return null; }
    }
}
