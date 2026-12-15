using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using Perch.Social;
using Perch.Avalonia.Services;
using Perch.Avalonia.Theming;
using Perch.Avalonia.Views;
using Perch.Avalonia.Windows;
using Perch.Data;
using Perch.Data.Control;
using Perch.Data.Hypertree;
using Perch.Data.Sensors;
using Perch.Data.Sprig;
using Perch.Platform;

namespace Perch.Avalonia;

/// <summary>
/// The Avalonia application shell: dark Fluent theme, the system-tray icon + menu, the live overlay,
/// and lazy single-reused windows — the Avalonia counterpart of the WinForms
/// <c>OverlayApplicationContext</c>. The overlay is driven by a <see cref="SessionMonitorHost"/> over
/// Perch.Core, so the app shows live sessions end-to-end. Only the tray's Exit quits the app.
/// </summary>
public partial class App : Application
{
    private SessionMonitorHost? _monitorHost;
    private UsageMonitorHost? _usageHost;
    private SignInRefreshHost? _signInHost;
    private CredentialWatchHost? _credentialWatch;
    private MetricsMonitorHost? _metricsHost;
    private StatusMonitorHost? _statusHost;
    private MediaMonitorHost? _mediaHost;
    private MicMonitorHost? _micHost;
    private SupabaseSocialClient? _social;
    private SocialFeedMonitorHost? _feedHost;
    private HypertreeMonitorHost? _hypertreeHost;
    private SprigMonitorHost? _sprigHost;
    private RemembarMonitorHost? _remembarHost;
    private SprigStatus _sprigPrevious = SprigStatus.Empty;                        // for SprigNotices.Diff
    private readonly HashSet<string> _sprigAwaitingReady = new(StringComparer.Ordinal);   // started from Perch
    private DaemonMonitorHost? _daemonHost;
    // The latest daemon roster, kept so the "show +N more" window opens on current data; the single
    // reused list window itself follows the WindowHost idiom below.
    private IReadOnlyList<DaemonWorker> _lastDaemonWorkers = [];
    private DaemonListWindow? _daemonListWindow;
    private QuickLinkLauncher? _quickLinkLauncher;
    private GitKrakenLauncher? _gitKrakenLauncher;
    // Executable paths whose host-editor icon we've already kicked off resolving, so a session scan doesn't
    // re-request the same icon every tick. IDE executables are few and stable, so this only ever holds a
    // handful of entries.
    private readonly HashSet<string> _requestedIdeIcons = new(StringComparer.OrdinalIgnoreCase);
    private LiveOverlayWindow? _overlay;
    private SettingsWindow? _settings;
    private OnboardingWindow? _onboardingWindow;
    private StatsWindow? _statsWindow;
    private StatuslineDesignerWindow? _statuslineWindow;
    private AchievementsWindow? _achievementsWindow;
    private FlightPathWindow? _flightWindow;
    private ResourceMonitorWindow? _resourceWindow;
    private SensorMonitorHost? _sensorHost;
    // Perch-controlled sessions over stream-json (docs/session-ui-plan.md). The app owns every live
    // PerchSession; a SessionWindow is just a view onto one — closing it leaves the session running, and the
    // session's overlay row reopens a window onto it. Several sessions/windows may exist at once.
    private readonly List<Services.PerchSession> _perchSessions = new();
    private readonly List<SessionWindow> _sessionWindows = new();
    // The `perch` CLI's way in: a second `perch --resume …` / `perch [dir]` launch forwards its request here
    // over a named pipe and this tray opens the session window (docs/session-ui-plan.md, Phase 3).
    private Perch.Data.Control.ControlServer? _controlServer;
    private ArcadeMenuWindow? _arcadeWindow;        // shhh
    private SpaceInvadersWindow? _invadersWindow;   // shhh
    private FroggerWindow? _froggerWindow;          // shhh
    private WordleWindow? _wordleWindow;            // shhh
    private Connect4Window? _connect4Window;        // shhh
    private readonly Dictionary<Guid, Connect4Window> _onlineGameWindows = new();   // overlay-opened games, by id
    private DrawWithPerchLobbyWindow? _drawLobbyWindow;   // shhh (Draw with Perch is online-only, so it opens the lobby)
    private readonly Dictionary<Guid, DrawWithPerchWindow> _drawGameWindows = new();   // overlay-/lobby-opened draw games, by id
    private IDisposable? _inboxSub;                  // transient inbox (Connect 4 invites / nudges / rematches)
    private NudgeBubbleWindow? _nudgeBubble;         // at most one on screen at a time
    private HistoryWindow? _historyWindow;
    private TranscriptSearchWindow? _transcriptSearchWindow;
    // The Roost (docs/roost-plan.md): its roster is app-owned and fed every scan, so the rail and the closed
    // panes survive closing the window; the window (and its per-pane feeds) exists only while it's open.
    private readonly Perch.Data.Roost.RoostRoster _roostRoster = new();
    // …and so are its tabs (docs/roost-tabs-plan.md), saved (debounced) whenever their persisted form moves.
    private readonly Perch.Data.Roost.RoostTabSet _roostTabs = new();
    private readonly Perch.Data.Roost.RoostLayoutLibrary _roostLayouts = new();
    private DispatcherTimer? _roostTabsSave;
    private RoostWindow? _roostWindow;
    private GitTreeWindow? _treeWindow;
    private MarkdownWindow? _markdownWindow;
    private PlacementEditorWindow? _placementEditor;
    private ComposeWindow? _composeWindow;
    private FriendsWindow? _friendsWindow;
    private DebugSocialWindow? _debugSocialWindow;
    // Open sticky notes, keyed so a second request for the same note focuses the existing one rather than
    // stacking a duplicate: "__scratch__" for the global pad, the sessionId for a session's row note. They
    // are non-modal and owned by the overlay (see StickyNoteWindow); closed together in CloseAuxWindows.
    private readonly Dictionary<string, StickyNoteWindow> _noteWindows = new();
    private const string ScratchNoteKey = "__scratch__";
    // The searchable project-note picker (right-click the note button). A single reused instance, owned by
    // the overlay like the sticky notes; torn down in CloseAuxWindows.
    private ProjectNotePickerWindow? _projectPicker;
    // The user's to-do list: a single shared store, the reused editor window, and the poller that feeds the
    // overlay strip + fires due reminders. All three share the one TodoStore instance so an edit in the
    // window is seen by the poller (and vice versa) without reloading from disk.
    private TodoStore? _todoStore;
    private TodoWindow? _todoWindow;
    private Services.TodoMonitorHost? _todoHost;
    // GitHub alerts: the poller behind the overlay's one-line GitHub strip, and the reused list window it opens.
    private Services.GitHubAlertsMonitorHost? _gitHubHost;
    private Services.FeedsMonitorHost? _feedsHost;
    private readonly Services.FeedIconCache _feedIcons = new();
    private FeedStoryWindow? _feedStoryWindow;
    private GitHubAlertsWindow? _gitHubWindow;
    private AppSettings? _appSettings;
    // The effective settings: _appSettings with the "playful" features masked off while Quiet mode is active
    // (see Perch.Data.QuietMode). Behavioral reads use Effective; editing/persistence uses _appSettings.
    // Recomputed by ApplyEffectiveSettings on a settings change, a Quiet-mode toggle, and at window expiry.
    private AppSettings? _effectiveSettings;
    private DispatcherTimer? _quietTimer;
    private IClassicDesktopStyleApplicationLifetime? _desktop;

    // Debug-only replay transport, present only under `perch replay <recording>`. It advances the scrub
    // position, projects the sandbox, and reconciles the monitor. Null in a normal launch.
    private Services.Replay.ReplayController? _replayController;
    private ReplayControllerWindow? _replayWindow;

    // Notifications: the notifier (real Windows Action Center toasts, or the owner-drawn fallback off
    // Windows) + the toolkit-neutral dispatcher over it, plus the session-lock seam the dispatcher reads
    // for the AFK-lock external override.
    private INotifier? _notifier;
    private NotificationService? _notifications;
    private ISessionLock? _sessionLock;
    // The usage, status and social polls wait out a locked desktop through this, catching up on unlock.
    private LockWatch? _lockWatch;

    // Achievement badges: evaluates lifetime trophies against an all-time scan and toasts newly-unlocked
    // ones (once). The all-time scan is the slowest stats path, so checks are throttled — one at startup,
    // then at most one per AchievementCheckInterval when a session finishes.
    private AchievementService? _achievements;
    private DateTime _lastAchievementCheck = DateTime.MinValue;
    private bool _achievementCheckInFlight;
    private static readonly TimeSpan AchievementCheckInterval = TimeSpan.FromMinutes(3);
    // AchievementMoments waiting to reach the store. They're handed to the next check's background task, so the
    // store stays owned by that single-flighted task; a moment arriving mid-check queues one more check.
    private readonly HashSet<string> _pendingMoments = new(StringComparer.Ordinal);
    private bool _achievementRecheck;
    // Above this many new unlocks in one check (a first run, a store migration, a long-away return), we
    // collapse to a single "you've earned N achievements" toast instead of stacking that many.
    private const int AchievementToastMax = 3;

    // The in-app updater (startup + hourly GitHub check, and the user-initiated apply). Its
    // AvailabilityChanged event lights up the tray item, the overlay badge and any open Settings window.
    private UpdateService? _updateService;
    private NativeMenuItem? _updateItem;

    // Auto-close after the last session ends (only for an --autostarted tray with the setting on). The
    // overlay shows a depleting bar for this grace period; if still no sessions when it elapses, exit.
    private const int AutoCloseGraceMs = 20_000;
    private DispatcherTimer? _autoCloseTimer;

    private bool _seenSession;
    private int _lastSessionCount;
    private IReadOnlyList<ClaudeSession> _lastSessions = [];

    // Global keyboard shortcuts. Each configured binding gets its own IGlobalHotkey instance (a Windows
    // instance owns a fixed hotkey id + message-loop thread), rebuilt whenever the Hotkeys settings page
    // edits them. _lastCycledSessionId tracks the "jump to next session" round-robin; _switcher is the
    // single reused keyboard session-switcher popup.
    private readonly List<IGlobalHotkey> _hotkeys = new();
    private string? _lastCycledSessionId;
    private SessionSwitcherWindow? _switcher;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown; // tray app — outlives its windows
            // Avalonia raises ShutdownRequested on WM_QUERYENDSESSION (an OS shutdown/logoff) but not on our own
            // desktop.Shutdown(), which is forced and goes straight to Exit (docs/session-recovery-plan.md, R0). So
            // ShutdownRequested is only the OS-shutdown signal, and the teardown lives on Exit, which fires on both
            // paths. (It used to hang on ShutdownRequested, so a normal Exit skipped it.) The log lines carry the
            // timestamps for the owed live restart check.
            desktop.ShutdownRequested += (_, _) =>
            {
                LaunchLog.Write("shutdown requested (OS shutdown/logoff)");
                StampLedgerShutdown();
            };
            desktop.Exit += (_, _) =>
            {
                LaunchLog.Write("lifetime exit");
                // End Perch's own sessions cleanly on every exit, not just an update: closing stdin lets each claude
                // write its exit flush and run SessionEnd hooks (the user's too). They stay held in the ledger, so
                // they come back dormant next start (D9). Their exit finishes in the background after ours.
                foreach (var s in _perchSessions.ToArray()) s.End();
                StampLedgerExit();
                _replayController?.Dispose();
                _replayWindow?.Close();
                _monitorHost?.Dispose();
                _usageHost?.Dispose();
                _signInHost?.Dispose();
                _credentialWatch?.Dispose();
                _metricsHost?.Dispose();
                _sensorHost?.Dispose();
                _statusHost?.Dispose();
                _mediaHost?.Dispose();
                _micHost?.Dispose();
                _feedHost?.Dispose();
                _hypertreeHost?.Dispose();
                _sprigHost?.Dispose();
                _remembarHost?.Dispose();
                _daemonHost?.Dispose();
                _todoHost?.Dispose();
                _gitHubHost?.Dispose();
                _feedsHost?.Dispose();
                _controlServer?.Dispose();
                foreach (var hk in _hotkeys) hk.Dispose();
                _lockWatch?.Dispose();
                _sessionLock?.Dispose();
                _overlay?.Canvas.ReleaseDocked();   // already done on the overlay's Closing; harmless twice
                _overlay?.Canvas.DisposeDense();
                Services.Replay.ReplayBootstrap.Cleanup(); // delete the disposable replay sandbox
            };

            SetUpTray(desktop);

            // Live overlay + the data pipelines that feed it. Every host delivers on the UI thread, so
            // feeding the owner-drawn canvas from their callbacks is UI-thread-safe.
            _overlay = new LiveOverlayWindow();
            // Give the reserved screen edge back while the overlay's window still exists: the lifetime closes every
            // window before Exit runs, and the AppBar is removed by window handle.
            _overlay.Closing += (_, _) => _overlay.Canvas.ReleaseDocked();
            // Under `perch replay`, brand the overlay light-blue "Perch - Replay" (set before first paint)
            // so it's unmistakably a recording and not live sessions.
            _overlay.Canvas.ReplayMode = Services.Replay.ReplaySession.IsActive;
            var settings = AppSettings.Load();
            _appSettings = settings;
            StartSessionLedger();
            if (settings.RoostClosedPanes is { Count: > 0 } closedPanes) _roostRoster.SeedClosed(closedPanes);
            // Closing / reopening a pane, and the roster pruning one whose session ended, all move the saved set.
            _roostRoster.ClosedChanged += () =>
            {
                if (_appSettings is not { } s) return;
                var closed = _roostRoster.PersistedClosed;
                s.RoostClosedPanes = closed.Count > 0 ? closed.ToList() : null;
                s.Save();
            };
            _roostTabs.Seed(settings.RoostTabs);
            // A drag or a tab switch moves the saved tabs; coalesce a burst of them into one write.
            _roostTabsSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _roostTabsSave.Tick += (_, _) => FlushRoostTabs();
            _roostTabs.Changed += () => { _roostTabsSave.Stop(); _roostTabsSave.Start(); };
            // Saved painter layouts change only on an explicit save / rename / delete, so they're written at once.
            _roostLayouts.Seed(settings.RoostSavedLayouts);
            _roostLayouts.Changed += () =>
            {
                if (_appSettings is not { } s) return;
                s.RoostSavedLayouts = _roostLayouts.ToState();
                s.Save();
            };

            // Seed the user-defined initial placements before the window is shown (OnOpened applies the
            // floating one; the dense one is used on first dense entry). Null on either keeps the default.
            _overlay.Canvas.SetInitialPlacements(settings.FloatingPlacement, settings.DensePlacement, settings.DockedPlacement);
            // Seed the user's chosen overlay widths (set in the placement editor; drag a live grip to adjust for
            // the session). Null keeps the default width for that presentation.
            _overlay.Canvas.SetFloatingWidth(settings.FloatingWidthDip);
            _overlay.Canvas.SetDockedWidth(settings.DockedWidthDip);

            // Desktop basketball: keep the hoop tied to the panel edge through drags, dock/mode changes and
            // the constant SizeToContent height changes. No-ops while the toy is off. Docked geometry gets
            // its own explicit signal (collapse/expand writes can be swallowed mid-layout and re-applied
            // from a posted callback, so the plain window events see stale bounds); it's re-posted so the
            // handler reads the settled Bounds, not the mid-flight ones.
            _overlay.PositionChanged += (_, _) => UpdateBasketballAnchor();
            _overlay.Resized += (_, _) => UpdateBasketballAnchor();
            _overlay.Canvas.DockedGeometryChanged += () =>
                Dispatcher.UIThread.Post(UpdateBasketballAnchor, DispatcherPriority.Background);

            // Register the curated palettes harvested from the ArcticGizmo package as built-in-like presets,
            // so a saved ActiveThemeId that names one (e.g. "nord-dark") resolves below.
            Perch.Theming.ThemeCatalog.RegisterImported(Theming.PaletteImport.All());

            // Colour theme first, before anything paints, so the overlay's first frame is already themed.
            // Via ThemeService so the Fluent variant is flipped for a light theme from the very first frame.
            ThemeService.Apply(Perch.Theming.ThemeCatalog.Resolve(settings.ActiveThemeId, settings.CustomThemes), desktop);

            // First launch after an update: grab the changelog entries newer than the version that last
            // ran here, then stamp the current version so they're only ever shown once. A null last-seen is
            // a fresh install (or the first run of this feature) — seed it silently, nothing to show.
            _pendingChangelog = ResolvePendingChangelog(settings);
            if (settings.LastSeenVersion != AppInfo.Version)
            {
                settings.LastSeenVersion = AppInfo.Version;
                settings.Save();
            }
            _sessionLock = PlatformServices.CreateSessionLock();
            _lockWatch = new LockWatch(_sessionLock);
            _usageHost = new UsageMonitorHost(_overlay.Canvas.UpdateUsage, PlatformServices.ClaudeCredentials, _lockWatch);
            // The opt-in sign-in refresher (started from ApplyDisplaySettings per AutoRefreshSignIn). A renewal or a
            // recovered login re-polls usage so the strip leaves its stale/expired state without waiting 5 minutes.
            _signInHost = new SignInRefreshHost(PlatformServices.ClaudeCredentials);
            _signInHost.Changed += map =>
            {
                _overlay?.Canvas.SetLoginRequired(map);
                SyncCredentialWatch();
            };
            _signInHost.ActivityChanged += map => _overlay?.Canvas.SetSignInActivity(map);
            _signInHost.LoginLost += OnLoginLost;
            _signInHost.Refreshed += () => { if (_appSettings?.ShowUsage == true) _ = _usageHost?.RefreshAsync(); };
            _overlay.Canvas.LoginRequested += OpenLoginTerminal;
            // While an account needs a login, its credentials file is watched so the button clears as soon as any login
            // lands, not on the next pass/poll. Which accounts need one changes with the refresher and with each usage poll.
            _credentialWatch = new CredentialWatchHost();
            _credentialWatch.Changed += OnCredentialsChanged;
            _usageHost.Updated += _ => SyncCredentialWatch();
            _metricsHost = new MetricsMonitorHost(PlatformServices.SystemMetrics,
                _overlay.Canvas.UpdateSystemMetrics, _overlay.Canvas.UpdateSessionMetrics);
            // Temperatures → the strip's chip. Samples only while a consumer wants it (SyncSensorDemand).
            _sensorHost = new SensorMonitorHost(PlatformServices.SensorReader);
            _sensorHost.Updated += _overlay.Canvas.UpdateSensors;
            _sensorHost.Updated += OnSensorsForAchievements;
            // Public Claude service status → the overlay's outage footer (only shown when there's an issue).
            _statusHost = new StatusMonitorHost(_overlay.Canvas.UpdateStatus, settings.ServiceStatusIntervalMinutes, _lockWatch);
            // System media session → the overlay's now-playing strip (opt-in; started below when enabled).
            _mediaHost = new MediaMonitorHost(PlatformServices.CreateMediaController(), _overlay.Canvas.UpdateMedia);
            // Who holds the microphone → the overlay's mic strip (opt-in; started below).
            _micHost = new MicMonitorHost(
                PlatformServices.CreateMicrophoneMonitor(), _overlay.Canvas.UpdateMic);
            // Social feed backend (GitHub sign-in + friends/posts). Constructed always (cheap — no network
            // until you sign in); the overlay's sign-in strip only appears when SocialEnabled is on and you're
            // signed out. Push auth-state changes to the overlay, and restore any saved session in the
            // background (a no-op when unconfigured or signed out).
            _social = new SupabaseSocialClient(SupabaseConfig.Resolve(),
                PlatformServices.SecretStore, PlatformServices.UrlOpener);
            _feedHost = new SocialFeedMonitorHost(_social,
                snap => { _overlay?.Canvas.UpdateRoster(snap); CheckDnd(); },   // re-check DND on each roster tick
                OnFriendPosted,
                OnReactionToMyPost,
                (games, requests) => _overlay?.Canvas.SetGames(games, requests, _social?.Current.Me?.Id ?? Guid.Empty),
                OnGameInvited,
                (games, requests) => _overlay?.Canvas.SetDrawGames(games, requests, _social?.Current.Me?.Id ?? Guid.Empty),
                OnDrawInvited,
                _lockWatch);
            _overlay.Canvas.SetSocialRegionExpanded(settings.SocialRegionExpanded);
            _social.AuthChanged += st => Dispatcher.UIThread.Post(() =>
            {
                _overlay?.Canvas.SetSocialAccount(st.SignedIn, st.Me is not null);
                OnSocialFaultChanged(st.Fault);
                _feedHost?.SetActive(Effective.SocialEnabled && st.SignedIn);   // poll the feed while signed in (paused in Quiet mode)
                SetInboxActive(Effective.SocialEnabled && st is { SignedIn: true, Me: not null });
                if (!st.SignedIn) { _reactionBubbles?.Close(); _reactionBubbles = null; }
            });
            _ = _social.TryRestoreAsync();
            // Hypertree's published status file → the overlay's Hypertree strip (opt-in; started below).
            _hypertreeHost = new HypertreeMonitorHost(_overlay.Canvas.SetHypertree);
            // Sprig's `watch --json` stream → the overlay's Sprig section (opt-in; started in ApplyDisplaySettings).
            _sprigHost = new SprigMonitorHost();
            _sprigHost.Changed += OnSprigChanged;
            _overlay.Canvas.SetSprigExpanded(settings.SprigSectionExpanded);
            // Remembar's control pipe (`watch`) → the overlay's Remembar strip (opt-in; started in ApplyDisplaySettings).
            // A dev Perch talks to a dev Remembar. The strip's buttons go back over the same pipe.
            var remembarHost = _remembarHost = new RemembarMonitorHost();
            remembarHost.Changed += () => _overlay?.Canvas.SetRemembar(remembarHost.Status, remembarHost.Feed);
            _overlay.Canvas.RemembarOpenRequested += () => remembarHost.Send(Perch.Data.Remembar.RemembarPipe.Open);
            _overlay.Canvas.RemembarQuickAddRequested += () => remembarHost.Send(Perch.Data.Remembar.RemembarPipe.QuickAdd);
            _overlay.Canvas.RemembarNoteRequested += () => remembarHost.Send(Perch.Data.Remembar.RemembarPipe.NewNote);
            // The Claude Code background daemon's worker roster → the overlay's "daemon" section. These
            // headless sessions have no window to focus, so they get their own rows with an options menu.
            // The full-list window (opened from the strip's overflow line) follows the roster live too.
            _daemonHost = new DaemonMonitorHost(workers =>
            {
                _lastDaemonWorkers = workers;
                _overlay!.Canvas.SetDaemonWorkers(workers);
                _daemonListWindow?.SetWorkers(workers);
            });

            // Each scan feeds both the canvas and the metrics sampler (which pids to measure). Under
            // replay the projector doubles as the process-probe so recorded (dead) pids read as alive.
            _monitorHost = new SessionMonitorHost(sessions =>
            {
                _lastSessions = sessions;
                var roster = WithDormantRows(sessions);   // + Perch sessions that aren't running
                _overlay!.Canvas.Update(roster);
                RefreshSessionActivity(sessions);   // mirror each session's live sub-agents into its own window
                _metricsHost!.SetSessionPids(sessions.Select(s => s.Pid));
                _resourceWindow?.SetSessions(sessions);
                if (_historyWindow is { } h) h.SetActiveSessions(sessions);
                _treeWindow?.SetSessions(sessions);   // which session is working in which worktree
                _roostScanned = true;
                UpdateRoost(sessions);
                RefreshOriginIcons(sessions);
                RefreshComposerActions();   // grow/drop each session window's artifact + markdown glyphs
                UpdateUsageDirs(sessions);  // one usage bar-set per org currently in use (+ the default)
                MaybeHandleAutoClose(sessions.Count);
                FlushFirstScan();           // session requests held until the live list was known
            }, Services.Replay.ReplaySession.Current?.Projector, PlatformServices.IdeHostDetector);

