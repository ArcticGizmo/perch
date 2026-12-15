using Perch.Avalonia.Views;
using Perch.Data;

namespace Perch.Avalonia.Services;

/// <summary>
/// The single place that maps a persisted <see cref="AppSettings"/> onto an <see cref="OverlayCanvas"/>'s
/// display gates. Pure UI wiring — it only calls the canvas's <c>Set*</c> methods and touches nothing in
/// the data layer — so it's safe to run against any canvas, including a detached preview one seeded with a
/// temporary settings snapshot.
///
/// <para>The live overlay drives this from <c>App.ApplyDisplaySettings</c> (which additionally flips the
/// monitor's data-layer sources); the Settings live-preview pane drives the same method against its own
/// canvas and a cloned <see cref="AppSettings"/>, so the two can never drift.</para>
/// </summary>
internal static class OverlaySettingsGates
{
    /// <summary>Pushes every overlay display gate from <paramref name="s"/> onto <paramref name="c"/>.</summary>
    public static void Apply(OverlayCanvas c, AppSettings s)
    {
        c.SetShowUsage(s.ShowUsage);
        c.SetShowMonthlySpend(s.ShowMonthlySpend);
        c.SetShowAuthExpiry(s.ShowAuthExpiry);
        c.SetShowSystemMetrics(s.ShowSystemMetrics);
        c.SetSystemMetricsTimeline(s.SystemMetricsTimeline);
        c.SetShowTemperature(s.ShowTemperature);
        c.SetSensorPreferences(s.SensorLabels, s.HiddenSensors, s.TemperatureChipSensor);
        c.SetWeatherReport(s.WeatherReport);
        c.SetTemperatureFire(s.TemperatureFire ? Math.Clamp(s.TemperatureFireCelsius, 30, 150) : null);
        c.SetShowSessionMetrics(s.ShowSessionMetrics);
        c.SetShowContextPressure(s.ShowContextPressure);
        c.SetShowContextGreenSegment(s.ShowContextGreenSegment);
        c.SetContextThresholds(s.ContextPressureYellowPercent, s.ContextPressureOrangePercent, s.ContextPressureRedPercent);
        c.SetShowModeBadges(s.ShowPermissionModeBadges);
        c.SetShowTaskProgress(s.ShowTaskProgress);
        c.SetShowBackgroundTasks(s.ShowBackgroundTasks);
        c.SetShowNoteLine(s.ShowNotes);
        c.SetShowBurnRate(s.ShowBurnRate);
        c.SetShowGitStats(s.ShowGitStats);
        c.SetShowConfigDirLabels(s.ShowConfigDirLabels);
        c.SetAccountRules(s.AccountRules);
        c.SetExpectedAccounts(s.ExpectedAccounts);
        c.SetShowPullRequests(s.ShowPullRequests);
        c.SetShowJiraTickets(s.ShowJiraTicket);
        c.SetShowWorktreeGlyph(s.ShowWorktreeGlyph);
        c.SetShowDaemonProcesses(s.ShowDaemonProcesses);
        c.SetShowTodos(s.ShowTodos);
        c.SetShowGitHubAlerts(s.ShowGitHubAlerts);
        c.SetShowFeeds(s.ShowFeeds);
        c.SetShowSprig(s.ShowSprig);
        c.SetShowRemembar(s.ShowRemembar);
        c.SetShowRecent(s.ShowRecentSessions);
        c.SetStuckDetectionEnabled(s.StuckDetectionEnabled);
        c.SetShowWaitingTimer(s.ShowWaitingTimer);
        c.SetWaitingTimerRedMinutes(s.WaitingTimerRedMinutes);
        c.SetShowArtifacts(s.ShowArtifacts);
        c.SetShowRoostButton(s.ShowRoostButton);
        // A settings file carried over from Windows mustn't put a dead button on a head that can't toggle DND.
        c.SetShowDndButton(s.ShowDndButton && PlatformServices.DoNotDisturb.CanToggle);
        c.SetShowMarkdown(s.ShowMarkdown);
        c.SetShowIdeStatusIcons(s.ShowIdeStatusIcons);
        c.SetServiceStatusEnabled(s.ShowServiceStatus);
        c.SetShowMediaController(s.ShowMediaController);
        c.SetShowMicPresence(s.ShowMicPresence);
        c.SetSocialEnabled(s.SocialEnabled);
        c.SetMaxFriendsShown(s.MaxFriendsShown);
        c.SetSocialStatusFreshness(s.SocialStatusFreshnessHours);
        c.SetHideInactiveTeamMembers(s.HideInactiveTeamMembers);
        c.SetExternalNotificationsAvailable(s.ExternalNotificationsEnabled);
        c.SetDenseStatusChangeStyle(s.DenseStatusChangeStyle);
        c.SetSectionOrder(OverlaySectionOrder.Normalize(s.SectionOrder));
        // Quiet mode is meta, not a display toggle: QuietMode.Resolve leaves QuietUntil intact on the masked
        // copy, so this reflects the live window whether s is the raw or the effective settings.
        c.SetQuietUntil(s.QuietUntil);
    }
}
