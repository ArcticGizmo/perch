using Avalonia.Threading;
using Perch.Data;
using Perch.Platform;
using Velopack;

namespace Perch.Avalonia.Services;

/// <summary>Where a running update is: a caption for the stage and the download percent (0–100), or null when
/// the stage has no measurable progress.</summary>
internal readonly record struct UpdateProgress(string Caption, int? Percent);

/// <summary>
/// The in-app updater: a startup + hourly background check against the GitHub release source, plus the
/// user-initiated "Check for Updates" / "Update now" flows. Ported from the WinForms
/// <c>OverlayApplicationContext</c> update block; the Velopack install/uninstall lifecycle itself lives
/// in <see cref="Program"/>. A pending update is persisted (<see cref="AppSettings.PendingUpdateVersion"/>)
/// so the UI restores its "update available" state across restarts and doesn't re-notify.
///
/// Checking is channel-agnostic — a portable copy resolves the same update feed — but *applying* is only
/// ours to do on a Velopack install, which is every route except the hand-extracted portable zip. There the
/// apply path explains who does install updates instead (see <see cref="InstallChannel"/>).
///
/// Every callback marshals to the UI thread. The check itself is a synchronous-over-async metadata fetch,
/// so it runs on the thread pool; failures (including "not installed" in a dev run) collapse to a quiet
/// error the callers decide whether to surface.
/// </summary>
internal sealed class UpdateService
{
    private const int CheckIntervalMs = 3_600_000; // hourly

    private readonly AppSettings _settings;
    private readonly NotificationService _notifications;
    private readonly DispatcherTimer _timer;

    // Latched while a download/apply is in flight so a second trigger (overlay badge, tray item, or the
    // Settings button all reach PerformUpdate) can't kick off a parallel run and race two installs. Also
    // blocks a background check from starting mid-apply.
    private bool _inProgress;

    /// <summary>Raised on the UI thread whenever the pending-update state changes, so the tray item,
    /// overlay badge and open Settings window can light up (or clear) together.</summary>
    public event Action<bool, string?>? AvailabilityChanged;

    /// <summary>Raised on the UI thread as an update runs, so the overlay can show its progress strip and the
    /// update controls can grey out; null once a run ends without restarting (drift or failure).</summary>
    public event Action<UpdateProgress?>? ProgressChanged;

    /// <summary>The running update's progress, or null when none is running. Lets a window opened mid-update
    /// pick up the current state.</summary>
    public UpdateProgress? Progress { get; private set; }