            // One-shot grace timer: fires AutoCloseGraceMs after the last session ends; if still none by
            // then, an auto-started tray exits. Armed/cancelled from the scan callback above.
            _autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(AutoCloseGraceMs) };
            _autoCloseTimer.Tick += (_, _) =>
            {
                _autoCloseTimer!.Stop();
                if (_monitorHost is not null && _lastSessionCount == 0) desktop.Shutdown();
            };

            // A session finishing or blocking flashes the overlay's attention chase-border (and expands
            // it if collapsed). Both fire the desktop toast + chime + external push (gated per settings)
            // via the notification dispatcher.
            _monitorHost.NeedsAttention += OnNeedsAttention;
            _monitorHost.AwaitingInput += OnAwaitingInput;
            _monitorHost.ApiError += OnApiError;
            _monitorHost.PrFinished += OnPrFinished;
            _monitorHost.PrReviewed += OnPrReviewed;
            _monitorHost.PrApproved += OnPrApproved;
            _monitorHost.OpenHistoryRequested += OpenHistory; // the plugin's jump-to-session

            // A tray that crashed mid-session leaves {sessionId}.perch-lock behind; drop the dead ones so no
            // resume is ever refused over phantom ownership (docs/session-ui-plan.md, defence (b)).
            Task.Run(() => Perch.Data.Control.SessionLock.SweepStale());

            // `perch --resume <id>` / `perch -c` / `perch [dir]`: from a second launch (over the pipe) or from
            // this launch's own command line (stashed by Program before the tray came up).
            _controlServer = new Perch.Data.Control.ControlServer { Handle = HandleControlIntent };
            _controlServer.Start();
            // Both wait for the monitor's first scan, so a resume of a session that's already running finds it.
            if (Program.PendingSessionIntent is { } pendingIntent)
                Dispatcher.UIThread.Post(() => AfterFirstScan(() => OpenSessionIntent(pendingIntent)));

            // Row click focuses the session's terminal; the artifact glyph always pops a picker list, and
            // the chosen artifact is opened here.
            _overlay.Canvas.SessionActivated += FocusSession;
            // A not-running Perch session's row (App.DormantRows.cs).
            _overlay.Canvas.DormantEndRequested += s => EndDormant(s.SessionId);
            _overlay.Canvas.DormantTerminalRequested += s => ResumeDormantInTerminal(s.Cwd, s.SessionId);
            _overlay.Canvas.NewSessionRequested += OpenSessionWindow;   // "+ New session" row → rich session window
            _overlay.Canvas.RoostRequested += OpenRoost;                // …its split-panes button → the Roost
            _overlay.Canvas.ArtifactChosen += OpenArtifact;
            _overlay.Canvas.DaemonListRequested += OpenDaemonList;
            _overlay.Canvas.SetCompactRows(settings.CompactSessionRows);
            _overlay.Canvas.CompactRowsChanged += compact =>
            {
                if (_appSettings is { } s) { s.CompactSessionRows = compact; s.Save(); }
            };
            _overlay.Canvas.RowsOverflowed += () =>
                Dispatcher.UIThread.Post(() => RecordAchievementMoment(AchievementMoments.SessionListOverflowed));

            // Media transport buttons on the now-playing strip → the system media session.
            _overlay.Canvas.MediaPlayPauseRequested += () => _mediaHost?.Controller.TogglePlayPause();
            _overlay.Canvas.MediaNextRequested += () => _mediaHost?.Controller.Next();
            _overlay.Canvas.MediaPreviousRequested += () => _mediaHost?.Controller.Previous();

            // Mic strip: its one control is the app's name, which focuses whatever holds the microphone.
            _overlay.Canvas.MicJumpRequested += JumpToMicApp;

            // Social entry points from the overlay (strip + right-click menu) — the same actions as the
            // Settings Social page, so Social isn't Settings-only.
            _overlay.Canvas.SignInRequested += OnSocialSignInRequested;
            _overlay.Canvas.SignOutRequested += () => { _ = _social?.SignOutAsync(); };
            _overlay.Canvas.SocialManageRequested += OpenSocialSettings;
            _overlay.Canvas.PostStatusRequested += OpenCompose;
            _overlay.Canvas.FriendsRequested += OpenFriends;
            _overlay.Canvas.ReactRequested += OnReactRequested;
            // Emoji picker recents: read from and write back to the persisted AppSettings.RecentEmojis, so the
            // picker's default grid tracks what the user actually reacts with across sessions.
            _overlay.Canvas.RecentEmojisProvider = () =>
                (IReadOnlyList<string>?)_appSettings?.RecentEmojis ?? [];
            _overlay.Canvas.EmojiUsed = emoji =>
            {
                if (_appSettings is { } s) { s.RecordRecentEmoji(emoji); s.Save(); }
            };
            _overlay.Canvas.GameOpenRequested += OpenOnlineGameFromOverlay;   // a game icon in the friends region
            _overlay.Canvas.GameRequestResponded += OnGameRequestResponded;   // accept / decline / cancel an invite
            _overlay.Canvas.DrawGameOpenRequested += OpenDrawGame;            // a Draw game icon in the friends region
            _overlay.Canvas.DrawGameRequestResponded += OnDrawRequestResponded;
            _overlay.Canvas.SocialRegionExpandChanged += expanded =>
            {
                if (_appSettings is { } s) { s.SocialRegionExpanded = expanded; s.Save(); }
            };

            // Right-click context menu. The strip toggles persist and apply live; Exit shuts the app
            // down. History / QR / external-notify are Phase-5 concerns — their triggers are wired here so
            // the menu is complete, with best-effort/stub handlers until those windows land.
            _overlay.Canvas.ExitRequested += RequestExit;
            _overlay.Canvas.SetPlacementsRequested += OpenPlacementEditor;
            _overlay.Canvas.OverlayModeToggleRequested += ToggleOverlayMode;
            _overlay.Canvas.QuietModeRequested += OnQuietModeRequested;
            _overlay.Canvas.SystemMetricsToggleRequested += SetSystemMetricsEnabled;
            _overlay.Canvas.ResourceAnalysisRequested += OpenResourceMonitor;
            _overlay.Canvas.TemperatureChipSensorChosen += OnTemperatureChipSensorChosen;
            _overlay.Canvas.SystemMetricsTimelineChanged += OnSystemMetricsTimelineChanged;
            _overlay.Canvas.SensorHiddenChanged += OnSensorHiddenChanged;
            _overlay.Canvas.UsageToggleRequested += SetUsageEnabled;
            // Per-account usage collapse: clicking an account collapses its bars to a chip (or expands a chip).
            // Seeded from the persisted overrides; each toggle is written back (not a Settings-window control).
            _overlay.Canvas.SetUsageCollapsedAccounts(settings.UsageAccountCollapsed);
            _overlay.Canvas.UsageAccountCollapseChanged += (key, collapsed) =>
            {
                if (_appSettings is { } s) { s.UsageAccountCollapsed[key] = collapsed; s.Save(); }
            };
            _overlay.Canvas.HistoryRequested += OpenHistory;
            _overlay.Canvas.QrRequested += ShowQrCode;
            _overlay.Canvas.ExternalNotifyToggleRequested += OnToggleExternalNotify;
            _overlay.Canvas.WorktreePinRequested += (s, worktree) => _monitorHost?.SetWorktreePin(s.SessionId, s.Cwd, worktree);
            _overlay.Canvas.ReadStateRequested += (pid, unread) =>
            {
                if (unread) _monitorHost?.MarkUnread(pid);
                else _monitorHost?.Acknowledge(pid);
            };
            _overlay.Canvas.NoteEditRequested += OnEditNote;
            _overlay.Canvas.MarkdownRequested += OnOpenMarkdown;
            _overlay.Canvas.ViewTreeRequested += OnViewTree;
            // "Open in GitKraken" — only offered when GitKraken's CLI is on PATH (detected once). The launch
            // + window-focus runs off-thread through the platform activator (see GitKrakenLauncher).
            _gitKrakenLauncher = new GitKrakenLauncher(PlatformServices.WindowActivator);
            // The probe stats every PATH entry × PATHEXT, which can stall on an offline network drive.
            Task.Run(() => GitKrakenLauncher.CliPath.Value is not null).ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully && t.Result)
                    Dispatcher.UIThread.Post(() => _overlay?.Canvas.SetGitKrakenAvailable(true));
            }, TaskScheduler.Default);
            _overlay.Canvas.OpenInGitKrakenRequested += s => _gitKrakenLauncher.Open(s.Cwd);
#if DEBUG
            // DEBUG-only: the PR glyph's right-click test items drive the real PR alert path (toast/chime/push
            // + banner) with the PR state/reviews synthesised, so any of them can be previewed without a real
            // merge/review. The overlay banner is forced (bypassing its setting) so both surfaces always show.
            _overlay.Canvas.DebugTestPrEventRequested += (s, kind) => FirePrEvent(s, kind, forceBanner: true);
#endif
            _overlay.Canvas.NoteClearRequested += cwd => _monitorHost?.SetProjectNote(cwd, null);
            _overlay.Canvas.TerminateRequested += OnTerminateSession;
            _overlay.Canvas.ElevateToPerchRequested += OnElevateToPerch;   // PoC: take over a session (M4)
            _overlay.Canvas.ScratchPadRequested += OnOpenScratchPad;
            _overlay.Canvas.ProjectNotesRequested += OnOpenProjectNotePicker;

            // Quick-links strip: launch/focus goes through the platform seams; icons resolve off-thread.
            _quickLinkLauncher = new QuickLinkLauncher(PlatformServices.WindowActivator, PlatformServices.AppIconProvider,
                PlatformServices.FileRevealer, PlatformServices.UrlOpener);
            _overlay.Canvas.QuickLinkActivated += OnQuickLinkActivated;

            // Hypertree strip: a click asks Hypertree's tray (via its CLI) to open its map.
            _overlay.Canvas.HypertreeMapRequested += OnHypertreeMapRequested;

            // Sprig section: a line opens sprig on the workspace, its menu runs sprig's CLI, the chevron persists.
            _overlay.Canvas.SprigOpenRequested += OnSprigOpenRequested;
            _overlay.Canvas.SprigActionRequested += OnSprigActionRequested;
            _overlay.Canvas.SprigExpandChanged += expanded =>
            {
                if (_appSettings is { } s) { s.SprigSectionExpanded = expanded; s.Save(); }
            };

            // Notifications: real Windows Action Center toasts (owner-drawn fallback off Windows); the
            // dispatcher gates toast/chime/external per settings. A toast click focuses that terminal and
            // acknowledges it.
            Func<Screen?> toastScreen =
                () => _overlay is null ? null : _overlay.Screens.ScreenFromWindow(_overlay) ?? _overlay.Screens.Primary;
#if WINDOWS
            // The UWP Action Center notifier only exists in the Windows head; off Windows it isn't compiled.
            _notifier = OperatingSystem.IsWindows()
                ? new Notifications.WindowsToastNotifier()
                : new Notifications.AvaloniaToastNotifier(toastScreen);
#else
            _notifier = new Notifications.AvaloniaToastNotifier(toastScreen);
