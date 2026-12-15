namespace Perch.Data;

using System.Text.Json;
using System.Text.Json.Serialization;
using Perch.Platform;

/// <summary>
/// The terminal Perch launches to reopen a closed session (<c>claude --resume</c>). The ordinal is what's
/// persisted in settings, so keep the order stable and append new members at the end.
/// </summary>
public enum TerminalApp
{
    /// <summary>Best available: Windows Terminal if present, otherwise Command Prompt.</summary>
    Auto = 0,
    WindowsTerminal = 1,
    PowerShell = 2,
    CommandPrompt = 3,
}

/// <summary>
/// When Perch launches itself. Persisted by <em>name</em> (see the converter) rather than ordinal, because
/// perch-hook reads the raw settings.json with a string-only mini-parser — so keep the member names stable.
/// </summary>
[JsonConverter(typeof(TolerantStringEnumConverter<StartMode>))]
public enum StartMode
{
    /// <summary>Never launch on its own — Perch only runs when you start it.</summary>
    Off = 0,
    /// <summary>perch-hook launches the tray when a Claude Code session opens and none is running.</summary>
    OnSessionStart = 1,
    /// <summary>The OS launches the tray when you log in (Run key on Windows, LaunchAgent on macOS).</summary>
    OnLogin = 2,
}

/// <summary>
/// How the dense strip announces a session status change (finished / awaiting input / API error).
/// Persisted by <em>name</em> so the member order can change without breaking an older settings file.
/// </summary>
[JsonConverter(typeof(TolerantStringEnumConverter<DenseStatusChangeStyle>))]
public enum DenseStatusChangeStyle
{
    /// <summary>Pop the hover panel open (the original behaviour) so the changed session is visible.</summary>
    Expand = 0,
    /// <summary>Float a small speech bubble off the perch-logo row that fades away after a couple of seconds,
    /// leaving the strip collapsed.</summary>
    Bubble = 1,
}

/// <summary>
/// How the live overlay presents itself. <see cref="Floating"/> is the classic always-on-top panel that
/// floats over a corner (and still supports the runtime dense hover-strip). <see cref="Docked"/> reserves a
/// screen-edge column via the OS (Windows AppBar) so maximized windows never cover it; Ctrl+Shift+W toggles
/// that column between a narrow collapsed strip and the full panel. Persisted by <em>name</em> so the member
/// order can change without breaking an older settings file; a missing key keeps Floating. See
/// docs/reserve-edge-plan.md.
/// </summary>
[JsonConverter(typeof(TolerantStringEnumConverter<OverlayPresentationMode>))]
public enum OverlayPresentationMode
{
    Floating = 0,
    Docked = 1,
}