    public UpdateService(AppSettings settings, NotificationService notifications)
    {
        _settings = settings;
        _notifications = notifications;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(CheckIntervalMs) };
        _timer.Tick += (_, _) => CheckAuto();
    }

    /// <summary>True while a previously-detected update is waiting to be applied.</summary>
    public bool HasPendingUpdate => !string.IsNullOrEmpty(_settings.PendingUpdateVersion);
    public string? PendingVersion => _settings.PendingUpdateVersion;

    /// <summary>Kicks off the initial check and starts the hourly timer. Call once at startup, after the
    /// tray/overlay are wired so <see cref="AvailabilityChanged"/> lands on live surfaces.</summary>
    public void Start()
    {
        // Restore a persisted "update available" state up front so the surfaces reflect it before the
        // first check completes.
        if (HasPendingUpdate) AvailabilityChanged?.Invoke(true, PendingVersion);
        _timer.Start();
        CheckAuto();
    }

    // ── Update checking ──────────────────────────────────────────────────────────
    private enum Outcome { UpToDate, Available, Error }
    private readonly record struct CheckResult(Outcome Outcome, string? Version, string? Error);

    private static CheckResult RunCheck()
    {
        try
        {
            var mgr = InstallChannel.CreateManager();
            var update = mgr.CheckForUpdatesAsync().GetAwaiter().GetResult();
            return update == null
                ? new CheckResult(Outcome.UpToDate, null, null)
                : new CheckResult(Outcome.Available, update.TargetFullRelease.Version.ToString(), null);
        }
        catch (Exception ex)
        {
            return new CheckResult(Outcome.Error, null, ex.Message);
        }
    }

    // Startup + hourly background check. Silent: errors and "up to date" produce no toast, and an
    // available update notifies only the first time it is surfaced.
    private void CheckAuto()
    {
        if (_inProgress || !InstallChannel.CanCheck) return;
        Task.Run(RunCheck).ContinueWith(t =>
        {
            var r = t.Result;
            if (r.Outcome == Outcome.Available && r.Version is { } v)
                MarkAvailable(v, notify: !HasPendingUpdate);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // The tray "Check for Updates…" item / Settings "Check for updates" button: user-initiated, so it
    // always gives explicit feedback (checking → up-to-date / available / failed).
    public void CheckManual()
    {
        if (_inProgress) return;
        // A dev run has no update feed to consult — say so rather than reporting a check failure.
        if (!InstallChannel.CanCheck)
        {
            _notifications.ShowInfo("Perch", InstallChannel.OwnershipNote, ToastLevel.Info);
            return;
        }
        _notifications.ShowInfo("Perch", "Checking for updates…", ToastLevel.Info);
        Task.Run(RunCheck).ContinueWith(t =>
        {
            var r = t.Result;
            switch (r.Outcome)
            {
                case Outcome.Available when r.Version is { } v:
                    MarkAvailable(v, notify: true);
                    break;
                case Outcome.UpToDate:
                    _notifications.ShowInfo("Perch", "You're on the latest version.", ToastLevel.Info);
                    break;
                default:
                    _notifications.ShowInfo("Perch — Update check failed",
                        r.Error ?? "Could not check for updates.", ToastLevel.Error);
                    break;
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // Records a pending update, persists it (so it survives a restart and suppresses re-notifying), and
    // lights up every surface. The toast fires only on the first surfacing.
    private void MarkAvailable(string version, bool notify)
    {
        _settings.PendingUpdateVersion = version;
        _settings.Save();
        AvailabilityChanged?.Invoke(true, version);
        if (!notify) return;

        // On a self-updating install the toast is actionable (clicking it applies the update); on a portable
        // copy it can only say who does.
        _notifications.ShowUpdateAvailable("Perch — Update available", InstallChannel.SelfUpdates
            ? $"Version {version} is ready to install. Click this notification or the update button to update."
            : $"Version {version} is available. {InstallChannel.Instruction}");
    }

    // Clears a pending update and returns every surface to default. Used after applying and to self-heal
    // when a check finds the pending update is no longer actually available.
    private void ClearPending()
    {
        _settings.PendingUpdateVersion = null;
        _settings.Save();
        AvailabilityChanged?.Invoke(false, null);
    }

    private void Report(UpdateProgress? progress)
    {
        Progress = progress;
        ProgressChanged?.Invoke(progress);
    }

#if DEBUG
    /// <summary>Walks every update surface through a fake run (check, a ~6s download, install) via the same
    /// <see cref="ProgressChanged"/> path a real update uses, so the progress strip and greyed controls can be
    /// seen in a dev run, which has no update feed. Lights the badge for the duration and restores the real
    /// pending state after. Downloads nothing, closes nothing and never restarts (debug only).</summary>
    public async void SimulateUpdate()
    {
        if (_inProgress) return;
        _inProgress = true;
        const string version = "9.9.9";
        AvailabilityChanged?.Invoke(true, version);
        try
        {
            Report(new UpdateProgress("Checking for the update…", null));
            await Task.Delay(1200);
            string downloading = $"Downloading v{version}…";
            for (int pct = 0; pct <= 100; pct += 2)
            {
                Report(new UpdateProgress(downloading, pct));
                await Task.Delay(120);
            }
            Report(new UpdateProgress($"Installing v{version} — Perch will restart", null));
            await Task.Delay(1500);
        }
        finally
        {
            _inProgress = false;
            Report(null);
            AvailabilityChanged?.Invoke(HasPendingUpdate, PendingVersion);
        }
    }
#endif

    /// <summary>Downloads and applies the pending update, then restarts, reporting each stage through
    /// <see cref="ProgressChanged"/>. <paramref name="closeWindows"/> runs only once the download has landed,
    /// so open windows and sessions keep working through it and a failed download tears nothing down. On
    /// drift (already latest / release pulled) it self-heals the UI instead.
    ///
    /// On a channel Perch doesn't own (the portable zip) it applies nothing and explains what to do instead
    /// — the pending state stays lit so the badge keeps nagging until the new version is actually in
    /// place.</summary>
    public async void PerformUpdate(Action closeWindows)
    {
        if (_inProgress) return;
        if (!InstallChannel.SelfUpdates)
        {
            _notifications.ShowInfo("Perch — Update available",
                HasPendingUpdate
                    ? $"Version {PendingVersion} is available. {InstallChannel.Instruction}"
                    : InstallChannel.OwnershipNote,
                ToastLevel.Info);
            return;
        }
        _inProgress = true;
        Report(new UpdateProgress("Checking for the update…", null));
        try
        {
            var mgr = InstallChannel.CreateManager();
            var update = await mgr.CheckForUpdatesAsync();
            if (update == null)
            {
                ClearPending();
                _notifications.ShowInfo("Perch", "You're already on the latest version.", ToastLevel.Info);
                return;
            }

            string version = update.TargetFullRelease.Version.ToString();
            await DownloadAndRestartAsync(mgr, update, $"Downloading v{version}…",
                $"Installing v{version} — Perch will restart", closeWindows);
        }
        catch (Exception ex)
        {
            _notifications.ShowInfo("Perch — Update Failed", ex.Message, ToastLevel.Error);
        }
        finally
        {
            // ApplyUpdatesAndRestart exits the process, so this only runs on the drift/failure paths —
            // both of which should allow another attempt later.
            _inProgress = false;
            Report(null);
        }
    }

    /// <summary>True when this is an emulated build with a native one to move to (an x64 Perch installed on
    /// ARM64 Windows), so Settings → About offers <see cref="SwitchToNativeBuild"/>.</summary>
    public static bool CanSwitchToNativeBuild => InstallChannel.NativeSwitchChannel is not null;

    /// <summary>
    /// Moves this install to the native build's update channel (x64 → <c>win-arm64</c>): downloads the newest
    /// release on that channel and restarts into it. From then on the install follows the ARM64 channel, because
    /// the channel an install updates from is the one recorded in its current package. Usually that release is the
    /// same version as this one, a "lateral move" Velopack allows when an explicit channel is given and
    /// downgrades are allowed (<see cref="UpdateInfo.IsDowngrade"/>). It refuses an ARM64 build *older* than
    /// what's running (the ARM64 leg of a release failed, say) rather than quietly downgrade.
    /// </summary>
    public async void SwitchToNativeBuild(Action closeWindows)
    {
        if (_inProgress || InstallChannel.NativeSwitchChannel is not { } channel) return;
        _inProgress = true;
        Report(new UpdateProgress("Looking for the native ARM64 build…", null));
        try
        {
            var mgr = InstallChannel.CreateManager(new UpdateOptions { ExplicitChannel = channel, AllowVersionDowngrade = true });
            var update = await mgr.CheckForUpdatesAsync();
            if (update == null)
            {
                _notifications.ShowInfo("Perch — No ARM64 build yet",
                    "The latest release has no native ARM64 build. Try again after the next release.", ToastLevel.Info);
                return;
            }

            var target = update.TargetFullRelease.Version;
            if (mgr.CurrentVersion is { } current && target < current)
            {
                _notifications.ShowInfo("Perch — ARM64 build is older",
                    $"The newest ARM64 build is v{target}, older than this v{current}. Try again after the next release.",
                    ToastLevel.Info);
                return;
            }

            // Any pending x64 update is moot: the ARM64 install checks its own channel on its first start.
            await DownloadAndRestartAsync(mgr, update, $"Downloading the ARM64 build (v{target})…",
                "Switching to the ARM64 build — Perch will restart", closeWindows);
        }
        catch (Exception ex)
        {
            _notifications.ShowInfo("Perch — Couldn't switch to the ARM64 build", ex.Message, ToastLevel.Error);
        }
        finally
        {
            _inProgress = false;
            Report(null);
        }
    }

    // The tail every update shares: download with progress, clear the pending record, close windows, apply and
    // restart (which exits the process). Throws on a failed download, leaving the pending record in place.
    private async Task DownloadAndRestartAsync(UpdateManager mgr, UpdateInfo update, string downloading,
        string installing, Action closeWindows)
    {
        // The toast still matters when the overlay is down to its edge strip, where the progress strip has
        // nowhere to show.
        _notifications.ShowInfo("Perch — Updating", downloading, ToastLevel.Info);

        Report(new UpdateProgress(downloading, 0));
        // Velopack reports from a worker thread, and many times per percent; a post that lands after the
        // download finished must not drag the strip back from "Installing".
        bool downloadDone = false;
        int lastPercent = 0;
        await mgr.DownloadUpdatesAsync(update, pct => Dispatcher.UIThread.Post(() =>
        {
            if (downloadDone || pct == lastPercent) return;
            lastPercent = pct;
            Report(new UpdateProgress(downloading, Math.Clamp(pct, 0, 100)));
        }));
        downloadDone = true;

        Report(new UpdateProgress(installing, null));

        // Clear the persisted record now the process is about to be replaced, so the next startup re-detects
        // any version drift from scratch. A failed download above leaves it in place.
        _settings.PendingUpdateVersion = null;
        _settings.Save();

        closeWindows();
        // ApplyUpdatesAndRestart blocks the UI thread until the process exits, so give the overlay a moment to
        // paint the "Installing" stage first.
        await Task.Delay(300);
        mgr.ApplyUpdatesAndRestart(update); // exits the process
    }
}