#endif
            _notifier.SessionActivated += OnToastActivated;
            _notifier.ActionActivated += OnToastAction;
            _notifications = new NotificationService(_notifier, settings, _sessionLock, PlatformServices.AudioCue);
            _achievements = new AchievementService(AchievementStore.Load());

            // The user's to-do list: the shared store, the poller that keeps the overlay "To do" strip current
            // and fires due reminders. Started/stopped from ApplyDisplaySettings per the ShowTodos / reminders
            // settings. Clicking the strip opens the Todos window.
            _todoStore = TodoStore.Load();
            _todoHost = new Services.TodoMonitorHost(
                _todoStore, (lines, total, overdue) => _overlay!.Canvas.SetTopTodos(lines, total, overdue), _notifications, settings);
            _overlay.Canvas.TodosRequested += OpenTodos;
            // GitHub alerts: the poller feeding the overlay's GitHub strip (started/stopped from
            // ApplyDisplaySettings per ShowGitHubAlerts); clicking the strip opens the list window.
            _gitHubHost = new Services.GitHubAlertsMonitorHost(GitHubAlertsSeenStore.Load(), GitHubAlertsDismissStore.Load(),
                strip => _overlay!.Canvas.SetGitHubStrip(strip), _sessionLock);
            _gitHubHost.SeedOptions(new GhListOptions(
                settings.GitHubDashboardGroupBy, settings.GitHubDashboardSortBy, settings.GitHubDashboardMaxAgeDays));
            _gitHubHost.OptionsChanged += o =>
            {
                if (_appSettings is not { } s) return;
                s.GitHubDashboardGroupBy = o.GroupBy;
                s.GitHubDashboardSortBy = o.SortBy;
                s.GitHubDashboardMaxAgeDays = o.MaxAgeDays;
                s.Save();
            };
            _overlay.Canvas.GitHubAlertsRequested += OpenGitHubAlerts;
            // Feeds: the engine behind the overlay's story-heads row (started/stopped from ApplyDisplaySettings per
            // ShowFeeds). Nothing is fetched while it's off. See docs/feeds-plan.md.
            _feedsHost = new Services.FeedsMonitorHost(
                new Perch.Feeds.FeedsService(Perch.Feeds.FeedStore.Default(), new Perch.Feeds.FeedFetcher()), _sessionLock);
            _feedsHost.Changed += () => { PushFeedsRow(); _settings?.RefreshFeedStatus(); };
            _feedsHost.Arrived += OnFeedsArrived;
            _feedIcons.Loaded += () => { PushFeedsRow(); _feedStoryWindow?.RefreshIcons(); };
            _overlay.Canvas.FeedStoryRequested += OpenFeedStory;
            _overlay.Canvas.FeedAddRequested += () => OpenSettings("feeds");
            _overlay.Canvas.FeedSettingsRequested += () => OpenSettings("feeds");
            _overlay.Canvas.FeedEditRequested += _ => OpenSettings("feeds");
            _overlay.Canvas.FeedRefreshRequested += id => _feedsHost?.RefreshNow(id);
            _overlay.Canvas.FeedMarkAllReadRequested += id => _feedsHost?.MarkAllRead(id);
            _overlay.Canvas.FeedOpenSiteRequested += id =>
            {
                if (_feedsHost?.Head(id)?.SiteUrl is { } site) PlatformServices.UrlOpener.Open(site);
            };
            // The Recent button's flyout (session recovery; lines from App.RoostDormant.cs's Recent build).
            // Both bring forward a session that's running by now, rather than resuming it a second time.
            _overlay.Canvas.RecentResumeRequested += (id, cwd) => OpenOrFocus(id, cwd, SessionOpenTarget.Window);
            _overlay.Canvas.RecentTerminalRequested += (id, cwd) => OpenOrFocus(id, cwd, SessionOpenTarget.Terminal);
            _overlay.Canvas.RecentDismissRequested += DismissRecent;
            _overlay.Canvas.RecentMoreRequested += OpenSessionWindow;

            // In-app updater: reflect availability on the tray item, the overlay badge and any open
            // Settings window. The overlay's badge click and the tray/Settings actions all route here.
            _updateService = new UpdateService(settings, _notifications);
            _updateService.AvailabilityChanged += OnUpdateAvailabilityChanged;
            _updateService.ProgressChanged += OnUpdateProgressChanged;
            _overlay.Canvas.UpdateRequested += () => StartUpdate();
            _overlay.Canvas.DndToggleRequested += OnDndToggleRequested;
            // Secret: press and hold the brand mark (~700ms) to open the little arcade chooser (Invaders /
            // Crossing / Wordle). Once discovered, ArcadeUnlocked flips on and is persisted so the header's
            // right-click menu can offer a quick shortcut thereafter.
            _overlay.Canvas.ArcadeUnlocked = settings.ArcadeUnlocked;
            _overlay.Canvas.EasterEggTriggered += OpenArcade;
            _overlay.Canvas.ArcadeUnlockChanged += () =>
            {
                if (_appSettings is { } s && !s.ArcadeUnlocked) { s.ArcadeUnlocked = true; s.Save(); }
            };
            // Clicking the "update available" toast starts the update, same as the update button.
            _notifier.UpdateActivated += () => StartUpdate();

            // Drive every overlay display gate + the monitor's data-layer toggles from persisted settings
            // (the Phase-3 Settings UI will edit these; this reads whatever's on disk, defaults included).
            // Goes through the Quiet-mode resolver so a quiet window restored from disk applies at startup.
            ApplyEffectiveSettings();

            _overlay.Opened += LogStartupTime;
            _overlay.Show();

            // If the persisted mode is Docked, reserve the edge column now the window (and its handle) exist.
            // Floating is the default, so an older settings file just keeps floating. A settings file carrying
            // Docked from a Windows machine stays floating here when the platform can't reserve an edge — the
            // value is left on disk untouched so it still applies when the same profile is read on Windows.
            if (settings.OverlayMode == OverlayPresentationMode.Docked && DockedModeAvailable)
                _overlay.Canvas.SetOverlayMode(OverlayPresentationMode.Docked);

            // Once the UI is up, pop the post-update "what's new" window (if this launch detected an update).
            if (_pendingChangelog is { Count: > 0 } changelog)
                Dispatcher.UIThread.Post(() => ShowChangelog(changelog), DispatcherPriority.Background);

            // First launch on a fresh install: pop the guided Quick Start once. Seeded true for upgraders by
            // MigrateFirstRun, so it never ambushes a returning user; skipped under replay (which must not
            // mutate settings). See docs/onboarding-quickstart-plan.md (M2).
            if (!Services.Replay.ReplaySession.IsActive && !settings.FirstRunComplete)
                Dispatcher.UIThread.Post(ShowOnboarding, DispatcherPriority.Background);

            _metricsHost.Configure(system: settings.ShowSystemMetrics, perSession: settings.ShowSessionMetrics, subprocess: settings.IncludeSubprocessMetrics);
            _monitorHost.Start(); // initial scan, on the monitor's worker — its result (which also sets the pids) is posted back

            // Replay: hand the monitor over to the transport, which advances the scrub position, projects
            // the sandbox, and forces a rescan. The controller window binds play/pause/scrub/markers to
            // this engine. It starts paused at the beginning — the user hits Play (or scrubs) when ready.
            if (Services.Replay.ReplaySession.Current is { } replay)
            {
                _replayController = new Services.Replay.ReplayController(
                    replay.Projector, replay.SceneDurationMs, () => _monitorHost!.Reconcile());
                _replayWindow = new ReplayControllerWindow(
                    _replayController, Perch.Data.Replay.MarkerExtractor.Extract(replay.Recording));
                _replayWindow.Show();
            }
            // Background all-time scan → celebrate anything unlocked while away. On a genuinely fresh install
            // (the Quick Start is about to show) record silently instead, so pre-existing history doesn't bury
            // the wizard in cards.
            CheckAchievements(force: true, present: settings.FirstRunComplete);
            // Re-evaluate which orgs the usage strip polls when the config-dir set changes (the primary can
            // change, dirs can be declared/discovered). The event fires off-thread, so marshal to the UI thread.
            ClaudeConfigSet.Changed += () =>
                Dispatcher.UIThread.Post(() => UpdateUsageDirs(_lastSessions ?? []));
            UpdateUsageDirs(_lastSessions ?? []);       // seed with whatever's already live (else just the primary)
            if (settings.ShowUsage) _usageHost.Start(); // initial usage fetch (polls every 5 min thereafter)
            if (settings.ShowServiceStatus) _statusHost.Start(); // initial fetch (polls every 2 min thereafter)
            if (settings.ShowMediaController) _mediaHost.Start(); // begin listening to the system media session
            SyncMicMonitor();                                     // watch the mic if either strip needs it
            if (settings.HypertreeEnabled) _hypertreeHost.Start(); // begin polling Hypertree's status file
            // Begin watching the daemon roster (a no-op until the directory exists); off with the setting.
            if (settings.ShowDaemonProcesses) _daemonHost.Start();
            ReloadQuickLinks(settings);

            // Global hotkeys: dense-toggle, jump-to-next-session, and the keyboard switcher — each read
            // from settings and (re)registered together. Callbacks fire on a hotkey's own thread, so each
            // hops to the UI thread.
            RegisterHotkeys();

            // Re-dock the dense strip when monitors are added/removed (the controller self-heals to primary).
            if (_overlay.Screens is { } screens)
                screens.Changed += (_, _) => _overlay?.Canvas.OnScreensChanged();

            // Live-only startup work — skipped entirely under replay, which must never mutate the real
            // ~/.claude/settings.json, install hooks, register PATH, or nag about updates while it drives
            // a disposable sandbox.
            if (!Services.Replay.ReplaySession.IsActive)
            {
                // Startup + hourly update check (restores a persisted "update available" state first).
                _updateService.Start();

                // Drop imported quick-link icons no link uses any more (left behind by a crash between storing an
                // icon and saving settings). Only after a clean load, since a salvaged file may be missing links.
                if (settings.LoadedCleanly)
                {
                    var referenced = (settings.QuickLinks ?? []).Select(l => l.CustomIcon).ToList();
                    System.Threading.Tasks.Task.Run(() => QuickLinkIcons.Sweep(referenced, QuickLinkIcons.DefaultDirectory));
                }

                // Self-managed hooks: on every launch, copy perch-hook to a stable per-user path and
                // reconcile our managed block in ~/.claude/settings.json (idempotent; self-corrects after
                // an update changes the versioned install dir), then migrate any user still on the retired
                // marketplace plugin so events aren't delivered twice. All off the UI thread, best-effort.
                System.Threading.Tasks.Task.Run(async () =>
                {
                    // macOS has no Velopack install callback (the .app is drag-installed), so keep the
                    // `perch` PATH symlink in sync here instead — but only for a real installed bundle, never a
                    // dev `dotnet run` (which would point ~/.local/bin/perch at a throwaway build dir). On
                    // Windows the equivalent runs from Velopack's install/update fast callbacks (see Program).
                    if (!OperatingSystem.IsWindows() && IsInsideAppBundle())
                        PlatformServices.PathInstaller.Register();

                    // Re-assert the login registration against the setting: registering again refreshes a
                    // path an update (or a move) left stale, and a stray registration is cleared if the
                    // mode is no longer "on login" — e.g. the settings file was edited while Perch was shut.
                    SyncLoginItem(settings.StartMode);

                    // Config dirs are explicit-only now: a settings file from before that declares, once, the
                    // dirs the old auto-discovery showed, so an update drops nothing. Not while pinned — the
                    // scan is off there, and migrating an empty scan would drop them.
                    if (!settings.ConfigDirsExplicit && !ClaudeConfigSet.IsPinned
                        && ConfigDirMigration.Apply(settings, ClaudeConfigSet.Suggestions(asOldDiscovery: true)))
                        settings.Save();

                    // Feed the user-declared config dirs into the set (Layer 1) before wiring hooks, so
                    // declared dirs become hook-install targets this launch.
                    ClaudeConfigSet.ConfigureFromSettings(
                        () => settings.DeclaredConfigDirs ?? (IReadOnlyList<string>)Array.Empty<string>(),
                        () => settings.ConfigDirLabels ?? (IReadOnlyList<ConfigDirLabel>)Array.Empty<ConfigDirLabel>());

                    // Which dirs the user turned hooks off for (read live on every reconcile).
                    HookInstaller.DisabledRealRootsProvider =
                        () => settings.HooksDisabledDirs ?? (IReadOnlyList<string>)Array.Empty<string>();

                    HookInstaller.Install();
                    await MigrateOffPlugin();
                });
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Brings the OS login registration in line with <paramref name="mode"/> — registered only
    /// while the mode is <see cref="StartMode.OnLogin"/>. Called at startup and whenever the Getting
    /// started page changes the mode. Best-effort: the registration is a convenience, never load-bearing.</summary>
    internal static void SyncLoginItem(StartMode mode)
    {
        try
        {
            // Only a real install registers (review fixes CP16). A portable copy or a dev build would otherwise
            // point the login entry at wherever it happened to be run from — a Downloads folder, a build output —
            // and take the entry over from the installed Perch. Such a copy leaves an existing entry alone rather
            // than removing it: settings are shared with the install, whose entry it is.
            if (mode == StartMode.OnLogin)
            {
                if (InstallChannel.Kind == InstallChannelKind.Setup) PlatformServices.LoginItem.Register();
            }
            else if (PlatformServices.LoginItem.IsRegistered()) PlatformServices.LoginItem.Unregister();
        }
        catch { /* best-effort */ }
    }

    // True when this process is running from inside a macOS .app bundle (…/Perch.app/Contents/MacOS/perch),
    // i.e. an installed build rather than a `dotnet run` from the repo. Gates the mac PATH-symlink install
    // so a dev run never clobbers an installed Perch's ~/.local/bin/perch link with a build-output path.
    private static bool IsInsideAppBundle() =>
        Environment.ProcessPath?.Contains("/Contents/MacOS/", StringComparison.Ordinal) == true;

    // One-time-ish migration off the retired marketplace plugin. Only acts when the plugin/marketplace
    // is still registered (a fast settings.json read), so it's a no-op for fresh installs and on every
    // launch after the first successful migration. Best-effort — any failure is swallowed.
    private static async System.Threading.Tasks.Task MigrateOffPlugin()
    {
        try
        {
            var (marketplace, plugin) = PluginManager.ReadInstalledState();
            if (!marketplace && !plugin) return;
            await new PluginManager().RemoveAsync();
        }
        catch { /* best-effort */ }
    }

    // Reflects the updater's availability on every surface: the tray menu item's wording, the overlay's
    // header badge, and any open Settings window's About page. Fires on the UI thread.
    private void OnUpdateAvailabilityChanged(bool available, string? version)
    {
        if (_updateItem is not null)
            _updateItem.Header = available ? "Update available" : "Check for Updates…";
        _overlay?.Canvas.SetUpdateAvailable(available);
        _settings?.SetUpdateAvailable(available, version);
    }

    // Shows a running update on the overlay's progress strip and greys out every way of starting another: the
    // overlay badge, the Settings buttons and the tray item. Fires on the UI thread.
    private void OnUpdateProgressChanged(UpdateProgress? progress)
    {
        _overlay?.Canvas.SetUpdateProgress(progress?.Caption, progress?.Percent);
        _settings?.SetUpdateProgress(progress);
        if (_updateItem is not null) _updateItem.IsEnabled = progress is null;
    }

    // Closes the auxiliary windows once an update has downloaded and is about to apply. The overlay stays up
    // to show the "Installing" stage — ApplyUpdatesAndRestart tears everything down when it relaunches. The Perch sessions it
    // stops stay held: not-running rows now, and in the next run (App.DormantRows.cs).
    private void CloseAuxWindows()
    {
        _settings?.Close();
        _onboardingWindow?.Close();
        _historyWindow?.Close();
        _transcriptSearchWindow?.Close();
        _roostWindow?.Close();
        FlushRoostTabs();
        _treeWindow?.Close();
        _markdownWindow?.CloseWithoutPrompt();
        _placementEditor?.Close();
        _composeWindow?.Close();
        _friendsWindow?.Close();
        _debugSocialWindow?.Close();
        _statsWindow?.Close();
        _statuslineWindow?.Close();
        _daemonListWindow?.Close();
        _achievementsWindow?.Close();
        _achievementCard?.Close();
        _reactionBubbles?.Close();
        _basketball?.Close();
        _flightWindow?.Close();
        _resourceWindow?.Close();
        foreach (var w in _sessionWindows.ToArray()) w.Close();
        // An update restarts the tray: the processes must not be orphaned. Sessions stay resumable on disk.
        foreach (var s in _perchSessions.ToArray()) s.End();
        _arcadeWindow?.Close();
        _invadersWindow?.Close();
        _froggerWindow?.Close();
        _wordleWindow?.Close();
        _connect4Window?.Close();
        foreach (var w in _onlineGameWindows.Values.ToList()) w.Close();
        _drawLobbyWindow?.Close();
        foreach (var w in _drawGameWindows.Values.ToList()) w.Close();
        _nudgeBubble?.Close();
        _qrWindow?.Close();
        _changelogWindow?.Close();
        _switcher?.Close();
        _projectPicker?.Close();
        _todoWindow?.Close();
        _gitHubWindow?.Close();
        _feedStoryWindow?.Close();
        foreach (var note in _noteWindows.Values.ToList())
            note.CloseWithoutPrompt();
    }

    // Focuses the terminal hosting a clicked session (sub-agent rows already resolve to their parent) and
    // acknowledges it, so clicking a finished ("done"/NeedsAttention) session clears its badge — the
    // WinForms SessionFocused → AcknowledgeSession behaviour. Acknowledge is a no-op for a session that
    // isn't done, and rescans so the overlay refreshes.
    private void FocusSession(ClaudeSession session) => FocusSessionCore(session);

    // FocusSession, saying what came of it (the control pipe's reply). Focused when something was brought forward
    // (on the wrong tab, even); NoWindow when the session runs with nothing on screen, which the toast also says.
    private ControlAction FocusSessionCore(ClaudeSession session)
    {
        // A Perch session that isn't running: its conversation, waiting for a reply to start it.
        if (session.IsDormant)
        {
            OpenDormantRow(session);
            return ControlAction.Opened;
        }

        // A session Perch drives over stream-json lives in a SessionWindow, not a terminal — bring its window
        // forward (Activate switches to the virtual desktop it's on), or open a fresh view if the user had
        // closed it, instead of hunting for a terminal that doesn't exist.
        if (PerchSessionFor(session.SessionId) is { } owned)
        {
            ShowSessionView(owned);
            _monitorHost?.Acknowledge(session.Pid);
            return ControlAction.Focused;
        }

        var outcome = ControlAction.NoWindow;
        if (int.TryParse(session.Pid, out int pid))
        {
            if (session.IsDesktop)
            {
                if (FocusDesktopSession(session, pid)) outcome = ControlAction.Focused;
            }
            else if (session.IsBackground)
                // An autonomous / SDK-driven run has no window of its own to bring forward — the same
                // reason the jump hotkey and switcher skip these. Say so and acknowledge; walking the
                // process ancestry (as FocusTerminalForProcess does) would only risk un-hiding some
                // unrelated host window — the shell that launched the agent, say — which isn't the session.
                _notifier?.Show(
                    "Autonomous session",
                    $"{session.DisplayName} is an autonomous (SDK) session — there's no window to open.",
                    ToastLevel.Info, null, null);
            else if (PlatformServices.WindowActivator.FocusTerminal(pid, session.ProjectName) is { Raised: true } focus)
            {
                outcome = ControlAction.Focused;
                // The window came forward but on some other tab. Without a word that looks like Perch picked
                // the wrong session, so say why it couldn't choose.
                if (focus.TabMiss is { } miss)
                    _notifier?.Show("Couldn't pick the tab", DescribeTabMiss(session.DisplayName, miss),
                        ToastLevel.Info, null, null);
            }
            else
            {
                // The session is alive but has no terminal to bring forward — its window was hidden or torn
                // down while the process kept running. Say so: an unexplained no-op click reads as Perch
                // being broken, and the row itself gives no hint that there's nothing behind it. A plain
                // info toast (null pid), so clicking it just dismisses rather than retrying the failed focus.
                _notifier?.Show(
                    "No window to focus",
                    $"{session.DisplayName} is still running (PID {pid}) but has no terminal window on "
                        + "screen. Right-click the row to terminate it.",
                    ToastLevel.Warning, null, null);
            }
        }
        _monitorHost?.Acknowledge(session.Pid);
        return outcome;
    }

    private static string DescribeTabMiss(string sessionName, TabMiss miss) => miss.Reason switch
    {
        TabMissReason.Ambiguous =>
            $"{sessionName} is in this Windows Terminal window, but {miss.SameTitleCount} of its tabs are "
            + $"named \"{miss.Title}\" and Perch couldn't tell which is which.",
        _ =>
            $"{sessionName} is in this Windows Terminal window, but no tab is named \"{miss.Title}\". The tab "
            + "may have been renamed, or the session is in a split pane that doesn't have focus.",
    };

    // Un-minimises (if needed) and raises a Perch-owned window — used to focus the embedded terminal that
    // hosts a Perch-controlled session.
    private static void BringToFront(Window w)
    {
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Show();
        ForceFront(w);
    }

    // Raises an already-shown window to the top and hands it focus. A background tray isn't the foreground
    // process, so Windows silently ignores the SetForegroundWindow inside Activate() — the window only flashes
    // in the taskbar (worst for a CLI launch, where the terminal stays on top). ForceForeground borrows the
    // current foreground thread's input queue to lift the restriction, the same trick the session switcher uses
    // for its hotkey. Best-effort and cross-platform (the Mac chrome no-ops); call after Show().
    private static void ForceFront(Window w)
    {
        w.Activate();
        if (w.TryGetPlatformHandle() is { } handle)
            PlatformServices.WindowChrome.ForceForeground(handle.Handle);
    }

    // Focuses a Claude Desktop session. The claude process runs under the Claude Desktop app, whose window
    // is a process *ancestor*, so FocusAppWindowForProcess walks up to it and raises it (it can't pick out
    // the specific in-app session — one app window hosts them all, the best Win32 allows). When no window
    // is found the app has been quit or closed to the tray, so we launch/re-activate it and say so rather
    // than leaving the click dead. True when Desktop was raised or is being brought up.
    private bool FocusDesktopSession(ClaudeSession session, int pid)
    {
        if (PlatformServices.WindowActivator.FocusAppWindowForProcess(pid)) return true;

        if (PlatformServices.SessionLauncher.OpenClaudeDesktop())
        {
            _notifier?.Show(
                "Opening Claude Desktop",
                $"Claude Desktop wasn't showing a window, so Perch is bringing it up for {session.DisplayName}.",
                ToastLevel.Info, null, null);
            return true;
        }
        _notifier?.Show(
            "Couldn't open Claude Desktop",
            $"{session.DisplayName} is hosted by Claude Desktop, which has no window on screen and "
                + "couldn't be launched. Open it manually to get back to this session.",
            ToastLevel.Warning, null, null);
        return false;
    }

    // Terminates a session from the row's right-click menu, after an explicit confirmation — this kills
    // the process tree, so whatever turn it was mid-way through is lost. The escape hatch for a session
    // that has outlived its terminal (see FocusSession): still running, still holding context, with no
    // window left to interrupt it in.
    private async void OnTerminateSession(ClaudeSession session)
    {
        if (_overlay is not { } owner) return;

        bool confirmed = await ConfirmDialog.ShowAsync(
            owner,
            "Terminate session?",
            $"Kill {session.DisplayName} (PID {session.Pid}) and everything it started? "
                + "Any work in its current turn is lost. This can't be undone.",
            "Terminate", "Cancel");
        if (!confirmed) return;

        var result = SessionTerminator.Terminate(session.Pid);

        // The kill leaves the {pid}.json behind, so no watcher event fires — rescan to drop the row (the
        // monitor discards a session file whose pid is dead).
        _monitorHost?.Rescan();

        var (title, body, level) = result switch
        {
            TerminateResult.Terminated => ("Session terminated",
                $"{session.DisplayName} (PID {session.Pid}) was stopped.", ToastLevel.Info),
            TerminateResult.AlreadyGone => ("Session already gone",
                $"{session.DisplayName} had already exited.", ToastLevel.Info),
            TerminateResult.NotTheSession => ("Not terminated",
                $"PID {session.Pid} no longer looks like {session.DisplayName}, so Perch left it alone.",
                ToastLevel.Warning),
            _ => ("Couldn't terminate",
                $"{session.DisplayName} (PID {session.Pid}) refused to stop — it may be running elevated.",
                ToastLevel.Error),
        };
        _notifier?.Show(title, body, level, null, null);
    }

    // Elevate a running terminal session into Perch (session-control — ConPTY pivot): confirm, stop the
    // external terminal's process, then resume the same session id in Perch's own embedded ConPTY
    // terminal. The conversation continues under the same id/transcript in a real terminal that lives
    // inside Perch's rich session window — no orphaned external window.
    // Only a real interactive CLI session can be elevated (not desktop / SDK, or one Perch already owns) — the
    // overlay row menu's rule, shared with the Roost's "Take over in Perch".
    internal static bool CanElevate(ClaudeSession s) =>
        s.Entrypoint == "cli" && !Perch.Data.Control.ControlledSessions.Owns(s.SessionId);

    private void OnElevateToPerch(ClaudeSession session) => OnElevateToPerch(session, null);

    // The confirm is modal over whichever window asked (the Roost, else the overlay); nothing stops until Elevate.
    private async void OnElevateToPerch(ClaudeSession session, Window? requester)
    {
        Window? owner = requester ?? _overlay;
        if (owner is null) return;

        bool confirmed = await ConfirmDialog.ShowAsync(
            owner,
            "Elevate to Perch?",
            $"Take over {session.DisplayName} (PID {session.Pid}) in a Perch session window? "
                + "Its current terminal process is stopped and the same conversation resumes inside Perch. "
                + "(The old terminal window may show teardown output — you can close it.)",
            "Elevate", "Cancel");
        if (!confirmed) return;

        // The dialog can sit open a while: act on the session as it is now, not as it was at the click. It may
        // have ended, been /cleared onto another conversation, or been taken over already.
        var current = _lastSessions.FirstOrDefault(s => s.Pid == session.Pid);
        if (current is null || !CanElevate(current))
        {
            _notifier?.Show("Not taken over", $"{session.DisplayName} changed while you were deciding, so Perch left it alone.",
                ToastLevel.Warning, null, null);
            return;
        }

        // Stop the external process so its --resume can be picked up, then rescan to drop the dead row —
        // the window's refuse-if-live guard would otherwise (rightly) see it as still running. Resume only once
        // it's really stopped: a refused or failed kill leaves the terminal session running.
        var result = SessionTerminator.Terminate(current.Pid);
        _monitorHost?.Rescan();
        if (result is not (TerminateResult.Terminated or TerminateResult.AlreadyGone))
        {
            _notifier?.Show("Couldn't take over",
                result == TerminateResult.NotTheSession
                    ? $"PID {current.Pid} no longer looks like {current.DisplayName}, so Perch left it alone."
                    : $"{current.DisplayName} (PID {current.Pid}) refused to stop — it may be running elevated.",
                ToastLevel.Error, null, null);
            return;
        }
        OpenSessionResume(current.SessionId, current.Cwd);
    }

    // Opens the artifact the user picked from the overlay's artifact-glyph list. Middle-click asks for a
    // fresh browser window (lands on the current virtual desktop) instead of reusing a running instance.
    private static void OpenArtifact(Artifact artifact, bool newWindow)
    {
        if (newWindow) PlatformServices.UrlOpener.OpenInNewWindow(artifact.Url);
        else PlatformServices.UrlOpener.Open(artifact.Url);
    }

    // Auto-close: only an --autostarted tray with the setting on ever closes itself, so a manually
    // opened window never vanishes under the user. Once at least one session has been seen, dropping
    // back to zero arms the grace timer (and the overlay's depleting bar); any session reappearing
    // cancels both. The setting is read live, so toggling it takes effect immediately.
    private void MaybeHandleAutoClose(int sessionCount)
    {
        _lastSessionCount = sessionCount;
        if (_overlay is null || _autoCloseTimer is null) return;

        if (!Program.AutoStarted || _appSettings is not { AutoCloseAfterLastSession: true })
        {
            _autoCloseTimer.Stop();
            _overlay.Canvas.CancelAutoCloseCountdown();
            return;
        }

        if (sessionCount > 0)
        {
            _seenSession = true;
            _autoCloseTimer.Stop();
            _overlay.Canvas.CancelAutoCloseCountdown();
            return;
        }

        // Zero sessions: hold off until we've actually seen one (don't exit during the startup race).
        if (!_seenSession) return;

        // Leave an already-running countdown alone. The scan callback re-enters on every scan (not just
        // on a real change), so re-arming each time would reset the grace period so it never elapsed —
        // the countdown must measure time since sessions actually hit zero.
        if (_autoCloseTimer.IsEnabled) return;

        _autoCloseTimer.Start();
        _overlay.Canvas.StartAutoCloseCountdown(AutoCloseGraceMs);
    }

    // Applies every persisted overlay display gate to the canvas and the monitor's data-layer toggles,
    // so the overlay honours the user's settings from the first frame. Mirrors the block the WinForms
    // OverlayApplicationContext runs at startup; the Phase-3 Settings UI drives the same setters live.
    // ── Quiet mode ───────────────────────────────────────────────────────────────────────────────────────
    // The effective settings (playful features masked while quiet); falls back to the raw settings before the
    // first resolve. Non-null once _appSettings is set (which is before any behavioral read can fire).
    private AppSettings Effective => _effectiveSettings ?? _appSettings!;

    private bool QuietActive => _appSettings is { } s && QuietMode.IsActive(s.QuietUntil, DateTime.Now);

    // Recompute the effective settings from the raw settings + the live quiet state, push them onto every gate
    // and host (ApplyDisplaySettings), and (re)arm the one-shot expiry timer. The single place quiet state and
    // a settings change both funnel through, so the two can never drift.
    private void ApplyEffectiveSettings()
    {
        if (_appSettings is not { } raw) return;
        _effectiveSettings = QuietMode.Resolve(raw, QuietActive);
        ApplyDisplaySettings(_effectiveSettings);
        ScheduleQuietExpiry();
    }

    // Arms a one-shot timer to un-quiet exactly when the window ends; a null/past deadline just clears it.
    private void ScheduleQuietExpiry()
    {
        _quietTimer?.Stop();
        _quietTimer = null;
        if (_appSettings?.QuietUntil is not { } until) return;
        var delay = until - DateTime.Now;
        if (delay <= TimeSpan.Zero) return;   // already elapsed; the next resolve reads it as off
        _quietTimer = new DispatcherTimer { Interval = delay };
        _quietTimer.Tick += (_, _) => OnQuietExpired();
        _quietTimer.Start();
    }

    private void OnQuietExpired()
    {
        _quietTimer?.Stop();
        _quietTimer = null;
        if (_appSettings is { } s) { s.QuietUntil = null; s.Save(); }
        ApplyEffectiveSettings();   // bring the playful features back
    }

    // The header menu picked a Quiet-mode duration (or "off"): set the deadline, persist, and re-resolve so the
    // playful features go quiet / return at once.
    private void OnQuietModeRequested(QuietDuration duration)
    {
        if (_appSettings is not { } s) return;
        s.QuietUntil = QuietMode.DeadlineFor(duration, DateTime.Now);
        s.Save();
        ApplyEffectiveSettings();
    }

    private void ApplyDisplaySettings(AppSettings s)
    {
        if (_overlay is null) return;

        // Push every display gate onto the live canvas. The same helper drives the Settings live-preview
        // pane against a detached canvas + a cloned AppSettings, so preview and overlay can't diverge.
        OverlaySettingsGates.Apply(_overlay.Canvas, s);
        SyncSensorDemand(s);

        // Poll the feed only while Social is enabled and signed in (turning Social off stops the poll).
        _feedHost?.SetActive(s.SocialEnabled && (_social?.Current.SignedIn ?? false));
        // The transient Connect 4 inbox (invites / nudges) follows the same gate.
        SetInboxActive(s.SocialEnabled && _social is { Current: { SignedIn: true, Me: not null } });

        // Run the to-do poller while either the overlay strip or the due reminders are enabled; stop it (and
        // clear the strip) when both are off. The canvas gate (SetShowTodos, applied above) hides the strip
        // independently, so the poller can keep firing reminders with the strip turned off.
        if (_todoHost is { } todoHost)
        {
            if (s.ShowTodos || s.TodoRemindersEnabled) todoHost.Start();
            else todoHost.Stop();
        }

        // Poll GitHub only while the alerts strip is on; off stops the poll and launches no further gh.
        if (_gitHubHost is { } gitHubHost)
        {
            gitHubHost.IntervalMinutes = s.GitHubAlertsIntervalMinutes;
            if (s.ShowGitHubAlerts) gitHubHost.Start();
            else gitHubHost.Stop();
        }

        // Feeds: subscriptions + interval + on/off into the engine (idempotent; off fetches nothing).
        _feedsHost?.Apply(s);

        // Sprig: one `sprig watch` child while the section is on; off ends it (both idempotent).
        if (s.ShowSprig) _sprigHost?.Start(); else _sprigHost?.Stop();

        // Remembar: one `watch` connection to its tray while the strip is on; off closes it (both idempotent).
        if (s.ShowRemembar) _remembarHost?.Start(); else _remembarHost?.Stop();

        // The experimental sign-in refresher runs only while opted in (idempotent).
        _signInHost?.SetEnabled(s.AutoRefreshSignIn);

        // Watch Windows Do Not Disturb only while Social is on and the auto-close option is enabled.
        ApplyDndMonitor(s);
        // The header's Do Not Disturb button: poll the OS state only while it's shown.
        ApplyDndButton(s);

        // Desktop basketball follows the effective toggle, so Quiet mode packs the hoop away and brings
        // it back at expiry like the other playful features.
        ApplyBasketball(s);

        // Data-layer sources for the git chip / stuck glyph (off in the monitor unless enabled here).
        if (_monitorHost is not null)
        {
            _monitorHost.GitStatsEnabled = s.ShowGitStats;
            _monitorHost.StuckDetectionEnabled = s.StuckDetectionEnabled;
            _monitorHost.PrEnabled = s.ShowPullRequests;
            _monitorHost.PrIntervalMinutes = s.PullRequestIntervalMinutes;
            _monitorHost.JiraEnabled = s.ShowJiraTicket;
            _monitorHost.WorktreeGlyphEnabled = s.ShowWorktreeGlyph;
            _monitorHost.JiraSubdomain = s.JiraSubdomain;
            _monitorHost.JiraProjectFilter = s.JiraProjectFilter;
        }
    }

    // The overlay sign-in strip was clicked: run the GitHub sign-in (browser + loopback). SignInAsync is
    // async throughout, so the UI stays responsive while the user completes it in the browser; AuthChanged
    // then hides the strip. Errors surface as a toast rather than throwing out of the event handler.
    private async void OnSocialSignInRequested()
    {
        if (_social is null) return;
        try
        {
            await _social.SignInAsync();
        }
        catch (SocialException ex)
        {
            _notifier?.Show("Perch Social", ex.Message, ToastLevel.Info, null, null);
        }
        catch
        {
            _notifier?.Show("Perch Social", "Sign-in didn't complete. Please try again.", ToastLevel.Info, null, null);
        }
    }

    // Reflects the Social feature-wide fault onto the overlay and warns once per onset. Timestamp drift means
    // the backend's token-minting and token-validating clocks disagree, so nothing works until they're synced;
    // we surface it plainly instead of leaving the feature mysteriously empty.
    private bool _socialFaulted;
    private void OnSocialFaultChanged(SocialFault fault)
    {
        bool drift = fault == SocialFault.TimestampDrift;
        _overlay?.Canvas.SetSocialFault(drift);
        if (drift && !_socialFaulted)
            _notifier?.Show("Perch Social",
                "Timestamp drift — the server's clock is out of sync, so Social is paused until it's fixed.",
                ToastLevel.Warning, null, null);
        _socialFaulted = drift;
    }

    // Open Settings on the Social page (from the overlay strip's "finish setup" click or its menu item).
    private void OpenSocialSettings()
    {
        OpenSettings();
        _settings?.NavigateTo("social");
    }

    // Compose a status — posts via the client, then refreshes the feed so it appears at once.
    private void OpenCompose()
    {
        if (_social is null) return;
        _composeWindow = WindowHost.ShowOrFocus(
            _composeWindow,
            () => new ComposeWindow(async (body, mood) =>
            {
                await _social.PostAsync(body, mood);
                _feedHost?.RefreshSoon();
            }, _social.Current.Me?.MoodEmoji,   // seed the composer with your current mood
                // Share the reaction picker's recents + extended search, so mood picks and reactions draw on one history.
                recents: () => (IReadOnlyList<string>?)_appSettings?.RecentEmojis ?? [],
                onEmojiUsed: emoji => { if (_appSettings is { } s) { s.RecordRecentEmoji(emoji); s.Save(); } }),
            () => _composeWindow = null);
    }

    // Manage friends (add / accept / list).
    private void OpenFriends()
    {
        if (_social is null) return;
        _friendsWindow = WindowHost.ShowOrFocus(
            _friendsWindow,
            () => new FriendsWindow(_social, () => _feedHost?.RefreshSoon()),
            () => _friendsWindow = null,
            w => w.RefreshExternal());
    }

    // Developer testing tool: drive a puppet account (gated behind PERCH_SOCIAL_DEBUG; the Settings button
    // that opens this only shows when that flag is set).
    private void OpenSocialDebug()
    {
        if (_social is null) return;
        _debugSocialWindow = WindowHost.ShowOrFocus(
            _debugSocialWindow,
            () => new DebugSocialWindow(_social, () => _feedHost?.RefreshSoon(), ShowReactionBubble,
                () => $"ShowLargeReactions={_appSettings?.ShowLargeReactions}, DND active={_dndActive}, " +
                      $"DND suppressing={DndSuppressing}, SocialEnabled={_appSettings?.SocialEnabled}, " +
                      $"feed polling={_feedHost is not null}"),
            () => _debugSocialWindow = null);
    }

    // A reaction chip / "+" picker in the overlay social region was used: toggle the reaction on the backend,
    // then refresh the roster so the chip settles to the server truth. Errors are swallowed (best-effort, like
    // the other social overlay actions) — a failed reaction just leaves the chip as it was.
    private async void OnReactRequested(Guid postId, string emoji, bool on)
    {
        if (_social is null) return;
        try
        {
            await _social.ReactAsync(postId, emoji, on);
            _feedHost?.RefreshSoon();
        }
        catch (SocialException ex)
        {
            // Surface it — a reaction that silently does nothing is impossible to diagnose (e.g. the reactions
            // migration not applied yet, or an RLS denial).
            _notifier?.Show("Perch Social", $"Couldn't react: {ex.Message}", ToastLevel.Info, null, null);
        }
        catch { /* transient network blip — the next poll reconciles */ }
    }

    // ── Do Not Disturb → close the friends region ────────────────────────────────────────────────────────
    // No dedicated poll: the DND state is re-checked whenever the feed's roster stream ticks (the 60s poll, or a
    // realtime nudge) and once when the setting changes. Lightweight for a low-stakes convenience.
    private bool _dndActive;

    private void ApplyDndMonitor(AppSettings s)
    {
        if (s.SocialEnabled && s.CloseFeedInDoNotDisturb) CheckDnd();   // apply immediately on enable
        else _dndActive = false;
    }

    // On the rising edge (not-DND → DND), collapse the region once (it won't spring back open on a new post).
    // Guarded on the setting so it's a no-op unless enabled. IsActive is a cheap OS query, safe on the UI thread.
    private void CheckDnd()
    {
        if (_appSettings is not { SocialEnabled: true, CloseFeedInDoNotDisturb: true }) { _dndActive = false; return; }
        bool now;
        try { now = PlatformServices.DoNotDisturb.IsActive; } catch { now = false; }
        if (now && !_dndActive) _overlay?.Canvas.SetSocialRegionExpanded(false);
        _dndActive = now;
    }

    private bool DndSuppressing => _dndActive && (_appSettings?.CloseFeedInDoNotDisturb ?? false);

    // ── Do Not Disturb header button ─────────────────────────────────────────────────────────────────────
    // While the button is shown, a 5s poll mirrors the OS state onto it (DND is also flipped from the Action
    // Center, a schedule or a Focus session, so the button can't just remember its own clicks). IsActive is a
    // registry read, cheap enough for the UI thread, like CheckDnd.
    private DispatcherTimer? _dndButtonPoll;

    private void ApplyDndButton(AppSettings s)
    {
        bool show = s.ShowDndButton && PlatformServices.DoNotDisturb.CanToggle;
        if (show)
        {
            if (_dndButtonPoll is null)
            {
                _dndButtonPoll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                _dndButtonPoll.Tick += (_, _) => RefreshDndButton();
            }
            _dndButtonPoll.Start();
            RefreshDndButton();
        }
        else _dndButtonPoll?.Stop();
    }

    private void RefreshDndButton()
    {
        bool on;
        try { on = PlatformServices.DoNotDisturb.IsActive; } catch { on = false; }
        _overlay?.Canvas.SetDndActive(on);
    }

    // The header button was clicked: flip the OS state (a cross-process COM call, so off the UI thread), then
    // re-read it so a refusal snaps the button back, and let the Social auto-close react straight away rather
    // than on the next roster tick.
    private void OnDndToggleRequested(bool on)
    {
        Task.Run(() => PlatformServices.DoNotDisturb.TrySetActive(on)).ContinueWith(t =>
        {
            if (!t.Result)
                _notifier?.Show("Do Not Disturb", "Windows didn't accept the change. Try the bell in the notification centre.",
                    ToastLevel.Info, null, null);
            // The shell persists the new profile asynchronously; give it a moment before reading it back.
            DispatcherTimer.RunOnce(() => { RefreshDndButton(); CheckDnd(); }, TimeSpan.FromMilliseconds(600));
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // Startup cost is otherwise invisible outside a profiler, and it moves with the publish settings (PF11), so
    // every launch records how long the overlay took to appear.
    private void LogStartupTime(object? sender, EventArgs e)
    {
        if (_overlay is { } overlay) overlay.Opened -= LogStartupTime;
        double ms;
        try { ms = (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds; }
        catch { return; }
        Task.Run(() => LaunchLog.Write($"startup: overlay open {ms:F0} ms after process start"));
    }

    // A friend posted a new status (surfaced by the feed poll, whether nudged live by Realtime or found on the
    // next tick): a quiet desktop toast, gated by the master notifications switch and NotifyOnFriendPost. Never
    // fires for your own posts or the backlog present when the feed starts (see SocialFeedMonitorHost).
    private void OnFriendPosted(FeedItem item)
    {
        if (Effective is not { NotificationsEnabled: true, NotifyOnFriendPost: true }) return;   // NotifyOnFriendPost is masked off in Quiet mode
        if (DndSuppressing) return;   // Do Not Disturb: stay quiet
        var body = item.Body.Length <= 120 ? item.Body : item.Body[..117] + "…";
        _notifier?.Show($"@{item.Author.Handle} just posted", body, ToastLevel.Info, null, null);
    }

    // A friend challenged you to a Connect 4 game (surfaced by the feed poll — nudged live by the inbox broadcast,
    // or found on the next tick): a quiet desktop toast, gated by the master notifications switch and
    // NotifyOnGameInvite. Never fires for invites you sent or the backlog present when the feed starts.
    private void OnGameInvited(Perch.Social.GameRequest request)
    {
        if (Effective is not { NotificationsEnabled: true, NotifyOnGameInvite: true }) return;   // masked off in Quiet mode
        if (DndSuppressing) return;   // Do Not Disturb: stay quiet
        _notifier?.Show($"@{request.Requester.Handle} challenged you to Connect 4",
            "Open Perch to accept or decline.", ToastLevel.Info, null, null);
    }

    // A newly-seen Draw with Perch challenge waiting on you — same gating as OnGameInvited (reuses
    // NotifyOnGameInvite, which is playful:true so Quiet mode masks it).
    private void OnDrawInvited(Perch.Social.DrawRequest request)
    {
        if (Effective is not { NotificationsEnabled: true, NotifyOnGameInvite: true }) return;
        if (DndSuppressing) return;
        _notifier?.Show($"@{request.Requester.Handle} challenged you to Draw with Perch",
            "Open Perch to accept and guess.", ToastLevel.Info, null, null);
    }

    // A Draw game icon's invite in the overlay was accepted (opens the new game) or declined/cancelled.
    private async void OnDrawRequestResponded(Perch.Social.DrawRequest request, bool accept)
    {
        if (_social is null) return;
        try
        {
            if (accept)
            {
                var state = await _social.AcceptDrawRequestAsync(request.Id);
                _feedHost?.RefreshSoon();
                OpenDrawGame(state.Summary);
            }
            else
            {
                await _social.DeclineDrawRequestAsync(request.Id);
                _feedHost?.RefreshSoon();
            }
        }
        catch { /* best-effort — a failed accept/decline just leaves the challenge where it was */ }
    }

    // A session finished (NeedsAttention): flash the overlay and fire the notification (toast/chime/external,
    // gated per settings).
    // True when the session is one of the daemon's headless background workers. Those are deliberately
    // silent: no attention flash, no toast/chime/external push — they have no terminal to jump to, so an
    // alert would only lead to a dead click. Read from the roster watcher's latest list, which is empty
    // while the "Display daemon processes" setting is off (daemon alerts return with the section).
    private bool IsDaemonSession(ClaudeSession session)
        => _lastDaemonWorkers.Any(w => w.SessionId == session.SessionId);

    private void OnNeedsAttention(ClaudeSession session)
    {
        if (IsDaemonSession(session)) return;
        // Controlled (Perch-window) sessions still alert: you might not be watching the window, so a finished
        // turn should flash + toast like any other. Clicking through focuses the Perch window (FocusSession).
        _overlay!.Canvas.TriggerAttention(SessionStatus.NeedsAttention);
        NotifyUnlessSeenInRoost(NotificationKind.Done, session);
        CheckAchievements(force: false); // a finish is a natural moment to have crossed a threshold
    }

    // Evaluates lifetime achievement badges off the UI thread and toasts any newly-unlocked ones (once,
    // via the store). The all-time scan is the slowest stats path, so this is throttled (force bypasses it
    // for the startup check) and single-flighted so overlapping finishes can't stack scans.
    // present:false runs the all-time Sync (so newly-crossed levels are still *recorded*) but skips the
    // celebration — used on the very first launch so a fresh install with prior Claude Code history doesn't
    // throw a stack of achievement cards over the Quick Start. Because the levels are recorded, they won't
    // re-celebrate on a later check; only genuinely new unlocks pop from then on.
    private void CheckAchievements(bool force, bool present = true)
    {
        if (_achievements is not { } svc || _appSettings is not { } settings)
            return;
        if (_achievementCheckInFlight)
        {
            if (_pendingMoments.Count > 0) _achievementRecheck = true;
            return;
        }
        var now = DateTime.Now;
        if (!force && now - _lastAchievementCheck < AchievementCheckInterval)
            return;
        _lastAchievementCheck = now;
        _achievementCheckInFlight = true;

        bool includeCost = settings.ShowEstimatedCost;
        var today = DateOnly.FromDateTime(now);
        var moments = _pendingMoments.ToArray();
        _pendingMoments.Clear();
        Task.Run(() =>
        {
            foreach (var m in moments) svc.RecordMoment(m);
            var range = SessionStatsService.ReportAllTime(today);
            return svc.Sync(range.Totals, range, includeCost);
        }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            _achievementCheckInFlight = false;
            if (_achievementRecheck)
            {
                _achievementRecheck = false;
                CheckAchievements(force: true, present: _appSettings?.FirstRunComplete ?? false);
            }
            if (!t.IsCompletedSuccessfully || t.Result.Count == 0)
                return;
            if (present) PresentAchievementUnlocks(t.Result);   // else: recorded silently (first-run load)
        }));
    }

    // Something happened in Perch itself that a badge watches for. A replay's sessions are someone else's
    // recording, so nothing it does counts.
    private void RecordAchievementMoment(string id)
    {
        if (Services.Replay.ReplaySession.Current is not null) return;
        _pendingMoments.Add(id);
        CheckAchievements(force: true, present: _appSettings?.FirstRunComplete ?? false);
    }

    // Announces a batch of freshly-crossed rungs through two independent channels, each with its own gate:
    // optional desktop toasts (off by default — noisy; a summary for a big batch, else one each), and the
    // full-screen card reveal (the primary celebration). When both are off the batch unlocks silently — the
    // levels are still recorded and show in the Achievements window.
    private void PresentAchievementUnlocks(IReadOnlyList<AchievementUnlock> unlocks)
    {
        // The unlocks are already recorded by the achievement store; this only presents them, so the celebration
        // gates read the effective settings — NotifyOnAchievement / AchievementToasts are masked off in Quiet mode.
        if (unlocks.Count == 0 || _appSettings is null) return;
        var settings = Effective;

        if (settings.AchievementToasts && _notifications is { } n)
        {
            if (unlocks.Count > AchievementToastMax)
                n.ShowInfo("🏆 Achievements unlocked",
                    $"You've earned {unlocks.Count} achievements — open Achievements to see them.", ToastLevel.Info);
            else
                foreach (var u in unlocks)
                    n.ShowInfo("🏆 Achievement unlocked", $"{u.Emoji} {u.Name} — {u.Criteria}", ToastLevel.Info);
        }

        // The reveal stays reserved for a notable batch — one that crossed a rare gold-tier rung — so a lone
        // bronze unlock mid-work won't throw up a full-screen card. It shows the whole batch (shiniest first,
        // up to a few cards) with the rest folded into a "+N more" card.
        if (settings.NotifyOnAchievement && unlocks.Any(u => u.Tier == AchievementTier.Gold))
            ShowAchievementCards(unlocks);
    }

    // A session blocked awaiting input: flash the overlay and fire the "waiting for input" notification.
    private void OnAwaitingInput(ClaudeSession session)
    {
        if (IsDaemonSession(session)) return;
        _overlay!.Canvas.TriggerAttention(SessionStatus.AwaitingInput);
        NotifyUnlessSeenInRoost(NotificationKind.WaitingForInput, session);
    }

    // A session's last API request failed (e.g. 529 Overloaded): flash the overlay and fire the API-error
    // notification. Deliberately not a "done" — this is the failure alert that replaces it.
    private void OnApiError(ClaudeSession session)
    {
        if (IsDaemonSession(session)) return;
        _overlay!.Canvas.TriggerAttention(SessionStatus.ApiError);
        NotifyUnlessSeenInRoost(NotificationKind.ApiFailed, session);
    }

    // A tracked PR changed state (merged/closed, reviewed, approved): fire the matching desktop alert (toast/
    // chime/push, each gated inside NotificationService) and — if the banner setting is on — the overlay
    // banner, two independent surfaces for the same event.
    private void OnPrFinished(ClaudeSession session) => FirePrEvent(session, NotificationKind.PrFinished, forceBanner: false);
    private void OnPrReviewed(ClaudeSession session) => FirePrEvent(session, NotificationKind.PrReviewed, forceBanner: false);
    private void OnPrApproved(ClaudeSession session) => FirePrEvent(session, NotificationKind.PrApproved, forceBanner: false);

    private void FirePrEvent(ClaudeSession session, NotificationKind kind, bool forceBanner)
    {
        if (IsDaemonSession(session)) return;
        _notifications?.Notify(kind, session);
        if ((forceBanner || _appSettings?.PrFinishedOverlayBanner == true) && session.PullRequest is { } pr)
            _overlay?.Canvas.ShowPrBanner(session.SessionId, PrBannerText(kind, pr), PrBannerKindOf(kind, pr));
    }

    // The banner's label — concise, naming the reviewer/approver where relevant (the toast carries the
    // fuller wording).
    private static string PrBannerText(NotificationKind kind, PullRequestInfo pr) => kind switch
    {
        NotificationKind.PrFinished => pr.State == PrState.Closed ? "Closed" : "Merged",
        NotificationKind.PrApproved => pr.NewestApproval?.Author is { Length: > 0 } a ? $"Approved by {a}" : "Approved",
        _ => pr.NewestReview is { State: PrReviewState.ChangesRequested, Author: { Length: > 0 } cr } ? $"{cr} requested changes"
           : pr.NewestReview?.Author is { Length: > 0 } r ? $"Reviewed by {r}"
           : "Reviewed",
    };

    // The banner's colour, from the event kind (and, for reviews, the review's state).
    private static OverlayCanvas.PrBannerKind PrBannerKindOf(NotificationKind kind, PullRequestInfo pr) => kind switch
    {
        NotificationKind.PrFinished => pr.State == PrState.Closed ? OverlayCanvas.PrBannerKind.Closed : OverlayCanvas.PrBannerKind.Merged,
        NotificationKind.PrApproved => OverlayCanvas.PrBannerKind.Approved,
        _ => pr.NewestReview?.State == PrReviewState.ChangesRequested
            ? OverlayCanvas.PrBannerKind.ChangesRequested : OverlayCanvas.PrBannerKind.Reviewed,
    };

    // A toast was clicked: focus the session's terminal and acknowledge it (clears the "done" badge) —
    // the Avalonia counterpart of the WinForms balloon-click handler.
    private void OnToastActivated(string pid, string? project)
    {
        // Focus failure is deliberately swallowed here, unlike in FocusSession: answering a toast click
        // with another toast about the first toast is worse than doing nothing quietly.
        if (int.TryParse(pid, out int p))
            _ = PlatformServices.WindowActivator.FocusTerminalForProcess(p, project);
        _monitorHost?.Acknowledge(pid);
    }

    // Reveals the achievement card(s) — a vignette + coin-flip reveal in the middle of the overlay's
    // screen. "Don't show again" turns off "Celebrate new unlocks" (NotifyOnAchievement) — the same
    // setting the toggle on the Achievements settings page drives — so it never fires again until
    // re-enabled there. Reuses one live window across batches.
    // "Big reactions": a friend reacted to your own status. Float it up the screen as a large poppable bubble,
    // gated on the setting (and quiet in Do Not Disturb, like the friend-post toasts). Arrives on the UI
    // thread from SocialFeedMonitorHost. Best-effort — a missing overlay/screen just skips the flourish.
    private ReactionBubbleWindow? _reactionBubbles;
    private void OnReactionToMyPost(string emoji)
    {
        bool showByGate = Effective is { ShowLargeReactions: true };   // masked off in Quiet mode
        bool suppressed = _dndActive && (_appSettings?.CloseFeedInDoNotDisturb ?? false);
        if (!showByGate || suppressed) return;
        ShowReactionBubble(emoji);
    }

    // Puts a bubble on screen, creating the layer window if needed. Separate from OnReactionToMyPost's gates so
    // the debug testing tool can force a bubble regardless of the setting / Do Not Disturb.
    private void ShowReactionBubble(string emoji)
    {
        if (_overlay is null) return;
        var screen = _overlay.Screens.ScreenFromWindow(_overlay) ?? _overlay.Screens.Primary;
        if (screen is null) return;

        if (_reactionBubbles is null)
        {
            _reactionBubbles = new ReactionBubbleWindow();
            _reactionBubbles.TurnOff += () =>
            {
                if (_appSettings is not { } s) return;
                s.ShowLargeReactions = false;
                s.Save();
                _settings?.SyncLargeReactions();   // keep an open settings window's toggle in step
            };
            _reactionBubbles.Closed += (_, _) => _reactionBubbles = null;
            _reactionBubbles.Present(screen);
        }
        _reactionBubbles.Spawn(emoji);
    }

    // Desktop basketball: the click-through hoop/ball layer + its tiny hit window (see BasketballWindow).
    // Created/closed by ApplyBasketball off the effective BasketballEnabled toggle; the hoop re-anchors from
    // the overlay window's PositionChanged/Resized (wired at startup, no-op while this is null).
    private BasketballWindow? _basketball;

    private void ApplyBasketball(AppSettings s)
    {
        if (!s.BasketballEnabled)
        {
            _basketball?.Close();
            _basketball = null;
            return;
        }
        if (_basketball is null)
        {
            if (_overlay is null) return;
            _basketball = new BasketballWindow();
            _basketball.SetTally(_appSettings?.BasketballHoops ?? 0);
            _basketball.SetRimOffset(_appSettings?.BasketballRimOffsetDip);
            _basketball.Scored += () =>
            {
                if (_appSettings is not { } a) return;
                a.BasketballHoops++;
                a.Save();
            };
            // The ring was dragged to a new height (or its menu reset it) — remember it panel-relative.
            _basketball.RimOffsetChanged += offset =>
            {
                if (_appSettings is not { } a) return;
                a.BasketballRimOffsetDip = offset;
                a.Save();
            };
            // "Hide desktop basketball" on the ring menu = the Whimsy toggle, off. ApplyEffectiveSettings
            // re-runs ApplyBasketball, which closes the windows.
            _basketball.HideRequested += () =>
            {
                if (_appSettings is not { } a) return;
                a.BasketballEnabled = false;
                a.Save();
                ApplyEffectiveSettings();
            };
            _basketball.Closed += (_, _) => _basketball = null;
        }
        UpdateBasketballAnchor();
    }

    // Re-covers the overlay's screen and hangs the hoop off the panel's roomier side. Called on every
    // overlay move/resize (cheap: Present short-circuits an unchanged work area). The court's extent comes
    // from a LIVE OS work-area read, not Avalonia's cached Screens.WorkingArea — the cache goes stale
    // across the docked column's own edge reservation and display changes (the docked code documents the
    // same), and a stale court let the ball roll in behind the docked column.
    private void UpdateBasketballAnchor()
    {
        if (_basketball is null || _overlay is null) return;
        var screen = _overlay.Screens.ScreenFromWindow(_overlay) ?? _overlay.Screens.Primary;
        if (screen is null) return;

        // The window's RenderScaling is the DIP<->px authority for windows on this screen (the docked
        // column's rule); the OS read is the authority on where and how much space.
        double scale = _overlay.RenderScaling > 0 ? _overlay.RenderScaling : screen.Scaling;
        var overlayRect = new PixelRect(_overlay.Position, PixelSize.FromSize(_overlay.Bounds.Size, scale));
        var wa = screen.WorkingArea;
        if (PlatformServices.WindowChrome.GetMonitorGeometryAt(
                overlayRect.X + overlayRect.Width / 2, overlayRect.Y + overlayRect.Height / 2) is { } live)
            wa = new PixelRect(live.WorkX, live.WorkY, live.WorkWidth, live.WorkHeight);

        _basketball.Present(wa, scale);
        _basketball.SetAnchor(overlayRect, wa);
    }

    private AchievementCardWindow? _achievementCard;
    private void ShowAchievementCards(IReadOnlyList<AchievementUnlock> unlocks)
    {
        if (_overlay is null || unlocks.Count == 0) return;
        var screen = _overlay.Screens.ScreenFromWindow(_overlay) ?? _overlay.Screens.Primary;
        if (screen is null) return;

        if (_achievementCard is { IsVisible: true } live)
        {
            live.Enqueue(unlocks);   // a reveal's still up — add these to its queue
            return;
        }
        _achievementCard = new AchievementCardWindow();
        _achievementCard.DoNotShowAgain += () =>
        {
            if (_appSettings is not { } s) return;
            s.NotifyOnAchievement = false;
            s.Save();
            _settings?.SyncAchievementCelebration();   // keep an open settings window's toggle in step
        };
        _achievementCard.Closed += (_, _) => _achievementCard = null;
        _achievementCard.Present(unlocks, screen);
    }

    // ── Context-menu handlers ─────────────────────────────────────────────────
    // Toggle the whole-machine metrics strip from the overlay's right-click menu. This is a full settings
    // change — the same one the "System metrics" toggle in Settings makes: persist the flag, apply it to
    // the canvas, reconfigure the sampler (so turning it on actually starts collection and off stops it),
    // and keep an open Settings window's toggle in step.
    private void SetSystemMetricsEnabled(bool enabled)
    {
        if (_appSettings is null || _overlay is null) return;
        if (_appSettings.ShowSystemMetrics == enabled) return;
        _appSettings.ShowSystemMetrics = enabled;
        _appSettings.Save();
        _overlay.Canvas.SetShowSystemMetrics(enabled);
        _metricsHost?.Configure(_appSettings.ShowSystemMetrics, _appSettings.ShowSessionMetrics, _appSettings.IncludeSubprocessMetrics);
        SyncSensorDemand(_appSettings);
        _settings?.SyncDisplayToggles();
    }

    // The overlay's temperature row wants sensor readings only while the strip and the row are both on.
    private void SyncSensorDemand(AppSettings s) =>
        _sensorHost?.SetDemand(SensorMonitorHost.ChipDemand, s.ShowSystemMetrics && s.ShowTemperature);

    // Sauna: the first reading in which a sensor (one the user hasn't hidden) reports the firmware throttling.
    private bool _saunaRecorded;
    private void OnSensorsForAchievements(SensorSnapshot snapshot)
    {
        if (_saunaRecorded || _appSettings is not { } s) return;
        if (!ThermalZones.Visible(snapshot.Temperatures, s.HiddenSensors).Any(r => ThermalZones.Level(r) == HeatLevel.Throttling)) return;
        _saunaRecorded = true;
        RecordAchievementMoment(AchievementMoments.SensorThrottled);
    }

    // The system strip's right-click menu: CPU and RAM as timelines or simple bars.
    private void OnSystemMetricsTimelineChanged(bool timeline)
    {
        if (_appSettings is not { } s || _overlay is null) return;
        s.SystemMetricsTimeline = timeline;
        s.Save();
        OverlaySettingsGates.Apply(_overlay.Canvas, s);
        _settings?.SyncDisplayToggles();
    }

    // The chip's right-click menu: which sensor the chip shows (null = hottest), and hiding a sensor.
    private void OnTemperatureChipSensorChosen(string? id)
    {
        if (_appSettings is not { } s || _overlay is null) return;
        s.TemperatureChipSensor = id;
        s.Save();
        OverlaySettingsGates.Apply(_overlay.Canvas, s);
    }

    // The Resource monitor's sensor column edited a label, hidden flag or chip choice in the live settings.
    private void OnSensorPrefsChanged()
    {
        if (_appSettings is not { } s || _overlay is null) return;
        s.Save();
        OverlaySettingsGates.Apply(_overlay.Canvas, s);
    }

    private void OnSensorHiddenChanged(string id, bool hidden)
    {
        if (_appSettings is not { } s || _overlay is null) return;
        s.HiddenSensors.Remove(id);
        if (hidden) s.HiddenSensors.Add(id);
        if (hidden && s.TemperatureChipSensor == id) s.TemperatureChipSensor = null;
        s.Save();
        OverlaySettingsGates.Apply(_overlay.Canvas, s);
    }

    // Toggle the account-usage strip from the right-click menu — the counterpart of the Settings "Usage
    // limits" toggle: persist the flag, apply it to the canvas, start/stop the poller (so turning it on
    // fetches data rather than showing an empty strip), and sync an open Settings window.
    private void SetUsageEnabled(bool enabled)
    {
        if (_appSettings is null || _overlay is null) return;
        if (_appSettings.ShowUsage == enabled) return;
        _appSettings.ShowUsage = enabled;
        _appSettings.Save();
        _overlay.Canvas.SetShowUsage(enabled);
        if (enabled) _usageHost?.Start(); else _usageHost?.Stop();
        _settings?.SyncDisplayToggles();
    }

    // The mic monitor backs two things: the mic strip itself, and the media strip's suppression of a call app
    // that grabbed the media controls (which needs to know who holds the mic). So it runs whenever either
    // strip is enabled and stops only when neither does. Start/Stop are idempotent, so this is safe to call
    // on every relevant settings change.
    private void SyncMicMonitor()
    {
        if (_appSettings is not { } s || _micHost is null) return;
        if (s.ShowMicPresence || s.ShowMediaController) _micHost.Start();
        else _micHost.Stop();
    }

    // "Take me back to the call I'm talking into": focus the window of whatever app currently holds the
    // microphone. The pid to hand over is the one owning the capture stream, which for Teams (and any
    // Electron/WebView2 app) is a windowless media child process — FocusAppWindowForProcess widens the
    // search to the app's other processes, and a window parked on another virtual desktop is the normal case
    // here rather than a problem: foregrounding it makes Windows switch desktop, which is the whole point.
    // CallWindow picks the call's own window out of an app with several (the Teams meeting, not its hub).
    private void JumpToMicApp()
    {
        if (_micHost?.Microphone.Current?.Primary is not { } holder || holder.ProcessId <= 0) return;
        if (PlatformServices.WindowActivator.FocusAppWindowForProcess(
                holder.ProcessId, preferredWindow: holder.CallWindow)) return;

        // Same reasoning as FocusSession: a click that silently does nothing reads as Perch being broken,
        // and the strip gives no hint that the app has no window to go to.
        _notifier?.Show(
            "No window to focus",
            $"{holder.DisplayName} is using your microphone (PID {holder.ProcessId}) but has no window "
                + "on screen to bring forward.",
            ToastLevel.Warning, null, null);
    }

#if DEBUG
    // A sample outage the Settings "Show example outage" button pushes onto the overlay so the footer can
    // be eyeballed without waiting for a real incident. A real poll replaces it within a couple of minutes.
    private static StatusInfo SampleOutage() =>
        new(StatusLevel.Major, "Partial System Outage",
            [new StatusIncident("Elevated errors on the Messages API", "major", "investigating",
                "We are investigating elevated error rates.", "https://status.claude.com")],
            StatusInfo.DefaultPageUrl, DateTime.Now, true, null);

    // Four fake unlocks (a mix of tiers) the Settings "Simulate 4 unlocks" button fires through the real
    // announce path, to test the post-update / first-run batch case (a single summary toast, no cards).
    private static IReadOnlyList<AchievementUnlock> SampleAchievementBatch() =>
    [
        new("Token Titan", "🏆", "Tokens · Lvl 5", "1B input tokens", AchievementTier.Gold),
        new("Night Owl", "🦉", "Sessions · Lvl 3", "100 sessions", AchievementTier.Silver),
        new("Streak Keeper", "🔥", "Streak · Lvl 2", "7-day streak", AchievementTier.Bronze),
        new("Tool Master", "🛠", "Tools · Lvl 4", "100,000 tool calls", AchievementTier.Gold),
    ];
#endif

    // ── Tray / overlay window openers (single reused instances via WindowHost) ─
    // "Session history…" (tray) or "View history" (overlay row) — opens/focuses the one viewer and, when
    // a session id is given, jumps to it. The list + transcript pane land in 5.7; the wiring is here now.
    private void OpenHistory(string? sessionId) => OpenHistory(sessionId, null);

    // With a transcript-search hit, the viewer lands on it (the query lit, the hit's record current).
    private void OpenHistory(string? sessionId, (string Query, string? Uuid)? hit)
    {
        _historyWindow = WindowHost.ShowOrFocus(_historyWindow,
            () =>
            {
                var h = new HistoryWindow();
                // File references in the read-only render route to the same app-owned viewer/tree windows the
                // live session UI uses, keyed to the selected transcript's own cwd/session (not a live session).
                h.OpenFileInViewerRequested += (cwd, sid, active, path) => OpenFileInViewer(cwd, sid, active, path);
                h.ViewFileDiffRequested += (cwd, active, path) => ViewFileDiff(cwd, active, path);
                h.SearchTranscriptsRequested += () => OpenTranscriptSearch();
                return h;
            },
            () => _historyWindow = null,
            w =>
            {
                if (_monitorHost is not null) w.SetActiveSessions(_lastSessions);
                if (hit is { } at) w.ShowSearchHit(sessionId!, at.Query, at.Uuid);
                else w.ShowSession(sessionId);
            });
    }

    // "Search transcripts…" (tray) or the history viewer's "Search text" — full-text search across every
    // transcript. A picked hit opens the history viewer on it, find bar lit on the query.
    private void OpenTranscriptSearch()
    {
        _transcriptSearchWindow = WindowHost.ShowOrFocus(_transcriptSearchWindow,
            () =>
            {
                var w = new TranscriptSearchWindow();
                w.HitChosen += (entry, query, hit) => OpenHistory(entry.SessionId, (query, hit.Uuid));
                return w;
            },
            () => _transcriptSearchWindow = null,
            w => w.SetActiveSessions(_lastSessions.Select(s => s.SessionId)));
    }

    // ── Roost ─────────────────────────────────────────────────────────────────
    // Every scan folds into the roster (cheap — no IO), and an open Roost re-syncs. Autonomous SDK runs stay
    // out, as they do from the overlay's main list: nobody is at the keyboard for them.
    // The dormant panes (App.RoostDormant.cs) fold in with every scan too.
    private void UpdateRoost(IReadOnlyList<ClaudeSession> sessions)
    {
        var live = sessions.Where(s => !s.IsBackground).ToList();
        _roostRoster.Update(live, Clock.Now, RoostDormantSessions(live));
        // Before the window's own sync: a take-over (or a dormant pane waking, or a process ending) re-keys a pane, and
        // its region must follow the new key. Persisted cells wait for the dormant set before they're settled.
        _roostTabs.Sync(_roostRoster.Panes, _roostRoster.Adopted, settleSeeds: _roostDormantReady);
        _roostWindow?.RosterChanged();
        ReplayRoostSuppressed();
        NoteRoostLiveSet(sessions);
        PushRecentLines();   // the overlay's Recent list drops a session the moment it's live again
    }

    // The Roost half of AttentionSeen for a session: is the Roost the active window, and is the pane on screen?
    private (bool RoostActive, bool OnScreen) RoostView(string sessionId) =>
        _roostWindow is { } r ? (r.IsActive, r.IsOnScreen(sessionId)) : (false, false);

    // The monitor's done / waiting / API-error toasts skip a session the Roost already has in front of the user.
    private bool SeenInRoost(ClaudeSession session)
    {
        var (active, onScreen) = RoostView(session.SessionId);
        return Perch.Data.Roost.AttentionSeen.Seen(ownWindowActive: false, active, onScreen);
    }

    // Toasts the Roost swallowed because the pane was in front of the user, by session id. They aren't dropped:
    // if the user looks away (the Roost deactivates or closes, or the pane pages / filters out of view) while the
    // session is still in that state, the toast fires then. One that's been dealt with, or moved on, is forgotten.
    private readonly Dictionary<string, NotificationKind> _roostSuppressed = new(StringComparer.Ordinal);

    private void NotifyUnlessSeenInRoost(NotificationKind kind, ClaudeSession session)
    {
        if (SeenInRoost(session)) { _roostSuppressed[session.SessionId] = kind; return; }
        _roostSuppressed.Remove(session.SessionId);
        _notifications?.Notify(kind, session);
    }

    private void ReplayRoostSuppressed()
    {
        if (_roostSuppressed.Count == 0) return;
        foreach (var (sid, kind) in _roostSuppressed.ToList())
        {
            var s = _lastSessions.FirstOrDefault(x => x.SessionId == sid);
            if (s is null || s.Status != StatusOf(kind)) { _roostSuppressed.Remove(sid); continue; }
            if (SeenInRoost(s)) continue;
            _roostSuppressed.Remove(sid);
            _notifications?.Notify(kind, s);
        }

        static SessionStatus StatusOf(NotificationKind k) => k switch
        {
            NotificationKind.Done => SessionStatus.NeedsAttention,
            NotificationKind.WaitingForInput => SessionStatus.AwaitingInput,
            _ => SessionStatus.ApiError,
        };
    }

    private void OpenRoost()
    {
        if (_roostWindow is null) RefreshRecent();   // fresh ages and endings for its dormant panes
        OpenRoostWindow();
    }

    private void OpenRoostWindow() =>
        _roostWindow = WindowHost.ShowOrFocus(_roostWindow,
            () =>
            {
                // First run (D8): nothing was ever saved, so start the user off with a "Main" tab holding the
                // live sessions. Once tabs have been saved — even all closed — this never fires again.
                if (_appSettings is { RoostTabs: null } && _roostTabs.Tabs.Count == 0)
                    _roostTabs.CreateDefault(_roostRoster.Panes, aspect: 1.6);
                var w = new RoostWindow(_roostRoster, _roostTabs, CreateRoostFeed,
                    railSort: _appSettings?.RoostRailSort ?? default, layouts: _roostLayouts);
                // A prompt that was only "seen" in the Roost gets its toast once the user looks away from it.
                w.Deactivated += (_, _) =>
                {
                    foreach (var sw in _sessionWindows) sw.ReevaluateAttention();
                    ReplayRoostSuppressed();
                };
                w.PlacementChanged += ReplayRoostSuppressed;
                w.NewSessionRequested += OpenSessionWindow;
                w.OpenSessionRequested += FocusSession;
                // Dormant panes (session recovery R6): open in a Perch window (still dormant), resume in a terminal,
                // dismiss, or wake on the first send.
                w.OpenDormantRequested += p => OpenSessionResume(p.Session.SessionId, p.Session.Cwd);
                w.ResumeInTerminalRequested += p => ResumeDormantInTerminal(p.Session.Cwd, p.Session.SessionId);
                w.DismissRequested += p => DismissRecent(p.Session.SessionId);
                w.WakeAndSend = WakeFromRoostAsync;
                w.AcknowledgeRequested += pid => _monitorHost?.Acknowledge(pid);
                w.RailSortChanged += sort => { if (_appSettings is { } s) { s.RoostRailSort = sort; s.Save(); } };
                w.SetZoom(_appSettings?.RoostZoom ?? ViewZoom.Default);
                w.ZoomChanged += zoom => { if (_appSettings is { } s) { s.RoostZoom = zoom; s.Save(); } };
                w.PermissionAnswered += (sid, item, allow, mode) =>
                    PerchSessionFor(sid)?.AnswerPermission(item, allow, mode);
                w.QuestionAnswered += (sid, item, answers) => PerchSessionFor(sid)?.AnswerQuestion(item, answers);
                w.InterruptRequested += sid => PerchSessionFor(sid)?.Interrupt();
                w.StopTaskRequested += (sid, task) => PerchSessionFor(sid)?.StopTask(task);
                w.PromptSubmitted += (sid, text) => PerchSessionFor(sid)?.SendPrompt(text);
                // Take over = the overlay's Elevate: same eligibility, same confirm (modal over the Roost).
                w.CanTakeOver = CanElevate;
                w.TakeOverRequested += s => OnElevateToPerch(s, _roostWindow);
                return w;
            },
            () => { _roostWindow = null; FlushRoostTabs(); ReplayRoostSuppressed(); });

    // Writes a pending (debounced) tab save: the debounce running out, or now — the Roost closing, or an update
    // about to restart the app. Nothing pending, nothing written.
    private void FlushRoostTabs()
    {
        if (_roostTabsSave is not { IsEnabled: true } timer) return;
        timer.Stop();
        if (_appSettings is not { } s) return;
        s.RoostTabs = _roostTabs.ToState();
        s.Save();
    }

    // A Perch-driven session reads its live in-memory conversation; anything else (or a Perch session this
    // app doesn't own) tails its transcript from disk.
    private RoostFeed? CreateRoostFeed(Perch.Data.Roost.RoostPane pane) =>
        PerchSessionFor(pane.Session.SessionId) is { } owned
            ? RoostFeed.ForControlled(owned)
            : RoostFeed.ForTranscript(pane.Session.SessionId, pane.Session.Cwd);

    // The Perch session driving a live (monitor-seen) pane. A dormant one never is: it has no process, and if the same
    // id is live in a terminal the pane must tail that, not the dormant copy.
    private Services.PerchSession? PerchSessionFor(string? sessionId) =>
        sessionId is null ? null : _perchSessions.FirstOrDefault(s => s.SessionId == sessionId && !s.IsDormant);

    private void OpenStats() =>
        _statsWindow = WindowHost.ShowOrFocus(_statsWindow,
            () => new StatsWindow(_appSettings ?? AppSettings.Load()), () => _statsWindow = null);

    // "Statusline designer…" (tray) — opens/focuses the one designer. It reads/writes its own profile
    // library (statusline.json) and, on "Set active", generates the standalone Node script + points
    // ~/.claude/settings.json at it; Perch is never in the status line's refresh loop.
    private void OpenStatuslineDesigner() =>
        _statuslineWindow = WindowHost.ShowOrFocus(_statuslineWindow,
            () => new StatuslineDesignerWindow(), () => _statuslineWindow = null);

    // "Set initial placements…" (overlay header) — opens/focuses the placement editor on the overlay's
    // current monitor, seeded with the saved placements and the real preview sizes so what's dragged
    // matches what will appear. Commit persists via ApplyPlacements.
    private void OpenPlacementEditor()
    {
        if (_overlay is not { } o || o.Screens is not { } screens) return;
        var screen = screens.ScreenFromWindow(o) ?? screens.Primary
                     ?? (screens.All.Count > 0 ? screens.All[0] : null);
        if (screen is null) return;

        var ctx = new PlacementEditorContext(
            screen,
            _appSettings?.FloatingPlacement, _appSettings?.DensePlacement, _appSettings?.DockedPlacement,
            Views.OverlayCanvas.DefaultFloatingPlacement(), o.Canvas.DefaultDensePlacement(),
            Views.OverlayCanvas.DefaultDockedPlacement(),
            o.Canvas.FloatingMockSizeDip(), o.Canvas.DenseMockSizeDip(), o.Canvas.DockedMockSizeDip(),
            Views.OverlayCanvas.MinOverlayWidthDip,
            ApplyPlacements);

        _placementEditor = WindowHost.ShowOrFocus(_placementEditor,
            () => new PlacementEditorWindow(ctx), () => _placementEditor = null);
    }

    // The per-config-directory modal for a Claude Code setting (the multi-dir form of its single toggle).
    // Opened only from the settings window, so the settings window owns it.
    private void OpenPerDirToggleEditor(SettingDescriptor setting)
    {
        if (_settings is not { } owner) return;
        _ = new ConfigDirToggleDialog(setting, ClaudeConfigSet.Instance.All).ShowDialog<bool>(owner);
    }

    // Persists the chosen placements (null = "use the default") and applies them: the floating one lands
    // live now; the dense one takes effect on the next dense entry / launch. See OverlayCanvas.
    private void ApplyPlacements(OverlayPlacement? floating, OverlayPlacement? dense, OverlayPlacement? docked,
        double? floatingWidth, double? dockedWidth)
    {
        if (_appSettings is not { } s) return;
        s.FloatingPlacement = floating;
        s.DensePlacement = dense;
        s.DockedPlacement = docked;
        s.FloatingWidthDip = floatingWidth;
        s.DockedWidthDip = dockedWidth;
        s.Save();
        _overlay?.Canvas.ApplyPlacementsLive(floating, dense, docked);
        // SetFloatingWidth/SetDockedWidth reseed the configured width and reset the runtime width to it.
        _overlay?.Canvas.SetFloatingWidth(floatingWidth);
        _overlay?.Canvas.SetDockedWidth(dockedWidth);
    }

    // "View tree…" (overlay row) — opens/focuses the one git Tree window and points it at the clicked
    // session's working directory. The menu item only appears when the feature is on and the cwd is a git
    // repo (see OverlayCanvas), so this just re-points the reused window.
    private void OnViewTree(ClaudeSession session)
    {
        var pr = session.PullRequest;
        // "Active" = the session is live and may be writing to this tree (working or waiting to resume), so
        // the Tree window guards a commit behind a confirm. Idle / finished / errored sessions don't.
        bool isActive = session.Status is SessionStatus.Running or SessionStatus.AwaitingInput;
        _treeWindow = WindowHost.ShowOrFocus(_treeWindow,
            NewTreeWindow,
            () => _treeWindow = null,
            w => w.Retarget(session.Cwd, session.DisplayName, pr, isActive));
    }

    private GitTreeWindow NewTreeWindow()
    {
        var w = new GitTreeWindow(_appSettings ?? AppSettings.Load());
        PlaceBesideOverlay(w);
        w.SetSessions(_lastSessions);
        w.StartSessionRequested += path =>
        {
            var session = NewSessionWindow();
            session.Show();
            ForceFront(session);
            session.StartNew(path);
        };
        return w;
    }

    // Opens a big window on the overlay's monitor in the space beside the overlay (never underneath it, docked or
    // floating), shrunk to fit that space. The work area is read live from the OS: Avalonia's cached one goes stale
    // across the docked column's own edge reservation (see UpdateBasketballAnchor).
    private void PlaceBesideOverlay(Window w)
    {
        if (_overlay is null || (_overlay.Screens.ScreenFromWindow(_overlay) ?? _overlay.Screens.Primary) is not { } screen) return;
        double scale = screen.Scaling > 0 ? screen.Scaling : 1;
        var overlay = new PixelRect(_overlay.Position, PixelSize.FromSize(_overlay.Bounds.Size, scale));
        var wa = screen.WorkingArea;
        if (PlatformServices.WindowChrome.GetMonitorGeometryAt(overlay.X + overlay.Width / 2, overlay.Y + overlay.Height / 2) is { } live)
            wa = new PixelRect(live.WorkX, live.WorkY, live.WorkWidth, live.WorkHeight);
        var r = PlacementMath.BesideOverlay((wa.X, wa.Y, wa.Width, wa.Height),
            _overlay.IsVisible ? (overlay.X, overlay.Y, overlay.Width, overlay.Height) : null,
            (int)(w.Width * scale), (int)(w.Height * scale), (int)(w.MinWidth * scale), (int)(16 * scale));
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Position = new PixelPoint(r.X, r.Y);
        w.Width = r.W / scale;
        w.Height = r.H / scale;
    }

    private void OnOpenMarkdown(ClaudeSession session)
    {
        // "Active" = the session is live and may still be writing to these files, so the editor warns
        // before overwriting one that changed on disk. Idle / finished sessions don't.
        bool isActive = session.Status is SessionStatus.Running or SessionStatus.AwaitingInput;
        _markdownWindow = WindowHost.ShowOrFocus(_markdownWindow,
            () => new MarkdownWindow(_appSettings ?? AppSettings.Load()),
            () => _markdownWindow = null,
            w => w.Retarget(session.Cwd, session.SessionId, session.DisplayName, isActive));
    }

    // A session UI file reference wants a specific file opened in the Markdown viewer. Reuses the one viewer
    // window: retarget it at the session's cwd (so the project pane populates), then open the chosen file.
    private void OpenSessionFileInViewer(SessionWindow w, string absPath)
    {
        var s = w.Session;
        OpenFileInViewer(s?.Cwd ?? "", s?.SessionId ?? "", s?.IsRunning ?? false, absPath);
    }

    // Opens (or focuses) the one Markdown viewer on a file, pointed at the owning session's cwd/id. Shared by
    // the live session UI and the read-only history viewer (which passes the transcript entry's context).
    private void OpenFileInViewer(string cwd, string sessionId, bool isActive, string absPath)
    {
        _markdownWindow = WindowHost.ShowOrFocus(_markdownWindow,
            () => new MarkdownWindow(_appSettings ?? AppSettings.Load()),
            () => _markdownWindow = null,
            mw =>
            {
                if (cwd.Length > 0)
                    mw.Retarget(cwd, sessionId, System.IO.Path.GetFileName(cwd.TrimEnd('\\', '/')), isActive);
                mw.OpenPath(absPath);
            });
    }

    private void ViewSessionFileDiff(SessionWindow w, string absPath)
    {
        var s = w.Session;
        ViewFileDiff(s?.Cwd ?? System.IO.Path.GetDirectoryName(absPath) ?? "", s?.IsRunning ?? false, absPath);
    }

    // A file reference's "View diff": reuse the one git Tree window, pointed at the owning session's cwd and
    // asked to land on the chosen file. Shared by the live session UI and the read-only history viewer.
    private void ViewFileDiff(string cwd, bool isActive, string absPath)
    {
        if (cwd.Length == 0) cwd = System.IO.Path.GetDirectoryName(absPath) ?? "";
        string title = cwd.Length > 0 ? System.IO.Path.GetFileName(cwd.TrimEnd('\\', '/')) : "Changes";
        _treeWindow = WindowHost.ShowOrFocus(_treeWindow,
            NewTreeWindow,
            () => _treeWindow = null,
            tw => tw.Retarget(cwd, title, null, isActive, focusPath: absPath));
    }

    // Opens (or focuses) the to-do list window. Edits flow through the shared TodoStore; an edit there
    // saves and re-runs the poller so the overlay strip and reminders track it — see the onChanged callback.
    private void OpenTodos()
    {
        _todoStore ??= TodoStore.Load();
        _todoWindow = WindowHost.ShowOrFocus(_todoWindow,
            () => new TodoWindow(_todoStore, () => _todoHost?.RefreshNow()),
            () => _todoWindow = null,
            w => w.Retarget());
    }

    // Opens (or focuses) the GitHub alerts list. It renders the host's snapshot and re-renders on its Changed.
    private void OpenGitHubAlerts()
    {
        if (_gitHubHost is not { } host) return;
        _gitHubWindow = WindowHost.ShowOrFocus(_gitHubWindow,
            () => new GitHubAlertsWindow(host) { StartSessionRequested = OpenPrSession },
            () => _gitHubWindow = null,
            w => w.Retarget());
    }

    // "Start session" on a dashboard card: the dialog asks how the PR is checked out (none, or the user's clone with a
    // new / existing / no worktree) and the prompt, prepares the folder, then starts an ordinary Perch-controlled
    // session named after the PR, sends the prompt and opens its window — or copies the terminal command instead. See
    // docs/github-dashboard-plan.md (parts 3 and 5).
    private void OpenPrSession(GhPrItem item)
    {
        var active = ActiveSessionIds();
        var slug = GitRemote.FromPullRequestUrl(item.Pr.Url)?.Slug ?? item.Pr.Repo;
        string? remembered = null, rememberedLayout = null;
        _appSettings?.GitHubRepoCheckouts?.TryGetValue(slug, out remembered);
        _appSettings?.GitHubRepoWorktreeLayouts?.TryGetValue(slug, out rememberedLayout);
        var w = new PrSessionWindow(item,
            knownFolders: () => SessionHistory.DistinctFolders(SessionHistory.ListAll(active)),
            remembered: remembered,
            rememberedLayout: rememberedLayout,
            remember: (repo, folder) =>
            {
                if (_appSettings is not { } s) return;
                var map = s.GitHubRepoCheckouts ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (map.TryGetValue(repo, out var had) && had == folder) return;
                map[repo] = folder;
                s.GitHubRepoCheckouts = map;
                s.Save();
            },
            // A worktree strategy picked for the repo; null = back to the inferred one, so forget it.
            rememberLayout: (repo, template) =>
            {
                if (_appSettings is not { } s) return;
                var map = s.GitHubRepoWorktreeLayouts ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (template is null ? !map.Remove(repo) : map.TryGetValue(repo, out var had) && had == template) return;
                if (template is not null) map[repo] = template;
                s.GitHubRepoWorktreeLayouts = map.Count > 0 ? map : null;
                s.Save();
            },
            rules: () => _appSettings?.AccountRules,
            expected: () => _appSettings?.ExpectedAccounts,
            launch: LaunchPrSession,
            customTemplates: _appSettings?.PrSessionCustomTemplates,
            // The "⋯" menu's Save as / Rename / Save / Delete: the whole list, written back at once.
            saveCustomTemplates: list =>
            {
                if (_appSettings is not { } s) return;
                s.PrSessionCustomTemplates = list.Count > 0 ? list : null;
                s.Save();
            });
        if (_gitHubWindow is { IsVisible: true } owner) w.Show(owner);
        else w.Show();
    }

    // Starts the PR session, names it (/rename, which the CLI records in the transcript so the name survives a resume),
    // hands it the prompt — the CLI queues the two in order — and opens its window. Null on success, else the error
    // line to show in the dialog.
    private string? LaunchPrSession(PrSessionLaunch launch)
    {
        try
        {
            var session = StartPerchSession(new Services.SessionLaunchOptions(
                launch.Cwd, PermissionMode: launch.PermissionMode, ConfigDir: launch.ConfigDir));
            session.SendPrompt($"/rename {launch.Title}");
            session.SendPrompt(launch.Prompt);
            var w = NewSessionWindow();
            w.Show();
            w.Attach(session);
            ForceFront(w);
            return null;
        }
        catch (Exception ex)
        {
            return $"Couldn't start the session: {ex.Message}";
        }
    }

    // Pushes the feeds engine's heads onto the overlay row, with icons from the off-thread decode cache.
    private void PushFeedsRow()
    {
        if (_overlay is null || _feedsHost is null) return;
        var heads = _feedsHost.Current.Heads
            .Select(h => new OverlayCanvas.FeedHeadView(h.SubId, h.Title, _feedIcons.Get(h.IconPath), h.UnreadCount,
                h.LatestTitle, h.LatestUtc, h.Error, h.SiteUrl))
            .ToList();
        _overlay.Canvas.SetFeedsRow(heads);
    }

    // A check brought new entries (never a priming fetch): toast them, batched per feed (FeedNotice), when the user
    // asked for feed notifications. NotifyOnFeedEntry is playful, so Quiet mode masks it on Effective; the master
    // switch and Do Not Disturb hold them too. A click plays that feed's story (OnToastAction).
    private void OnFeedsArrived(IReadOnlyList<Perch.Feeds.FeedArrivals> arrivals)
    {
        if (Effective is not { NotificationsEnabled: true, NotifyOnFeedEntry: true } || _notifier is null) return;
        bool dnd;
        try { dnd = PlatformServices.DoNotDisturb.IsActive; } catch { dnd = false; }
        if (dnd) return;
        foreach (var t in Perch.Feeds.FeedNotice.Build(arrivals))
            _notifier.ShowAction(t.Title, t.Body, ToastLevel.Info, FeedToastPrefix + (t.SubId ?? ""));
    }

    private const string FeedToastPrefix = "feed:";
    private const string LoginToastPrefix = "login:";

    // An action toast was clicked. "feed:<id>" plays that feed ("feed:" alone, the first with news); "login:<root>"
    // opens the login terminal for that config dir.
    private void OnToastAction(string action)
    {
        if (action.StartsWith(FeedToastPrefix, StringComparison.Ordinal))
        {
            var id = action[FeedToastPrefix.Length..];
            OpenFeedStory(id.Length > 0 ? id : null);
        }
        else if (action.StartsWith(SprigToastPrefix, StringComparison.Ordinal))
        {
            OnSprigOpenRequested(_sprigHost?.Status.Find(action[SprigToastPrefix.Length..]));
        }
        else if (action.StartsWith(LoginToastPrefix, StringComparison.Ordinal)
                 && ClaudeConfigSet.Instance.ForRoot(action[LoginToastPrefix.Length..]) is { } dir)
        {
            OpenLoginTerminal(dir);
        }
    }

    // The sign-in refresher found an account's login dead: say so once (the overlay's button stays until it's fixed).
    // Held by the notifications master switch like every other toast, but not by Quiet mode — it isn't playful.
    private void OnLoginLost(ClaudeConfigDir dir, string reason)
    {
        // Which usage row carries the button: the dir's own, or the account's it's merged into. Logged because a button
        // on no row is otherwise invisible, with only the toast to show for it.
        static bool Is(ClaudeConfigDir a, ClaudeConfigDir b) => ClaudeConfigDir.PathComparer.Equals(a.RealRoot, b.RealRoot);
        var rows = _usageHost?.Last ?? [];
        var row = rows.FirstOrDefault(r => Is(r.Dir, dir)) ?? rows.FirstOrDefault(r => r.Merged.Any(m => Is(m, dir)));
        DiagnosticLog.Append("signin.log", row is not null ? $"{dir.Label}: button on usage row {row.Dir.Label}"
            : rows.Count == 0 ? $"{dir.Label}: usage not read yet; the button appears with the first reading"
            : $"{dir.Label}: on no usage row (rows: {string.Join(", ", rows.Select(r => $"{r.Dir.Label}[{string.Join("+", r.Merged.Select(m => m.Label))}]"))})");

        if (Effective is not { NotificationsEnabled: true } || _notifier is null) return;
        var name = row is not null && Is(row.Dir, dir) ? row.Header : dir.DisplayLabel ?? dir.Label;
        _notifier.ShowAction($"Claude login required - {name}",
            $"{reason} Perch won't log in for you. Click to run claude auth login in a terminal.",
            ToastLevel.Warning, LoginToastPrefix + dir.RealRoot);
    }

    // Watches exactly the dirs that need a login: those the refresher found dead, plus any account whose own login clock
    // has lapsed (shown even with the refresher off). A merged dir only ever needs one through the refresher.
    private void SyncCredentialWatch()
    {
        if (_credentialWatch is null) return;
        var dead = _signInHost?.LoginRequired ?? new Dictionary<string, string>();
        var dirs = ClaudeConfigSet.Instance.All.Where(d => dead.ContainsKey(d.RealRoot)).ToList();
        var noReasons = new Dictionary<string, string>();
        var now = DateTime.Now;
        foreach (var row in _usageHost?.Last ?? [])
            if (row.LoginNeed(noReasons, now) is { } need)
                dirs.Add(need.Dir);
        _credentialWatch.Watch(dirs);
    }

    // A watched credentials file changed: re-judge now. The refresher re-reads every dir and, on a recovered login,
    // raises Refreshed (which re-polls usage); with it off, re-poll usage directly so a lapsed login clock is re-read.
    private void OnCredentialsChanged()
    {
        if (_appSettings?.AutoRefreshSignIn == true) _signInHost?.Nudge();
        else if (_appSettings?.ShowUsage == true) _ = _usageHost?.RefreshAsync();
    }

    // "Login required" (the overlay button or its toast): a terminal running `claude auth login` under that account's
    // config dir. The primary inherits Perch's environment, as every launch does (SessionAccountChoice.InjectRootFor):
    // pinning ~/.claude explicitly would move Claude's .claude.json lookup.
    private void OpenLoginTerminal(ClaudeConfigDir dir)
    {
        string? configDir = dir.Equals(ClaudeConfigSet.Instance.Primary) ? null : dir.Root;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (PlatformServices.SessionLauncher.RunClaudeCommand(home, "auth login",
                _appSettings?.ReopenTerminal ?? TerminalApp.Auto, configDir))
        {
            _signInHost?.Nudge();
            return;
        }
        _notifier?.Show("Couldn't open a terminal",
            configDir is null
                ? "Run claude auth login in a terminal to log in again."
                : $"Run claude auth login in a terminal with CLAUDE_CONFIG_DIR set to {configDir} to log in again.",
            ToastLevel.Warning, null, null);
    }

    // A head (or the "+N" chip, null) was clicked: play its story in the one story window, opened centred on the
    // overlay's monitor.
    private void OpenFeedStory(string? subId)
    {
        if (_feedsHost is not { } host) return;
        _feedStoryWindow = WindowHost.ShowOrFocus(_feedStoryWindow,
            () =>
            {
                var w = new FeedStoryWindow(host, _feedIcons.Get);
                w.EditRequested += _ => OpenSettings("feeds");
                w.ImagesToggleRequested += SetFeedImages;
                w.SizeChosen += (width, height) =>
                {
                    if (_appSettings is not { } s) return;
                    s.FeedStoryWidthDip = Math.Round(width);
                    s.FeedStoryHeightDip = Math.Round(height);
                    s.Save();
                };
                SizeFeedStory(w);
                CenterOnOverlayScreen(w);
                return w;
            },
            () => _feedStoryWindow = null,
            w => w.Play(subId));
    }

    // A feed's "Show images" was switched from the story player: save it on the subscription and re-apply, so the
    // host's next snapshot carries it (the player rebuilds its card) and an open Settings page shows it.
    private void SetFeedImages(string subId, bool on)
    {
        if (_appSettings is not { Feeds: { } feeds } s || feeds.FirstOrDefault(f => f.Id == subId) is not { } sub) return;
        sub.ShowImages = on;
        s.Save();
        _feedsHost?.Apply(s);
        _settings?.ReloadFeeds();
    }

    // The story player opens at the size the user last left it (else its default), never bigger than the overlay's
    // screen allows — a size remembered on a large monitor mustn't overflow a laptop's.
    private void SizeFeedStory(FeedStoryWindow w)
    {
        double width = _appSettings?.FeedStoryWidthDip ?? FeedStoryWindow.DefaultWidth;
        double height = _appSettings?.FeedStoryHeightDip ?? FeedStoryWindow.DefaultHeight;
        if (_overlay is not null && (_overlay.Screens.ScreenFromWindow(_overlay) ?? _overlay.Screens.Primary) is { } screen)
        {
            double scale = screen.Scaling > 0 ? screen.Scaling : 1;
            width = Math.Min(width, screen.WorkingArea.Width / scale - 40);
            height = Math.Min(height, screen.WorkingArea.Height / scale - 40);
        }
        w.Width = Math.Max(FeedStoryWindow.MinSize.Width, width);
        w.Height = Math.Max(FeedStoryWindow.MinSize.Height, height);
    }

    // Centres a not-yet-shown window on the monitor the overlay is on (else the primary).
    private void CenterOnOverlayScreen(Window w)
    {
        if (_overlay is null || (_overlay.Screens.ScreenFromWindow(_overlay) ?? _overlay.Screens.Primary) is not { } screen) return;
        var wa = screen.WorkingArea;
        int physW = (int)Math.Round(w.Width * screen.Scaling), physH = (int)Math.Round(w.Height * screen.Scaling);
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Position = new PixelPoint(wa.X + Math.Max(0, (wa.Width - physW) / 2), wa.Y + Math.Max(0, (wa.Height - physH) / 2));
    }

    private void OpenAchievements() =>
        _achievementsWindow = WindowHost.ShowOrFocus(_achievementsWindow,
            () =>
            {
                var w = new AchievementsWindow(_appSettings ?? AppSettings.Load());
#if DEBUG
                w.PreviewReveal = u => ShowAchievementCards([u]);   // click a badge to test the reveal
#endif
                return w;
            }, () => _achievementsWindow = null);

    private void OpenFlightPath() =>
        _flightWindow = WindowHost.ShowOrFocus(_flightWindow, () => new FlightPathWindow(), () => _flightWindow = null);

    // "Analyse resource usage…" (overlay system strip / header). The window owns its recorder, so it only ever
    // samples between the user's Start and Stop.
    private void OpenResourceMonitor() =>
        _resourceWindow = WindowHost.ShowOrFocus(_resourceWindow,
            () => new ResourceMonitorWindow(_sensorHost, _appSettings, OnSensorPrefsChanged, () => Effective),
            () => _resourceWindow = null, w => w.SetSessions(_lastSessions));

    // ── Perch-controlled sessions (docs/session-ui-plan.md) ────────────────────────

    // Tray "New session…" / overlay "+ New session": a fresh window on its launcher. An idle launcher window
    // that's already open is reused rather than stacking blank ones.
    private void OpenSessionWindow()
    {
        // "New session" is transient, so it must come to the user — never drag the user across virtual
        // desktops to a launcher left elsewhere. Reuse an idle launcher only if it's already on the desktop
        // on screen (bringing it forward here); if the only idle one is off on another desktop, leave it be
        // and open a fresh launcher right here instead. (Moving a window across desktops via the shell is
        // unreliable for this window; not reusing sidesteps it entirely.)
        var idle = _sessionWindows.FirstOrDefault(w =>
            w.SessionId is null &&
            PlatformServices.VirtualDesktops.IsWindowOnCurrentDesktop(w.TryGetPlatformHandle()?.Handle ?? 0));
        if (idle is not null)
        {
            if (idle.WindowState == WindowState.Minimized) idle.WindowState = WindowState.Normal;
            idle.Show();
            ForceFront(idle);
            idle.LoadRecents(ActiveSessionIds());
            return;
        }
        var w = NewSessionWindow();
        w.Show();
        ForceFront(w);
        w.LoadRecents(ActiveSessionIds());
    }

    // Elevate / CLI --resume: a session already driving that id gets its view shown, else a new window
    // opens straight onto a resume of it.
    private void OpenSessionResume(string sessionId, string cwd, MonitorGeometry? origin = null)
    {
        if (_perchSessions.FirstOrDefault(s => s.SessionId == sessionId) is { } existing)
        {
            ShowSessionView(existing);
            return;
        }
        var w = NewSessionWindow();
        PlaceOnLaunchMonitor(w, origin);
        w.Show();
        w.ResumeSession(sessionId, cwd);
        ForceFront(w);
    }

    // /resume "resume here": swap window `w` to the picked session. If it's already a live Perch session, just
    // view it here; otherwise resume it in place (the previous session keeps running, reachable from its row).
    private void ResumeIntoWindow(SessionWindow w, string sessionId, string cwd)
    {
        if (_perchSessions.FirstOrDefault(s => s.SessionId == sessionId) is { IsRunning: true } existing)
        {
            w.Attach(existing);
            BringToFront(w);
            return;
        }
        w.ResumeReplace(sessionId, cwd);
    }

    // CLI `perch [dir]`: a fresh session started directly in the folder.
    private void OpenSessionNew(string cwd, string? model, string? mode, MonitorGeometry? origin = null)
    {
        var w = NewSessionWindow();
        PlaceOnLaunchMonitor(w, origin);
        w.Show();
        w.StartNew(cwd, model, mode);
        ForceFront(w);
    }

    // Positions a not-yet-shown session window centred on the monitor the CLI launch came from (the terminal's
    // monitor, sampled in the launching process and carried in the intent). No hint → leave the window's own
    // CenterScreen default. The hint's bounds/work area are physical pixels in this machine's virtual-desktop
    // space, so they're valid to position against directly; we size the window in physical pixels using the
    // target monitor's scale so the centring is right even across a DPI boundary.
    private static void PlaceOnLaunchMonitor(SessionWindow w, MonitorGeometry? origin)
    {
        if (origin is not { } m || m.WorkWidth <= 0 || m.WorkHeight <= 0) return;
        double scale = m.Scale > 0 ? m.Scale : 1.0;
        int physW = (int)Math.Round(w.Width * scale);
        int physH = (int)Math.Round(w.Height * scale);
        int x = m.WorkX + Math.Max(0, (m.WorkWidth - physW) / 2);
        int y = m.WorkY + Math.Max(0, (m.WorkHeight - physH) / 2);
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Position = new PixelPoint(x, y);
    }

    // The window viewing `session`, brought forward (Activate follows it to its virtual desktop), or a new
    // view when the user had closed it. Prefers an idle launcher window over stacking another.
    private void ShowSessionView(Services.PerchSession session)
    {
        var w = _sessionWindows.FirstOrDefault(x => ReferenceEquals(x.Session, session))
             ?? _sessionWindows.FirstOrDefault(x => x.Session is null);
        if (w is null)
        {
            w = NewSessionWindow();
            w.Show();
        }
        w.Attach(session);
        BringToFront(w);
    }

    private SessionWindow NewSessionWindow()
    {
        var w = new SessionWindow
        {
            // Refuse-if-live oracle: the monitor's latest roster (terminal-hosted sessions with a live PID).
            LiveLookup = id => _lastSessions.FirstOrDefault(s => s.SessionId == id),
            StartRequested = StartPerchSession,
            DormantRequested = OpenDormantPerchSession,
            // Live account guardrails so the launcher's account selector reflects the current rules.
            AccountRulesProvider = () => _appSettings?.AccountRules,
            ExpectedAccountsProvider = () => _appSettings?.ExpectedAccounts,
            TerminalProvider = () => _appSettings?.ReopenTerminal ?? TerminalApp.Auto,
        };
        // The context readout mirrors the floating overlay's context-pressure thresholds so the two read alike
        // (same thermometer glyph, same colour at the same fill).
        var cs = Effective;
        w.SetContextPressureConfig(cs.ContextPressureYellowPercent,
            cs.ContextPressureOrangePercent, cs.ContextPressureRedPercent);
        w.SetAutoCompactConfig(cs.SessionAutoCompactEnabled, cs.SessionAutoCompactThresholdPercent);
        // /usage overlay reads the same account rate-limit data the floating strip does — the tray's cached
        // last reading, with a forced fetch on open/Refresh (works even when the overlay usage strip is off) — for the
        // account the window's session runs under.
        w.UsageProvider = () => _usageHost?.UsageFor(w.AccountConfigDir) ?? UsageInfo.Empty;
        w.UsageRefresh = async () =>
        {
            if (_usageHost is null) return UsageInfo.Empty;
            await _usageHost.RefreshAsync();
            return _usageHost.UsageFor(w.AccountConfigDir);
        };
        // Mirror the overlay's enabled, actionable glyphs as quick-action buttons above the composer.
        w.SetComposerActions(BuildComposerActions(w));
        // The /autocompact modal changed the Perch auto-compaction setting: persist it and push it to every
        // open session window so they all agree.
        w.AutoCompactChanged += (enabled, threshold) =>
        {
            if (_appSettings is { } s)
            {
                s.SessionAutoCompactEnabled = enabled;
                s.SessionAutoCompactThresholdPercent = threshold;
                s.Save();
            }
            foreach (var sw in _sessionWindows) sw.SetAutoCompactConfig(enabled, threshold);
        };
        // Every session window shares one zoom: a step in one is saved and applied to the rest.
        w.SetZoom(_appSettings?.SessionZoom ?? ViewZoom.Default);
        w.ZoomChanged += zoom =>
        {
            if (_appSettings is { } s) { s.SessionZoom = zoom; s.Save(); }
            foreach (var sw in _sessionWindows) if (!ReferenceEquals(sw, w)) sw.SetZoom(zoom);
        };
        w.NewSessionRequested += OpenSessionWindow;
        w.OpenSettingsRequested += page => OpenSettings(page);   // e.g. /theme → Settings → Appearance
        // /resume overlay pick: replace this window's view (default), or open a separate window (Shift+Enter).
        w.ResumeSessionRequested += (id, cwd, newWindow) =>
        {
            if (newWindow) OpenOrFocus(id, cwd, SessionOpenTarget.Window);
            else ResumeIntoWindow(w, id, cwd);
        };
        w.ActiveSessionIdsProvider = ActiveSessionIds;           // mark sessions live in the resume overlay
        // File references in the session UI: open a Markdown file in the viewer, or a file's diff in the tree.
        w.OpenFileInViewerRequested += path => OpenSessionFileInViewer(w, path);
        w.ViewFileDiffRequested += path => ViewSessionFileDiff(w, path);
        w.ComposerOverflowRequested += anchor => ShowComposerOverflowMenu(anchor, w);   // "…" activate menu
        w.ForkRequested += OpenForkedSession;
        // A background session needing a decision (permission / question / plan) raises a desktop toast.
        w.AttentionRequested += (title, body) => _notifier?.Show(title, body, ToastLevel.Warning, null, null);
        w.RoostView = RoostView;   // …unless the Roost already has it on screen
        _sessionWindows.Add(w);
        w.Closed += (_, _) =>
        {
            _sessionWindows.Remove(w);
            // A dormant session has no process to keep alive: once nothing views it, drop it (its transcript stays
            // on disk). A woken one is a live session and outlives its windows, as before. Swept rather than read off
            // `w`, because the window has already detached its session by the time Closed fires.
            if (_perchSessions.RemoveAll(s => s.IsDormant && !_sessionWindows.Any(o => ReferenceEquals(o.Session, s))) > 0)
                RefoldRoost();
        };
        return w;
    }

    // A resumed session opened dormant (docs/session-recovery-plan.md, D4): its conversation shows, and claude starts
    // on the first send. Owned like a started session, so opening the same id again shows this one rather than a
    // twin that could wake into a second writer. The Roost shows it as a dormant pane (App.RoostDormant.cs); the overlay
    // once it wakes (the monitor sees its process then).
    private Services.PerchSession OpenDormantPerchSession(Services.SessionLaunchOptions options)
    {
        if (options.ResumeId is { } id && _perchSessions.FirstOrDefault(s => s.SessionId == id && !s.HasEnded) is { } existing)
            return existing;
        // A Perch session Perch holds opens with the settings it last ran with, so a window's first send (which reads
        // them off the session) starts it the way it was running.
        if (ParkedEntry(options.ResumeId) is { } held)
            options = options with
            {
                Model = options.Model ?? held.Model,
                PermissionMode = options.PermissionMode ?? held.PermissionMode,
                Effort = options.Effort ?? held.Effort,
            };
        var session = Services.PerchSession.Dormant(options);
        _perchSessions.Add(session);
        Dispatcher.UIThread.Post(RefoldRoost);   // after the caller has attached it
        session.Ended += s =>
        {
            _perchSessions.Remove(s);
            _monitorHost?.Rescan();
        };
        session.Woke += s =>
        {
            HoldSession(s);   // live now: held like any started session
            _monitorHost?.Rescan();
        };
        session.Restarted += _ => _monitorHost?.Rescan();   // same session, new process: refresh its row promptly
        // "End session" in its window while it's still dormant: Perch stops holding it (the overlay row and Roost pane
        // go). Once it's woken, ending it goes through HoldSession's release instead.
        session.Released += s =>
        {
            if (s.IsDormant && s.SessionId is { } sid) EndDormant(sid);
        };
        return session;
    }

    // Builds the composer toolbar's overlay-mirrored quick actions for a given window. Two kinds:
    //   • The project note (settings-gated on ShowNotes) — the same line-drawn note glyph the overlay paints,
    //     but keyed to THIS session's project (its cwd) rather than the global scratch pad, since a note above
    //     a session's composer is naturally about that project. Unlike the floating UI (where a row's note
    //     glyph only appears once a note exists, with a right-click "Add note…" to create one) the composer
    //     has no right-click affordance, so the glyph shows whenever ShowNotes is on — click to add/edit.
    //     The to-dos surface and status-only glyphs (mode, context, PR/Jira…) and the quick-link app
    //     launchers aren't project-scoped, so they don't belong above a chat composer and aren't mirrored.
    //   • Session-specific glyphs that mirror what the floating overlay shows on this session's row — the
    //     published-Artifact glyph and the produced-Markdown glyph — added only when the attached session
    //     actually has them (looked up in the latest scan roster). These track the session live because the
    //     scan callback rebuilds the toolbar as the session produces artifacts / .md files.
    // The composer-native paperclip is added by the window itself.
    private IReadOnlyList<ComposerAction> BuildComposerActions(SessionWindow w)
    {
        var cs = Effective;
        var actions = new List<ComposerAction>();
        if (cs.ShowNotes && w.Cwd is { Length: > 0 } noteCwd)
            actions.Add(new ComposerAction("", "Project note", _ => OpenProjectNote(noteCwd),
                GlyphFactory: brush => new Views.NoteGlyph(brush)));

        // The session this window is viewing, as seen by the latest monitor scan (carries HasArtifacts /
        // HasProducedMarkdown / PullRequest / JiraTicket / ExternalNotify / RemoteControlled; the live
        // PerchSession itself doesn't compute those).
        var session = w.SessionId is { } id ? _lastSessions.FirstOrDefault(s => s.SessionId == id) : null;

        // The session-row integration glyphs, mirrored onto the composer alongside the note — each shown only
        // when this session actually has it and the integration is enabled, exactly as the floating overlay
        // row shows them (and they track live because RefreshComposerActions re-runs on every scan). PR and
        // Jira are deep-links; the external-notify and remote-control marks are indicators whose click mirrors
        // the overlay's secondary action (toggle the opt-in / show the QR code).
        if (cs.ShowPullRequests && session?.PullRequest is { } pr)
            actions.Add(new ComposerAction("", $"PR #{pr.Number} · {pr.State}{(pr.IsApproved ? " · approved" : "")} — open on GitHub · middle-click for a new window",
                _ => PlatformServices.UrlOpener.Open(pr.Url),
                GlyphFactory: _ => new Views.PrGlyph(pr.State, pr.ChecksRollup, pr.IsApproved),
                MiddleInvoke: _ => PlatformServices.UrlOpener.OpenInNewWindow(pr.Url)));

        if (cs.ShowJiraTicket && session?.JiraTicket is { } jira)
            actions.Add(new ComposerAction("", $"{jira.Key} — open in Jira · middle-click for a new window",
                _ => PlatformServices.UrlOpener.Open(jira.Url),
                GlyphFactory: _ => new Views.JiraGlyph(),
                MiddleInvoke: _ => PlatformServices.UrlOpener.OpenInNewWindow(jira.Url)));

        if (session is { ExternalNotify: true } notifySession)
            actions.Add(new ComposerAction("", "External notifications on for this session — click to turn off",
                _ => OnToggleExternalNotify(notifySession.SessionId),
                GlyphFactory: _ => new Views.MailGlyph()));

        // Shown once RC is on — either observed on disk (scan) or enabled in-process via Perch's control
        // request (RemoteControlEnabled, which lights the glyph immediately, before the next scan). Clicking
        // opens a small menu: show the QR again, or stop remote control.
        bool rcOn = (session?.RemoteControlled ?? false) || (w.Session?.RemoteControlEnabled ?? false);
        if (rcOn)
            actions.Add(new ComposerAction("", "Remote control — show the QR code or stop",
                anchor => ShowRemoteControlMenu(anchor, w),
                GlyphFactory: _ => new Views.RemoteGlyph()));

        if (session is { HasArtifacts: true })
        {
            var arts = session.Artifacts;
            string tip = arts.Count == 1
                ? "Artifact — click to open on claude.ai · middle-click for a new window"
                : $"Artifacts ({arts.Count}) — click to choose · middle-click for a new window";
            actions.Add(new ComposerAction("", tip,
                anchor => ShowArtifactMenu(anchor, arts),
                GlyphFactory: _ => new Views.ArtifactGlyph(),
                // Middle-click the glyph: a lone artifact opens straight in a new browser window (like the
                // floating UI); with several, open the picker so the specific one can be middle-clicked.
                MiddleInvoke: anchor =>
                {
                    if (arts.Count == 1) OpenArtifact(arts[0], newWindow: true);
                    else ShowArtifactMenu(anchor, arts);
                }));
        }
        if (session is { HasProducedMarkdown: true })
        {
            var s = session;
            actions.Add(new ComposerAction("", "Markdown files this session produced",
                _ => OnOpenMarkdown(s),
                GlyphFactory: _ => new Views.MarkdownGlyph()));
        }
        return actions;
    }

    // Pushes fresh composer actions to every open session window — called on each scan so a session that
    // starts publishing an Artifact or writing a .md file mid-conversation grows the matching glyph, exactly
    // as its floating-overlay row does. Cheap: a WrapPanel rebuild of a handful of buttons.
    private void RefreshComposerActions()
    {
        foreach (var w in _sessionWindows)
            w.SetComposerActions(BuildComposerActions(w));
    }

    // Push each open session window its own live ClaudeSession (matched by id) so its header strip can show
    // the same background sub-agents the overlay does. A window with no live session (the launcher, or an
    // ended one) gets null and hides the strip. Runs on the UI thread from the monitor scan callback.
    private void RefreshSessionActivity(IReadOnlyList<ClaudeSession> sessions)
    {
        foreach (var w in _sessionWindows)
        {
            var mine = w.SessionId is { } id ? sessions.FirstOrDefault(s => s.SessionId == id) : null;
            w.UpdateBackgroundActivity(mine);
        }
    }

    // The Artifact glyph's click: a small menu of this session's published Artifacts (title → open on
    // claude.ai), anchored to the toolbar button — the composer-toolbar counterpart of the overlay's
    // artifact picker. A single artifact still lists (a click never silently navigates). Matching the
    // floating UI, an item opens in the current browser on left-click and a fresh browser window on
    // middle-click (see OverlayCanvas.ShowArtifactPicker / WireMiddleClick).
    private void ShowArtifactMenu(Control anchor, IReadOnlyList<Artifact> artifacts)
    {
        if (artifacts.Count == 0) return;
        var menu = new MenuFlyout { Placement = PlacementMode.Top };
        foreach (var art in artifacts)
        {
            var captured = art;
            var item = new MenuItem { Header = art.Title is { Length: > 0 } t ? t : art.Url };
            item.Click += (_, _) => OpenArtifact(captured, newWindow: false);
            // Middle-click → new browser window. Tunnelled so it wins before the item's own routing, and it
            // dismisses the flyout itself since a middle-click isn't the menu's normal "invoke" gesture.
            item.AddHandler(global::Avalonia.Input.InputElement.PointerReleasedEvent, (_, e) =>
            {
                if (e.InitialPressMouseButton != global::Avalonia.Input.MouseButton.Middle) return;
                menu.Hide();
                OpenArtifact(captured, newWindow: true);
                e.Handled = true;
            }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
            menu.Items.Add(item);
        }
        menu.ShowAt(anchor);
    }

    // The remote-control glyph's menu: re-show the claude.ai QR, or stop remote control. The QR URL is the
    // one the CLI's remote_control ack returned (PerchSession.RemoteControlUrl); if that's unknown (RC seen
    // only on disk) fall back to the bridge-id deep link the overlay uses.
    private void ShowRemoteControlMenu(Control anchor, SessionWindow w)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.Top };
        string? url = w.Session?.RemoteControlUrl;
        if (string.IsNullOrEmpty(url) && w.SessionId is { } id
            && _lastSessions.FirstOrDefault(x => x.SessionId == id)?.BridgeSessionId is { Length: > 0 } bridge)
            url = $"https://claude.ai/code/{bridge}";

        if (!string.IsNullOrEmpty(url))
        {
            var capUrl = url;
            var qr = new MenuItem { Header = "Show QR code" };
            qr.Click += (_, _) => ShowQrCode("Remote control", capUrl, TopLevel.GetTopLevel(anchor) as Window);
            menu.Items.Add(qr);
        }
        var stop = new MenuItem { Header = "Stop remote control" };
        stop.Click += (_, _) => w.Session?.RequestRemoteControl(false);
        menu.Items.Add(stop);
        menu.ShowAt(anchor);
    }

    // The composer toolbar's "…" overflow: activate features whose glyph isn't showing yet — remote control,
    // this session's external notifications, and a jump to the git history. Built per-open from live state so
    // each entry reads on/off correctly.
    private void ShowComposerOverflowMenu(Control anchor, SessionWindow w)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.Top };
        var s = w.Session;
        var scan = w.SessionId is { } id ? _lastSessions.FirstOrDefault(x => x.SessionId == id) : null;

        // Remote control (live session only — it's a control request to the running process).
        if (s is { IsRunning: true })
        {
            bool on = s.RemoteControlEnabled || (scan?.RemoteControlled ?? false);
            var rc = new MenuItem { Header = on ? "Stop remote control" : "Turn on remote control" };
            rc.Click += (_, _) => s.RequestRemoteControl(!on);
            menu.Items.Add(rc);
        }

        // Rewind and fork (docs/session-rewind-plan.md): any session Perch holds, live or dormant.
        if (s is { HasEnded: false })
        {
            var rewind = new MenuItem { Header = "Rewind…" };
            rewind.Click += (_, _) => w.OpenRewind();
            menu.Items.Add(rewind);
            var fork = new MenuItem { Header = "Fork into a new session" };
            fork.Click += (_, _) => w.ForkSession();
            menu.Items.Add(fork);
        }

        // External notifications for this session — the per-session opt-in when the feature is on globally,
        // else a jump to set it up.
        if (scan is { } sc && _appSettings?.ExternalNotificationsEnabled == true)
        {
            var sid = sc.SessionId;
            bool on = sc.ExternalNotify;
            var n = new MenuItem { Header = on ? "Stop external notifications" : "Send external notifications" };
            n.Click += (_, _) => OnToggleExternalNotify(sid);
            menu.Items.Add(n);
        }
        else
        {
            var n = new MenuItem { Header = "Set up external notifications…" };
            n.Click += (_, _) => OpenSettings("notify");
            menu.Items.Add(n);
        }

        // Git history for this session's working directory (reuses the one Tree window).
        var git = new MenuItem { Header = "Git graph" };
        git.Click += (_, _) => OpenGitHistoryForSession(w);
        menu.Items.Add(git);

        menu.ShowAt(anchor);
    }

    // Opens/focuses the git Tree window on a session window's working directory (the "Git graph"
    // overflow entry). Mirrors ViewSessionFileDiff without a specific file to land on.
    private void OpenGitHistoryForSession(SessionWindow w)
    {
        var s = w.Session;
        string cwd = s?.Cwd ?? w.Cwd;
        if (string.IsNullOrEmpty(cwd)) return;
        string title = System.IO.Path.GetFileName(cwd.TrimEnd('\\', '/'));
        bool isActive = s?.IsRunning ?? false;
        _treeWindow = WindowHost.ShowOrFocus(_treeWindow,
            NewTreeWindow,
            () => _treeWindow = null,
            tw => tw.Retarget(cwd, title.Length > 0 ? title : "Changes", null, isActive));
    }

    // Starts and owns a Perch-driven session; the window that asked attaches to the result. The session
    // outlives its windows: it leaves the roster only when its process ends. Rescans so the overlay picks up
    // the new row (and the ended one's removal) promptly.
    private Services.PerchSession StartPerchSession(Services.SessionLaunchOptions options)
    {
        var session = Services.PerchSession.Start(options);
        _perchSessions.Add(session);
        session.Ended += s =>
        {
            _perchSessions.Remove(s);
            _monitorHost?.Rescan();
        };
        session.Restarted += _ => _monitorHost?.Rescan();   // same session, new process: refresh its row promptly
        HoldSession(session);   // in the ledger, so it comes back dormant if Perch closes first
        _monitorHost?.Rescan();
        return session;
    }

    // A fork (docs/session-rewind-plan.md, R5) runs as a new session in a window of its own, beside the original.
    // The fork claims a fresh id up front, so the source session and its lock are never touched.
    private void OpenForkedSession(Services.SessionLaunchOptions options, string? prefill,
        IReadOnlyList<Perch.Data.Control.MessageAttachment>? attachments)
    {
        Services.PerchSession session;
        try { session = StartPerchSession(options); }
        catch (Exception ex)
        {
            _notifier?.Show("Couldn't fork the session", ex.Message, ToastLevel.Warning, null, null);
            return;
        }
        var w = NewSessionWindow();
        w.Show();
        w.Attach(session);
        if (prefill is { Length: > 0 }) w.PrefillComposer(prefill, attachments);
        BringToFront(w);
    }

    private HashSet<string> ActiveSessionIds() => new(_lastSessions.Select(s => s.SessionId));

    // Pipe-server callback (worker thread): act on the CLI's request on the UI thread, once the monitor has
    // scanned (so a running session is recognised), and report what happened.
    private Task<ControlReply> HandleControlIntent(SessionOpenIntent intent)
    {
        var tcs = new TaskCompletionSource<ControlReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() => AfterFirstScan(() =>
        {
            try
            {
                OpenSessionIntent(intent).ContinueWith(t => tcs.TrySetResult(t.IsCompletedSuccessfully
                    ? ReplyFor(t.Result)
                    : new ControlReply(false, $"Perch couldn't open the session: {t.Exception?.GetBaseException().Message}",
                        ControlAction.Failed)), TaskScheduler.Default);
            }
            catch (Exception ex)
            {
                tcs.TrySetResult(new ControlReply(false, $"Perch couldn't open the session: {ex.Message}", ControlAction.Failed));
            }
        }));
        return tcs.Task;
    }

    // The CLI prints the message; a caller such as Remembar words its own from the action.
    private static ControlReply ReplyFor(ControlAction action) => action switch
    {
        ControlAction.Focused => new(true, "Brought it forward.", action),
        ControlAction.NoWindow => new(false, "It's running, but has no window on screen to bring forward.", action),
        ControlAction.Terminal => new(true, "Resuming it in a terminal.", action),
        ControlAction.Copied => new(true, "Couldn't start a terminal, so the resume command is on the clipboard.", action),
        ControlAction.Failed => new(false, "Perch couldn't open the session.", action),
        _ => new(true, "Opening in Perch.", action),
    };

    // Maps a claude-shaped request onto the session windows: a specific id resumes (in the CLI's cwd, as
    // claude itself would) or, when it's running, is brought forward; a bare --resume opens the launcher's
    // recents, -c continues the folder's most recent transcript (falling back to a fresh session when there is
    // none), else start fresh there. Completes with what was done.
    private Task<ControlAction> OpenSessionIntent(SessionOpenIntent intent)
    {
        if (intent.ResumeId is { } id)
            return Task.FromResult(OpenOrFocus(id, intent.Cwd, intent.Target, intent.OriginMonitor));
        if (intent.PickResume)
        {
            OpenSessionWindow();
            return Task.FromResult(ControlAction.Opened);
        }
        if (intent.Continue)
        {
            var done = new TaskCompletionSource<ControlAction>(TaskCreationOptions.RunContinuationsAsynchronously);
            var active = ActiveSessionIds();
            Task.Run(() => SessionHistory.ListAll(active)).ContinueWith(t =>
            {
                var latest = t.IsCompletedSuccessfully
                    ? t.Result.FirstOrDefault(e => !e.IsActive && string.Equals(
                        e.Cwd.TrimEnd('\\', '/'), intent.Cwd.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    : null;
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        if (latest is not null)
                            done.TrySetResult(OpenOrFocus(latest.SessionId, latest.Cwd, intent.Target, intent.OriginMonitor));
                        else
                        {
                            OpenSessionNew(intent.Cwd, intent.Model, intent.PermissionMode, intent.OriginMonitor);
                            done.TrySetResult(ControlAction.Opened);
                        }
                    }
                    catch (Exception ex) { done.TrySetException(ex); }
                });
            }, TaskScheduler.Default);
            return done.Task;
        }
        OpenSessionNew(intent.Cwd, intent.Model, intent.PermissionMode, intent.OriginMonitor);
        return Task.FromResult(ControlAction.Opened);
    }

    // The one "open this session" rule (SessionOpenRouting, docs/remembar-sessions-proposal.md): a session Perch
    // holds shows its view, one running anywhere else is brought forward rather than resumed a second time, and only
    // one nobody runs opens, in a session window or a new terminal as asked.
    private ControlAction OpenOrFocus(string sessionId, string cwd, SessionOpenTarget target, MonitorGeometry? origin = null)
    {
        bool perchHolds = _perchSessions.Any(s => s.SessionId == sessionId);
        var live = _lastSessions.FirstOrDefault(s => s.SessionId == sessionId && !s.IsDormant);
        switch (SessionOpenRouting.Decide(perchHolds, live is not null, target))
        {
            case SessionOpenRoute.Focus:
                return FocusSessionCore(live!);
            case SessionOpenRoute.OpenTerminal:
                return TryReopenSession(cwd, sessionId) ? ControlAction.Terminal : ControlAction.Copied;
            case SessionOpenRoute.ShowPerchView:
                OpenSessionResume(sessionId, cwd, origin);
                return ControlAction.Focused;
            default:
                OpenSessionResume(sessionId, cwd, origin);
                return ControlAction.Opened;
        }
    }

    // Requests that need the live session list (a resume must know whether its session is running) wait for the
    // monitor's first scan, which lands a moment after start-up. Capped, so a scan that never comes can't swallow them.
    private bool _firstScanDone;
    private List<Action>? _afterFirstScan;
    private IDisposable? _firstScanCap;
    private static readonly TimeSpan FirstScanCap = TimeSpan.FromSeconds(5);

    private void AfterFirstScan(Action action)
    {
        if (_firstScanDone)
        {
            action();
            return;
        }
        (_afterFirstScan ??= []).Add(action);
        _firstScanCap ??= DispatcherTimer.RunOnce(FlushFirstScan, FirstScanCap);
    }

    private void FlushFirstScan()
    {
        if (_firstScanDone) return;
        _firstScanDone = true;
        _firstScanCap?.Dispose();
        _firstScanCap = null;
        var queued = _afterFirstScan;
        _afterFirstScan = null;
        if (queued is null) return;
        foreach (var a in queued)
        {
            try { a(); }
            catch (Exception ex) { LaunchLog.Write($"queued session request failed: {ex.Message}"); }
        }
    }

    // The reward for long-pressing the brand mark: the arcade chooser. It hands off to one of the three toys
    // below and closes as it does. All are reused like every other aux window.
    private void OpenArcade() =>
        _arcadeWindow = WindowHost.ShowOrFocus(_arcadeWindow,
            () => new ArcadeMenuWindow(OpenInvaders, OpenFrogger, OpenWordle, OpenConnect4, OpenDrawWithPerch,
                basketballOn: () => _appSettings?.BasketballEnabled ?? false,
                toggleBasketball: ToggleBasketball),
            () => _arcadeWindow = null);

    // The arcade chooser's basketball card flips the same Whimsy toggle Settings does; the effective
    // re-apply hangs the hoop / packs the court away live.
    private void ToggleBasketball()
    {
        if (_appSettings is not { } s) return;
        s.BasketballEnabled = !s.BasketballEnabled;
        s.Save();
        ApplyEffectiveSettings();
    }

    private void OpenInvaders() =>
        _invadersWindow = WindowHost.ShowOrFocus(_invadersWindow, () => new SpaceInvadersWindow(), () => _invadersWindow = null);

    private void OpenFrogger() =>
        _froggerWindow = WindowHost.ShowOrFocus(_froggerWindow, () => new FroggerWindow(), () => _froggerWindow = null);

    // The daily Wordle keeps today's progress in AppSettings so it survives a restart; the window reads and
    // writes AppSettings.WordleState directly and saves after each guess.
    private void OpenWordle() =>
        _wordleWindow = WindowHost.ShowOrFocus(_wordleWindow, () => new WordleWindow(_appSettings!), () => _wordleWindow = null);

    // Connect 4: local hot-seat / vs-computer, plus — when Social is signed in — an online "Play a friend" mode
    // the window reaches via the lobby (see docs/connect4-plan.md). Passing the social client is what lights up
    // the "Play a friend" pill; local play works with or without it.
    private void OpenConnect4() =>
        _connect4Window = WindowHost.ShowOrFocus(_connect4Window, () => new Connect4Window(_social), () => _connect4Window = null);

    // Draw with Perch is online-only (a bot can't draw or guess), so the arcade card opens the lobby when Social
    // is signed in; otherwise it points the user at the Friends/sign-in window (see docs/draw-with-perch-plan.md).
    private void OpenDrawWithPerch()
    {
        if (_social is { Current: { SignedIn: true, Me: not null } })
            _drawLobbyWindow = WindowHost.ShowOrFocus(_drawLobbyWindow,
                () => new DrawWithPerchLobbyWindow(_social, OpenDrawGame, StartDrawChallenge),
                () => _drawLobbyWindow = null);
        else
            OpenFriends();   // sign in to Social first, then re-open the arcade
    }

    // Opens (or focuses) a draw game's board, reused per game id and pulled onto the current virtual desktop.
    private void OpenDrawGame(Perch.Social.DrawGameSummary game)
    {
        if (_social?.Current.Me is not { } me) return;
        var existing = _drawGameWindows.GetValueOrDefault(game.Id) ?? FindDrawGameWindow(game.Id, currentDesktopOnly: false);
        if (existing is not null) { BringToCurrentDesktop(existing); existing.Activate(); return; }
        var w = new DrawWithPerchWindow(_social, me.Id, game);
        w.GameChanged += () => _feedHost?.RefreshSoon();   // e.g. a resign drops the ✎ from the strip right away
        _drawGameWindows[game.Id] = w;
        w.Closed += (_, _) => _drawGameWindows.Remove(game.Id);
        w.Show();
    }

    // Opens the compose board to challenge a friend (you draw first, then the invite is sent).
    private void StartDrawChallenge(Perch.Social.Profile opponent)
    {
        if (_social?.Current.Me is not { } me) return;
        var w = new DrawWithPerchWindow(_social, me.Id, opponent);
        w.GameChanged += () => _feedHost?.RefreshSoon();
        w.Show();
    }

    // A game icon in the overlay's friends region was clicked — open (or focus, if already open) that game's
    // online board. Reused per game id so clicking twice doesn't stack duplicate windows.
    private void OpenOnlineGameFromOverlay(Perch.Social.GameSummary game)
    {
        if (_social?.Current.Me is not { } me) return;
        // Reuse an already-open board for this game (tracked here, or a lobby/compose one found by id) — and pull
        // it onto the virtual desktop you're on now, so it isn't left stranded on another desktop.
        var existing = _onlineGameWindows.GetValueOrDefault(game.Id) ?? FindGameWindow(game.Id, currentDesktopOnly: false);
        if (existing is not null) { BringToCurrentDesktop(existing); existing.Activate(); return; }
        var w = new Connect4Window(_social, me.Id, game);
        _onlineGameWindows[game.Id] = w;
        w.Closed += (_, _) => _onlineGameWindows.Remove(game.Id);
        w.Show();
    }

    // Moves a window onto the current virtual desktop (best-effort; no-op where virtual desktops don't apply).
    private static void BringToCurrentDesktop(Window w)
    {
        if (w.TryGetPlatformHandle() is { } h) PlatformServices.WindowChrome.MoveWindowToCurrentDesktop(h.Handle);
    }

    // A game invite in the overlay was accepted (opens the new game) or declined/cancelled (just removed).
    private async void OnGameRequestResponded(Perch.Social.GameRequest request, bool accept)
    {
        if (_social is null) return;
        try
        {
            if (accept)
            {
                var state = await _social.AcceptGameRequestAsync(request.Id);
                _feedHost?.RefreshSoon();
                OpenOnlineGameFromOverlay(state.Summary);   // jump straight into the accepted game
            }
            else
            {
                await _social.DeclineGameRequestAsync(request.Id);
                _feedHost?.RefreshSoon();
            }
        }
        catch { /* best-effort — a failed accept/decline just leaves the invite where it was */ }
    }

    // ── Transient inbox: Connect 4 invites / invite-responses / nudges ──────────────────────────────
    // These broadcasts only accelerate what the poll already surfaces (invites/games) or drive a fleeting toast
    // (nudge); the persisted rows remain authoritative, so a missed broadcast just means "a little slower".
    private void SetInboxActive(bool active)
    {
        if (active)
        {
            if (_inboxSub is null && _social is not null)
                _inboxSub = _social.SubscribeInbox(m => Dispatcher.UIThread.Post(() => OnInboxMessage(m)));
        }
        else { _inboxSub?.Dispose(); _inboxSub = null; }
    }

    private void OnInboxMessage(Perch.Social.InboxMessage m)
    {
        switch (m.Kind)
        {
            case Perch.Social.InboxKind.Nudge:
            case Perch.Social.InboxKind.DrawNudge:
                ShowNudge(m);
                break;
            default:
                // Invite / accepted / declined: pull the authoritative games + requests now so the overlay's
                // GAMES strip reflects it immediately instead of waiting for the next 60s feed tick.
                _feedHost?.RefreshSoon();
                break;
        }
    }

    // Floats a "your turn" bubble off the side of the nudged game's board (if it's open) or the overlay.
    private void ShowNudge(Perch.Social.InboxMessage m)
    {
        string handle = m.FromHandle is { Length: > 0 } h ? "@" + h : "Your opponent";
        string label = $"{handle} nudged you — your turn!";
        // Only anchor to a board that's on the virtual desktop you're actually looking at — otherwise the bubble
        // would float over empty space beside a board that lives on another desktop. Fall back to the overlay.
        Window? anchor = (Window?)FindGameWindow(m.GameId, currentDesktopOnly: true)
                         ?? (Window?)FindDrawGameWindow(m.GameId, currentDesktopOnly: true) ?? _overlay;
        if (anchor is null || !anchor.IsVisible) return;

        _nudgeBubble?.Close();
        var bubble = new NudgeBubbleWindow(() => _nudgeBubble = null);
        _nudgeBubble = bubble;

        double scale = anchor.RenderScaling <= 0 ? 1 : anchor.RenderScaling;
        bubble.Configure(tailRight: false, label);           // provisional (right side); size is side-independent
        double bw = bubble.Width * scale, bh = bubble.Height * scale;

        var pos = anchor.Position;
        double aw = anchor.Bounds.Width * scale, ah = anchor.Bounds.Height * scale;
        var screen = anchor.Screens.ScreenFromWindow(anchor) ?? anchor.Screens.Primary;
        double gap = 10 * scale;

        bool right = screen is null || pos.X + aw + gap + bw <= screen.Bounds.Right;
        if (!right) bubble.Configure(tailRight: true, label);  // bubble sits to the anchor's left instead

        int x = right ? (int)(pos.X + aw + gap) : (int)(pos.X - bw - gap);
        int y = (int)(pos.Y + (ah - bh) / 2);
        if (screen is not null)
        {
            x = Math.Clamp(x, screen.Bounds.X, Math.Max(screen.Bounds.X, screen.Bounds.Right - (int)bw));
            y = Math.Clamp(y, screen.Bounds.Y, Math.Max(screen.Bounds.Y, screen.Bounds.Bottom - (int)bh));
        }
        bubble.Position = new PixelPoint(x, y);
        bubble.Present();
    }

    // Any open Connect 4 board currently showing the given online game. With currentDesktopOnly, skips boards on
    // another virtual desktop (for anchoring a nudge bubble to a board the user can actually see right now);
    // without it, matches any board (for reusing/relocating a window when re-opening a game).
    private Connect4Window? FindGameWindow(Guid? gameId, bool currentDesktopOnly)
    {
        if (gameId is not { } id || id == Guid.Empty) return null;
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            foreach (var w in desktop.Windows)
            {
                if (w is not Connect4Window c || !c.IsVisible || c.CurrentGameId != id) continue;
                if (currentDesktopOnly && c.TryGetPlatformHandle() is { } h
                    && !PlatformServices.WindowChrome.IsWindowOnCurrentDesktop(h.Handle)) continue;
                return c;
            }
        return null;
    }

    // The Draw-with-Perch twin of FindGameWindow: any open Draw board showing the given game.
    private DrawWithPerchWindow? FindDrawGameWindow(Guid? gameId, bool currentDesktopOnly)
    {
        if (gameId is not { } id || id == Guid.Empty) return null;
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            foreach (var w in desktop.Windows)
            {
                if (w is not DrawWithPerchWindow d || !d.IsVisible || d.CurrentGameId != id) continue;
                if (currentDesktopOnly && d.TryGetPlatformHandle() is { } h
                    && !PlatformServices.WindowChrome.IsWindowOnCurrentDesktop(h.Handle)) continue;
                return d;
            }
        return null;
    }

    // "Show QR code" — a centred card with the session's remote-control deep-link QR. Only one is shown
    // at a time; opening another (or clicking away) closes the previous.
    private QrWindow? _qrWindow;
    private void ShowQrCode(ClaudeSession session)
    {
        if (string.IsNullOrEmpty(session.BridgeSessionId)) return;
        ShowQrCode(session.DisplayName, $"https://claude.ai/code/{session.BridgeSessionId}", _overlay);
    }

    // Shows a QR for an arbitrary title + URL — used by a rich session window's remote-control glyph, which
    // has the canonical claude.ai session URL straight from the CLI's remote_control ack. The card is centred
    // on the monitor of the window it was asked for from (the session window, or the overlay). Unowned, it
    // would land on the primary monitor.
    private void ShowQrCode(string title, string url, Window? near)
    {
        if (string.IsNullOrEmpty(url)) return;
        _qrWindow?.Close();
        _qrWindow = new QrWindow(title, url, near);
        _qrWindow.Closed += (_, _) => _qrWindow = null;
        _qrWindow.Show();
        _qrWindow.Activate();
    }

    // The "what's new" entries captured at startup (newer than the last-run version), or null if this
    // launch wasn't a post-update one. Shown once, then discarded.
    private System.Collections.Generic.IReadOnlyList<ChangelogSection>? _pendingChangelog;
    private ChangelogWindow? _changelogWindow;

    // Picks the changelog sections to surface on this launch: nothing unless the feature is on, we have a
    // prior version on record, and it differs from the current one — then only the sections in between.
    private static System.Collections.Generic.IReadOnlyList<ChangelogSection>? ResolvePendingChangelog(AppSettings settings)
    {
        if (!settings.ShowChangelogOnUpdate) return null;
        if (string.IsNullOrWhiteSpace(settings.LastSeenVersion)) return null; // fresh install — nothing to show
        if (settings.LastSeenVersion == AppInfo.Version) return null;         // same version — no update
        var markdown = ChangelogMarkdown.LoadEmbedded();
        if (markdown is null) return null;
        var sections = ChangelogParser.UnseenSince(markdown, settings.LastSeenVersion, AppInfo.Version);
        return sections.Count > 0 ? sections : null;
    }

    private void ShowChangelog(System.Collections.Generic.IReadOnlyList<ChangelogSection> sections)
    {
        string subhead = sections.Count == 1
            ? $"Updated to {sections[0].Display}."
            : $"Updated to {sections[0].Display} — {sections.Count} releases since {sections[^1].Display}.";
        DisplayChangelogWindow(subhead, sections);
    }

    private void DisplayChangelogWindow(string subhead, System.Collections.Generic.IReadOnlyList<ChangelogSection> sections)
    {
        _changelogWindow?.Close();
        _changelogWindow = new ChangelogWindow("What's new in Perch", subhead, sections, onSuppress: () =>
        {
            if (_appSettings is { } s) { s.ShowChangelogOnUpdate = false; s.Save(); }
        });
        _changelogWindow.Closed += (_, _) => _changelogWindow = null;
        _changelogWindow.Show();
        _changelogWindow.Activate();
    }

