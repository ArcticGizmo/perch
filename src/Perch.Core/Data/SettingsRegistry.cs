namespace Perch.Data;

/// <summary>
/// The single description of every user-facing setting — the spine the redesigned Settings window is built
/// on. Search filters <see cref="All"/> by name/keywords, the catalogue groups it by
/// <see cref="SettingDescriptor.Surface"/>, and the live preview reads each entry's
/// <see cref="SettingDescriptor.Preview"/> to know which glyph to spotlight. Every entry names the
/// <see cref="AppSettings"/> property it governs (<see cref="SettingDescriptor.Backing"/>), and a test
/// (<c>SettingsRegistryTests</c>) fails the build if a user-facing property is ever added without an entry.
///
/// <para>Toggle and stepper entries carry live get/set bindings; richer kinds (slider, dropdown, hotkey,
/// field, list) are listed for findability and get their bespoke editors as the catalogue is built out.</para>
/// </summary>
internal static class SettingsRegistry
{
    /// <summary>Every setting, in a sensible reading order (grouped by surface).</summary>
    public static IReadOnlyList<SettingDescriptor> All { get; } =
    [
        // ── Session row ──────────────────────────────────────────────────────
        Toggle("permission-mode-badges", "Permission-mode badges",
            "Show Plan / Accept edits / Auto / Bypass next to a session.",
            SettingSurface.SessionRow, ["plan", "accept", "edits", "auto", "bypass", "mode", "badge", "permission"],
            PreviewTarget.ModeBadge, nameof(AppSettings.ShowPermissionModeBadges),
            s => s.ShowPermissionModeBadges, (s, v) => s.ShowPermissionModeBadges = v),

        Toggle("task-progress", "Task progress",
            "The n/m task-checklist count from a session's to-do list.",
            SettingSurface.SessionRow, ["task", "todo", "checklist", "progress", "count"],
            PreviewTarget.TaskProgress, nameof(AppSettings.ShowTaskProgress),
            s => s.ShowTaskProgress, (s, v) => s.ShowTaskProgress = v),

        Toggle("background-tasks", "Background tasks",
            "A count of a session's background shells and monitors, so an idle session with a dev server or watcher still running doesn't look finished.",
            SettingSurface.SessionRow, ["background", "shell", "monitor", "server", "watch", "running", "task", "count"],
            PreviewTarget.BackgroundTasks, nameof(AppSettings.ShowBackgroundTasks),
            s => s.ShowBackgroundTasks, (s, v) => s.ShowBackgroundTasks = v),

        Toggle("context-pressure", "Context pressure",
            "Thermometer glyph showing how full a session's context window is.",
            SettingSurface.SessionRow,
            ["context", "window", "pressure", "thermometer", "fill", "tokens", "full", "green", "segment"],
            PreviewTarget.ContextPressure, nameof(AppSettings.ShowContextPressure),
            s => s.ShowContextPressure, (s, v) => s.ShowContextPressure = v),

        Info("context-thresholds", "Context pressure thresholds",
            "The yellow / orange / red bands for the context thermometer.",
            SettingSurface.SessionRow, SettingKind.Slider,
            ["context", "threshold", "yellow", "orange", "red", "band", "percent"], PreviewTarget.ContextPressure,
            nameof(AppSettings.ContextPressureYellowPercent), nameof(AppSettings.ContextPressureOrangePercent),
            nameof(AppSettings.ContextPressureRedPercent)),

        Toggle("context-green-segment", "Always show context pressure",
            "Always show the thermometer — green while context is low — instead of hiding it until the first threshold.",
            SettingSurface.SessionRow, ["context", "green", "segment", "below", "threshold", "always", "show"],
            PreviewTarget.ContextPressure, nameof(AppSettings.ShowContextGreenSegment),
            s => s.ShowContextGreenSegment, (s, v) => s.ShowContextGreenSegment = v),

        Toggle("notes", "Pinned notes",
            "Show a session's pinned note glyph and text on its row.",
            SettingSurface.SessionRow, ["note", "pinned", "sticky", "reminder", "text"],
            PreviewTarget.Note, nameof(AppSettings.ShowNotes),
            s => s.ShowNotes, (s, v) => s.ShowNotes = v),

        Toggle("burn-rate", "Burn rate",
            "Live tokens-per-minute for a running session.",
            SettingSurface.SessionRow, ["burn", "rate", "tokens", "minute", "speed", "live"],
            PreviewTarget.BurnRate, nameof(AppSettings.ShowBurnRate),
            s => s.ShowBurnRate, (s, v) => s.ShowBurnRate = v),

        Toggle("waiting-timer", "Waiting timer",
            "How long a blocked session has been waiting on you.",
            SettingSurface.SessionRow, ["waiting", "timer", "idle", "attention", "blocked", "input"],
            PreviewTarget.WaitingTimer, nameof(AppSettings.ShowWaitingTimer),
            s => s.ShowWaitingTimer, (s, v) => s.ShowWaitingTimer = v),

        Stepper("waiting-timer-red", "Waiting timer red threshold",
            "Minutes a session waits before the timer reaches full red.",
            SettingSurface.SessionRow, ["waiting", "timer", "red", "minutes", "threshold"],
            PreviewTarget.WaitingTimer, nameof(AppSettings.WaitingTimerRedMinutes),
            s => s.WaitingTimerRedMinutes, (s, v) => s.WaitingTimerRedMinutes = v),

        Toggle("artifacts", "Artifacts",
            "Clickable glyph for a session's published web artifacts.",
            SettingSurface.SessionRow, ["artifact", "published", "link", "web", "claude.ai"],
            PreviewTarget.Artifacts, nameof(AppSettings.ShowArtifacts),
            s => s.ShowArtifacts, (s, v) => s.ShowArtifacts = v),

        Toggle("roost-button", "Roost button",
            "Split-panes button on the + New session row that opens the Roost - every session side by side, with the ones that need you drawn to the eye. A dot on it means a session is waiting. The Roost is also on the tray menu and its shortcut (Alt+Shift+R).",
            SettingSurface.SessionRow, ["roost", "command center", "tmux", "panes", "grid", "dashboard", "all sessions", "side by side"],
            PreviewTarget.RoostButton, nameof(AppSettings.ShowRoostButton),
            s => s.ShowRoostButton, (s, v) => s.ShowRoostButton = v),

        Toggle("markdown", "Markdown glyph",
            "Glyph on a session that produced a .md file. The \"Markdown files...\" right-click item (a viewer/editor for the project's Markdown) is always available regardless.",
            SettingSurface.SessionRow, ["markdown", "md", "docs", "readme", "notes", "editor", "viewer", "glyph"],
            PreviewTarget.Markdown, nameof(AppSettings.ShowMarkdown),
            s => s.ShowMarkdown, (s, v) => s.ShowMarkdown = v),

        Toggle("ide-status-icons", "IDE status icons",
            "For a session hosted by an app - an IDE (VS Code, Cursor, a JetBrains IDE) or Claude Desktop - show that app's icon in place of the status dot, recoloured to the status colour. Off shows the plain coloured dot.",
            SettingSurface.SessionRow, ["ide", "editor", "vscode", "cursor", "windsurf", "jetbrains", "desktop", "icon", "host", "dot", "status"],
            PreviewTarget.None, nameof(AppSettings.ShowIdeStatusIcons),
            s => s.ShowIdeStatusIcons, (s, v) => s.ShowIdeStatusIcons = v),

        Toggle("git-stats", "Git line churn",
            "The +added / -removed chip from git diff in a session's directory.",
            SettingSurface.SessionRow, ["git", "diff", "lines", "added", "removed", "churn", "numstat"],
            PreviewTarget.GitStats, nameof(AppSettings.ShowGitStats),
            s => s.ShowGitStats, (s, v) => s.ShowGitStats = v),

        Toggle("worktree-glyph", "Worktree glyph",
            "A tree glyph on a session working in a git worktree rather than the repo's main checkout - whether it started there or moved in to edit. Hover for the worktree and branch; click for the git graph.",
            SettingSurface.SessionRow, ["worktree", "git", "tree", "branch", "checkout", "linked", "glyph"],
            PreviewTarget.Worktree, nameof(AppSettings.ShowWorktreeGlyph),
            s => s.ShowWorktreeGlyph, (s, v) => s.ShowWorktreeGlyph = v),

        Toggle("media-controller", "Now-playing media",
            "The media controller strip - track plus previous / play-pause / next.",
            SettingSurface.SessionRow, ["media", "music", "now", "playing", "spotify", "track", "controller", "sound"],
            PreviewTarget.MediaController, nameof(AppSettings.ShowMediaController),
            s => s.ShowMediaController, (s, v) => s.ShowMediaController = v),

        Toggle("mic-presence", "Microphone presence",
            "Which app currently holds the microphone.",
            SettingSurface.SessionRow, ["mic", "microphone", "voice", "recording", "presence", "teams", "zoom", "slack"],
            PreviewTarget.MicPresence, nameof(AppSettings.ShowMicPresence),
            s => s.ShowMicPresence, (s, v) => s.ShowMicPresence = v),

        Toggle("daemon-processes", "Daemon workers",
            "List the Claude Code background daemon's headless worker sessions.",
            SettingSurface.SessionRow, ["daemon", "background", "headless", "worker", "processes"],
            PreviewTarget.DaemonProcesses, nameof(AppSettings.ShowDaemonProcesses),
            s => s.ShowDaemonProcesses, (s, v) => s.ShowDaemonProcesses = v),

        Toggle("todos", "Todos",
            "Show a Todo line on the overlay counting your open and overdue todos; click it to open the list.",
            SettingSurface.SessionRow, ["todo", "to-do", "task", "reminder", "due", "checklist"],
            PreviewTarget.Todos, nameof(AppSettings.ShowTodos),
            s => s.ShowTodos, (s, v) => s.ShowTodos = v),

        Toggle("recent-sessions", "Recent sessions",
            "A Recent button beside the Roost button lists the sessions that ended lately, to pick back up - filter it to the ones a restart interrupted or that ended just before a shutdown.",
            SettingSurface.SessionRow, ["recent", "history", "ended", "closed", "interrupted", "restart", "shutdown", "resume", "recover", "crash"],
            PreviewTarget.RecentSessions, nameof(AppSettings.ShowRecentSessions),
            s => s.ShowRecentSessions, (s, v) => s.ShowRecentSessions = v),

        Toggle("todo-reminders", "Todo reminders",
            "Fire a desktop notification when a todo's due time arrives.",
            SettingSurface.Notifications, ["todo", "reminder", "due", "notify", "alert", "toast"],
            PreviewTarget.Todos, nameof(AppSettings.TodoRemindersEnabled),
            s => s.TodoRemindersEnabled, (s, v) => s.TodoRemindersEnabled = v),

        Toggle("stuck-detection", "Stuck detection",
            "Amber warning glyph when a session is spinning - error streaks or failing loops.",
            SettingSurface.SessionRow, ["stuck", "runaway", "loop", "error", "streak", "frozen", "spinning"],
            PreviewTarget.Stuck, nameof(AppSettings.StuckDetectionEnabled),
            s => s.StuckDetectionEnabled, (s, v) => s.StuckDetectionEnabled = v),

        Toggle("detect-error-streaks", "Detect error streaks",
            "Flag a session with several tool calls failing in a row.",
            SettingSurface.SessionRow, ["stuck", "error", "streak", "failing", "detect"],
            PreviewTarget.Stuck, nameof(AppSettings.DetectErrorStreaks),
            s => s.DetectErrorStreaks, (s, v) => s.DetectErrorStreaks = v),

        Toggle("detect-failing-loops", "Detect failing loops",
            "Flag a session repeating the same failing action.",
            SettingSurface.SessionRow, ["stuck", "loop", "failing", "repeat", "detect"],
            PreviewTarget.Stuck, nameof(AppSettings.DetectFailingLoops),
            s => s.DetectFailingLoops, (s, v) => s.DetectFailingLoops = v),

        Toggle("hide-inactive-team", "Hide inactive team members",
            "Drop idle teammates from the overlay roster.",
            SettingSurface.SessionRow, ["team", "teammate", "idle", "inactive", "roster", "hide", "agents"],
            PreviewTarget.None, nameof(AppSettings.HideInactiveTeamMembers),
            s => s.HideInactiveTeamMembers, (s, v) => s.HideInactiveTeamMembers = v),

        // ── Usage bars ───────────────────────────────────────────────────────
        Toggle("usage-bars", "Usage bars",
            "The 5-hour and weekly rate-limit usage bars.",
            SettingSurface.UsageBars, ["usage", "limit", "quota", "5-hour", "weekly", "consumption", "rate", "bar"],
            PreviewTarget.UsageBars, nameof(AppSettings.ShowUsage),
            s => s.ShowUsage, (s, v) => s.ShowUsage = v),

        Toggle("monthly-spend", "Monthly spend",
            "A bar showing this month's extra-usage spend against your monthly limit.",
            SettingSurface.UsageBars,
            ["monthly", "spend", "extra", "usage", "credits", "overage", "cost", "dollars", "budget", "limit", "mtd", "bill"],
            PreviewTarget.UsageBars, nameof(AppSettings.ShowMonthlySpend),
            s => s.ShowMonthlySpend, (s, v) => s.ShowMonthlySpend = v),

        Toggle("auth-expiry", "Sign-in expiry",
            "Countdowns beside each account for when its access token expires and when you'll need to log in again.",
            SettingSurface.UsageBars,
            ["sign-in", "signin", "login", "log in", "token", "expiry", "expire", "expires", "auth", "oauth", "refresh", "session"],
            PreviewTarget.UsageBars, nameof(AppSettings.ShowAuthExpiry),
            s => s.ShowAuthExpiry, (s, v) => s.ShowAuthExpiry = v),

        Toggle("auto-refresh-sign-in", "Keep sign-ins fresh (experimental)",
            "5 minutes before an account's access token expires, Perch briefly runs Claude Code to renew it, so usage keeps updating and new or restarted sessions start signed in even with no Claude Code open. It never logs in for you: if a login can't be renewed, a Login required button appears over that account's usage bars. Sessions already running keep the token they started with.",
            SettingSurface.UsageBars,
            ["sign-in", "signin", "login", "log in", "token", "refresh", "renew", "auth", "oauth", "expiry", "experimental", "beta"],
            PreviewTarget.UsageBars, nameof(AppSettings.AutoRefreshSignIn),
            s => s.AutoRefreshSignIn, (s, v) => s.AutoRefreshSignIn = v),

        // ── System & metrics ─────────────────────────────────────────────────
        Toggle("system-metrics", "System metrics",
            "Whole-machine CPU + RAM strip at the top of the panel.",
            SettingSurface.SystemMetrics, ["cpu", "ram", "memory", "system", "machine", "metrics", "usage"],
            PreviewTarget.SystemMetrics, nameof(AppSettings.ShowSystemMetrics),
            s => s.ShowSystemMetrics, (s, v) => s.ShowSystemMetrics = v),

        Toggle("system-metrics-timeline", "CPU and RAM timelines",
            "Draw CPU and RAM as graphs of the last fifteen minutes (0–100%), like the temperature row, instead of simple bars. You can also switch from the system metrics' right-click menu. Needs System metrics.",
            SettingSurface.SystemMetrics, ["cpu", "ram", "memory", "timeline", "graph", "history", "chart", "sparkline", "simple", "bars"],
            PreviewTarget.SystemMetrics, nameof(AppSettings.SystemMetricsTimeline),
            s => s.SystemMetricsTimeline, (s, v) => s.SystemMetricsTimeline = v),

        Toggle("temperature-chip", "Temperature",
            "A temperature row under the system metrics bars: the last fifteen minutes as a graph and the reading now, from the hottest sensor (or the one you pick from its right-click menu), coloured by how hot it is. Hover for every sensor. Needs System metrics.",
            SettingSurface.SystemMetrics, ["temperature", "temp", "thermal", "heat", "hot", "sensor", "gpu", "disk", "throttle", "throttling", "celsius"],
            PreviewTarget.SystemMetrics, nameof(AppSettings.ShowTemperature),
            s => s.ShowTemperature, (s, v) => s.ShowTemperature = v),

        Toggle("session-metrics", "Per-session metrics",
            "A CPU/RAM mini-bar on each session row.",
            SettingSurface.SystemMetrics, ["cpu", "ram", "memory", "session", "per-session", "mini", "bar"],
            PreviewTarget.SessionMetrics, nameof(AppSettings.ShowSessionMetrics),
            s => s.ShowSessionMetrics, (s, v) => s.ShowSessionMetrics = v),

        Toggle("include-subprocess-metrics", "Include subprocesses",
            "Roll a session's metrics up over its whole process tree.",
            SettingSurface.SystemMetrics, ["subprocess", "process", "tree", "rollup", "cpu", "ram", "mcp"],
            PreviewTarget.None, nameof(AppSettings.IncludeSubprocessMetrics),
            s => s.IncludeSubprocessMetrics, (s, v) => s.IncludeSubprocessMetrics = v),

        Toggle("service-status", "Service status footer",
            "Outage footer when status.claude.com reports a problem.",
            SettingSurface.SystemMetrics, ["status", "outage", "incident", "service", "down", "claude.com"],
            PreviewTarget.ServiceStatus, nameof(AppSettings.ShowServiceStatus),
            s => s.ShowServiceStatus, (s, v) => s.ShowServiceStatus = v),

        Stepper("service-status-interval", "Service status poll interval",
            "How often (minutes) to poll status.claude.com.",
            SettingSurface.SystemMetrics, ["status", "poll", "interval", "minutes"],
            PreviewTarget.ServiceStatus, nameof(AppSettings.ServiceStatusIntervalMinutes),
            s => s.ServiceStatusIntervalMinutes, (s, v) => s.ServiceStatusIntervalMinutes = v),

        // ── Notifications ────────────────────────────────────────────────────
        Toggle("notifications-enabled", "Desktop notifications",
            "Master switch for desktop toasts and chimes.",
            SettingSurface.Notifications, ["notification", "toast", "desktop", "alert", "popup", "balloon"],
            PreviewTarget.None, nameof(AppSettings.NotificationsEnabled),
            s => s.NotificationsEnabled, (s, v) => s.NotificationsEnabled = v),

        Toggle("notify-done", "Notify when done",
            "Toast when a session finishes working.",
            SettingSurface.Notifications, ["notify", "done", "finished", "complete", "toast"],
            PreviewTarget.None, nameof(AppSettings.NotifyOnDone),
            s => s.NotifyOnDone, (s, v) => s.NotifyOnDone = v),

        Toggle("notify-waiting", "Notify when waiting for input",
            "Toast when a session is blocked on a prompt.",
            SettingSurface.Notifications, ["notify", "waiting", "input", "prompt", "blocked"],
            PreviewTarget.None, nameof(AppSettings.NotifyOnWaitingInput),
            s => s.NotifyOnWaitingInput, (s, v) => s.NotifyOnWaitingInput = v),

        Toggle("notify-api-error", "Notify on API error",
            "Toast when a session's request errored and it stopped.",
            SettingSurface.Notifications, ["notify", "api", "error", "failure", "529", "overloaded"],
            PreviewTarget.None, nameof(AppSettings.NotifyOnApiError),
            s => s.NotifyOnApiError, (s, v) => s.NotifyOnApiError = v),

        Toggle("notify-pr-finished", "Notify when a PR finishes",
            "Toast when a tracked pull request is merged or closed.",
            SettingSurface.Notifications, ["notify", "pr", "pull request", "merged", "closed", "github"],
            PreviewTarget.None, nameof(AppSettings.NotifyOnPrFinished),
            s => s.NotifyOnPrFinished, (s, v) => s.NotifyOnPrFinished = v),

        Toggle("notify-pr-reviewed", "Notify when a PR is reviewed",
            "Toast when a new review is added to a tracked pull request.",
            SettingSurface.Notifications, ["notify", "pr", "pull request", "review", "reviewed", "comment", "changes"],
            PreviewTarget.None, nameof(AppSettings.NotifyOnPrReviewed),
            s => s.NotifyOnPrReviewed, (s, v) => s.NotifyOnPrReviewed = v),

        Toggle("notify-pr-approved", "Notify when a PR is approved",
            "Toast when a tracked pull request is approved.",
            SettingSurface.Notifications, ["notify", "pr", "pull request", "approved", "review", "lgtm"],
            PreviewTarget.None, nameof(AppSettings.NotifyOnPrApproved),
            s => s.NotifyOnPrApproved, (s, v) => s.NotifyOnPrApproved = v),

        Toggle("pr-finished-banner", "Flash a PR state banner",
            "Flash a banner over the overlay row on a PR state change (merged, closed, reviewed, approved).",
            SettingSurface.Notifications, ["pr", "pull request", "merged", "closed", "approved", "banner", "overlay", "indicator"],
            PreviewTarget.None, nameof(AppSettings.PrFinishedOverlayBanner),
            s => s.PrFinishedOverlayBanner, (s, v) => s.PrFinishedOverlayBanner = v),

        Toggle("chime-done", "Chime when done",
            "Play a sound when a session finishes.",
            SettingSurface.Notifications, ["chime", "sound", "beep", "audio", "bell", "done"],
            PreviewTarget.None, nameof(AppSettings.ChimeOnDone),
            s => s.ChimeOnDone, (s, v) => s.ChimeOnDone = v),

        Toggle("chime-waiting", "Chime when waiting",
            "Play a sound when a session needs input.",
            SettingSurface.Notifications, ["chime", "sound", "beep", "audio", "bell", "waiting"],
            PreviewTarget.None, nameof(AppSettings.ChimeOnWaitingInput),
            s => s.ChimeOnWaitingInput, (s, v) => s.ChimeOnWaitingInput = v),

        Toggle("chime-api-error", "Chime on API error",
            "Play a sound when a session errors.",
            SettingSurface.Notifications, ["chime", "sound", "beep", "audio", "bell", "error"],
            PreviewTarget.None, nameof(AppSettings.ChimeOnApiError),
            s => s.ChimeOnApiError, (s, v) => s.ChimeOnApiError = v),

        Toggle("chime-pr-finished", "Chime when a PR finishes",
            "Play a sound when a pull request is merged or closed.",
            SettingSurface.Notifications, ["chime", "sound", "beep", "audio", "bell", "pr", "merged", "closed"],
            PreviewTarget.None, nameof(AppSettings.ChimeOnPrFinished),
            s => s.ChimeOnPrFinished, (s, v) => s.ChimeOnPrFinished = v),

        Toggle("chime-pr-reviewed", "Chime when a PR is reviewed",
            "Play a sound when a review is added to a pull request.",
            SettingSurface.Notifications, ["chime", "sound", "beep", "audio", "bell", "pr", "review", "reviewed"],
            PreviewTarget.None, nameof(AppSettings.ChimeOnPrReviewed),
            s => s.ChimeOnPrReviewed, (s, v) => s.ChimeOnPrReviewed = v),

        Toggle("chime-pr-approved", "Chime when a PR is approved",
            "Play a sound when a pull request is approved.",
            SettingSurface.Notifications, ["chime", "sound", "beep", "audio", "bell", "pr", "approved"],
            PreviewTarget.None, nameof(AppSettings.ChimeOnPrApproved),
            s => s.ChimeOnPrApproved, (s, v) => s.ChimeOnPrApproved = v),

        Toggle("external-notifications", "External push (ntfy)",
            "Send pushes to your phone via ntfy.",
            SettingSurface.Notifications, ["ntfy", "push", "phone", "mobile", "remote", "external"],
            PreviewTarget.None, nameof(AppSettings.ExternalNotificationsEnabled),
            s => s.ExternalNotificationsEnabled, (s, v) => s.ExternalNotificationsEnabled = v),

        Info("ntfy-host", "ntfy server",
            "The ntfy host that external pushes are sent to.",
            SettingSurface.Notifications, SettingKind.Field,
            ["ntfy", "host", "server", "url", "address"], PreviewTarget.None, nameof(AppSettings.NtfyHost)),

        Info("ntfy-topic", "ntfy topic",
            "The ntfy topic external pushes are published to.",
            SettingSurface.Notifications, SettingKind.Field,
            ["ntfy", "topic", "channel"], PreviewTarget.None, nameof(AppSettings.NtfyTopic)),

        Toggle("notify-when-locked", "Push while screen locked",
            "Push any session while the screen is locked (AFK).",
            SettingSurface.Notifications, ["locked", "afk", "away", "push", "screen", "lock"],
            PreviewTarget.None, nameof(AppSettings.NotifyWhenLocked),
            s => s.NotifyWhenLocked, (s, v) => s.NotifyWhenLocked = v),

        Toggle("external-remote-link", "Include claude.ai link in push",
            "Add a claude.ai deep link to a remote-controlled session's push.",
            SettingSurface.Notifications, ["remote", "link", "claude.ai", "deep", "push"],
            PreviewTarget.None, nameof(AppSettings.ExternalNotificationsIncludeRemoteLink),
            s => s.ExternalNotificationsIncludeRemoteLink, (s, v) => s.ExternalNotificationsIncludeRemoteLink = v),

        // ── Tray & stats ─────────────────────────────────────────────────────
        Toggle("today-stats-tray", "Today's stats in tray",
            "The 'Today: N sessions - active' line in the tray menu.",
            SettingSurface.TrayAndStats, ["tray", "stats", "today", "menu", "summary", "sessions"],
            PreviewTarget.None, nameof(AppSettings.ShowTodayStatsInTray),
            s => s.ShowTodayStatsInTray, (s, v) => s.ShowTodayStatsInTray = v),

        Toggle("estimated-cost", "Estimated cost",
            "The equivalent-API-cost figure in the stats window.",
            SettingSurface.TrayAndStats, ["cost", "price", "dollars", "money", "api", "spend", "estimate"],
            PreviewTarget.None, nameof(AppSettings.ShowEstimatedCost),
            s => s.ShowEstimatedCost, (s, v) => s.ShowEstimatedCost = v),

        Stepper("active-idle-minutes", "Active-time idle threshold",
            "Gaps longer than this count as stepped-away rather than active.",
            SettingSurface.TrayAndStats, ["active", "idle", "minutes", "threshold", "time", "stats"],
            PreviewTarget.None, nameof(AppSettings.StatsActiveIdleMinutes),
            s => s.StatsActiveIdleMinutes, (s, v) => s.StatsActiveIdleMinutes = v),

        // ── Whimsy ───────────────────────────────────────────────────────────
        Toggle("perch-reacts", "Perch reacts",
            "The bird reflects the aggregate session mood.",
            SettingSurface.Whimsy, ["bird", "mood", "reacts", "whimsy", "perch", "emotion"],
            PreviewTarget.PerchReacts, nameof(AppSettings.PerchReacts),
            s => s.PerchReacts, (s, v) => s.PerchReacts = v, playful: true),

        Toggle("weather-report", "Perch weather report",
            "A forecast for your machine from its sensors (\"Hot and sticky over the SoC at 88°, gusty CPU winds\"), in the temperature row's tooltip and the Resource monitor.",
            SettingSurface.Whimsy, ["weather", "forecast", "temperature", "sensor", "fun", "whimsy", "heat"],
            PreviewTarget.SystemMetrics, nameof(AppSettings.WeatherReport),
            s => s.WeatherReport, (s, v) => s.WeatherReport = v, playful: true),

        Toggle("kitchen-thermometer", "Kitchen thermometer",
            "Kitchen comparisons under hot sensors in the Resource monitor (\"could poach an egg\").",
            SettingSurface.Whimsy, ["kitchen", "egg", "steak", "temperature", "sensor", "fun", "whimsy"],
            PreviewTarget.None, nameof(AppSettings.KitchenThermometer),
            s => s.KitchenThermometer, (s, v) => s.KitchenThermometer = v, playful: true),

        Toggle("temperature-fire", "Temperature on fire",
            "While the reading is past the fire threshold, the temperature graph's edge flickers, small flame tips rise along the hot stretch and sparks lift off it.",
            SettingSurface.Whimsy, ["fire", "flame", "flames", "burn", "temperature", "graph", "hot", "whimsy", "heat"],
            PreviewTarget.SystemMetrics, nameof(AppSettings.TemperatureFire),
            s => s.TemperatureFire, (s, v) => s.TemperatureFire = v, playful: true),

        Stepper("temperature-fire-threshold", "Fire threshold (°C)",
            "The temperature, in °C, past which the temperature graph burns.",
            SettingSurface.Whimsy, ["fire", "flame", "threshold", "temperature", "celsius", "degrees", "hot"],
            PreviewTarget.SystemMetrics, nameof(AppSettings.TemperatureFireCelsius),
            s => s.TemperatureFireCelsius, (s, v) => s.TemperatureFireCelsius = v),

        Toggle("notify-achievement", "Achievement reveal card",
            "Full-screen card reveal when new achievement badges unlock.",
            SettingSurface.Whimsy, ["achievement", "unlock", "badge", "reveal", "card", "trophy"],
            PreviewTarget.None, nameof(AppSettings.NotifyOnAchievement),
            s => s.NotifyOnAchievement, (s, v) => s.NotifyOnAchievement = v, playful: true),

        Toggle("achievement-toasts", "Achievement toasts",
            "Also pop a desktop toast for each unlock.",
            SettingSurface.Whimsy, ["achievement", "toast", "unlock", "badge", "popup"],
            PreviewTarget.None, nameof(AppSettings.AchievementToasts),
            s => s.AchievementToasts, (s, v) => s.AchievementToasts = v, playful: true),

        Toggle("basketball", "Desktop basketball",
            "A hoop beside the overlay and a ball that bounces around the screen. Flick the ball to shoot.",
            SettingSurface.Whimsy, ["basketball", "hoop", "ball", "physics", "shoot", "sport", "game", "fun"],
            PreviewTarget.None, nameof(AppSettings.BasketballEnabled),
            s => s.BasketballEnabled, (s, v) => s.BasketballEnabled = v, playful: true),

        // ── Integrations ─────────────────────────────────────────────────────
        Info("quick-links", "Quick links",
            "The launcher icons shown below the usage bars.",
            SettingSurface.Integrations, SettingKind.List,
            ["quick", "links", "launch", "apps", "shortcut", "icons", "tools"], PreviewTarget.QuickLinks,
            nameof(AppSettings.QuickLinks)),

        Info("feed-subscriptions", "Feed subscriptions",
            "The Atom and RSS feeds shown as story-style heads on the overlay. Add, edit, reorder or remove them, " +
            "or import and export the list as OPML.",
            SettingSurface.Integrations, SettingKind.List,
            ["feed", "feeds", "atom", "rss", "blog", "news", "subscribe", "subscription", "stories", "releases",
             "opml", "import", "export", "xkcd"],
            PreviewTarget.Feeds, nameof(AppSettings.Feeds)),

        Toggle("feeds", "Feeds",
            "A one-line overlay row of story-style feed heads. A head's ring lights up when its feed has entries " +
            "you haven't seen; click it to play them.",
            SettingSurface.Integrations,
            ["feed", "feeds", "atom", "rss", "blog", "news", "stories", "story", "heads", "ring", "unread"],
            PreviewTarget.Feeds, nameof(AppSettings.ShowFeeds),
            s => s.ShowFeeds, (s, v) => s.ShowFeeds = v),

        Stepper("feeds-interval", "Feeds check interval",
            "How often (minutes) each feed is checked for new entries. Feeds are also checked shortly after Perch starts.",
            SettingSurface.Integrations, ["feed", "feeds", "atom", "rss", "interval", "minutes", "poll", "check"],
            PreviewTarget.Feeds, nameof(AppSettings.FeedsIntervalMinutes),
            s => s.FeedsIntervalMinutes, (s, v) => s.FeedsIntervalMinutes = v),

        Toggle("feeds-notify", "Notify on new feed entries",
            "A notification when a feed you follow publishes something new (one per feed per check).",
            SettingSurface.Notifications, ["feed", "feeds", "atom", "rss", "notify", "notification", "toast", "new", "post"],
            PreviewTarget.None, nameof(AppSettings.NotifyOnFeedEntry),
            s => s.NotifyOnFeedEntry, (s, v) => s.NotifyOnFeedEntry = v, playful: true),   // Quiet mode holds feed toasts

        Toggle("sprig-notify", "Notify on sprig changes",
            "A notification when a sprig app exits or fails, when a workspace fails to start, and when a workspace " +
            "you started from Perch is ready. Needs the Sprig section on.",
            SettingSurface.Notifications,
            ["sprig", "notify", "notification", "toast", "workspace", "app", "crash", "exited", "failed", "ready"],
            PreviewTarget.None, nameof(AppSettings.NotifySprig),
            s => s.NotifySprig, (s, v) => s.NotifySprig = v),

        Info("config-dirs", "Config directories",
            "Extra Claude Code config directories (CLAUDE_CONFIG_DIR roots) Perch watches alongside " +
            "~/.claude, so sessions and transcripts in each are found and attributed. Add them yourself, or " +
            "scan for likely ones; rename each dir's label (shown on session rows) or remove ones you don't want. " +
            "Set the account each one is expected to be signed into, and Perch flags it if its login drifts.",
            SettingSurface.Integrations, SettingKind.List,
            ["config", "dir", "directory", "directories", "claude", "org", "multi", "env", "environment",
             "workspace", "CLAUDE_CONFIG_DIR", "declared", "label", "labels", "rename", "name", "display",
             "chip", "hide", "remove", "hook", "hooks", "scan", "suggest", "discover", "add",
             "expected", "account", "drift", "login", "signed", "email"], PreviewTarget.None,
            nameof(AppSettings.DeclaredConfigDirs), nameof(AppSettings.ConfigDirLabels),
            nameof(AppSettings.HiddenConfigDirs), nameof(AppSettings.HooksDisabledDirs),
            nameof(AppSettings.HooksEnabledDirs), nameof(AppSettings.ConfigDirsExplicit),
            nameof(AppSettings.ExpectedAccounts)),

        Info("account-rules", "Account guardrails",
            "Warn when a session runs on the wrong Claude account. Declare that everything under a directory " +
            "must be signed into one of the accounts you choose; a session there on a different org gets an " +
            "aggressive mismatch outline on its row. Alerting only — sessions are never blocked. Managed on " +
            "the Config directories page.",
            SettingSurface.Integrations, SettingKind.List,
            ["account", "accounts", "org", "organization", "guard", "guardrail", "mismatch", "wrong", "login",
             "path", "directory", "dir", "rule", "rules", "allow", "allowed", "warn", "alert", "env",
             "environment", "workspace", "claude"], PreviewTarget.None,
            nameof(AppSettings.AccountRules)),

        Toggle("config-labels", "Config labels",
            "Show each session's config directory label on its row (only when more than one config " +
            "directory is in play). Rename the labels on the Config directories page.",
            SettingSurface.Integrations,
            ["config", "label", "labels", "directory", "dir", "chip", "org", "env", "environment",
             "session", "row", "name"], PreviewTarget.ConfigDirLabel, nameof(AppSettings.ShowConfigDirLabels),
            s => s.ShowConfigDirLabels, (s, v) => s.ShowConfigDirLabels = v),

        Toggle("hypertree", "Hypertree",
            "The Hypertree branch section under the quick links.",
            SettingSurface.Integrations, ["hypertree", "branch", "worktree", "desktop", "integration"],
            PreviewTarget.None, nameof(AppSettings.HypertreeEnabled),
            s => s.HypertreeEnabled, (s, v) => s.HypertreeEnabled = v),

        Toggle("remembar", "Remembar",
            "A one-line overlay strip of your Remembar tasks: overdue, coming up and later, as on Remembar's own strip. " +
            "Click the counts to open your tasks; the note and + buttons start a note or a task. Needs Remembar running.",
            SettingSurface.Integrations,
            ["remembar", "task", "tasks", "todo", "to-do", "reminder", "reminders", "overdue", "due", "note", "notes",
             "quick", "add", "integration"],
            PreviewTarget.Remembar, nameof(AppSettings.ShowRemembar),
            s => s.ShowRemembar, (s, v) => s.ShowRemembar = v),

        Toggle("sprig", "Sprig",
            "A collapsible overlay section of the workspaces sprig has checked out: each one's branch, whether it's " +
            "running and how many of its apps are ready. Click one to open it in sprig; right-click to start, stop, " +
            "pause or resume it, or open a running app. Needs sprig installed.",
            SettingSurface.Integrations,
            ["sprig", "workspace", "workspaces", "slot", "slots", "apps", "services", "run", "start", "stop", "pause",
             "resume", "docker", "worktree", "integration"],
            PreviewTarget.Sprig, nameof(AppSettings.ShowSprig),
            s => s.ShowSprig, (s, v) => s.ShowSprig = v),

        // Not a catalogue control — edited by dragging the sections in the live preview's "Rearrange" mode —
        // but listed so search surfaces it and it points the user at the preview.
        Info("section-order", "Section arrangement",
            "Drag the overlay's sections into the order you want (in the live preview's Rearrange mode).",
            SettingSurface.Advanced, SettingKind.List,
            ["section", "sections", "order", "arrange", "arrangement", "rearrange", "reorder", "layout", "move"],
            PreviewTarget.None, nameof(AppSettings.SectionOrder)),

        Toggle("pull-requests", "Pull requests",
            "A GitHub PR merge glyph on a session whose branch has a PR.",
            SettingSurface.Integrations, ["github", "pr", "pull", "request", "merge", "branch"],
            PreviewTarget.PullRequest, nameof(AppSettings.ShowPullRequests),
            s => s.ShowPullRequests, (s, v) => s.ShowPullRequests = v),

        Stepper("pull-request-interval", "PR re-check interval",
            "How often (minutes) to re-check a branch's PR with the gh CLI.",
            SettingSurface.Integrations, ["pr", "pull", "request", "interval", "minutes", "recheck"],
            PreviewTarget.PullRequest, nameof(AppSettings.PullRequestIntervalMinutes),
            s => s.PullRequestIntervalMinutes, (s, v) => s.PullRequestIntervalMinutes = v),

        Toggle("github-alerts", "GitHub alerts",
            "A one-line overlay section saying which of your open PRs need you - reviews requested, new comments, ready to merge, assigned - with a list grouped by repo. Uses the gh CLI.",
            SettingSurface.Integrations, ["github", "pr", "pull", "request", "review", "assigned", "alert", "merge", "comments", "inbox"],
            PreviewTarget.GitHubAlerts, nameof(AppSettings.ShowGitHubAlerts),
            s => s.ShowGitHubAlerts, (s, v) => s.ShowGitHubAlerts = v),

        Stepper("github-alerts-interval", "GitHub alerts interval",
            "How often (minutes) to check GitHub for PRs that need you.",
            SettingSurface.Integrations, ["github", "alerts", "pr", "interval", "minutes", "poll"],
            PreviewTarget.GitHubAlerts, nameof(AppSettings.GitHubAlertsIntervalMinutes),
            s => s.GitHubAlertsIntervalMinutes, (s, v) => s.GitHubAlertsIntervalMinutes = v),

        Toggle("jira-ticket", "Jira ticket",
            "A ticket glyph on a session whose branch name carries a Jira key (e.g. SFTY-1234), linking to the issue.",
            SettingSurface.Integrations, ["jira", "ticket", "issue", "atlassian", "branch", "link", "sfty"],
            PreviewTarget.JiraTicket, nameof(AppSettings.ShowJiraTicket),
            s => s.ShowJiraTicket, (s, v) => s.ShowJiraTicket = v),

        Info("jira-subdomain", "Jira site",
            "Your Jira sub-domain - \"acme\" or \"acme.atlassian.net\" - that branch tickets link into.",
            SettingSurface.Integrations, SettingKind.Field,
            ["jira", "site", "subdomain", "domain", "atlassian", "host", "url"], PreviewTarget.JiraTicket,
            nameof(AppSettings.JiraSubdomain)),

        Info("jira-project-filter", "Jira project keys",
            "Optional comma-separated project keys (e.g. \"SFTY, PROJ\") to match; blank matches any key.",
            SettingSurface.Integrations, SettingKind.Field,
            ["jira", "project", "key", "filter", "prefix", "sfty"], PreviewTarget.JiraTicket,
            nameof(AppSettings.JiraProjectFilter)),

        // ── Social ───────────────────────────────────────────────────────────
        Toggle("social", "Social feed",
            "The opt-in friends feed: sign in, add friends by handle, post a status, and see friends' statuses under the overlay. Off makes no network calls at all.",
            SettingSurface.Social, ["social", "friends", "feed", "status", "post", "update", "myspace", "connect"],
            PreviewTarget.None, nameof(AppSettings.SocialEnabled),
            s => s.SocialEnabled, (s, v) => s.SocialEnabled = v, playful: true),

        Toggle("notify-friend-post", "Notify when a friend posts",
            "Pop a desktop toast when a friend posts a status.",
            SettingSurface.Social, ["notify", "friend", "post", "status", "social", "toast", "notification"],
            PreviewTarget.None, nameof(AppSettings.NotifyOnFriendPost),
            s => s.NotifyOnFriendPost, (s, v) => s.NotifyOnFriendPost = v, playful: true),

        Toggle("notify-game-invite", "Notify when challenged to a game",
            "Pop a desktop toast when a friend challenges you to a Connect 4 game.",
            SettingSurface.Social, ["notify", "game", "invite", "challenge", "connect 4", "connect4", "social", "toast", "notification"],
            PreviewTarget.None, nameof(AppSettings.NotifyOnGameInvite),
            s => s.NotifyOnGameInvite, (s, v) => s.NotifyOnGameInvite = v, playful: true),

        Toggle("social-dnd-close", "Close friends in Do Not Disturb",
            "When Windows Do Not Disturb is on, collapse the friends region and hold off friend-post toasts. It won't reopen on a new post.",
            SettingSurface.Social, ["dnd", "do not disturb", "focus", "quiet", "close", "friends", "social"],
            PreviewTarget.None, nameof(AppSettings.CloseFeedInDoNotDisturb),
            s => s.CloseFeedInDoNotDisturb, (s, v) => s.CloseFeedInDoNotDisturb = v),

        // Windows-only: there's no way to switch macOS Focus from a plain app, so the button is hidden there.
        Toggle("dnd-button", "Do Not Disturb button",
            "A sleeping-bell button on the right of the overlay header: lit while Windows Do Not Disturb is on, and one click turns it on or off.",
            SettingSurface.Notifications, ["dnd", "do not disturb", "focus", "quiet", "notifications", "mute", "silence", "header", "button", "bell", "sleep"],
            PreviewTarget.None, nameof(AppSettings.ShowDndButton),
            s => s.ShowDndButton, (s, v) => s.ShowDndButton = v)
            with { Requires = PlatformFeature.DoNotDisturbToggle },

        Stepper("social-max-friends", "Friends shown at once",
            "How many friends the roster shows before the rest fold into a \"+N more\" line (most recent first).",
            SettingSurface.Social, ["friends", "count", "rows", "shown", "roster", "social", "limit"],
            PreviewTarget.FeedStrip, nameof(AppSettings.MaxFriendsShown),
            s => s.MaxFriendsShown, (s, v) => s.MaxFriendsShown = v),

        Toggle("social-large-reactions", "Show large reactions",
            "When a friend reacts to your status, float the reaction as a big emoji bubble that wobbles up the screen — pop it with a click.",
            SettingSurface.Social, ["reactions", "bubbles", "big", "large", "celebrate", "animation", "emoji", "social"],
            PreviewTarget.None, nameof(AppSettings.ShowLargeReactions),
            s => s.ShowLargeReactions, (s, v) => s.ShowLargeReactions = v, playful: true),

        // ── Advanced ─────────────────────────────────────────────────────────
        Info("theme", "Theme",
            "The app's colour theme — pick a preset or design your own on the Appearance page.",
            SettingSurface.Advanced, SettingKind.Dropdown,
            ["theme", "colour", "color", "palette", "dark", "light", "appearance", "contrast", "accessibility", "ember", "midnight"],
            PreviewTarget.None, nameof(AppSettings.ActiveThemeId)),

        // Rendered as a two-option segmented toggle (see SettingsCatalogView.DropdownEditor). Order matches
        // the OverlayPresentationMode enum ordinals (Floating, Docked).
        // Windows-only: docking means *reserving* the edge via the shell's AppBar API, and macOS has no
        // equivalent, so the whole setting is hidden there rather than offering a mode that can't hold its
        // space. See docs/macos-docked-mode-investigation.md.
        Info("overlay-mode", "Overlay mode",
            "Float the overlay over a corner, or dock it as a reserved screen-edge column that maximized windows can't cover (Ctrl+Shift+W collapses/expands it).",
            SettingSurface.Advanced, SettingKind.Dropdown,
            ["overlay", "mode", "float", "floating", "dock", "docked", "column", "reserve", "sidebar", "edge", "appbar"],
            PreviewTarget.None, nameof(AppSettings.OverlayMode))
            with { Requires = PlatformFeature.EdgeReservation },

        Info("start-mode", "Start Perch",
            "When Perch launches itself - off, on session start, or at login.",
            SettingSurface.Advanced, SettingKind.Dropdown,
            ["start", "startup", "launch", "login", "boot", "autostart", "session"], PreviewTarget.None,
            nameof(AppSettings.StartMode)),

        // Opens the drag-to-place editor (also reachable from the overlay header's right-click menu).
        // Backs both placement properties so the coverage test is satisfied without a NotSettings entry.
        Info("overlay-placement", "Initial overlay placement",
            "Choose where each overlay layout first appears, by dragging a preview.",
            SettingSurface.Advanced, SettingKind.List,
            ["placement", "position", "corner", "dock", "docked", "move", "initial", "location", "overlay", "dense", "side", "where"],
            PreviewTarget.None,
            nameof(AppSettings.FloatingPlacement), nameof(AppSettings.DensePlacement), nameof(AppSettings.DockedPlacement)),

        // Rendered as a two-option segmented toggle (see SettingsCatalogView.DropdownEditor), not a combo.
        Info("dense-status-style", "Dense strip status changes",
            "How the collapsed dense strip reacts when a session finishes, blocks, or errors: expand the panel, or float a fading speech bubble off the logo.",
            SettingSurface.Advanced, SettingKind.Dropdown,
            ["dense", "strip", "status", "change", "expand", "bubble", "speech", "popup", "notification", "toast"],
            PreviewTarget.None, nameof(AppSettings.DenseStatusChangeStyle)),

        Toggle("auto-close", "Auto-close after last session",
            "Exit a short while after the last session ends (only when auto-started).",
            SettingSurface.Advanced, ["auto", "close", "exit", "quit", "shutdown", "last", "session"],
            PreviewTarget.None, nameof(AppSettings.AutoCloseAfterLastSession),
            s => s.AutoCloseAfterLastSession, (s, v) => s.AutoCloseAfterLastSession = v),

        // Keyboard shortcuts and the reopen-terminal choice live on the dedicated Shortcuts page (they want
        // per-binding enable + key capture, not a catalogue card), so they're intentionally not registry
        // entries — see the NotSettings exclusion in SettingsRegistryTests.

        Toggle("changelog-on-update", "Show changelog after update",
            "Pop the 'what's new' window on the first launch after an update.",
            SettingSurface.Advanced, ["changelog", "whats", "new", "update", "release", "notes"],
            PreviewTarget.None, nameof(AppSettings.ShowChangelogOnUpdate),
            s => s.ShowChangelogOnUpdate, (s, v) => s.ShowChangelogOnUpdate = v),

        // Not AppSettings flags — these write Claude Code's own settings.json (per config dir), so they bind
        // through the raw accessors and carry no Backing.
        new SettingDescriptor("agent-teams", "Enable Agent Teams in Claude Code",
            "Turn on Claude Code's experimental Agent Teams (multi-agent) feature via its settings.json.",
            SettingSurface.Advanced, SettingKind.Toggle,
            ["agent", "teams", "multi", "experimental", "claude code", "env"], PreviewTarget.None, Backing: [],
            GetBoolRaw: ClaudeUserSettings.IsAgentTeamsEnabled,
            SetBoolRaw: v => ClaudeUserSettings.SetAgentTeamsEnabled(v),
            GetBoolForDir: ClaudeUserSettings.IsAgentTeamsEnabled,
            SetBoolForDir: (path, v) => ClaudeUserSettings.SetAgentTeamsEnabled(path, v)),

        new SettingDescriptor("idle-compaction", "Idle compaction in Claude Code",
            "Let Claude Code compact a long conversation while the session sits idle, before the prompt cache expires. Off writes \"idleCompaction\": false to its settings.json.",
            SettingSurface.Advanced, SettingKind.Toggle,
            ["idle", "compaction", "compact", "auto", "context", "cache", "summary", "claude code"],
            PreviewTarget.None, Backing: [],
            GetBoolRaw: ClaudeUserSettings.IsIdleCompactionEnabled,
            SetBoolRaw: v => ClaudeUserSettings.SetIdleCompactionEnabled(v),
            GetBoolForDir: ClaudeUserSettings.IsIdleCompactionEnabled,
            SetBoolForDir: (path, v) => ClaudeUserSettings.SetIdleCompactionEnabled(path, v)),
    ];