internal sealed class AppSettings
{
    // Per-profile so a dev instance doesn't read/write the installed Perch's settings (see AppProfile).
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        AppProfile.DataFolderName, "settings.json");

    /// <summary>The absolute path to this profile's <c>settings.json</c>. Exposed so the generated
    /// statusline script can <em>try</em> to read Perch's own config (context-pressure thresholds, account
    /// guardrails) and degrade to sensible defaults when it isn't there — the file need not exist. Resolved
    /// on the generating machine, so it honours the dev/release profile and each OS's app-data location.</summary>
    public static string SettingsFilePath => FilePath;

    // Appearance. The active colour theme, by its stable id (see Perch.Theming.Themes). Defaults to
    // "midnight" — Perch's original palette — and an unknown/missing id falls back to it, so an older
    // settings file (or a custom theme that's since been deleted) never leaves the app uncoloured.
    public string ActiveThemeId { get; set; } = "midnight";

    // User-designed themes from the Appearance page's designer, appended to the built-in catalogue and
    // resolvable by id (see Perch.Theming.ThemeCatalog). Null/empty means none. Kept resilient: a saved
    // theme missing a role added in a later version simply degrades that one role (not the whole load).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Theming.Theme>? CustomThemes { get; set; }

    // Whether to show (and fetch, via the OAuth /usage endpoint) the session/weekly usage bars.
    // Defaults to true; a missing key in an older settings file keeps this default.
    public bool ShowUsage { get; set; } = true;

    // Whether to show a monthly "extra usage" spend bar in the usage strip — this billing month's overage
    // spend against the account's monthly cap (dollars, from the /usage endpoint's extra_usage block).
    // Off by default: many accounts never enable extra usage, and even when on it only appears while the
    // account itself has extra usage switched on. Independent of ShowUsage — the strip appears for either.
    public bool ShowMonthlySpend { get; set; } = false;

    // Whether each account heading in the usage strip shows its sign-in clocks: when the access token expires and
    // when the refresh token does (i.e. when the account must /login again). Dimmed until one is close.
    public bool ShowAuthExpiry { get; set; } = true;

    // Experimental and opt-in: 5 minutes before an account's OAuth access token expires, Perch briefly runs Claude Code
    // to renew it, so usage keeps polling and new/restarted sessions start signed in with no interactive Claude Code
    // running. It never logs in — a dead login surfaces as a "Login required" button instead. See SignInRefresher.
    public bool AutoRefreshSignIn { get; set; }

    // Whether to surface per-session context-window pressure — the thermometer glyph that appears on
    // a session row once its context fill crosses the warning threshold. Off hides the glyph entirely
    // (the fill is still computed; it just isn't drawn). Defaults to true; a missing key keeps it on.
    public bool ShowContextPressure { get; set; } = true;

    // Context-pressure thresholds, as whole percentages of the context window. The thermometer is
    // hidden below Yellow, then warms Yellow -> Orange -> Red as the fill climbs. Kept ordered
    // (Yellow < Orange < Red) by the settings slider. Defaults match the original hard-coded bands.
    public int ContextPressureYellowPercent { get; set; } = 50;
    public int ContextPressureOrangePercent { get; set; } = 65;
    public int ContextPressureRedPercent    { get; set; } = 80;

    // Whether to draw a green thermometer for the "first segment" — the below-yellow band that is
    // normally left blank. On makes the glyph appear as soon as any context is known (green until it
    // reaches Yellow), so low-but-nonzero fill is visible instead of hidden. Handy for confirming the
    // fill is being read at all. Defaults to false; a missing key keeps it off.
    public bool ShowContextGreenSegment { get; set; } = false;

    // Perch-managed early auto-compaction for rich (Perch-controlled) sessions: when on, Perch runs
    // `/compact` itself once a session's context fill reaches SessionAutoCompactThresholdPercent, rather
    // than waiting for the CLI's own near-full compaction. Opt-in (off by default, so nothing auto-spends
    // tokens unless the user asks); set from the session window's /autocompact modal. Threshold is a whole
    // percentage of the context window, clamped to a sane band by the modal's slider.
    public bool SessionAutoCompactEnabled { get; set; } = false;
    public int SessionAutoCompactThresholdPercent { get; set; } = 80;

    // Whether to draw the permission-mode badge (Plan / Accept edits / Auto / Bypass) next to a
    // session in the overlay. Off hides the badge and lets the session name reclaim its width; the
    // mode itself is still tracked, just not shown. Defaults to true; a missing key keeps it on.
    public bool ShowPermissionModeBadges { get; set; } = true;

    // Whether to draw the task-list "n/m" progress count (from a session's native TaskCreate/TaskUpdate
    // checklist) next to a session in the overlay. Off hides the count and lets the session name reclaim
    // its width; the checklist is still tracked, just not shown. Defaults to true; a missing key keeps it on.
    public bool ShowTaskProgress { get; set; } = true;

    // Whether to draw the count of a session's running background shells and Monitors (run_in_background, Monitor)
    // on its overlay row, so an idle session that still has a dev server or a watcher running doesn't read as
    // finished. They never hold the "done" alert; this count is their only overlay signal. Defaults to true.
    public bool ShowBackgroundTasks { get; set; } = true;

    // Whether to show a session's pinned note on its overlay row — the clickable note glyph and its text
    // line. Off (the default) hides the indicator entirely; the note is still stored and editable from the
    // session's right-click menu. A missing key keeps it off.
    public bool ShowNotes { get; set; }

    // Whether to list the Claude Code background daemon's headless worker sessions in their own "daemon"
    // section under the overlay's rows. Off hides the section and stops watching the roster — display
    // only; the workers themselves keep running. Defaults to true; a missing key keeps it on.
    public bool ShowDaemonProcesses { get; set; } = true;

    // Whether to show the user's own todo list as a "Todo" section on the overlay — the top few
    // outstanding items with their relative due times. Off hides the section (todos are still tracked and
    // editable from the Todos window and tray menu). Off by default (opt-in); a missing key keeps it off.
    public bool ShowTodos { get; set; } = false;

    // Whether a desktop reminder fires when a todo's due time arrives (once per item). Off keeps the
    // todo list purely visual - overdue items still surface in the overlay/window, just without a toast.
    // Defaults to true; a missing key keeps it on.
    public bool TodoRemindersEnabled { get; set; } = true;


    // Whether the overlay shows its Recent button (beside the Roost button): sessions that ended lately, to pick back
    // up, filterable to the interrupted ones and those that ended just before a shutdown. On by default. (The retired
    // Recent section's RecentExpanded key an older file may still carry is ignored when it loads.)
    public bool ShowRecentSessions { get; set; } = true;

    // How the Roost's rail orders sessions (by status group, or A–Z), picked by the toggle in the rail's header.
    // UI state, not a Settings-window control. See docs/roost-tabs-plan.md. (The pre-tabs RoostLayout,
    // RoostLayoutByCount and RoostOrder keys an older file may still carry are ignored when it loads.)
    public Roost.RoostRailSort RoostRailSort { get; set; } = Roost.RoostRailSort.Status;

    // Whole-window zoom (1.0 = 100%) for the session windows (all share one level) and the Roost, stepped with
    // Ctrl+= / Ctrl+− / Ctrl+wheel in the window itself — UI state, not a Settings control. See ViewZoom.
    public double SessionZoom { get; set; } = ViewZoom.Default;
    public double RoostZoom { get; set; } = ViewZoom.Default;

    // The Roost's tabs (RoostTabSet.ToState): each tab's name, painted layout and the "pid/sessionId" token of the
    // session in each region, plus the active tab. Null = never saved, so the first open creates a "Main" tab;
    // once saved it stays non-null even with every tab closed. UI state. See docs/roost-tabs-plan.md.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Roost.RoostTabsState? RoostTabs { get; set; }

    // The layouts saved from the Roost's tab painter (RoostLayoutLibrary.ToState), listed after the built-in
    // presets. Null = none. UI state. See docs/roost-tabs-plan.md.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Roost.RoostSavedLayout>? RoostSavedLayouts { get; set; }

    // The Roost panes the user closed, as "pid/sessionId" tokens (RoostRoster.PersistedClosed), so they stay hidden
    // across restarts while their session lives — and a recycled pid never hides an unrelated one. Pruned to live
    // sessions as the roster runs, on disk too. UI state, not a Settings-window control.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? RoostClosedPanes { get; set; }

    // The Recent list's dismissals (docs/session-recovery-plan.md, Q2): session id → the end time of the ending the
    // user dismissed, so a session that's resumed and ends again comes back (RecentSessions.Build). Pruned to the
    // Recent window on each dismissal. UI state, not a Settings-window control.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, DateTime>? RecentDismissed { get; set; }

    // Per-account collapse state for the usage strip: an account renders as full stacked bars or a compact
    // chip. The default follows activity (active account → bars, known-but-idle account → chip); this map
    // holds only the accounts the user has explicitly toggled, keyed by org UUID (or the config-dir path
    // when the account isn't signed in). Toggled by clicking an account on the overlay — not a Settings-window
    // control.
    public Dictionary<string, bool> UsageAccountCollapsed { get; set; } = new();

    // Secret "Perch Arcade" state. Once the brand mark has been long-pressed to reveal the arcade, this
    // flips true and stays true — the overlay header's right-click menu then carries a quick "Perch Arcade"
    // shortcut so it needn't be rediscovered by feel. Not a Settings-window control. Defaults to locked.
    public bool ArcadeUnlocked { get; set; }

    // Desktop basketball: a hoop hung off the roomier side of the overlay panel and a ball that bounces
    // around the screen (drag the resting ball back to shoot). A playful toggle, masked off in Quiet mode.
    // See BasketballWindow + Perch.Games.BasketballPhysics; plan in docs/basketball-plan.md.
    public bool BasketballEnabled { get; set; }

    // The lifetime desktop-basketball swish tally, painted on the backboard. Hidden toy state like
    // WordleState, not a Settings-window control.
    public int BasketballHoops { get; set; }

    // The hoop's vertical position, as an offset (DIPs) below the overlay panel's top edge — set by
    // dragging the ring itself, so it keeps riding the panel. Null = the default height. Like the overlay
    // widths, direct-manipulation state rather than a Settings-window control. See BasketballWindow.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? BasketballRimOffsetDip { get; set; }

    // The secret daily Wordle's progress, persisted as one compact string ("yyyy-MM-dd|guess1,guess2,...")
    // so today's guesses survive a restart. Scoped to a calendar day by WordleGame's codec; a past day reads
    // back as a fresh puzzle. Not a Settings-window control.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WordleState { get; set; }

    // Quiet mode: the local wall-clock time the current quiet window ends, or null when quiet mode is off.
    // While a window is active (now < QuietUntil) the "playful" features — the social feed, friend/achievement
    // celebrations and the whimsy toggles — are masked off through QuietMode.Resolve, without any feature
    // needing to know quiet mode exists. Toggled from the overlay header's right-click menu; persisted so a
    // window survives a restart (a past value simply reads as off). Not a Settings-window control. See
    // [[QuietMode]].
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? QuietUntil { get; set; }

    // The global scratch pad — free-form multi-line text opened from the note button leading the overlay's
    // quick-links row. Not tied to any session; persisted here so it survives a restart. Null/empty means
    // the pad is empty (nothing written to the file when empty). See StickyNoteWindow.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScratchText { get; set; }

    // Whether to draw the live token burn rate (tokens/min) next to a running session in the overlay —
    // measured over its most recent burst of assistant turns. A glanceable read on how hard a session is
    // leaning on the plan's token limits. Off by default (opt-in); a missing key keeps it off.
    public bool ShowBurnRate { get; set; } = false;

    // Whether to draw the "waiting on you" timer next to a session that's blocked awaiting input —
    // how long it's been waiting, warming from yellow toward red as it grows. Off hides it; the session
    // still shows its "input ↩" status. Defaults to true; a missing key keeps it on.
    public bool ShowWaitingTimer { get; set; } = true;

    // How many minutes a session must sit blocked before the "waiting on you" timer reaches full red;
    // the colour ramps yellow -> red linearly over this span. Clamped to a sane floor when applied.
    // Defaults to 10; a missing key keeps that.
    public int WaitingTimerRedMinutes { get; set; } = 10;

    // Whether to draw the clickable artifact glyph next to a session that has published one or more web
    // artifacts. Off hides the glyph (the row click just focuses the terminal) and lets the session name
    // reclaim its width; the artifacts are still tracked. Defaults to true; a missing key keeps it on.
    public bool ShowArtifacts { get; set; } = true;

    // Whether the overlay's "+ New session" row carries the right-aligned split-panes button that opens the
    // Roost (every session side by side — docs/roost-plan.md). The Roost stays reachable from the tray menu and
    // its hotkey either way. Defaults to true.
    public bool ShowRoostButton { get; set; } = true;

    // Whether to draw the Markdown glyph next to a session that has produced (written/edited) one or more
    // .md files. Purely the glyph: the "Markdown files..." right-click item is always available regardless.
    // Defaults to false (off); a missing key keeps it off.
    public bool ShowMarkdown { get; set; }

    // Whether a session hosted by an app (an IDE — VS Code, Cursor, a JetBrains IDE — or Claude Desktop)
    // replaces its leftmost status dot with that app's icon, recoloured to the status colour. Off falls back
    // to the plain coloured status dot for those sessions (the host is still detected, just not shown).
    // Defaults to true; a missing key keeps it on.
    public bool ShowIdeStatusIcons { get; set; } = true;

    // Whether to show the now-playing media controller strip on the overlay — what's currently playing
    // (from the Windows media session: Spotify, a browser media tab, etc.) plus previous / play-pause /
    // next controls. Off by default (opt-in); the strip is only visible while something is actually
    // playing. A missing key keeps it off.
    public bool ShowMediaController { get; set; } = false;

    // Whether to show the microphone strip on the overlay — which app currently holds the mic, whose name is a
    // link to its window. App-agnostic: Teams, Slack, Zoom, a browser tab and OBS all surface the same way. Off
    // by default (opt-in); the strip is only visible while the mic is in use.
    //
    // A companion TeamsCallControls/TeamsApiToken pair used to sit here, driving Teams' local API for in-app mute
    // and meeting state. Both are gone; a settings file still carrying them is simply ignored, and the keys
    // disappear the next time settings are saved.
    public bool ShowMicPresence { get; set; } = false;

    // Whether to show the outage footer at the bottom of the overlay when status.claude.com reports a
    // problem (clicking it lists the incidents + links to the status page). Off stops the poll entirely
    // and hides the footer. On by default; a missing key in an older settings file keeps it on.
    public bool ShowServiceStatus { get; set; } = true;

    // How often (minutes) to poll status.claude.com. Clamped to a sane range when applied. Polls are
    // conditional (ETag/If-None-Match), so an unchanged status costs an empty 304 — the interval mainly
    // bounds how quickly a new incident surfaces. Defaults to 2; a missing key keeps that.
    public int ServiceStatusIntervalMinutes { get; set; } = 2;

    // Stuck/runaway detection. When on, a session that's spinning — several tool calls failing in a
    // row, or the same action repeated and failing — gets an amber warning glyph in the overlay. The
    // two sub-switches scope which heuristics run, so a user plagued by false positives on one can
    // keep the other. On by default; a missing key in an older settings file keeps it on.
    public bool StuckDetectionEnabled { get; set; } = true;
    public bool DetectErrorStreaks   { get; set; } = true;
    public bool DetectFailingLoops   { get; set; } = true;

    // Master switch for Windows desktop (toast/balloon) notifications and chimes. When off, no
    // session balloon is ever shown and no chime is played; the overlay's own attention flash is
    // unaffected. The per-type switches below only take effect while this is on.
    public bool NotificationsEnabled { get; set; } = true;

    // Per-type switches: "Done" fires when a session finishes working (busy -> idle);
    // "WaitingForInput" fires when a session is blocked on a prompt (e.g. a permission request).
    public bool NotifyOnDone { get; set; } = true;
    public bool NotifyOnWaitingInput { get; set; } = true;
    // "ApiFailed" fires when a session's last request to the API errored (e.g. 529 Overloaded) and it
    // stopped — on by default, since a failed run is exactly the moment the user wants pulled to.
    public bool NotifyOnApiError { get; set; } = true;
    // "PrFinished" fires when a pull request Perch tracks for a session's directory reaches a finalised
    // state — merged or closed. On by default: a PR landing (or being closed) is a natural "you can move
    // on" moment. Only observable while the GitHub PR integration (ShowPullRequests) is on.
    public bool NotifyOnPrFinished { get; set; } = true;
    // "PrReviewed" fires when a new review (a comment or changes-requested) is added to a tracked PR;
    // "PrApproved" when someone approves it. Both name the reviewer/approver. On by default. Like the other
    // PR alerts, only observable while the GitHub PR integration (ShowPullRequests) is on.
    public bool NotifyOnPrReviewed { get; set; } = true;
    public bool NotifyOnPrApproved { get; set; } = true;

    // A second, independent surface for the PR state-change events (finished / reviewed / approved): a
    // transient banner flashed over the overlay row itself (the "front and centre" indicator), separate
    // from the desktop toasts above so either can be used alone. Like the attention flash it is an overlay
    // behaviour, so it is NOT gated by NotificationsEnabled — only by this toggle (and the PR integration
    // being on). On by default.
    public bool PrFinishedOverlayBanner { get; set; } = true;

    // Per-type sound switches: play the built-in Windows system chime when that notification type
    // fires (Done -> Asterisk, WaitingForInput -> Exclamation). Independent of the balloon switches
    // above but gated by NotificationsEnabled. Off by default — the chime opts in per type. External
    // (ntfy) pushes never chime; sound is for the local desktop only.
    public bool ChimeOnDone { get; set; }
    public bool ChimeOnWaitingInput { get; set; }
    public bool ChimeOnApiError { get; set; }
    public bool ChimeOnPrFinished { get; set; }
    public bool ChimeOnPrReviewed { get; set; }
    public bool ChimeOnPrApproved { get; set; }

    // External notifications via ntfy (https://ntfy.sh). The master switch gates whether any
    // external push is sent and whether the per-session toggle is offered in the overlay; the
    // host and topic stay saved and editable while it's off. Which sessions actually push is an
    // in-memory, per-session opt-in (right-click a session) and isn't persisted here.
    public bool ExternalNotificationsEnabled { get; set; }
    public string? NtfyHost  { get; set; }
    public string? NtfyTopic { get; set; }

    // Account-wide AFK override: when on, *any* session's external push fires while the Windows
    // session is locked, even sessions that haven't been individually opted in via the overlay's
    // right-click menu. Still gated by ExternalNotificationsEnabled (and the host/topic). Off by
    // default. See [[LockMonitor]].
    public bool NotifyWhenLocked { get; set; }

    // When on, a remote-controlled session's external push carries a "view" action that opens the
    // session on claude.ai (https://claude.ai/code/{bridgeSessionId}). Off by default — not
    // everyone wants the deep link in their notifications — and only relevant while the session
    // is actually connected via /remote-control. Gated by ExternalNotificationsEnabled.
    public bool ExternalNotificationsIncludeRemoteLink { get; set; }

    // Automation. StartMode: how Perch launches itself.
    //  • OnSessionStart — perch-hook reads this value straight out of settings.json (the tray usually isn't
    //    running when a session opens) and launches the installed perch. See Perch.Hook's HandleStart.
    //  • OnLogin — the OS starts the tray at login; the registration lives outside the app (a per-user Run
    //    key on Windows, a LaunchAgent on macOS) and is written/removed by ILoginItem as this value changes.
    //  • Off (the default) — Perch only ever runs when you start it.
    // AutoClose: the running tray exits a short grace period after the last session ends — but only when it
    // was itself auto-started (--autostarted), so neither a manually-opened nor a login-started window
    // vanishes under the user. See [[App]]'s auto-close flow.
    public StartMode StartMode { get; set; } = StartMode.Off;
    public bool AutoCloseAfterLastSession { get; set; }

    // Legacy auto-start switch (pre-StartMode). Kept only so an older settings file can be migrated;
    // nullable to tell "absent" from "false", and cleared once folded in so it's not re-written.
    // See MigrateStartMode.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AutoStartOnFirstSession { get; set; }

    // Session stats. ShowTodayStatsInTray: the "Today: N sessions · Hh Mm active" info line in the tray
    // right-click menu. ShowEstimatedCost: the equivalent-API-cost figure in the stats window.
    // StatsActiveIdleMinutes: the idle threshold for the "active time" estimate — gaps between transcript
    // records longer than this are capped (the user stepped away). Defaults match the original behaviour,
    // so an older settings file with these keys absent keeps the 5-minute window and both lines on.
    public bool ShowTodayStatsInTray { get; set; } = true;
    public bool ShowEstimatedCost    { get; set; } = true;
    public int  StatsActiveIdleMinutes { get; set; } = 5;

    // Monitoring. System resource metrics surfaced in the overlay:
    //  • ShowSystemMetrics    — the whole-machine CPU + RAM strip at the top of the panel.
    //  • ShowSessionMetrics   — a per-session CPU/RAM mini-bar on each session row (hover for numbers).
    //  • IncludeSubprocessMetrics — roll a session's number up over its whole process tree (the MCP
    //    servers, shells and tools its claude process spawns) rather than the claude process alone.
    // All off by default — monitoring is opt-in, so no counters are sampled until the user turns one on
    // (sampling runs only while system or per-session is enabled). A missing key keeps these defaults.
    public bool ShowSystemMetrics        { get; set; }
    public bool ShowSessionMetrics       { get; set; }
    public bool IncludeSubprocessMetrics { get; set; }

    // How the system strip draws CPU and RAM: false = simple bars (the default), true = timelines of the last
    // fifteen minutes, drawn like the temperature row's graph but over a fixed 0–100% range. Also switched from the strip's
    // right-click menu.
    public bool SystemMetricsTimeline { get; set; }

    // Temperature row on the system metrics strip, under CPU and RAM with a graph of the last fifteen minutes (it was a
    // chip beside the bars until the feedback round after SM6). Only shows while ShowSystemMetrics is on and at least
    // one sensor reads; on by default so turning the strip on brings it.
    //  • SensorLabels          — the user's own name for a sensor, keyed by TemperatureReading.Id.
    //  • HiddenSensors         — sensor ids left out of the chip, its tooltip and the hottest-sensor pick.
    //  • TemperatureChipSensor — the sensor the chip shows; null = the hottest visible one.
    // The three are edited from the chip's right-click menu, not the Settings window.
    public bool ShowTemperature { get; set; } = true;
    public Dictionary<string, string> SensorLabels { get; set; } = new();
    public List<string> HiddenSensors { get; set; } = new();
    public string? TemperatureChipSensor { get; set; }

    // The sensors' whimsy (system-monitor-plan SM4), all playful so Quiet mode silences them, all on by default:
    //  • WeatherReport       — a forecast line from the sensors in the chip's tooltip and the monitor's sensor column.
    //  • KitchenThermometer  — kitchen comparisons under hot sensors in the Resource monitor.
    public bool WeatherReport { get; set; } = true;
    public bool KitchenThermometer { get; set; } = true;

    // The overlay temperature row's graph catches fire where it runs at or past TemperatureFireCelsius (playful, so
    // Quiet mode puts it out). The threshold is in °C whatever unit the readings show in.
    public bool TemperatureFire { get; set; } = true;
    public int TemperatureFireCelsius { get; set; } = 90;

    // Experimental. When on, idle (waiting-for-the-lead) teammates are dropped from the overlay roster
    // instead of lingering as greyed rows — only teammates actively working are shown. Purely a display
    // filter: the teammates are still tracked, and a hidden one reappears the moment it starts working
    // again. Defaults to false (show the full roster); a missing key keeps the roster complete.
    public bool HideInactiveTeamMembers { get; set; }

    // Whether to draw the per-session unstaged git line-churn chip (+added / -deleted) next to a session
    // in the overlay, read from `git diff --numstat` in the session's working directory. Off by default
    // (experimental) and, importantly, load-bearing: while off no git process is ever launched, so the
    // feature costs nothing when disabled. A missing key keeps it off.
    public bool ShowGitStats { get; set; }

    // Whether to draw the tree glyph on a session working in a linked git worktree, rather than the repo's main
    // checkout. Offline (a few small reads under the repo's git dir), so it defaults to true; a missing key keeps
    // it on.
    public bool ShowWorktreeGlyph { get; set; } = true;

    // The git Tree diff layout: false = unified (one column), true = side-by-side split. Persisted so the
    // choice sticks between openings; set from the window's own toolbar mode selector — not a Settings
    // control (see SettingsRegistryTests.NotSettings). A missing key defaults to split (with
    // GitTreeHunkStaging, this pair encodes the three-way Unified/Split/Hunk mode).
    public bool GitReviewSplitView { get; set; } = true;

    // Whether the git Tree window renders in light mode (just that window — the rest of the app keeps its
    // theme). Off by default; toggled from the window's own light/dark button and persisted — not a Settings
    // control (see SettingsRegistryTests.NotSettings). A missing key keeps it dark.
    public bool GitTreeLight { get; set; }

    // Whether the git Tree diff shows per-hunk (and line) staging controls. Off by default — staging a whole
    // file is the common case; hunk/line staging is opt-in. Toggled from the window's own toolbar and
    // persisted — not a Settings control (see SettingsRegistryTests.NotSettings). A missing key keeps it off.
    public bool GitTreeHunkStaging { get; set; }

    // Which commits the git Tree graph shows (every branch / the worktrees / this branch). Set from the window's
    // own scope segment and persisted — not a Settings control (see SettingsRegistryTests.NotSettings). A missing
    // key shows every branch.
    public GitGraph.GraphScope GitTreeScope { get; set; } = GitGraph.GraphScope.All;

    // The git Tree graph's ref-pill column width and lane column width, in DIPs, set by dragging the column edges in
    // the graph and persisted — not a Settings control (see SettingsRegistryTests.NotSettings). 0 (or a missing key)
    // means the default pill width and lanes sized to the graph.
    public double GitTreeRefsWidth { get; set; }
    public double GitTreeLanesWidth { get; set; }

    // The git graph's left rail (worktrees, branches, tags) width in DIPs, set by dragging its edge and persisted —
    // not a Settings control (see SettingsRegistryTests.NotSettings). 0 (or a missing key) means the default width.
    public double GitTreeRailWidth { get; set; }

    // Whether the git Tree window's files pane is collapsed to a strip (more room for the graph). Set from the pane's
    // own chevron — not a Settings control (see SettingsRegistryTests.NotSettings).
    public bool GitTreeFilesCollapsed { get; set; }

    // Whether the git Tree window's files pane shows a folder tree rather than flat path rows. Set from the pane's own
    // List/Tree toggle — not a Settings control (see SettingsRegistryTests.NotSettings).
    public bool GitTreeFilesAsTree { get; set; }

    // Whether the git graph paints each commit's author picture (initials until one is found) on its node, looked up
    // through gh and GitHub's avatar host. Set from the window's own header button — not a Settings control (see
    // SettingsRegistryTests.NotSettings). On by default.
    public bool GitTreeAvatars { get; set; } = true;

    // What the git graph's Pull button does on a plain click: the last choice made from its menu. Not a Settings
    // control (see SettingsRegistryTests.NotSettings).
    public GitGraph.PullMode GitTreePullMode { get; set; } = GitGraph.PullMode.FastForwardOnly;

    // Branches hidden from the git Tree graph and the remote branches it has seen, per repo, keyed by the repo's
    // shared git dir (see GitGraph.GraphRepoPrefs); and whether new remote branches that aren't the user's are hidden
    // as they arrive. Both set from the Tree window's rail, not Settings controls (see SettingsRegistryTests.NotSettings).
    public Dictionary<string, GitGraph.GraphRepoPrefs> GitTreeRepos { get; set; } = new();
    public bool GitTreeAutoHideOthers { get; set; }

    // Whether the git graph rail lists tags grouped by name (a tree split at / . - _) rather than in graph order. Set
    // from the Tags "⋯" menu, not a Settings control (see SettingsRegistryTests.NotSettings). On by default.
    public bool GitTreeTagGroups { get; set; } = true;

    // Quick links. Icons displayed below the usage bars; each opens the app or focuses it. The list
    // is the source of truth; null means "never configured" and triggers a one-time seed (see
    // MigrateQuickLinks) with the well-known presets, honouring the legacy switches below. An empty
    // (non-null) list means the user deliberately removed every link and is left alone.
    public List<QuickLink>? QuickLinks { get; set; }

    // User-defined initial placement for the two overlay presentations, set from the "Set initial
    // placements…" editor (header right-click). Each is stored relative to the nearest monitor corner
    // (anchor + DIP offset; see OverlayPlacement) so it survives a resolution change. Null means "use
    // the computed default" — floating pins to the primary monitor's top-right, dense docks to the
    // right edge — so a settings file predating the feature simply keeps today's behaviour. The editor
    // is the sole source of truth: a normal drag of the overlay is not persisted here. See
    // PlacementMath, OverlayCanvas.PlaceAtDefaultFloating and DenseController.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OverlayPlacement? FloatingPlacement { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OverlayPlacement? DensePlacement { get; set; }
    // The docked column's initial placement. Only its horizontal anchor (which edge) is meaningful — the
    // column is full-height and its width is fixed for now — so the editor stores the side here and ignores
    // the offsets. Null means the default (right edge of the primary monitor). See OverlayCanvas docked path.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OverlayPlacement? DockedPlacement { get; set; }

    // The floating overlay's and docked column's user-chosen widths in DIPs, set from the "Set initial
    // placements…" editor (drag the preview's edge). Null (or any value at/below the built-in default width)
    // means "use the default", so a settings file predating the feature keeps today's fixed-width layout. The
    // panel can only grow wider than the classic width, never narrower. Like position, the editor is the sole
    // on-disk source of truth — a live drag of the overlay's resize grip is runtime-only and not persisted here
    // (reset it from the header's right-click menu). See OverlayCanvas resize grips + PlacementEditorWindow.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? FloatingWidthDip { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? DockedWidthDip { get; set; }

    // The top-to-bottom order of the overlay's movable sections, set by dragging them in the Settings live
    // preview's "Rearrange" mode. Null means "use the default order" (see OverlaySectionOrder.Default), so a
    // settings file predating the feature keeps today's layout. Persisted by section name; a stale/partial list
    // is reconciled by OverlaySectionOrder.Normalize on the way onto the canvas. The header and outage bar are
    // fixed chrome and never appear here. See OverlayCanvas section layout + PreviewPane.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<OverlaySection>? SectionOrder { get; set; }

    // Most-recently-used emoji from Perch's own emoji picker, most-recent first, de-duplicated and capped at
    // RecentEmojiCap. Powers the picker's default "Recently used" grid so the reactions you actually reach for
    // are one click away. Runtime state rather than a user-facing setting (excluded from the registry via
    // SettingsRegistryTests.NotSettings); null/empty until the first pick. See EmojiPickerWindow + RecordRecentEmoji.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? RecentEmojis { get; set; }

    /// <summary>How many recently-used emoji the picker remembers (see <see cref="RecentEmojis"/>).</summary>
    public const int RecentEmojiCap = 24;

    /// <summary>Promote <paramref name="emoji"/> to the front of <see cref="RecentEmojis"/> (de-duplicating and
    /// capping the list), so the picker's "Recently used" grid tracks what you actually pick. No-ops on blank
    /// input. The caller <see cref="Save"/>s.</summary>
    public void RecordRecentEmoji(string? emoji)
    {
        if (string.IsNullOrWhiteSpace(emoji)) return;
        var list = RecentEmojis ??= new();
        list.RemoveAll(e => e == emoji);
        list.Insert(0, emoji);
        if (list.Count > RecentEmojiCap) list.RemoveRange(RecentEmojiCap, list.Count - RecentEmojiCap);
    }

    // Config-dir discovery (Layer 1). The user-declared list of extra Claude Code config directories
    // (each a CLAUDE_CONFIG_DIR root) Perch should watch alongside the primary ~/.claude — the whole set
    // besides the primary; nothing joins it by auto-detection (the editor's scan only suggests). Null/empty
    // means "none declared". Managed by the dedicated config-directories editor page, not a registry toggle
    // (like QuickLinks) — see docs/config-dir-plan.md. A missing key keeps it empty.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? DeclaredConfigDirs { get; set; }

    // Config-dir discovery (Layer 1). User-assigned display labels for config dirs, keyed by resolved real
    // path (see ConfigDirLabel). Drives the overlay's per-session directory chip: a dir with an entry shows
    // that label instead of its slug/dir-name, and a labelled *primary* shows a chip where it normally
    // wouldn't. A dir with no entry uses its default (the primary shows nothing). Managed by the config-
    // directories editor page. A missing key keeps it empty.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ConfigDirLabel>? ConfigDirLabels { get; set; }

    // LEGACY (auto-discovery era): config dirs the user removed (hidden) from the auto-discovered set, keyed
    // by resolved real path. Read once by ConfigDirMigration (a hidden dir isn't carried over) and then
    // cleared; nothing else reads or writes it.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? HiddenConfigDirs { get; set; }

    // Config-dir discovery (Layer 1). Config dirs the user turned Perch's hook install OFF for, keyed by
    // resolved real path — an opt-OUT (every non-primary dir defaults ON). HookInstaller.ReconcileAll strips
    // (and stops re-adding) Perch's managed hook block in a listed dir. The primary is always hooked and can
    // never appear here. See HookPolicy.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? HooksDisabledDirs { get; set; }

    // LEGACY (auto-discovery era): the hooks opt-IN for auto-discovered dirs, which defaulted off. Read once by
    // ConfigDirMigration (an opted-in dir keeps its hooks) and then cleared; nothing else reads or writes it.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? HooksEnabledDirs { get; set; }

    // True once config dirs are explicit-only: set on a fresh install, or by ConfigDirMigration after it has
    // turned the dirs an older version auto-discovered into declared ones. False = a settings file from before
    // the change that still needs migrating (a missing key reads false). Not a Settings-window control.
    public bool ConfigDirsExplicit { get; set; }

    // Config-dir discovery (Layer 1). Whether the per-session config-directory label (the small chip on a
    // session row, shown only when more than one config directory is in play) is drawn at all. On by default;
    // turning it off hides every dir chip regardless of the per-dir labels. Toggle "Config labels".
    public bool ShowConfigDirLabels { get; set; } = true;

    // Account guardrails (org discovery, Layer 2 / M2). User-declared "this directory must run on one of these
    // Claude accounts" rules (see AccountRule): a session whose working directory is at or under a rule's path
    // but signed into a different org than the rule allows gets an aggressive mismatch outline on its row.
    // Alerting only — Perch never blocks the session. Longest matching path wins. Managed by the Config
    // directories settings page. Null/empty means "no guardrails". A missing key keeps it empty.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AccountRule>? AccountRules { get; set; }

    // The account each config dir is meant to be signed into (see ExpectedAccount), set in the config-dir Edit dialog.
    // A dir whose live sign-in drifts from it is flagged on its Settings row, in the account pickers and on its
    // session-row chip. Null/empty means no expectations. A missing key keeps it empty.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ExpectedAccount>? ExpectedAccounts { get; set; }

    // Whether the overlay floats (classic panel) or docks (reserves a screen-edge column via the OS so
    // maximized windows can't cover it). Defaults to Floating, so an older settings file keeps today's
    // behaviour. Ctrl+Shift+W (HotkeyToggleDocked) collapses/expands the docked column. See OverlayCanvas.
    public OverlayPresentationMode OverlayMode { get; set; } = OverlayPresentationMode.Floating;

    // How the dense strip surfaces a session status change: Expand pops the hover panel open (the original
    // behaviour); Bubble floats a small speech bubble off the perch-logo row that fades after a couple of
    // seconds, leaving the strip collapsed. Defaults to Expand, so an older settings file keeps today's
    // behaviour. See OverlayCanvas.TriggerAttention and DenseController.ShowBubble.
    public DenseStatusChangeStyle DenseStatusChangeStyle { get; set; } = DenseStatusChangeStyle.Expand;

    // Integrations. Hypertree (the virtual-desktop branch manager) — when on, the overlay grows a
    // "Hypertree" section under the quick links listing its branches (main included), marking the one
    // you're on and jumping to any of them on click. Off by default and load-bearing while off: nothing
    // polls Hypertree's status file and no `htree` process is ever spawned until it's turned on, so the
    // integration costs nothing to the vast majority who don't have Hypertree. A missing key keeps it off.
    // See Perch.Data.Hypertree and docs/hypertree-integration.md.
    public bool HypertreeEnabled { get; set; }

    // Sprig (the workspace runner). When on, the overlay grows a collapsible "Sprig" section listing the workspaces
    // sprig has checked out and how many of each one's apps are ready, with start/stop/pause/resume and "open in
    // sprig" on each. Off by default and load-bearing while off: no `sprig` process runs until it's turned on, and
    // then only one long-lived `sprig watch --json`. See Perch.Data.Sprig and docs/sprig-integration-plan.md.
    public bool ShowSprig { get; set; }

    // Remembar (the task app). When on, the overlay grows a one-line Remembar strip (its logo, then the same note /
    // overdue / coming up / later / + controls as Remembar's own floating strip) fed by one `watch` connection to
    // Remembar's control pipe; its buttons open Remembar's Tasks, quick add and a new note. Off by default and
    // load-bearing while off: nothing is connected or probed. A dev Perch talks to a dev Remembar. See
    // Perch.Data.Remembar and docs/remembar-integration-plan.md.
    public bool ShowRemembar { get; set; }

    // Whether the Sprig section is open, toggled from its header's chevron — UI state, not a Settings control (see
    // SettingsRegistryTests.NotSettings). On by default.
    public bool SprigSectionExpanded { get; set; } = true;

    // A toast when a sprig app exits or fails, a workspace fails to start, or a workspace started from Perch becomes
    // ready. Only while ShowSprig is on (that's what reads sprig). Off by default; a work alert, so Quiet mode
    // doesn't hold it. See Perch.Data.Sprig.SprigNotices.
    public bool NotifySprig { get; set; }

    // GitHub pull requests. When on, each session whose working directory is a GitHub repo grows a merge
    // glyph on its overlay row once its current branch has a PR — clicking it opens a small flyout (title,
    // state, number) that links out to the PR in a browser. Off by default and load-bearing while off:
    // nothing runs the gh CLI until it's turned on, so it costs nothing to those who don't want it. A PR is
    // checked when a session first appears and then only every PullRequestIntervalMinutes, with "no PR"
    // cached just as long, so gh runs rarely. A missing key keeps it off. See Perch.Data.PrStatusService.
    public bool ShowPullRequests { get; set; }

    // How often (minutes) to re-check a working directory's PR with gh; also how long a "no PR" answer is
    // cached before the next check. Clamped to a sane floor when applied. Defaults to 5; a missing key
    // keeps that.
    public int PullRequestIntervalMinutes { get; set; } = 5;

    // GitHub alerts. When on, the overlay grows a one-line "GitHub" section saying how many open pull requests
    // need you (a review requested, new comments or changes requested on yours, yours ready to merge or failing,
    // one assigned to you); clicking it opens the alerts window listing them by repo. Polled through the gh CLI
    // every GitHubAlertsIntervalMinutes. Independent of ShowPullRequests (which is per-session-branch). Off by
    // default and load-bearing while off: nothing runs gh. See Perch.Data.GitHubAlertsClassifier.
    public bool ShowGitHubAlerts { get; set; }

    // How often (minutes) the GitHub alerts poll runs. Clamped to 2–60 when applied. Defaults to 5.
    public int GitHubAlertsIntervalMinutes { get; set; } = 5;

    // The GitHub dashboard window's view: grouping, row order, and "Updated within" days (0 = any; otherwise older
    // PRs are hidden from the window and the overlay strip alike). Set from the window's own toolbar — UI state, not
    // Settings-window controls. Read through GhListOptions.Normalize. See docs/github-dashboard-plan.md.
    public GhGroupBy GitHubDashboardGroupBy { get; set; } = GhGroupBy.Repo;
    public GhSortBy GitHubDashboardSortBy { get; set; } = GhSortBy.Urgency;
    public int GitHubDashboardMaxAgeDays { get; set; }

    // Where each repository is checked out (owner/repo → folder), remembered when the user starts a session from a
    // dashboard PR, so the next one in that repo doesn't ask. Read by RepoCheckoutResolver; a folder that no longer
    // exists is ignored. UI state, not a Settings-window control.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? GitHubRepoCheckouts { get; set; }

    // The worktree layout (a WorktreeLayout template) the user picked for a repository (owner/repo → template) in the
    // start-a-session dialog, preselected next time over the inferred one. Only written when the pick differs from
    // what Perch inferred. UI state, not a Settings-window control.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? GitHubRepoWorktreeLayouts { get; set; }

    // Prompt templates the user saved from the start-a-session dialog's "⋯" menu (Save as / Rename / Save / Delete),
    // offered after the built-ins. Null = none. See PrPromptLibrary. UI state, not a Settings-window control.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PrCustomTemplate>? PrSessionCustomTemplates { get; set; }

    // Feeds (Atom; RSS later). The subscriptions, edited on the Feeds settings page; null = none yet. Each
    // carries a stable id that names its cache/read-state files (Perch.Feeds.FeedStore validates it). See
    // docs/feeds-plan.md.
    public List<Perch.Feeds.FeedSubscription>? Feeds { get; set; }

    // The overlay's one-line row of story-style feed heads. Off by default and load-bearing while off: no feed
    // is fetched at all.
    public bool ShowFeeds { get; set; }

    // How often (minutes) each feed is checked, plus once (delayed + staggered) at startup. Clamped to 5–240
    // when applied. Defaults to 30.
    public int FeedsIntervalMinutes { get; set; } = 30;

    // A toast when new feed entries arrive (batched per feed per check; never for a newly added feed's backlog).
    public bool NotifyOnFeedEntry { get; set; }

    // The feeds story player's size (DIP) as the user last resized it by its edges; null = the default. UI state,
    // not a Settings control; clamped to the screen when the window opens.
    public double? FeedStoryWidthDip { get; set; }
    public double? FeedStoryHeightDip { get; set; }

    // Jira ticket deep-link. When on, a session whose git branch carries a Jira issue key (e.g.
    // SFTY-1234-add-audit-log) grows a small ticket glyph on its overlay row; clicking it opens the ticket at
    // https://{JiraSubdomain}.atlassian.net/browse/{KEY}. Pure and offline — the key is parsed from the branch
    // name and the URL string-built — so nothing ever calls the Jira API and no credentials are needed. Off by
    // default, and inert until JiraSubdomain is set; a missing key keeps it off. See Perch.Data.JiraLink.
    public bool ShowJiraTicket { get; set; }

    // The Jira site the ticket glyph links into, entered as a bare sub-domain ("acme") or the full host
    // ("acme.atlassian.net" / "https://acme.atlassian.net/"). Stored raw; normalised when consumed
    // (JiraLink.NormalizeSubdomain). Null/empty leaves the glyph inert even when ShowJiraTicket is on.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? JiraSubdomain { get; set; }

    // Optional comma-separated Jira project keys ("SFTY, PROJ") the branch key must belong to, so an unrelated
    // key elsewhere in a branch name isn't mistaken for a ticket. Empty/null matches any standard Jira key.
    // Stored raw.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? JiraProjectFilter { get; set; }

    // Global keyboard shortcuts (system-wide, work even when Perch isn't focused). Each is registered on
    // startup and re-registered live when the Hotkeys settings page edits it. A binding that's disabled or
    // invalid simply isn't registered; the OS refusing a combo (another app owns it) is ignored. The
    // defaults are the house style (Alt+Shift + a key); a missing key in an older settings file keeps them.
    //  • Dense    — collapse/expand the overlay (this was the app's only shortcut before, Alt+Shift+W).
    //  • Cycle    — focus the next active session's terminal, round-robin.
    //  • Switcher — pop the centred keyboard session switcher (Alt+Shift+Space).
    public HotkeyBinding HotkeyToggleDense { get; set; } = new(HotkeyModifiers.Alt | HotkeyModifiers.Shift, 'W');
    public HotkeyBinding HotkeyCycleSessions { get; set; } = new(HotkeyModifiers.Alt | HotkeyModifiers.Shift, 'S');
    public HotkeyBinding HotkeyOpenSwitcher { get; set; } = new(HotkeyModifiers.Alt | HotkeyModifiers.Shift, ' ');
    //  • Docked — collapse/expand the docked column (Ctrl+Shift+W). Only fires anything in Docked mode.
    public HotkeyBinding HotkeyToggleDocked { get; set; } = new(HotkeyModifiers.Control | HotkeyModifiers.Shift, 'W');
    //  • Roost — open/focus the Roost, every session side by side (Alt+Shift+R). The dense strip has no
    //    "+ New session" row, so this (and the tray menu) is how it's reached there.
    public HotkeyBinding HotkeyOpenRoost { get; set; } = new(HotkeyModifiers.Alt | HotkeyModifiers.Shift, 'R');

    // Which terminal the session switcher launches when reopening a closed session (`claude --resume <id>`
    // in its working directory). Auto picks the best available (Windows Terminal, else Command Prompt); an
    // explicit choice still falls back to a plain console if it can't be launched, and reopening degrades to
    // copying the command when no terminal is available at all. Serialised as its enum ordinal; a missing key
    // keeps Auto. See <see cref="Perch.Platform.ISessionLauncher"/>.
    public TerminalApp ReopenTerminal { get; set; } = TerminalApp.Auto;

    // Social. Master switch for the (opt-in) friends feed — sign in, add friends, post a status, and see
    // friends' statuses under the overlay. Off by default and load-bearing while off: no account, no token,
    // and not a single network call is made until it's turned on, so the feature costs nothing to everyone
    // who never enables it. A missing key keeps it off. See docs/social-feed-plan.md.
    public bool SocialEnabled { get; set; }

    // Whether the overlay's social region is expanded (the full friends roster) or collapsed to just its header.
    // Toggled by the region's own chevron and persisted here so it survives a restart. Expanded by default.
    public bool SocialRegionExpanded { get; set; } = true;

    // Whether the overlay's session rows are compact (one line each, no activity/elapsed line) or roomy. Toggled by
    // the density button on the "+ New session" row. Roomy by default, the layout everyone already knows.
    public bool CompactSessionRows { get; set; }

    // Whether a friend posting a status pops a desktop notification (gated too by the master NotificationsEnabled
    // switch). Fired by SocialFeedMonitorHost when a poll (nudged live by Realtime, or on the next tick) surfaces
    // a new post by someone other than you. Gated by SocialEnabled. On by default; a missing key keeps it on.
    public bool NotifyOnFriendPost { get; set; } = true;

    // Whether being challenged to a Connect 4 game pops a desktop notification (gated too by the master
    // NotificationsEnabled switch). Fired by SocialFeedMonitorHost when a poll (nudged live by the inbox
    // broadcast, or on the next tick) surfaces a new invite waiting on you. Gated by SocialEnabled. On by
    // default; a missing key keeps it on.
    public bool NotifyOnGameInvite { get; set; } = true;

    // When Windows Do Not Disturb is on, collapse the friends region (and hold off friend-post toasts) so the
    // social feature goes quiet with the rest of the system. On by default; collapsing is one-shot — it won't
    // spring back open on a new post. A missing key keeps it on.
    public bool CloseFeedInDoNotDisturb { get; set; } = true;

    // Whether the overlay header carries a Do Not Disturb button (right-hand cluster) that shows the OS DND
    // state and flips it with one click. Windows-only (see IDoNotDisturb.CanToggle). Off by default; a missing
    // key keeps it off.
    public bool ShowDndButton { get; set; }

    // How many friends the roster shows at once (most-recently-active first); the rest fold into a "+N more"
    // line. Default 3 to keep the region compact in the narrow overlay.
    public int MaxFriendsShown { get; set; } = 3;

    // How long (in hours) a friend's posted status stays visible in the roster before it's considered stale and
    // filtered out. Set from the Friends window (a dropdown of presets), not a Settings-window control. Default
    // 48 (2 days) — long enough that a status posted yesterday is still there today. Clamped 1..168 on read.
    public int SocialStatusFreshnessHours { get; set; } = 48;

    // "Big reactions": when a friend reacts to your own status, float the reaction as a large emoji bubble
    // that wobbles up the screen and pops if you click it. On by default (only ever fires once Social is on
    // and someone reacts to you); the effect itself carries a "turn these off" control, which flips this.
    public bool ShowLargeReactions { get; set; } = true;

    // "Perch reacts": the tray and overlay bird wears the aggregate session mood — dozing (faded, a
    // trail of z's) when nothing's running, plainly alert while sessions work, a "!" badge when one
    // needs you, and visibly panicking (red bang + flying sweat) when a session looks stuck. Pure
    // whimsy layered over the existing status cues. On by default; a missing key keeps it on.
    public bool PerchReacts { get; set; } = true;

    // "Celebrate new unlocks": when on, unlocking new achievement badges plays the full-screen card reveal
    // (up to a few cards side by side, plus a "+N more" card for a big batch). Off unlocks silently (the
    // badges are still recorded and show in the Achievements window). On by default; a missing key keeps it on.
    public bool NotifyOnAchievement { get; set; } = true;

    // "Unlock toast messages": when on, each new unlock also pops a desktop toast (a single summary toast
    // for a big batch). This is separate from — and on top of — the card reveal, and can get noisy, so it's
    // off by default; a missing key keeps it off. The card reveal is the primary celebration.
    public bool AchievementToasts { get; set; }

    // Update checking. The version string of an update that has been detected and surfaced to the user
    // (via the "update available" notification, overlay button, tray menu and About highlight). Null
    // means no update is currently pending. Its presence is what suppresses re-notifying on subsequent
    // checks (even if a still-newer version appears) and what restores the "update available" UI across
    // restarts. Cleared the moment an update is actually applied, so a stale entry can't stick and any
    // drift is re-caught by the post-update startup check. See OverlayApplicationContext's update flow.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PendingUpdateVersion { get; set; }

    // Pop the "what's new" changelog window on the first launch after an update, showing only the entries
    // newer than LastSeenVersion. On by default; the window's "Don't show changelogs again" button flips
    // this off. See ChangelogWindow + App.OnFrameworkInitializationCompleted.
    public bool ShowChangelogOnUpdate { get; set; } = true;

    // The app version that last ran on this machine, stamped every launch. Compared against
    // AppInfo.Version at startup to detect an update and pick which changelog entries are new. Null on a
    // fresh install (nothing to show — seeded silently on first run). See the startup changelog check.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastSeenVersion { get; set; }

    // First-run onboarding (the guided Quick Start). FirstRunComplete flips true once the wizard has been
    // finished (or dismissed) — the tray only auto-shows it while this is false, so it appears on a genuinely
    // fresh install and never again. An install that predates onboarding (a settings.json with no
    // FirstRunComplete key) is seeded true by MigrateFirstRun so an update doesn't ambush a returning user
    // with it. Not a Settings-window control (re-run it from the Getting Started section instead). See
    // docs/onboarding-quickstart-plan.md.
    public bool FirstRunComplete { get; set; }

    // The starter tier last chosen in the Quick Start, or null when the user hand-customised the set (or has
    // never run it). Used only to pre-select a tier when the wizard is re-run. Persisted by name (see the enum
    // converter). Not a Settings-window control.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OnboardingTier? OnboardingTierChosen { get; set; }

    // Legacy quick-link switches (pre-configurable links). Kept only so an older settings file can be
    // migrated into QuickLinks on load; nullable to tell "absent" from "false", and cleared once
    // folded in so they're not re-written. See MigrateQuickLinks.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ShowGitKraken { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ShowSlack     { get; set; }

    // Process-wide persistence kill-switch, for hosts that build real windows/controls around throwaway
    // AppSettings instances — the headless render harness and the test host. Their Debug builds share the
    // real "Perch (Dev)" profile (AppProfile), so a stray Save() from a posed control overwrites the
    // developer's actual settings with defaults; FirstRunComplete=false in that file then re-runs the
    // first-run Quick Start on the next dev launch. That exact wipe shipped once: SettingsCatalogView's
    // field editor saves on TextChanged, and Avalonia raises the *initial* programmatic text assignment
    // asynchronously, so merely rendering the catalogue saved its throwaway defaults over the real file.
    // The per-call-site fixes stop the known offenders; this switch makes the whole class of bug impossible
    // in processes that should never persist.
    private static bool _persistenceDisabled;
    public static void DisablePersistence() => _persistenceDisabled = true;

    /// <summary>True in a process that must never persist (tests, the headless renderer). Other per-profile stores
    /// that shouldn't touch the real files there (e.g. <see cref="SessionStatsCache"/>) read this one switch.</summary>
    internal static bool PersistenceDisabled => _persistenceDisabled;

    // Set on the stand-in returned when a settings file exists but couldn't be read (locked by another
    // process mid-write, a permissions hiccup). This instance is defaults, not the user's data — persisting
    // it would overwrite their intact file — so Save() declines for the rest of the session and the next
    // clean launch reads the real file again. Internal (non-public accessors), so it never serializes.
    internal bool SaveSuppressed { get; private set; }

    // True when this instance came from the salvage path, so some of the user's values may be missing. Anything
    // that deletes data by what settings don't reference (the quick-link icon sweep) stands down. Internal, so it
    // never serializes.
    internal bool Recovered { get; private set; }

    /// <summary>Whether these settings are the user's whole file, read cleanly, so housekeeping may trust that
    /// what they don't mention is unused.</summary>
    internal bool LoadedCleanly => !SaveSuppressed && !Recovered;

    public static AppSettings Load()
    {
        var (json, existed) = ReadSettingsFile();

        if (json is not null)
        {
            try
            {
                var s = JsonSerializer.Deserialize<AppSettings>(json) ?? new();
                s.MigrateQuickLinks();
                s.MigrateStartMode();
                s.MigrateFirstRun(json);
                return s;
            }
            catch
            {
                // The file exists but wouldn't parse as a whole even with the tolerant enum converters (a
                // truncated write, a bad hand-edit, a property whose shape changed). NEVER silently discard
                // it and reset to defaults — that both loses the user's settings and, because a fresh
                // AppSettings has FirstRunComplete=false, re-runs the first-run Quick Start on someone who's
                // clearly used Perch before. Instead: keep a copy of the unreadable file for recovery, then
                // salvage optimistically — merge in every property that still reads individually, because a
                // broken settings file is usually only off by one value and still full of good ones.
                BackupUnreadable(json);
                var recovered = SalvageMerge(json);
                recovered.Recovered = true;
                recovered.MigrateQuickLinks();
                recovered.MigrateStartMode();
                return recovered;
            }
        }

        if (existed)
        {
            // A file is (or may be) there, but reading it failed even after retries. Not a first run, and
            // these defaults are not the user's settings: skip the Quick Start and refuse to save over the
            // intact file for this session (see SaveSuppressed).
            var standIn = new AppSettings { FirstRunComplete = true, SaveSuppressed = true };
            standIn.MigrateQuickLinks();
            standIn.MigrateStartMode();
            return standIn;
        }

        // No settings file — a genuinely fresh install. FirstRunComplete stays false so the Quick Start runs.
        // Nor are there any auto-discovered config dirs to carry over: start explicit.
        var fresh = new AppSettings { ConfigDirsExplicit = true };
        fresh.MigrateQuickLinks();
        fresh.MigrateStartMode();
        return fresh;
    }

    // Reads the settings file with shared access (the hook, an exiting instance and this one can touch it
    // concurrently) and a couple of brief retries, so a moment of contention never masquerades as a fresh
    // install. (null, false) = provably no file; (null, true) = a file may be there but wasn't readable.
    private static (string? Json, bool Existed) ReadSettingsFile()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(fs);
                return (reader.ReadToEnd(), true);
            }
            catch (FileNotFoundException) { return (null, false); }
            catch (DirectoryNotFoundException) { return (null, false); }
            catch { Thread.Sleep(40); }
        }
        return (null, true);
    }

    // The optimistic per-property merge behind Load()'s recovery path: when the file no longer deserializes
    // as a whole, every property that still reads individually is kept — only the broken value(s) fall back
    // to defaults. FirstRunComplete is seeded true up front (a file existing is proof this isn't a first
    // run) and then, like everything else, takes the file's own value when that value is readable.
    internal static AppSettings SalvageMerge(string json)
    {
        var salvaged = new AppSettings { FirstRunComplete = true };
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return salvaged;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                var pi = typeof(AppSettings).GetProperty(prop.Name);
                if (pi is not { CanWrite: true }) continue;
                try { pi.SetValue(salvaged, JsonSerializer.Deserialize(prop.Value, pi.PropertyType)); }
                catch { /* this property is the broken bit — skip it, keep the rest */ }
            }
        }
        catch { /* not even JSON (torn write) — defaults, with FirstRunComplete kept */ }
        return salvaged;
    }

    // Best-effort side copy of a settings file we couldn't parse, so a user (or a bug report) can recover it
    // instead of it being overwritten by the next Save. Kept at a fixed name — the latest unreadable file wins.
    private static void BackupUnreadable(string json)
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath)!;
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "settings.unreadable.json"), json);
        }
        catch { }
    }

    // Seeds FirstRunComplete for a settings file written before the onboarding Quick Start existed: such a
    // file has no "FirstRunComplete" key, and its owner has clearly used Perch before, so mark onboarding done
    // rather than ambushing them with the first-run wizard after an update. A file already written by this
    // version carries the key (even when false — a fresh install that quit mid-onboarding) and is left as-is,
    // so the wizard still reappears for someone who hasn't finished it. Keyed off raw key presence, not the
    // deserialized value, precisely so those two "false" cases can be told apart. Best-effort: unparseable
    // JSON leaves the default.
    internal void MigrateFirstRun(string? rawJson)
    {
        if (rawJson == null) return;
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                !doc.RootElement.TryGetProperty(nameof(FirstRunComplete), out _))
                FirstRunComplete = true;
        }
        catch { }
    }

    // Folds the legacy AutoStartOnFirstSession switch into StartMode: it was on -> "on session start",
    // it was off (or the file predates both) -> "off". Only applies when the legacy key is present and
    // StartMode is still at its default, so a file already written by this version keeps its mode. The
    // legacy switch is then dropped either way, so it stops being persisted.
    internal void MigrateStartMode()
    {
        if (AutoStartOnFirstSession is { } legacy && StartMode == StartMode.Off)
            StartMode = legacy ? StartMode.OnSessionStart : StartMode.Off;
        AutoStartOnFirstSession = null;
    }

    // Seeds QuickLinks the first time (null list), one entry per well-known preset. Each preset is
    // enabled only if its legacy ShowGitKraken/ShowSlack switch was on, so an upgrade preserves the
    // user's previous choice; a clean install gets both presets present-but-off. Presets are name-only
    // (no pinned path): the icon and launch resolve through the Start Menu, so they show the real logo
    // and survive app updates. The legacy switches are then dropped so they stop being persisted.
    private void MigrateQuickLinks()
    {
        if (QuickLinks != null) return;

        QuickLinks =
        [
            new QuickLink { Name = "GitKraken", Enabled = ShowGitKraken == true },
            new QuickLink { Name = "Slack",     Enabled = ShowSlack     == true },
        ];
        ShowGitKraken = null;
        ShowSlack     = null;
    }

    // A detached deep copy, made through the same JSON round-trip used to persist — so the Settings live
    // preview can mutate a snapshot and render it against a throwaway overlay without touching (or saving)
    // the user's real settings. `this` is already migrated, so the copy needs no re-migration: the legacy
    // nullable keys are cleared (and skipped when writing null), and QuickLinks is non-null so its one-time
    // seed doesn't re-run on the clone.
    public AppSettings Clone() =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this)) ?? new();

    // Saves run one at a time: two threads saving at once used to share a fixed ".tmp" name and could tear it.
    private static readonly Lock SaveGate = new();

    public void Save()
    {
        // No-persist guards: the render/test hosts (process-wide) and the unreadable-file stand-in
        // (per-instance) must never overwrite the user's real file. See DisablePersistence / SaveSuppressed.
        if (_persistenceDisabled || SaveSuppressed) return;
        try
        {
            // Atomic (unique temp, flushed, then renamed over the file) so a process killed mid-save can never
            // leave a truncated file for the next launch to misread as corrupt (review fixes CP14).
            lock (SaveGate)
                AtomicFile.Write(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            DiagnosticLog.Append("settings.log", $"Save failed for {FilePath}: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