#if DEBUG
    // Debug preview: pop the "what's new" window for any (from, to] version range, exactly as a real
    // update from `from` to `to` would render it — including the empty case when nothing lies between.
    private void PreviewChangelogWindow(string fromVersion, string toVersion)
    {
        var markdown = ChangelogMarkdown.LoadEmbedded();
        if (markdown is null) return;
        var sections = ChangelogParser.UnseenSince(markdown, fromVersion, toVersion);
        string subhead = sections.Count == 0
            ? $"Nothing between {fromVersion} and {toVersion}."
            : $"Preview: {fromVersion} → {toVersion} ({sections.Count} release{(sections.Count == 1 ? "" : "s")}).";
        DisplayChangelogWindow(subhead, sections);
    }
#endif

    // "Enable/Disable external notifications" — flips the session's marker file (the same source of truth
    // the plugin's /afk toggles) and rescans so the mail glyph + menu wording refresh. Whether external
    // pushes actually fire on this marker is the Phase-3 notification pipeline's job; the opt-in itself
    // is just this file, so the toggle is wired now.
    private void OnToggleExternalNotify(string sessionId) => _monitorHost?.ToggleExternalNotify(sessionId);

    // "Add note…/Edit note…" from a session row — opens the sticky-note editor on the row's project note
    // (shared by every session in the same working directory), prefilled from the current note and re-read
    // for freshness, writing the result to the project's project.note sidecar (empty clears it). The note
    // shows as a glyph on every session row in that directory. Keyed by cwd so opening the note from a row
    // OR the project picker focuses the same window rather than stacking a duplicate. Best-effort: a closed
    // overlay mid-flow just no-ops.
    private void OnEditNote(ClaudeSession session)
    {
        if (_monitorHost is not { } host) return;
        OpenStickyNote("projnote:" + session.Cwd, () =>
            StickyNoteWindow.ForProject(
                session.ProjectName, host.ReadProjectNote(session.Cwd),
                text => host.SetProjectNote(session.Cwd, text)));
    }

    // The composer's project note — opens the sticky-note editor on the note shared by every session in the
    // given working directory (the same project.note sidecar the overlay's row note uses), prefilled and
    // re-read for freshness. Keyed by cwd so opening it from the composer, a session row, or the picker all
    // focus the same window. Best-effort: no monitor host yet just no-ops.
    private void OpenProjectNote(string cwd)
    {
        if (_monitorHost is not { } host) return;
        OpenStickyNote("projnote:" + cwd, () =>
            StickyNoteWindow.ForProject(
                PathLeaf.Of(cwd), host.ReadProjectNote(cwd),
                text => host.SetProjectNote(cwd, text)));
    }

    // The global scratch pad — opened from the note button leading the overlay's quick-links row. Multi-line
    // free text persisted in AppSettings (not tied to any session). A non-modal sticky note like the
    // per-session editor.
    private void OnOpenScratchPad()
    {
        var settings = _appSettings ??= AppSettings.Load();
        OpenStickyNote(ScratchNoteKey, () =>
            StickyNoteWindow.Global(settings.ScratchText, text =>
            {
                settings.ScratchText = string.IsNullOrWhiteSpace(text) ? null : text;
                settings.Save();
            }));
    }

    // Right-clicking the note button: a searchable list of every known project, so a note can be pinned to
    // one that has no live session. Enumerating reads a transcript head per project (the project-folder name
    // is a lossy encoding of the cwd, and a project note is keyed by the real cwd), so it runs off the UI
    // thread; the picker then shows on it. A single reused instance — a repeat request re-focuses it.
    private void OnOpenProjectNotePicker()
    {
        if (_overlay is not { } overlay) return;
        if (_projectPicker is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }

        System.Threading.Tasks.Task.Run(ProjectNoteCatalog.Enumerate)
            .ContinueWith(t =>
            {
                if (_overlay is not { } live) return; // overlay torn down mid-flight
                var picker = new ProjectNotePickerWindow(t.Result);
                picker.ProjectChosen += OnEditProjectNote;
                picker.Closed += (_, _) => { if (ReferenceEquals(_projectPicker, picker)) _projectPicker = null; };
                _projectPicker = picker;
                picker.Show(live);   // owned + non-modal, like the sticky notes
                picker.Activate();   // take focus so the search box is ready to type
            }, System.Threading.CancellationToken.None, System.Threading.Tasks.TaskContinuationOptions.OnlyOnRanToCompletion,
               System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
    }

    // A project chosen from the picker: open the sticky-note editor on its project note (prefilled from the
    // current note, re-read for freshness) and persist to the project's project.note sidecar. Keyed by cwd
    // so picking the same project again focuses the open note rather than stacking a duplicate.
    private void OnEditProjectNote(ProjectEntry entry)
    {
        if (_monitorHost is not { } host) return;
        OpenStickyNote("projnote:" + entry.Cwd, () =>
            StickyNoteWindow.ForProject(
                entry.ProjectName, host.ReadProjectNote(entry.Cwd),
                text => host.SetProjectNote(entry.Cwd, text)));
    }

    // Opens (or re-focuses) a sticky note, owned by the overlay so it stays above it and never falls
    // behind. Keyed so a repeat request focuses the live note rather than stacking a duplicate; new notes
    // cascade off the count already open. Wired into CloseAuxWindows via the tracking dictionary.
    private void OpenStickyNote(string key, Func<StickyNoteWindow> factory)
    {
        if (_overlay is not { } overlay) return;
        if (_noteWindows.TryGetValue(key, out var existing))
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }

        var note = factory();
        note.CascadeIndex = _noteWindows.Count;
        note.Closed += (_, _) => _noteWindows.Remove(key);
        _noteWindows[key] = note;
        note.Show(overlay); // owned + non-modal: above the overlay, but the overlay stays clickable
    }

    /// <summary>
    /// Opens Hypertree's map from the overlay's Hypertree strip. The work is a process launch that waits on
    /// Hypertree's tray, so it runs off the UI thread; the strip's own poll picks up wherever you jump to.
    /// </summary>
    /// <remarks>
    /// Failures are silent, like a failed quick-link launch — Hypertree having exited clears the strip on
    /// the next poll anyway. The one exception is a Hypertree too old to know <c>htree map</c> (BadUsage):
    /// that gets a toast, since otherwise the click would just do nothing and look like a Perch bug.
    /// </remarks>
    private void OnHypertreeMapRequested()
    {
        var status = _hypertreeHost?.Last;
        var cli = status?.Cli;
        var version = string.IsNullOrWhiteSpace(status?.Version) ? "This version" : $"Hypertree {status!.Version}";
        System.Threading.Tasks.Task.Run(() =>
        {
            if (HypertreeBridge.OpenMap(cli) != HypertreeJump.BadUsage) return;
            Dispatcher.UIThread.Post(() =>
                _notifier?.Show("Hypertree is too old",
                    $"{version} can't open its map from Perch. Update Hypertree to use this.",
                    ToastLevel.Info, null, null));
        });
    }

    /// <summary>Brings sprig's window up on a workspace (or as it is). A process launch, so off the UI thread;
    /// only a missing sprig is worth a toast, since otherwise the click would look like it did nothing.</summary>
    private void OnSprigOpenRequested(SprigWorkspace? workspace)
    {
        Task.Run(() =>
        {
            var result = SprigCli.Open(workspace);
            if (!result.Ok) Dispatcher.UIThread.Post(() => ShowSprigFailure("Couldn't open sprig", result, null));
        });
    }

    /// <summary>
    /// Runs a sprig action from the Sprig section's menu. Progress arrives on the watch stream, so success says
    /// nothing; a failure gets one toast. When sprig needs a person (an unapproved definition, missing inputs, a
    /// checkout another definition holds), sprig is opened on the workspace to sort it out there.
    /// </summary>
    private void OnSprigActionRequested(SprigWorkspace workspace, SprigAction action, string? app)
    {
        // Asked for from here, so say when it's up (SprigNotices); a stop or pause cancels the wait.
        if (action is SprigAction.Start or SprigAction.Restart or SprigAction.Resume) _sprigAwaitingReady.Add(workspace.Key);
        else _sprigAwaitingReady.Remove(workspace.Key);

        var canvas = _overlay?.Canvas;
        int? pending = canvas?.BeginSprigPending(workspace.Key, SprigActions.ActivityOf(action));
        Task.Run(() =>
        {
            SprigActionResult result;
            try { result = SprigCli.Run(action, workspace, app); }
            finally { if (pending is { } token) Dispatcher.UIThread.Post(() => canvas!.EndSprigPending(workspace.Key, token)); }
            if (result.Ok) return;
            if (result.NeedsSprig) SprigCli.Open(workspace);
            var what = app is null ? workspace.Label : $"{app[(app.LastIndexOf('/') + 1)..]} in {workspace.Label}";
            Dispatcher.UIThread.Post(() => ShowSprigFailure($"Couldn't {action.ToString().ToLowerInvariant()} {what}", result, workspace));
        });
    }

    // Each change from sprig: repaint, then any toasts it's worth (SprigNotices.Diff only ever compares two states,
    // so a status pushed while notifications are off simply isn't announced later). Held by the notifications master
    // switch and Do Not Disturb; not by Quiet mode, since these are work alerts. A click opens sprig on the workspace.
    private void OnSprigChanged()
    {
        if (_sprigHost is not { } host) return;
        var status = host.Status;
        _overlay?.Canvas.SetSprig(status, host.Feed);

        var notices = SprigNotices.Diff(_sprigPrevious, status, _sprigAwaitingReady);
        _sprigPrevious = status;
        if (notices.Count == 0 || Effective is not { NotificationsEnabled: true, NotifySprig: true } || _notifier is null) return;
        bool dnd;
        try { dnd = PlatformServices.DoNotDisturb.IsActive; } catch { dnd = false; }
        if (dnd) return;
        foreach (var n in notices)
            _notifier.ShowAction(n.Title, n.Body, n.Problem ? ToastLevel.Warning : ToastLevel.Info, SprigToastPrefix + n.WorkspaceKey);
    }

    private const string SprigToastPrefix = "sprig:";

    private void ShowSprigFailure(string title, SprigActionResult result, SprigWorkspace? workspace)
    {
        var body = result.Code switch
        {
            SprigActionResult.Unavailable => "Sprig isn't installed, or couldn't be started.",
            "docker-unavailable" => "Docker isn't running. Start Docker Desktop and try again.",
            _ when result.NeedsSprig => (workspace is null ? "Sprig needs you to finish this. " : "Sprig needs you to finish this; it's open on the workspace. ") + result.Error,
            _ => result.Error ?? "Sprig reported a problem.",
        };
        _notifier?.Show(title, body, ToastLevel.Warning, null, null);
    }

    // Bumped on every reload so a slow icon pass from an earlier edit can't overwrite a newer strip.
    private int _quickLinksGeneration;
    // Created on first use, so nobody without a web link pays for its HTTP clients.
    private QuickLinkFavicons? _quickLinkFavicons;

    // Applies the enabled links to the overlay strip at once (initials), then resolves their icons off the UI
    // thread (the first shell lookup enumerates the Start Menu, ~1s) and swaps them in. Showing the links before
    // their icons means one link whose icon lookup fails or stalls can't hide the rest. An imported icon wins over
    // the kind's own. Local icons land first; web links' favicons follow in a second pass, so a slow site never
    // holds up the app icons. Always sets the strip (an empty list clears it), so a link removed or disabled in
    // Settings disappears immediately.
    private void ReloadQuickLinks(AppSettings settings)
    {
        if (_overlay is null || _quickLinkLauncher is null) return;

        var links = (settings.QuickLinks ?? []).Where(l => l.Enabled).ToList();
        int generation = ++_quickLinksGeneration;
        // File links get their mark at once from the extension; the off-thread pass below corrects a folder.
        var glyphs = links.Select(l => QuickLinkGlyphs.For(l, isDirectory: false)).ToList();
        _overlay.Canvas.SetQuickLinks(links, new List<string?>(), glyphs);
        if (links.Count == 0) return;

        var launcher = _quickLinkLauncher;
        string customDir = QuickLinkIcons.DefaultDirectory;
        var favicons = links.Any(l => l.Kind == QuickLinkKind.Url)
            ? _quickLinkFavicons ??= new QuickLinkFavicons(new Perch.Feeds.FeedFetcher())
            : null;

        void Apply(List<string?> icons) => Dispatcher.UIThread.Post(() =>
        {
            if (generation == _quickLinksGeneration) _overlay?.Canvas.SetQuickLinks(links, icons, glyphs);
        });

        System.Threading.Tasks.Task.Run(async () =>
        {
            glyphs = links.Select(l =>
                QuickLinkGlyphs.For(l, l.Kind == QuickLinkKind.File && Directory.Exists(l.Target.Trim()))).ToList();
            var icons = links.Select(l =>
            {
                try { return QuickLinkIcons.PathFor(l.CustomIcon, customDir) ?? launcher.IconFile(l, 32); }
                catch { return null; }
            }).ToList();
            Apply(icons);
            if (favicons is null) return;

            var fetched = await System.Threading.Tasks.Task.WhenAll(links.Select((l, i) =>
                l.Kind == QuickLinkKind.Url && icons[i] is null
                    ? favicons.GetAsync(l.Target)
                    : System.Threading.Tasks.Task.FromResult<string?>(null)));
            Apply(icons.Select((icon, i) => icon ?? fetched[i]).ToList());
        });
    }

    // A quick-link click (middle = a web link in a new window). A file link whose file has gone says so rather
    // than doing nothing.
    private void OnQuickLinkActivated(QuickLink link, bool middleClick)
    {
        if (_quickLinkLauncher?.Open(link, middleClick) == QuickLinkOpenResult.Missing)
            _notifier?.Show("Quick link", $"Can't find {link.Target}. Edit the link in Settings → Quick Links.",
                ToastLevel.Warning, null, null);
    }

    // Renders the real host-app icon for the origin glyph — an IDE-hosted session (from the editor's
    // executable) or a Claude Desktop session (from the Claude Desktop app) — via the same IAppIconProvider
    // the quick-links strip uses, and hands it to the overlay, which greyscales it and draws it in place of
    // the vector/monitor mark. Each distinct host is resolved once, off the UI thread; until an icon lands
    // the canvas shows its fallback. An IDE with only a bare base name (the detector couldn't resolve the
    // full path) is skipped, since there's nothing for the shell to render.
    // Tells the usage host which orgs to poll: the ACTIVE set (the config dir of every live session, plus the
    // default, always) and the full KNOWN set (every discovered config dir), so the strip can also show idle
    // accounts as chips. Runs on the UI thread (from the scan callback, or a marshalled ClaudeConfigSet.Changed).
    private void UpdateUsageDirs(IReadOnlyList<ClaudeSession> sessions) =>
        _usageHost?.SetDirs(
            UsageDirSelection.InUse(sessions.Select(s => s.AttributedConfigDir), ClaudeConfigSet.Instance.Primary),
            ClaudeConfigSet.Instance.All);

    private void RefreshOriginIcons(IReadOnlyList<ClaudeSession> sessions)
    {
        if (_overlay is null) return;
        if (_appSettings?.ShowIdeStatusIcons == false) return;   // setting off — don't render icons we won't draw

        // (cacheKey, iconName, resolvedPath) tuples to resolve. IDEs render straight off the exe path (empty
        // name skips the slow Start-Menu lookup); Claude Desktop is a Store app whose real logo only resolves
        // by its Start-Menu display name, so it goes by name with no path.
        var pending = new List<(string Key, string Name, string? Path)>();

        foreach (var exe in sessions
                     .Select(s => s.IdeHost?.Executable)
                     .Where(exe => !string.IsNullOrEmpty(exe) && (exe!.Contains('\\') || exe.Contains('/')))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
            if (_requestedIdeIcons.Add(exe!))
                pending.Add((exe!, "", exe));

        if (sessions.Any(s => s.IsDesktop) && _requestedIdeIcons.Add(OverlayCanvas.DesktopOriginKey))
            pending.Add((OverlayCanvas.DesktopOriginKey, "Claude", null));

        if (pending.Count == 0) return;

        var provider = PlatformServices.AppIconProvider;
        System.Threading.Tasks.Task.Run(() =>
        {
            foreach (var (key, name, path) in pending)
            {
                var png = provider.GetIconFile(name, null, path, 32);
                Dispatcher.UIThread.Post(() => _overlay?.Canvas.SetOriginIcon(key, png));
            }
        });
    }

    // A dev instance gets a colour-inverted mark so its tray icon can't be mistaken for the installed Perch's.
    // Windows gets a 32px PNG rather than the .ico: Avalonia hands Explorer the nearest .ico frame unresized, and
    // with no 20/28px frame the 125%/175% scales get a smaller one stretched up. A 32px image is only ever shrunk.
    private static WindowIcon TrayIconImage()
    {
        bool windows = OperatingSystem.IsWindows();
        if (AppProfile.IsDev)
        {
            var source = windows ? "avares://perch/Assets/tray.png" : "avares://perch/Assets/icon.png";
            try { return new WindowIcon(Rendering.InvertedIcon.Load(new Uri(source), windows ? 32 : 64)); }
            catch { /* fall back to the normal mark */ }
        }
        var asset = windows ? "avares://perch/Assets/tray.png" : "avares://perch/Assets/icon.ico";
        return new WindowIcon(AssetLoader.Open(new Uri(asset)));
    }

    private void SetUpTray(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var icon = TrayIconImage();

        // Read-only version indicator (dense mode is still toggled via the global hotkey Alt+Shift+W).
        // The (Dev) suffix marks an isolated development instance running alongside an installed Perch.
        var versionItem = new NativeMenuItem($"Perch{AppProfile.DisplaySuffix} - {AppInfo.Version}") { IsEnabled = false };

        var settingsItem = new NativeMenuItem("Settings…");
        settingsItem.Click += (_, _) => OpenSettings();

        var historyItem = new NativeMenuItem("Session history…");
        historyItem.Click += (_, _) => OpenHistory(null);

        var searchItem = new NativeMenuItem("Search transcripts…");
        searchItem.Click += (_, _) => OpenTranscriptSearch();

        var statsItem = new NativeMenuItem("Session stats…");
        statsItem.Click += (_, _) => OpenStats();

        var statuslineItem = new NativeMenuItem("Statusline designer…");
        statuslineItem.Click += (_, _) => OpenStatuslineDesigner();

        var flightItem = new NativeMenuItem("Flight path…");
        flightItem.Click += (_, _) => OpenFlightPath();

        var achievementsItem = new NativeMenuItem("Achievements…");
        achievementsItem.Click += (_, _) => OpenAchievements();

        var todosItem = new NativeMenuItem("Todos…");
        todosItem.Click += (_, _) => OpenTodos();

        var newSessionItem = new NativeMenuItem("New session…");
        newSessionItem.Click += (_, _) => OpenSessionWindow();

        var roostItem = new NativeMenuItem("Roost…");
        roostItem.Click += (_, _) => OpenRoost();

        // Reads "Check for Updates…" normally; flips to "Update available" once a pending update is
        // detected (see OnUpdateAvailabilityChanged). Clicking it applies the pending update, else checks.
        _updateItem = new NativeMenuItem("Check for Updates…");
        _updateItem.Click += (_, _) =>
        {
            if (_updateService is { HasPendingUpdate: true }) StartUpdate();
            else _updateService?.CheckManual();
        };

        var exitItem = new NativeMenuItem("Exit");
        exitItem.Click += (_, _) => RequestExit();

        // An opt-in debug log (PERCH_SESSION_LOG records full session output) is named in the tooltip and at the
        // top of the menu, so one switched on by accident — or by something else — can't go unnoticed (CP16).
        var debugWarning = DebugSwitches.ActiveWarning;
        // A test update feed (PERCH_UPDATE_SOURCE) is named the same way, so one left set can't go unnoticed.
        var feedWarning = DebugSwitches.UpdateSourceWarning;
        var tray = new TrayIcon
        {
            Icon = icon,
            ToolTipText = $"Perch{AppProfile.DisplaySuffix}" + (debugWarning is null ? "" : " - debug logging on")
                + (feedWarning is null ? "" : " - test update feed"),
            Menu = new NativeMenu
            {
                versionItem,
                new NativeMenuItemSeparator(),
                settingsItem,
                historyItem,
                searchItem,
                statsItem,
                statuslineItem,
                flightItem,
                achievementsItem,
                todosItem,
                newSessionItem,
                roostItem,
                _updateItem,
                new NativeMenuItemSeparator(),
                exitItem,
            },
        };
        if (tray.Menu is { } menu && (debugWarning ?? feedWarning) is not null)
        {
            int at = 0;
            foreach (var warning in new[] { debugWarning, feedWarning })
                if (warning is not null) menu.Items.Insert(at++, new NativeMenuItem("⚠ " + warning) { IsEnabled = false });
            menu.Items.Insert(at, new NativeMenuItemSeparator());
        }
        // Left-clicking the tray icon opens Settings (matching the WinForms tray); dense mode is toggled
        // via the global hotkey (Alt+Shift+W).
        tray.Clicked += (_, _) => OpenSettings();

        TrayIcon.SetIcons(this, new TrayIcons { tray });
    }

    // Dense mode replaces the old show/hide: the overlay is always on screen, shrinking to a slim
    // edge strip (that expands on hover) rather than hiding entirely.
    private void ToggleDense() => _overlay?.Canvas.ToggleDense();

    // Ctrl+Shift+W — collapse/expand the docked column. No-op unless the overlay is in Docked mode.
    private void ToggleDocked() => _overlay?.Canvas.ToggleDockedCollapsed();

    // Docked mode reserves a screen-edge column through the OS, which only Windows can do — everywhere else
    // the whole feature is withheld (setting, hotkey, overlay menu item, placement-editor segment) rather
    // than shipped as a column maximized windows quietly cover. See docs/macos-docked-mode-investigation.md.
    public static bool DockedModeAvailable => PlatformServices.EdgeReservation.IsSupported;

    // Switch the live overlay between Floating and Docked from the settings segmented control.
    private void SetOverlayMode()
    {
        if (!DockedModeAvailable) return;
        if (_appSettings is { } s) _overlay?.Canvas.SetOverlayMode(s.OverlayMode);
    }

    // Flip Floating ↔ Docked from the overlay header's right-click menu: persist the new mode and apply it
    // live (the settings segmented control reads it back next time it opens).
    private void ToggleOverlayMode()
    {
        if (!DockedModeAvailable) return;
        if (_appSettings is not { } s) return;
        s.OverlayMode = s.OverlayMode == OverlayPresentationMode.Docked
            ? OverlayPresentationMode.Floating
            : OverlayPresentationMode.Docked;
        s.Save();
        _overlay?.Canvas.SetOverlayMode(s.OverlayMode);
    }

    // ── Global hotkeys ────────────────────────────────────────────────────────────
    // Disposes any current bindings and re-registers the three configured shortcuts from settings. Called
    // once at startup and again whenever the Hotkeys settings page edits a binding, so a change takes
    // effect live. A disabled/invalid binding is skipped; a combo the OS refuses (another app owns it) is
    // dropped without fuss.
    private void RegisterHotkeys()
    {
        foreach (var hk in _hotkeys) hk.Dispose();
        _hotkeys.Clear();
        if (_appSettings is not { } s) return;

        TryRegister(s.HotkeyToggleDense,   () => Dispatcher.UIThread.Post(ToggleDense));
        TryRegister(s.HotkeyCycleSessions, () => Dispatcher.UIThread.Post(CycleSessions));
        TryRegister(s.HotkeyOpenSwitcher,  () => Dispatcher.UIThread.Post(OpenSwitcher));
        // A background tray can't take focus by itself, so the hotkey path forces the Roost to the front.
        TryRegister(s.HotkeyOpenRoost,     () => Dispatcher.UIThread.Post(() => { OpenRoost(); if (_roostWindow is { } r) ForceFront(r); }));
        if (DockedModeAvailable) TryRegister(s.HotkeyToggleDocked, () => Dispatcher.UIThread.Post(ToggleDocked));
    }

    private void TryRegister(HotkeyBinding binding, Action onPressed)
    {
        if (binding is not { Enabled: true } || !binding.IsValid) return;
        var hk = PlatformServices.CreateGlobalHotkey();
        if (hk.Register(binding.Modifiers, binding.KeyChar, onPressed)) _hotkeys.Add(hk);
        else hk.Dispose(); // OS refused the combo — leave the slot empty rather than hold a dead binding
    }

    // "Jump to next session": focus the host of the session after the last one we jumped to, wrapping
    // around — so repeatedly pressing the hotkey walks every interactive session in turn (terminal
    // sessions raise their terminal, Claude Desktop sessions raise the desktop app). Only background/SDK
    // sessions are skipped — no human is at the keyboard. Focusing also acknowledges the session, clearing
    // a "done" badge just like a click.
    private void CycleSessions()
    {
        var targets = _lastSessions.Where(s => !s.IsBackground).ToList();
        if (targets.Count == 0) return;

        int last = _lastCycledSessionId is null ? -1 : targets.FindIndex(s => s.SessionId == _lastCycledSessionId);
        var next = targets[(last + 1) % targets.Count];
        _lastCycledSessionId = next.SessionId;
        FocusSession(next);
        _overlay?.Canvas.HighlightCycledSession(next.SessionId); // mark the row so the user sees where they landed
    }

    // How many recently-closed sessions the switcher lists beneath the active ones. A cap keeps the palette
    // from turning into a full transcript history — that's what the History window is for.
    private const int SwitcherClosedLimit = 20;

    // "Session switcher": pop the centred keyboard palette over the current interactive sessions plus the
    // recently-closed ones (Enter reopens those in a fresh terminal). Pressing the hotkey again while it's
    // open dismisses it (Esc / clicking away do too). Focus is forced because a global hotkey firing in a
    // background tray doesn't grant foreground rights on its own.
    private void OpenSwitcher()
    {
        if (_switcher is { IsVisible: true } open) { open.Close(); return; }

        var active = _lastSessions.Where(s => !s.IsBackground).ToList();

        var switcher = new SessionSwitcherWindow(active, FocusSession, ReopenSession, CopyResumeCommand);
        _switcher = switcher;
        switcher.Closed += (_, _) => { if (ReferenceEquals(_switcher, switcher)) _switcher = null; };
        switcher.Show();
        switcher.TakeFocus();

        // The closed roster lives on disk (SessionMonitor only ever surfaces live-PID sessions), so read it
        // off the UI thread and stream it in — the hotkey stays instant even when many transcripts exist.
        var activeIds = new HashSet<string>(active.Select(s => s.SessionId));
        System.Threading.Tasks.Task.Run(() => SessionHistory.ListAll(activeIds)).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully) return;
            var closed = t.Result
                .Where(e => !e.IsActive && !string.IsNullOrEmpty(e.SessionId) && !string.IsNullOrEmpty(e.Cwd))
                .Take(SwitcherClosedLimit)
                .ToList();
            if (closed.Count == 0) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_switcher, switcher) && switcher.IsVisible)
                    switcher.SetClosedSessions(closed);
            });
        });
    }

    // Reopen a closed session: spawn a fresh terminal running `claude --resume <id>` in its working
    // directory. If no terminal can be launched (or the platform doesn't implement it yet), fall back to
    // copying the command so the user can paste it wherever they like.
    // The terminal runs under the config dir that owns the transcript: a session from a non-primary account resumed
    // under the primary's CLAUDE_CONFIG_DIR finds no such session.
    private void ReopenSession(string cwd, string sessionId) => TryReopenSession(cwd, sessionId);

    // ReopenSession, saying which happened: true for a terminal launched, false for the command copied instead.
    private bool TryReopenSession(string cwd, string sessionId)
    {
        var terminal = _appSettings?.ReopenTerminal ?? TerminalApp.Auto;
        var configDir = TranscriptLocator.ResumeConfigRoot(sessionId, cwd);
        LaunchLog.Write($"switcher reopen: {TranscriptLocator.DescribeResume(sessionId, cwd)}");
        if (PlatformServices.SessionLauncher.Reopen(cwd, sessionId, terminal, configDir)) return true;
        CopyResumeCommand(sessionId);
        return false;
    }

    // The centred window listing every daemon worker, opened from the overlay strip's "show +N more"
    // overflow line. Single reused instance via the WindowHost idiom; refreshed live by the daemon
    // host's callback while open, and closed with the other aux windows.
    private void OpenDaemonList()
    {
        _daemonListWindow = WindowHost.ShowOrFocus(
            _daemonListWindow,
            () => new DaemonListWindow(
                OpenHistory,
                sessionId => _lastSessions.FirstOrDefault(s => s.SessionId == sessionId)?.Status),
            () => _daemonListWindow = null,
            w => w.SetWorkers(_lastDaemonWorkers));
    }

    // Copy `claude --resume <id>` to the clipboard (via the overlay's TopLevel, which is always alive —
    // the switcher may be mid-close). Best-effort; a clipboard failure is swallowed.
    private void CopyResumeCommand(string sessionId)
    {
        try
        {
            if (_overlay is { } o && TopLevel.GetTopLevel(o)?.Clipboard is { } clip)
                _ = clip.SetTextAsync(ClaudeCli.ResumeCommand(sessionId));
        }
        catch { /* clipboard unavailable — best-effort */ }
    }

    // Lazily create-or-focus the single Settings window instance. The window edits the shared
    // AppSettings and applies changes live through the hooks below — the Avalonia counterpart of the
    // WinForms OverlayApplicationContext's SettingsForm wiring.
    // Show the first-run guided Quick Start (also re-runnable from Settings → Getting Started). Reused via
    // WindowHost like the other top-level windows; on Finish it persists the chosen set and calls
    // ApplyAllSettingsLive to bring it up without a relaunch. See docs/onboarding-quickstart-plan.md.
    private void ShowOnboarding()
    {
        var settings = _appSettings ??= AppSettings.Load();
        _onboardingWindow = WindowHost.ShowOrFocus(_onboardingWindow,
            () => new OnboardingWindow(settings, DockedModeAvailable, ApplyAllSettingsLive, QuietActive),
            () => _onboardingWindow = null);
    }

    // Reconcile every host a tier / placement change can flip, then push the display gates live — the same
    // set the Settings window's SettingsHooks cover, so applying an onboarding tier brings features alive
    // without a relaunch (persistence already happened in the wizard). See docs/onboarding-quickstart-plan.md.
    private void ApplyAllSettingsLive()
    {
        if (_appSettings is not { } s) return;

        if (s.ShowUsage) _usageHost?.Start(); else _usageHost?.Stop();
        if (s.ShowServiceStatus) _statusHost?.Start(); else _statusHost?.Stop();
        if (s.ShowMediaController) _mediaHost?.Start(); else _mediaHost?.Stop();
        if (s.HypertreeEnabled) _hypertreeHost?.Start(); else _hypertreeHost?.Stop();
        if (s.ShowDaemonProcesses) _daemonHost?.Start(); else _daemonHost?.Stop();
        _metricsHost?.Configure(s.ShowSystemMetrics, s.ShowSessionMetrics, s.IncludeSubprocessMetrics);
        SyncMicMonitor();
        ReloadQuickLinks(s);
        SetOverlayMode();   // no-op where docked isn't available; placement is Floating there anyway

        // Display gates + data-layer toggles (feed/todo/PR/Jira/stuck/git churn), through the Quiet resolver.
        ApplyEffectiveSettings();
    }

    private void OpenSettings(string? page = null)
    {
        if (_settings is { } w && w.IsVisible)
        {
            // Pull it onto the current virtual desktop before activating, so re-opening lands on the desktop
            // the user is looking at rather than switching them away to wherever it was left. (Settings
            // doesn't go through WindowHost, so it needs the same nudge WindowHost.ShowOrFocus applies.)
            PlatformServices.VirtualDesktops.MoveWindowToCurrentDesktop(w.TryGetPlatformHandle()?.Handle ?? 0);
            if (page is not null) w.NavigateTo(page);
            w.Activate();
            return;
        }
        var settings = _appSettings ??= AppSettings.Load();
        var hooks = new SettingsHooks
        {
            DisplayChanged = () => ApplyDisplaySettings(settings),
            ThemeChanged = () => ThemeService.Apply(
                Perch.Theming.ThemeCatalog.Resolve(settings.ActiveThemeId, settings.CustomThemes), _desktop),
            UsageEnabledChanged = on => { if (on) _usageHost?.Start(); else _usageHost?.Stop(); },
            ServiceStatusEnabledChanged = on => { if (on) _statusHost?.Start(); else _statusHost?.Stop(); },
            ServiceStatusIntervalChanged = () => _statusHost?.SetInterval(settings.ServiceStatusIntervalMinutes),
            // The media strip's call-app suppression reads the mic holder, so turning either strip on or off
            // re-evaluates whether the shared mic monitor needs to run.
            MediaEnabledChanged = on => { if (on) _mediaHost?.Start(); else _mediaHost?.Stop(); SyncMicMonitor(); },
            MicEnabledChanged = _ => SyncMicMonitor(),
            HypertreeEnabledChanged = on => { if (on) _hypertreeHost?.Start(); else _hypertreeHost?.Stop(); },
            DaemonProcessesEnabledChanged = on => { if (on) _daemonHost?.Start(); else _daemonHost?.Stop(); },
#if DEBUG
            TestServiceStatus = () => _overlay?.Canvas.UpdateStatus(SampleOutage()),
            TestAchievementBatch = () => ShowAchievementCards(SampleAchievementBatch()),
            PreviewChangelog = PreviewChangelogWindow,
            TestUpdateProgress = () => _updateService?.SimulateUpdate(),
#endif
            MetricsChanged = () => _metricsHost?.Configure(
                settings.ShowSystemMetrics, settings.ShowSessionMetrics, settings.IncludeSubprocessMetrics),
            QuickLinksChanged = () => ReloadQuickLinks(settings),
            HotkeysChanged = RegisterHotkeys,
            OverlayModeChanged = SetOverlayMode,
            TestNotification = kind => _notifications?.ShowTest(kind),
            TestExternalNotification = () => { if (_notifications is { } n) _ = n.SendExternalTestAsync(); },
            CheckForUpdates = () => _updateService?.CheckManual(),
            PerformUpdate = () => StartUpdate(_settings),
            SwitchToNativeBuild = () => StartNativeBuildSwitch(_settings),
            OpenStats = OpenStats,
            OpenFlightPath = OpenFlightPath,
            OpenAchievements = OpenAchievements,
            OpenQuickStart = ShowOnboarding,
            OpenPlacements = OpenPlacementEditor,
            OpenPerDirToggle = OpenPerDirToggleEditor,
            OpenStatuslineDesigner = OpenStatuslineDesigner,
            OpenSocialCompose = OpenCompose,
            OpenSocialFriends = OpenFriends,
            OpenSocialDebug = OpenSocialDebug,
            FeedsChanged = () => _feedsHost?.Apply(settings),
            FeedStatus = id => _feedsHost?.Head(id),
            FeedsMarkAllRead = () => _feedsHost?.MarkAllRead(),
            FeedsRefresh = () => _feedsHost?.RefreshNow(),
        };
        _settings = new SettingsWindow(settings, _usageHost!, hooks, PlatformServices.AppIconProvider, _social);
        _settings.SetUpdateAvailable(_updateService?.HasPendingUpdate ?? false, _updateService?.PendingVersion);
        _settings.SetUpdateProgress(_updateService?.Progress);
        _settings.Closed += (_, _) => _settings = null;
        _settings.Show();
        if (page is not null) _settings.NavigateTo(page);
        _settings.Activate();
    }
}