    /// <summary>Finds a descriptor by its stable <see cref="SettingDescriptor.Id"/>, or null.</summary>
    public static SettingDescriptor? ById(string id)
    {
        foreach (var d in All)
            if (d.Id == id) return d;
        return null;
    }

    /// <summary>Descriptors whose name/keywords/surface match <paramref name="query"/> (all match when blank).</summary>
    public static IEnumerable<SettingDescriptor> Search(string query, Func<PlatformFeature, bool> supports)
    {
        foreach (var d in All)
            if (supports(d.Requires) && d.MatchesQuery(query))
                yield return d;
    }

    /// <summary>Every setting this platform can actually offer — <see cref="All"/> minus the ones whose
    /// <see cref="SettingDescriptor.Requires"/> capability is missing here (Docked mode off Windows). The
    /// caller supplies the capability probe; the app head owns that mapping
    /// (<c>PlatformServices.Supports</c>).</summary>
    public static IEnumerable<SettingDescriptor> Available(Func<PlatformFeature, bool> supports)
        => All.Where(d => supports(d.Requires));

    private static SettingDescriptor Toggle(string id, string name, string desc, SettingSurface surface,
        string[] keywords, PreviewTarget preview, string backing,
        Func<AppSettings, bool> get, Action<AppSettings, bool> set, bool playful = false)
        => new(id, name, desc, surface, SettingKind.Toggle, keywords, preview, [backing],
            GetBool: get, SetBool: set, Playful: playful);

    private static SettingDescriptor Stepper(string id, string name, string desc, SettingSurface surface,
        string[] keywords, PreviewTarget preview, string backing,
        Func<AppSettings, int> get, Action<AppSettings, int> set)
        => new(id, name, desc, surface, SettingKind.Stepper, keywords, preview, [backing],
            GetInt: get, SetInt: set);

    // A findable-but-not-yet-live-bound entry (slider / dropdown / hotkey / field / list). Editing happens
    // in the entry's bespoke control as the catalogue is built out; search only needs it to be listed.
    private static SettingDescriptor Info(string id, string name, string desc, SettingSurface surface,
        SettingKind kind, string[] keywords, PreviewTarget preview, params string[] backing)
        => new(id, name, desc, surface, kind, keywords, preview, backing);
}
