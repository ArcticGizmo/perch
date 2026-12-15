using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Perch.Avalonia.Services;
using Perch.Avalonia.Theming;
using Perch.Avalonia.Views;
using Perch.Avalonia.Windows;
using Perch.Data;
using Perch.Data.Hypertree;
using Perch.Data.Replay;
using Perch.Data.Resources;
using Perch.Data.Sensors;
using Perch.Data.Sprig;
using Perch.Platform;

namespace Perch.Avalonia.Rendering;

/// <summary>
/// Renders Perch's Avalonia views to PNG on a headless Skia platform, so the UI can be eyeballed
/// without a display (and diffed across changes). Uses synthetic data — never touches the real
/// <c>~/.claude</c> — so it's deterministic and safe to run anywhere. The standing verification harness
/// for the UI-port phases. <see cref="OverlayCanvas"/> is an owner-drawn <see cref="Control"/>, so it
/// renders straight through <see cref="RenderTargetBitmap"/> at any DPI (no window/templating needed).
/// </summary>
internal static class HeadlessRenderer
{
    public static int RenderAll(string outDir, string? themeId = null)
    {
        // This process poses real windows/controls around throwaway AppSettings instances, and a Debug
        // build shares the developer's live "Perch (Dev)" profile — so make every Save() in the process a
        // no-op before anything is built. A posed control's change events (e.g. a TextBox's deferred
        // initial TextChanged) once saved throwaway defaults over the real settings file, which wiped the
        // developer's settings and re-ran the first-run Quick Start.
        AppSettings.DisablePersistence();
        // Recordings the window probe starts go to the output folder, never the user's diagnostics folder.
        Perch.Data.Resources.ResourceRecordingStore.RedirectTo(Path.Combine(outDir, "diagnostics"));
        // The statusline designer window Saves its profile library on close; posing it here must not write
        // over a real statusline.json (same hazard AppSettings.DisablePersistence guards against).
        Perch.Statusline.StatuslineStore.DisablePersistence();

        // Config-dir discovery (Layer 1): pose a two-dir set so the multi-config-dir directory chip renders
        // on the sample rows tagged with SampleData.WorkDir. The real primary stays first, so ClaudePaths
        // is untouched. Render is a one-shot process, so there's nothing to reset.
        ClaudeConfigSet.SetForTesting(new[] { ClaudeConfigSet.Instance.Primary, SampleData.WorkDir });

        Directory.CreateDirectory(outDir);

        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .WithEmojiFallback()
            .SetupWithoutStarting();

        // Render under the requested theme (default Midnight). Palette drives every owner-drawn surface.
        // Register the imported palettes too, so `render <dir> nord-dark` (etc.) resolves them.
        Perch.Theming.ThemeCatalog.RegisterImported(Theming.PaletteImport.All());
        Theming.Palette.Apply(Perch.Theming.ThemeCatalog.Resolve(themeId, null));

        // The real Resource monitor window, shown and left to run its live sampler for a few seconds: the window's
        // whole open path (newest recording loaded in the background, live ticks, sensors) under a real layout.
        // PERCH_RENDER_PROBE=resource-window renders only this, for a quick loop.
        RenderResourceWindow(outDir);
        if (Environment.GetEnvironmentVariable("PERCH_RENDER_PROBE") == "resource-window") return 0;

        var canvas = new OverlayCanvas();
        canvas.SetShowPullRequests(true);
        canvas.SetShowJiraTickets(true);
        canvas.SetShowMarkdown(true);   // off by default; enabled here so the sample row shows the glyph
        canvas.Update(SampleData.Sessions());
        ResolveIdeIcons(canvas);   // real host-editor icons for IDE-hosted sample rows (fake paths → vector mark)
        canvas.UpdateUsage(SampleData.OrgUsages());
        canvas.UpdateSystemMetrics(new SystemMetrics(CpuPercent: 37.5, UsedRamBytes: 12_000_000_000, TotalRamBytes: 32_000_000_000));
        foreach (var reading in SampleData.SensorHistory()) canvas.UpdateSensors(reading);
        canvas.SetTemperatureFire(90);
        canvas.UpdateSessionMetrics(new Dictionary<string, SessionMetrics>
        {
            ["1234"] = new(CpuPercent: 24.0, RamBytes: 1_800_000_000, ProcessCount: 5),
            ["7788"] = new(CpuPercent: 8.0,  RamBytes: 600_000_000,   ProcessCount: 2),
        });

        // Quick links: one real icon (the bundled brand PNG, materialised to a temp file the way the
        // seam would) plus two icon-less links so both the image and initials-fallback paths render.
        var (links, icons) = SampleQuickLinks(outDir);
        canvas.SetQuickLinks(links, icons);

        RenderControl(canvas, Path.Combine(outDir, "overlay_1x.png"), 96);
        RenderControl(canvas, Path.Combine(outDir, "overlay_1.5x.png"), 144);

        // Multi-org usage, per-account collapse: active accounts show full stacked bars, known-but-idle
        // accounts show as compact chips (all their bars, no labels, keeping the severity colour + pace tick).
        // The six-org sample marks the first two active and the rest idle, so the default render is the mixed
        // startup view. Then: everything collapsed to chips (the user collapsed the active ones too), and an
        // idle account expanded back to full bars — both via the per-account override map.
        var usageManyProbe = new OverlayCanvas();
        usageManyProbe.Update(SampleData.Sessions());
        usageManyProbe.SetShowMonthlySpend(true);   // so the "$" bar shows on the orgs that have extra usage
        usageManyProbe.UpdateUsage(SampleData.OrgUsagesMany());
        usageManyProbe.SetQuickLinks(links, icons);
        RenderControl(usageManyProbe, Path.Combine(outDir, "overlay_usage_mixed_1x.png"), 96);
        RenderControl(usageManyProbe, Path.Combine(outDir, "overlay_usage_mixed_1.5x.png"), 144);

        // "Login required": the refresher reports the second (expanded) account's refresh token rejected, so the button
        // sits centred over its bars; the idle "umbrella" chip's lapsed login shows the compact button over its mini bars.
        var loginProbe = new OverlayCanvas();
        loginProbe.Update(SampleData.Sessions());
        // The second account's state comes from a second config dir signed into it (merged into its bars), the way a
        // throwaway test dir shares the primary's account; the first account's renewal, below, likewise.
        var mergedLogin = new ClaudeConfigDir(@"C:\envs\test-dir");
        var mergedRenew = new ClaudeConfigDir(@"C:\envs\spare");
        var loginSets = SampleData.OrgUsagesMany()
            .Select((s, i) => i switch { 0 => s with { Merged = [mergedRenew] }, 1 => s with { Merged = [mergedLogin] }, _ => s })
            .ToList();
        loginProbe.UpdateUsage(loginSets);
        loginProbe.SetLoginRequired(new Dictionary<string, string>
        {
            [mergedLogin.RealRoot] = "The sign-in server rejected the refresh token (invalid_grant).",
        });
        RenderControl(loginProbe, Path.Combine(outDir, "overlay_usage_login_required_1x.png"), 96);
        RenderControl(loginProbe, Path.Combine(outDir, "overlay_usage_login_required_1.5x.png"), 144);

        // The refresher at work: the first (expanded) account renewing (through its merged dir), the idle "cyberdyne" chip
        // just renewed.
        var renewProbe = new OverlayCanvas();
        renewProbe.Update(SampleData.Sessions());
        renewProbe.UpdateUsage(loginSets);
        renewProbe.SetSignInActivity(new Dictionary<string, SignInActivity>
        {
            [mergedRenew.RealRoot] = SignInActivity.Renewing,
            [loginSets[2].Dir.RealRoot] = SignInActivity.Renewed,
        });
        RenderControl(renewProbe, Path.Combine(outDir, "overlay_usage_renewing_1x.png"), 96);
        RenderControl(renewProbe, Path.Combine(outDir, "overlay_usage_renewing_1.5x.png"), 144);

        // All accounts collapsed to chips (org-{0}/org-{1} are the two active ones the user collapsed).
        usageManyProbe.SetUsageCollapsedAccounts(new Dictionary<string, bool>
        {
            ["org-0"] = true, ["org-1"] = true,
        });
        RenderControl(usageManyProbe, Path.Combine(outDir, "overlay_usage_all_chips_1x.png"), 96);

        // One idle account (org-4 / initech) expanded to full bars while the actives stay collapsed — proves
        // the override works both ways and the mixed stacked-over-chips layout holds.
        usageManyProbe.SetUsageCollapsedAccounts(new Dictionary<string, bool>
        {
            ["org-0"] = true, ["org-1"] = true, ["org-4"] = false,
        });
        RenderControl(usageManyProbe, Path.Combine(outDir, "overlay_usage_idle_expanded_1x.png"), 96);

        // Widened panel: the floating overlay is horizontally resizable (drag the left-edge grip), with the
        // default width as the floor. Render one at a generous width so the reflow — longer session names, the
        // right-aligned status/glyphs riding the new right edge, the strips stretching — stays under review.
        canvas.SetFloatingWidth(460);
        RenderControl(canvas, Path.Combine(outDir, "overlay_wide_1x.png"), 96);
        canvas.SetFloatingWidth(null);

        // Attention flash: the sample already carries a NeedsAttention session, so trigger the chase
        // border and render one frame of it (the animation timer doesn't tick in headless, so this
        // captures the comet at phase 0 over its faint inward-glow base outline).
        canvas.TriggerAttention();
        RenderControl(canvas, Path.Combine(outDir, "overlay_attention_1x.png"), 96);

        // Dense status-change bubble (AppSettings.DenseStatusChangeStyle = Bubble): the fading speech bubble
        // that floats off the strip's logo. It's a separate top-level window at runtime, so render it
        // standalone — one per status colour/label, plus a left-docked variant to check the tail flips.
        RenderControl(DenseBubbleWindow.CreateForRender(DenseSide.Right, Palette.Active.StatusAttention.ToColor(), "done"),
            Path.Combine(outDir, "dense_bubble_done_1x.png"), 96);
        RenderControl(DenseBubbleWindow.CreateForRender(DenseSide.Right, Palette.Active.StatusAttention.ToColor(), "done"),
            Path.Combine(outDir, "dense_bubble_done_1.5x.png"), 144);
        RenderControl(DenseBubbleWindow.CreateForRender(DenseSide.Right, Palette.Active.StatusAwaiting.ToColor(), "input"),
            Path.Combine(outDir, "dense_bubble_input_1x.png"), 96);
        RenderControl(DenseBubbleWindow.CreateForRender(DenseSide.Right, Palette.Active.StatusError.ToColor(), "api error"),
            Path.Combine(outDir, "dense_bubble_apierror_1x.png"), 96);
        RenderControl(DenseBubbleWindow.CreateForRender(DenseSide.Left, Palette.Active.StatusAwaiting.ToColor(), "input"),
            Path.Combine(outDir, "dense_bubble_left_1x.png"), 96);

        // Update badge: the perch-orange download disc in the header cluster, shown while an update is
        // pending. Rendered at both DPIs so the owner-drawn disc + arrow stay crisp.
        canvas.SetUpdateAvailable(true);
        RenderControl(canvas, Path.Combine(outDir, "overlay_update_1x.png"), 96);
        RenderControl(canvas, Path.Combine(outDir, "overlay_update_1.5x.png"), 144);

        // The dev instance's tray mark (colour-inverted), at the size the tray loads it.
        using (var devTray = InvertedIcon.Load(new Uri("avares://perch/Assets/icon.png"), 64))
            devTray.Save(Path.Combine(outDir, "tray_icon_dev.png"));

        // Update under way: the progress strip under the header (mid-download, then the indeterminate
        // "Installing" stage) with the badge greyed out beside it. Rendered wide so the header cluster and the
        // strip's percent are inside the bitmap.
        canvas.SetFloatingWidth(460);
        canvas.SetUpdateProgress("Downloading v0.5.43…", 42);
        RenderControl(canvas, Path.Combine(outDir, "overlay_update_progress_1x.png"), 96);
        RenderControl(canvas, Path.Combine(outDir, "overlay_update_progress_1.5x.png"), 144);
        canvas.SetUpdateProgress("Installing v0.5.43 — Perch will restart", null);
        RenderControl(canvas, Path.Combine(outDir, "overlay_update_installing_1.5x.png"), 144);
        canvas.SetUpdateProgress(null, null);

        // Do Not Disturb header button: off (muted outline), on (accent fill), hovered, and next to the update
        // badge so the cluster spacing reads right. Rendered wide: at the default width the sample's header runs
        // past the bitmap's right edge, which is where the cluster sits.
        canvas.SetFloatingWidth(460);
        canvas.SetShowDndButton(true);
        RenderControl(canvas, Path.Combine(outDir, "overlay_dnd_with_update_1.5x.png"), 144);
        canvas.SetUpdateAvailable(false);
        RenderControl(canvas, Path.Combine(outDir, "overlay_dnd_off_1x.png"), 96);
        RenderControl(canvas, Path.Combine(outDir, "overlay_dnd_off_1.5x.png"), 144);
        canvas.SetDndActive(true);
        RenderControl(canvas, Path.Combine(outDir, "overlay_dnd_on_1x.png"), 96);
        RenderControl(canvas, Path.Combine(outDir, "overlay_dnd_on_1.5x.png"), 144);
        canvas.HoverDndForRender(true);
        RenderControl(canvas, Path.Combine(outDir, "overlay_dnd_on_hover_1.5x.png"), 144);
        canvas.HoverDndForRender(false);
        canvas.SetDndActive(false);
        canvas.SetShowDndButton(false);
        canvas.SetFloatingWidth(null);

        // Account guardrail mismatch (Layer 2, M2): a rule binds C:\src\perch to "Acme Corp", but the stub org
        // provider reports that dir is signed into Contoso — so that session wears the pulsing red mismatch
        // outline + red "⚠ Acme Corp ≠ Contoso" line (captured at a fixed pulse phase; the animation timer
        // doesn't tick in headless).
        var mismatchProbe = new OverlayCanvas();
        mismatchProbe.SetOrgProvider(new OrgProvider(
            _ => new Org("contoso-uuid") { Name = "Contoso", AccountEmail = "jon@contoso.com" }, _ => 0L));
        mismatchProbe.Update(SampleData.Sessions());
        mismatchProbe.SetAccountRules(new[]
        {
            new AccountRule
            {
                Path = @"C:\src\perch",
                Allowed = new() { new AccountRef { Uuid = "acme-uuid", Name = "Acme Corp", Email = "jon@acme.com" } },
            },
        });
        Pulse.Override = false;
        RenderControl(mismatchProbe, Path.Combine(outDir, "overlay_account_mismatch_1x.png"), 96);
        RenderControl(mismatchProbe, Path.Combine(outDir, "overlay_account_mismatch_1.5x.png"), 144);
        // …and under the OS reduce-motion preference: a steady, full-strength, slightly thicker outline.
        Pulse.Override = true;
        RenderControl(mismatchProbe, Path.Combine(outDir, "overlay_account_mismatch_still_1x.png"), 96);
        Pulse.Override = null;

        // Expected-account drift (org-discovery M3): the primary is expected on Acme Corp but the stub provider has it
        // on Contoso, so every session row from it wears a red "⚠ <dir>" config-dir chip.
        var driftProbe = new OverlayCanvas();
        driftProbe.SetOrgProvider(new OrgProvider(
            _ => new Org("contoso-uuid") { Name = "Contoso", AccountEmail = "jon@contoso.com" }, _ => 0L));
        driftProbe.Update(SampleData.Sessions());
        driftProbe.SetExpectedAccounts(new[]
        {
            new ExpectedAccount { Path = ClaudeConfigSet.Instance.Primary.RealRoot, OrgUuid = "acme-uuid", OrgName = "Acme Corp" },
        });
        RenderControl(driftProbe, Path.Combine(outDir, "overlay_account_drift_1.5x.png"), 144);

        // The Roost entry point on the "+ New session" row (docs/roost-plan.md CP9): hovered (the sample has
        // sessions awaiting input, so it's badged), and gated off by its setting.
        var roostProbe = new OverlayCanvas();
        roostProbe.Update(SampleData.Sessions());
        roostProbe.HoverRoostForRender(true);
        RenderControl(roostProbe, Path.Combine(outDir, "overlay_roost_hover_1.5x.png"), 144);
        roostProbe.HoverRoostForRender(false);
        roostProbe.SetShowRoostButton(false);
        RenderControl(roostProbe, Path.Combine(outDir, "overlay_roost_off_1x.png"), 96);
        BenchOverlayPaint();
        BenchSystemStrip();

        // A roster too long for its monitor (docs/session-list-scroll-testing.md): the rows become a scrolling
        // viewport with a thumb, and cues count the sessions waiting on you that are scrolled out of view.
        var manySessions = SampleData.Sessions().Concat(Enumerable.Range(1, 18).Select(i =>
            new ClaudeSession($"9{i:000}", $"many-{i}",
                i == 15 ? SessionStatus.AwaitingInput : i % 4 == 0 ? SessionStatus.Running : SessionStatus.Idle,
                $@"C:\src\proj-{i:00}", $"project-{i:00}", DateTime.Now))).ToList();
        var scrollProbe = new OverlayCanvas();
        scrollProbe.SetPanelMaxHeightForRender(560);
        scrollProbe.Update(manySessions);
        scrollProbe.ScrollRowsForRender(toEnd: false);
        RenderControl(scrollProbe, Path.Combine(outDir, "overlay_scroll_top_1x.png"), 96);
        RenderControl(scrollProbe, Path.Combine(outDir, "overlay_scroll_top_1.5x.png"), 144);
        scrollProbe.ScrollRowsForRender(toEnd: true);
        RenderControl(scrollProbe, Path.Combine(outDir, "overlay_scroll_end_1x.png"), 96);
        // Compact rows: one line per session, so far more of the same roster fits before it scrolls.
        scrollProbe.SetCompactRows(true);
        scrollProbe.ScrollRowsForRender(toEnd: false);
        RenderControl(scrollProbe, Path.Combine(outDir, "overlay_scroll_compact_1x.png"), 96);
        RenderControl(scrollProbe, Path.Combine(outDir, "overlay_scroll_compact_1.5x.png"), 144);
        var compactFew = new OverlayCanvas();
        compactFew.SetCompactRows(true);
        compactFew.Update(SampleData.Sessions());
        RenderControl(compactFew, Path.Combine(outDir, "overlay_compact_rows_1.5x.png"), 144);

        var probe = new OverlayCanvas();
        probe.Update(SampleData.Sessions());
        probe.StartAutoCloseCountdown(20_000);
        RenderControl(probe, Path.Combine(outDir, "overlay_autoclose_1x.png"), 96);

        // Now-playing media strip: below the session rows, a track label + previous / play-pause / next.
        // Rendered "playing" (pause glyph shown) with previous disabled, to exercise the enabled/disabled
        // button styling and the label truncation.
        var mediaProbe = new OverlayCanvas();
        mediaProbe.Update(SampleData.Sessions());
        mediaProbe.SetShowMediaController(true);
        mediaProbe.UpdateMedia(new MediaSnapshot(
            Title: "Weightless (Ambient Transmission, Pt. 3)", Artist: "Marconi Union",
            IsPlaying: true, CanPlayPause: true, CanNext: true, CanPrevious: false,
            Position: TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(14), Duration: TimeSpan.FromMinutes(8)));
        RenderControl(mediaProbe, Path.Combine(outDir, "overlay_media_1x.png"), 96);
        RenderControl(mediaProbe, Path.Combine(outDir, "overlay_media_1.5x.png"), 144);

        // Microphone strip: who currently holds the mic, whose name is a link to that app's window. One state,
        // because that is all it has — the second app is there to exercise the tooltip's "Also:" line and the
        // long device name to exercise nothing on the strip itself, which stays a glyph and a name.
        var micProbe = new OverlayCanvas();
        micProbe.Update(SampleData.Sessions());
        micProbe.SetShowMicPresence(true);
        micProbe.UpdateMic(new MicSnapshot(
            [new MicUser("91750D7E.Slack_8she8kybcnzg4", "Slack", 4242, true, DateTimeOffset.Now.AddMinutes(-7))],
            DeviceName: "Microphone (Logitech Webcam C930e)"));
        RenderControl(micProbe, Path.Combine(outDir, "overlay_mic_1x.png"), 96);
        RenderControl(micProbe, Path.Combine(outDir, "overlay_mic_1.5x.png"), 144);

        micProbe.UpdateMic(new MicSnapshot(
            [new MicUser("MSTeams_8wekyb3d8bbwe", "Microsoft Teams", 5028, true, DateTimeOffset.Now.AddMinutes(-23))],
            DeviceName: "Microphone (Logitech Webcam C930e)"));
        RenderControl(micProbe, Path.Combine(outDir, "overlay_mic_call_1x.png"), 96);
        RenderControl(micProbe, Path.Combine(outDir, "overlay_mic_call_1.5x.png"), 144);

        // Social region: below the session rows, an expandable "Friends" roster — a row per friend with mood
        // tile + @handle + latest status + relative time + reactions, then a "what are you working on?" compose
        // row. Exercises the multi-row, line-height-derived height, the reaction chips and the truncation.
        var feedProbe = new OverlayCanvas();
        feedProbe.Update(SampleData.Sessions());
        feedProbe.SetSocialEnabled(true);
        feedProbe.SetSocialAccount(signedIn: true, hasHandle: true);   // region shows in the signed-in state
        feedProbe.UpdateRoster(SampleData.Roster());
        // Connect 4 games strip: an incoming invite (accent ring + badge), an outgoing invite (muted ring), a
        // your-turn game in play (accent disc + badge) and one waiting on the opponent (muted disc) — so every
        // ring/fill + accent/muted + your-turn-badge variant renders.
        var youProf = new Perch.Social.Profile(Guid.NewGuid(), "you");
        var adaProf = new Perch.Social.Profile(Guid.NewGuid(), "ada");
        var graceProf = new Perch.Social.Profile(Guid.NewGuid(), "grace");
        List<Perch.Social.GameRequest> gameRequests =
        [
            new(Guid.NewGuid(), adaProf, youProf, DateTimeOffset.Now),     // incoming: ada invited you
            new(Guid.NewGuid(), youProf, graceProf, DateTimeOffset.Now),   // outgoing: you invited grace
        ];
        feedProbe.SetGames(
        [
            new(Guid.NewGuid(), youProf, adaProf, Perch.Social.GameStatus.InProgress, Perch.Games.Connect4Disc.Red, 5, DateTimeOffset.Now),     // your turn, in play
            new(Guid.NewGuid(), graceProf, youProf, Perch.Social.GameStatus.InProgress, Perch.Games.Connect4Disc.Red, 4, DateTimeOffset.Now),   // their turn, in play
        ], gameRequests, youProf.Id);
        RenderControl(feedProbe, Path.Combine(outDir, "overlay_feed_1x.png"), 96);
        RenderControl(feedProbe, Path.Combine(outDir, "overlay_feed_1.5x.png"), 144);

        // Social sign-in strip: shown when Social is enabled but signed out — a click starts GitHub sign-in.
        var socialProbe = new OverlayCanvas();
        socialProbe.Update(SampleData.Sessions());
        socialProbe.SetSocialEnabled(true);   // signed-out by default -> the sign-in prompt shows
        RenderControl(socialProbe, Path.Combine(outDir, "overlay_social_signin_1x.png"), 96);
        RenderControl(socialProbe, Path.Combine(outDir, "overlay_social_signin_1.5x.png"), 144);

        // "Big reactions" bubble layer: a few reactions caught mid-rise plus one popping (a static frame).
        RenderControl(ReactionBubbleLayer.CreateForRender(), Path.Combine(outDir, "reaction_bubbles_1x.png"), 96);
        RenderControl(ReactionBubbleLayer.CreateForRender(), Path.Combine(outDir, "reaction_bubbles_1.5x.png"), 144);

        // Desktop basketball: the hoop hung off a pretend panel edge, the resting ball mid-aim with its
        // rubber-band + partial trajectory, and the tally pill under the net (a static frame).
        RenderControl(BasketballLayer.CreateForRender(), Path.Combine(outDir, "basketball_1x.png"), 96);
        RenderControl(BasketballLayer.CreateForRender(), Path.Combine(outDir, "basketball_1.5x.png"), 144);

        // Hypertree strip: one line like the GitHub strip — the Hypertree mark, the current branch, and the
        // desktop on it at the right. The whole band opens Hypertree's map.
        var hyperProbe = new OverlayCanvas();
        hyperProbe.Update(SampleData.Sessions());
        hyperProbe.SetQuickLinks(links, icons);
        hyperProbe.SetHypertree(SampleHypertree());
        RenderControl(hyperProbe, Path.Combine(outDir, "overlay_hypertree_1x.png"), 96);
        RenderControl(hyperProbe, Path.Combine(outDir, "overlay_hypertree_1.5x.png"), 144);

        // Sprig section: open (a line per non-free workspace in each state, failures first), collapsed (header
        // only), with nothing checked out, and the header's not-installed / reconnecting states.
        void SprigProbe(string file, SprigStatus status, SprigFeed feed, bool expanded = true, double dpi = 96)
        {
            var c = new OverlayCanvas();
            c.Update(SampleData.Sessions());
            c.SetShowSprig(true);
            c.SetSprigExpanded(expanded);
            c.SetSprig(status, feed);
            RenderControl(c, Path.Combine(outDir, file), dpi);
        }
        SprigProbe("overlay_sprig_1x.png", SampleData.Sprig(), SprigFeed.Live);
        SprigProbe("overlay_sprig_1.5x.png", SampleData.Sprig(), SprigFeed.Live, dpi: 144);
        SprigProbe("overlay_sprig_collapsed_1x.png", SampleData.Sprig(), SprigFeed.Live, expanded: false);
        SprigProbe("overlay_sprig_empty_1x.png", new SprigStatus(true, false, null, []), SprigFeed.Live);
        SprigProbe("overlay_sprig_missing_1x.png", SprigStatus.Empty, SprigFeed.NotInstalled);
        SprigProbe("overlay_sprig_reconnecting_1x.png", SampleData.Sprig(), SprigFeed.Reconnecting);

        // Daemon strip: the background daemon's headless workers as their own "daemon" section below the
        // rows, capped at five with the "show +N more" overflow line (the spare is hidden as noise). One
        // worker also has a live session file (its hooks ran): it must render only in the daemon strip —
        // with the running-green dot taken from that session — while staying out of the normal rows and
        // the header's status counts (still 2 running, not 3).
        var daemonProbe = new OverlayCanvas();
        daemonProbe.Update(SampleData.Sessions()
            .Append(new ClaudeSession("61112", "f7d0b5fc-e679-492f-9fee-18a29f41602a",
                SessionStatus.Running, @"C:\src\hypertree", "hypertree", DateTime.Now))
            .ToList());
        daemonProbe.SetDaemonWorkers(SampleDaemonWorkers());
        RenderControl(daemonProbe, Path.Combine(outDir, "overlay_daemon_1x.png"), 96);
        RenderControl(daemonProbe, Path.Combine(outDir, "overlay_daemon_1.5x.png"), 144);

        // The Todo strip, one line in each of its states: some overdue (badge + attention count), all on time
        // (the next due label), and empty ("No todos" / "add one…").
        void TodoProbe(string file, IReadOnlyList<OverlayCanvas.TodoLine> lines, int open, int overdue, double dpi = 96)
        {
            var c = new OverlayCanvas();
            c.Update(SampleData.Sessions());
            c.SetTopTodos(lines, open, overdue);
            RenderControl(c, Path.Combine(outDir, file), dpi);
        }
        TodoProbe("overlay_todos_1x.png", SampleTodoLines(), 5, 1);
        TodoProbe("overlay_todos_1.5x.png", SampleTodoLines(), 5, 1, 144);
        TodoProbe("overlay_todos_ontime_1x.png", SampleTodoLines().Skip(1).ToList(), 2, 0);
        TodoProbe("overlay_todos_empty_1x.png", [], 0, 0);

        // GitHub alerts strip: the one line in each of its states — PRs need you (count + summary + badge), all clear,
        // still checking, and a failure with nothing to show.
        void GitHubProbe(string file, OverlayCanvas.GitHubStrip strip, double dpi = 96, double? width = null)
        {
            var c = new OverlayCanvas();
            c.Update(SampleData.Sessions());
            c.SetShowGitHubAlerts(true);
            c.SetGitHubStrip(strip);
            if (width is { } w) c.SetFloatingWidth(w);
            RenderControl(c, Path.Combine(outDir, file), dpi);
        }
        // The sample carries every kind at once: all seven symbol chips at the default width, then a narrow
        // panel where the tail drops behind a "…" instead of running off the edge, then a typical two-kind day.
        GitHubProbe("overlay_github_1x.png", SampleData.GitHubStrip());
        GitHubProbe("overlay_github_1.5x.png", SampleData.GitHubStrip(), 144);
        GitHubProbe("overlay_github_narrow_1x.png", SampleData.GitHubStrip(), width: OverlayCanvas.MinOverlayWidthDip);
        GitHubProbe("overlay_github_two_1x.png", new(OverlayCanvas.GitHubStripStatus.Ok, 3, 5, "",
            [(GhAlertKind.ReviewRequested, 2), (GhAlertKind.ReadyToMerge, 1)]));
        GitHubProbe("overlay_github_clear_1x.png", new(OverlayCanvas.GitHubStripStatus.Ok, 0, 4, ""));
        GitHubProbe("overlay_github_checking_1x.png", new(OverlayCanvas.GitHubStripStatus.Checking, 0, 0, ""));
        GitHubProbe("overlay_github_error_1x.png",
            new(OverlayCanvas.GitHubStripStatus.Error, 0, 0, "gh isn't signed in (run gh auth login)"));

        // Remembar strip: live with every pill filled, live with nothing due (all quiet), Remembar not running, and a
        // narrow panel, so the counters' share of the line can be checked at the minimum width.
        void RemembarProbe(string file, Perch.Data.Remembar.RemembarStatus status, Perch.Data.Remembar.RemembarFeed feed,
            double dpi = 96, double? width = null)
        {
            var c = new OverlayCanvas();
            c.Update(SampleData.Sessions());
            c.SetHypertree(SampleData.Hypertree());
            c.SetShowRemembar(true);
            c.SetRemembar(status, feed);
            if (width is { } w) c.SetFloatingWidth(w);
            RenderControl(c, Path.Combine(outDir, file), dpi);
        }
        RemembarProbe("overlay_remembar_1x.png", SampleData.Remembar(), Perch.Data.Remembar.RemembarFeed.Live);
        RemembarProbe("overlay_remembar_1.5x.png", SampleData.Remembar(), Perch.Data.Remembar.RemembarFeed.Live, 144);
        RemembarProbe("overlay_remembar_narrow_1x.png", SampleData.Remembar(), Perch.Data.Remembar.RemembarFeed.Live,
            width: OverlayCanvas.MinOverlayWidthDip);
        RemembarProbe("overlay_remembar_quiet_1x.png", new(0, 0, 4, 0, []), Perch.Data.Remembar.RemembarFeed.Live);
        RemembarProbe("overlay_remembar_big_1x.png", new(12, 140, 0, 0, []), Perch.Data.Remembar.RemembarFeed.Live);
        RemembarProbe("overlay_remembar_notrunning_1x.png", Perch.Data.Remembar.RemembarStatus.Empty,
            Perch.Data.Remembar.RemembarFeed.NotRunning);

        RenderGitHubAlertsWindow(outDir);
        RenderPrSessionWindow(outDir);
        RenderFeedDialog(outDir);
        RenderQuickLinkDialog(outDir);
        RenderFeedStory(outDir);
        RenderLinkPopup(outDir);

        // Feeds row: heads with news (gradient ring + count; one in double figures → "9+"), read heads, a failing
        // one (yellow badge), one with a real icon clipped round; then a narrow panel where the tail folds into
        // "+N" (its dot lit because a folded head has news), and the empty "Add a feed" row.
        global::Avalonia.Media.Imaging.Bitmap? perchIcon = null;
        try
        {
            perchIcon = new global::Avalonia.Media.Imaging.Bitmap(
                global::Avalonia.Platform.AssetLoader.Open(new Uri("avares://perch/Assets/icon.png")));
        }
        catch { }
        void FeedsProbe(string file, IReadOnlyList<OverlayCanvas.FeedHeadView> heads, double dpi = 96, double? width = null)
        {
            var c = new OverlayCanvas();
            c.Update(SampleData.Sessions());
            c.SetShowFeeds(true);
            c.SetFeedsRow(heads);
            if (width is { } w) c.SetFloatingWidth(w);
            RenderControl(c, Path.Combine(outDir, file), dpi);
        }
        var feedHeads = SampleData.FeedHeads().ToList();
        feedHeads[3] = feedHeads[3] with { Icon = perchIcon };
        FeedsProbe("overlay_feeds_1x.png", feedHeads);
        FeedsProbe("overlay_feeds_1.5x.png", feedHeads, 144);
        var manyHeads = feedHeads.Concat(Enumerable.Range(1, 6).Select(i =>
            new OverlayCanvas.FeedHeadView($"x{i}", $"Extra feed {i}", null, i == 6 ? 1 : 0, null, null, null, null))).ToList();
        FeedsProbe("overlay_feeds_narrow_1x.png", manyHeads, width: OverlayCanvas.MinOverlayWidthDip);
        FeedsProbe("overlay_feeds_empty_1x.png", []);

        // Session recovery: the Recent (clock) button beside the Roost button, its badge lit by the unseen interrupted
        // lines; with the Roost button off it takes the far-right box. Then its flyout under each filter.
        var recentProbe = new OverlayCanvas();
        recentProbe.Update(SampleData.Sessions());
        recentProbe.SetRecent(SampleData.RecentLines());
        RenderControl(recentProbe, Path.Combine(outDir, "overlay_recent_1x.png"), 96);
        RenderControl(recentProbe, Path.Combine(outDir, "overlay_recent_1.5x.png"), 144);
        var recentAloneProbe = new OverlayCanvas();
        recentAloneProbe.Update(SampleData.Sessions());
        recentAloneProbe.SetShowRoostButton(false);
        recentAloneProbe.SetRecent(SampleData.RecentLines());
        RenderControl(recentAloneProbe, Path.Combine(outDir, "overlay_recent_no_roost_1x.png"), 96);
        RenderRecentFlyout(outDir);

        // Section ordering: every movable section seeded at once, rendered in the default order and again in a
        // custom order, so the single ordered layout pass (measure + paint) can be eyeballed for clipping or
        // overlap. If these two differ only by section sequence, the reorder plumbing is sound.
        OverlayCanvas AllSectionsProbe()
        {
            var c = new OverlayCanvas();
            c.Update(SampleData.Sessions());
            c.UpdateUsage(SampleData.OrgUsages());
            c.UpdateSystemMetrics(SampleData.SystemMetrics());
            c.UpdateSessionMetrics(SampleData.SessionMetrics());
            c.SetQuickLinks(links, icons);
            c.SetHypertree(SampleData.Hypertree());
            c.SetTopTodos(SampleData.Todos(), SampleData.Todos().Count, 1);
            c.SetShowGitHubAlerts(true);
            c.SetGitHubStrip(SampleData.GitHubStrip());
            c.SetShowRemembar(true);
            c.SetRemembar(SampleData.Remembar(), Perch.Data.Remembar.RemembarFeed.Live);
            c.SetRecent(SampleData.RecentLines());
            c.SetDaemonWorkers(SampleData.DaemonWorkers());
            c.SetShowMediaController(true);   // off by default; enabled so the strip shows in this probe
            c.SetShowMicPresence(true);
            c.UpdateMedia(SampleData.Media());
            c.UpdateMic(SampleData.Mic());
            c.SetSocialEnabled(true);
            c.SetSocialAccount(signedIn: true, hasHandle: true);
            c.UpdateRoster(SampleData.Roster());
            return c;
        }

        var sectionsDefault = AllSectionsProbe();
        RenderControl(sectionsDefault, Path.Combine(outDir, "overlay_sections_default_1x.png"), 96);

        var sectionsReordered = AllSectionsProbe();
        sectionsReordered.SetSectionOrder(
        [
            OverlaySection.Sessions, OverlaySection.Friends, OverlaySection.ClaudeMetrics,
            OverlaySection.Call, OverlaySection.Media, OverlaySection.Todo,
            OverlaySection.Hypertree, OverlaySection.QuickLinks, OverlaySection.SystemInfo,
        ]);
        RenderControl(sectionsReordered, Path.Combine(outDir, "overlay_sections_reordered_1x.png"), 96);

        // Rearrange mode (Settings preview): the per-section drag grips and, with Media/Call left off in
        // settings, the dimmed-but-still-positionable disabled sections. (The mid-drag insertion line needs a
        // live pointer, so it isn't in the static render.)
        var rearrangeProbe = new OverlayCanvas();
        rearrangeProbe.Update(SampleData.Sessions());
        rearrangeProbe.UpdateUsage(SampleData.OrgUsages());
        rearrangeProbe.UpdateSystemMetrics(SampleData.SystemMetrics());
        rearrangeProbe.UpdateSessionMetrics(SampleData.SessionMetrics());
        rearrangeProbe.SetQuickLinks(links, icons);
        rearrangeProbe.SetHypertree(SampleData.Hypertree());
        rearrangeProbe.SetTopTodos(SampleData.Todos(), SampleData.Todos().Count, 1);
        rearrangeProbe.SetDaemonWorkers(SampleData.DaemonWorkers());
        rearrangeProbe.UpdateMedia(SampleData.Media());   // media/mic left disabled → dimmed in rearrange
        rearrangeProbe.UpdateMic(SampleData.Mic());
        rearrangeProbe.SetSocialEnabled(true);
        rearrangeProbe.SetSocialAccount(signedIn: true, hasHandle: true);
        rearrangeProbe.UpdateRoster(SampleData.Roster());
        rearrangeProbe.RearrangeMode = true;
        RenderControl(rearrangeProbe, Path.Combine(outDir, "overlay_sections_rearrange_1x.png"), 96);

        // Empty roster: no sessions at all, so the header reads "no sessions" and the rows are simply
        // absent — but the strips the session list has nothing to do with (machine metrics, plan limits,
        // quick links, Hypertree branches) all stay, which is the whole point of this surface.
        var emptyProbe = new OverlayCanvas();
        emptyProbe.Update([]);
        emptyProbe.UpdateUsage(SampleData.OrgUsages());
        emptyProbe.UpdateSystemMetrics(new SystemMetrics(CpuPercent: 37.5, UsedRamBytes: 12_000_000_000, TotalRamBytes: 32_000_000_000));
        emptyProbe.SetQuickLinks(links, icons);
        emptyProbe.SetHypertree(SampleHypertree());
        RenderControl(emptyProbe, Path.Combine(outDir, "overlay_empty_1x.png"), 96);
        RenderControl(emptyProbe, Path.Combine(outDir, "overlay_empty_1.5x.png"), 144);

        // The temperature row at each heat level, over ten minutes of history ending at that reading: cool, warm, hot
        // (on fire past 90), throttling (the SoC's passive limit under 100), a user-chosen sensor with a user label,
        // the fire off, and no sensors at all (no row).
        foreach (var (name, sensorSnap, chosen) in new (string, Perch.Platform.SensorSnapshot, string?)[]
        {
            ("cool", SampleData.Sensors(socC: 41) with { Temperatures = SampleData.Sensors(socC: 41).Temperatures.Where(t => t.Source != Perch.Platform.SensorSource.Gpu && !t.RawName.EndsWith("TGPU")).ToList() }, null),
            ("warm", SampleData.Sensors(socC: 80), null),
            ("hot", SampleData.Sensors(socC: 93), null),
            ("throttling", SampleData.Sensors(socC: 97) with { Temperatures = SampleData.Sensors(socC: 97).Temperatures
                .Select(t => t.RawName.EndsWith("TSOC") ? t with { PassiveLimitPercent = 62 } : t).ToList() }, null),
            ("chosen", SampleData.Sensors(socC: 80), "disk:0"),
            ("nofire", SampleData.Sensors(socC: 93), null),
            ("early", SampleData.Sensors(socC: 81), null),
            ("none", Perch.Platform.SensorSnapshot.Empty, null),
        })
        {
            var tempProbe = new OverlayCanvas();
            tempProbe.Update([]);
            tempProbe.UpdateSystemMetrics(SampleData.SystemMetrics());
            tempProbe.SetSensorPreferences(chosen is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["disk:0"] = "NVMe" },
                [], chosen);
            tempProbe.SetTemperatureFire(name == "nofire" ? null : 90);
            if (sensorSnap.Temperatures.Count > 0)
            {
                double end = sensorSnap.Temperatures.First(t => t.RawName.EndsWith("TSOC")).Celsius;
                // "early": only the last 15 readings (just over a minute), to show a young graph spanning the row.
                var history = SampleData.SensorHistory(end).SkipLast(1);
                if (name == "early") history = history.TakeLast(15);
                foreach (var reading in history) tempProbe.UpdateSensors(reading);
            }
            tempProbe.UpdateSensors(sensorSnap with { AtUtc = DateTime.UtcNow.AddSeconds(1) });
            RenderControl(tempProbe, Path.Combine(outDir, $"overlay_temperature_{name}_1x.png"), 96);
            if (name is "warm" or "hot") RenderControl(tempProbe, Path.Combine(outDir, $"overlay_temperature_{name}_1.5x.png"), 144);
        }

        // The system strip in timeline mode: CPU and RAM as fifteen-minute graphs over 0-100%, with and without the
        // temperature row under them, plus a young timeline with a single reading (a level tick).
        foreach (var (name, withTemp, history) in new (string, bool, int)[] { ("timeline", true, 450), ("timeline_notemp", false, 450), ("timeline_5min", true, 150), ("timeline_early", true, 1) })
        {
            var tlProbe = new OverlayCanvas();
            tlProbe.Update([]);
            tlProbe.SetSystemMetricsTimeline(true);
            foreach (var m in SampleData.SystemMetricsHistory().TakeLast(history)) tlProbe.UpdateSystemMetrics(m.Metrics, m.AtUtc);
            if (withTemp) foreach (var reading in SampleData.SensorHistory(80)) tlProbe.UpdateSensors(reading);
            RenderControl(tlProbe, Path.Combine(outDir, $"overlay_sysmetrics_{name}_1x.png"), 96);
            if (name == "timeline") RenderControl(tlProbe, Path.Combine(outDir, $"overlay_sysmetrics_{name}_1.5x.png"), 144);
        }

        // This machine's real sensors, through the platform reader: proves the PDH/NVML/IOCTL interop on this head.
        {
            var reader = PlatformServices.SensorReader;
            var live = reader.Read(includeDisks: true);
            var sensorLines = new List<string>
            {
                $"installed RAM: {ResourceFormat.Bytes(live.InstalledRamBytes)}",
                $"temperatures: {live.Temperatures.Count} ({ThermalZones.Visible(live.Temperatures).Count} plausible)",
            };
            sensorLines.AddRange(live.Temperatures.Select(t =>
                $"  {t.Id,-24} {t.Celsius,8:0.0} °C  {ThermalZones.Label(t),-28} level={ThermalZones.Level(t)} " +
                $"passive={t.PassiveLimitPercent?.ToString("0") ?? "-"} warn={t.WarnCelsius?.ToString("0") ?? "-"} crit={t.CriticalCelsius?.ToString("0") ?? "-"}" +
                (ThermalZones.IsPlausible(t) ? "" : "  (hidden: implausible)")));
            sensorLines.Add($"gpus: {live.Gpus.Count}");
            sensorLines.AddRange(live.Gpus.Select(g => $"  {g.Id} {g.Name} temp={g.Celsius} power={g.PowerWatts}W util={g.UtilizationPercent}%"));
            File.WriteAllLines(Path.Combine(outDir, "sensors_live.txt"), sensorLines);
            var liveProbe = new OverlayCanvas();
            liveProbe.Update([]);
            liveProbe.UpdateSystemMetrics(SampleData.SystemMetrics());
            liveProbe.SetTemperatureFire(90);
            liveProbe.UpdateSensors(live);
            RenderControl(liveProbe, Path.Combine(outDir, "overlay_temperature_live_1x.png"), 96);
        }

        // File links with no imported icon wear a drawn mark: a picture for an image, a folder, and a page for any
        // other file. An app link with no icon still shows its initials.
        var fileLinks = new List<QuickLink>
        {
            new() { Name = "Office Layout", Kind = QuickLinkKind.File, Target = @"C:\files\office-layout.png" },
            new() { Name = "Projects", Kind = QuickLinkKind.File, Target = @"C:\work\projects" },
            new() { Name = "Plan", Kind = QuickLinkKind.File, Target = @"C:\work\plan.pdf" },
            new() { Name = "Slack" },
        };
        var fileGlyphs = fileLinks.Select(l => QuickLinkGlyphs.For(l, isDirectory: l.Name == "Projects")).ToList();
        var fileLinksProbe = new OverlayCanvas();
        fileLinksProbe.Update([]);
        fileLinksProbe.SetQuickLinks(fileLinks, new List<string?>(), fileGlyphs);
        RenderControl(fileLinksProbe, Path.Combine(outDir, "overlay_quicklinks_files_1x.png"), 96);
        RenderControl(fileLinksProbe, Path.Combine(outDir, "overlay_quicklinks_files_1.5x.png"), 144);

        // Docked mode: the full-height reserved edge column, expanded (full panel, square corners, flush to
        // the edge) and collapsed (the narrow status-count strip). Rendered inside a fixed-height host so the
        // owner-drawn column fills it the way the live full-height window does (the reservation itself is a
        // Windows-only no-op here).
        RenderDockedColumn(collapsed: false, HAnchor.Right, Path.Combine(outDir, "overlay_docked_1x.png"), 96);
        RenderDockedColumn(collapsed: false, HAnchor.Right, Path.Combine(outDir, "overlay_docked_1.5x.png"), 144);
        RenderDockedColumn(collapsed: true,  HAnchor.Right, Path.Combine(outDir, "overlay_docked_collapsed_1x.png"), 96);
        RenderDockedColumn(collapsed: false, HAnchor.Left,  Path.Combine(outDir, "overlay_docked_left_1x.png"), 96);
        RenderDockedColumn(collapsed: true,  HAnchor.Left,  Path.Combine(outDir, "overlay_docked_left_collapsed_1x.png"), 96);
        // Collapsed + attention: the column stays collapsed and the session tiles carry it (chase border on,
        // needs-you tiles washed + badged). Then a short column, where the tiles overflow into a "+N" tile.
        RenderDockedColumn(collapsed: true,  HAnchor.Right, Path.Combine(outDir, "overlay_docked_collapsed_attention_1x.png"), 96, attention: true);
        RenderDockedColumn(collapsed: true,  HAnchor.Right, Path.Combine(outDir, "overlay_docked_collapsed_overflow_1x.png"), 96, heightDip: 330);
        RenderDockedColumn(collapsed: false, HAnchor.Right, Path.Combine(outDir, "overlay_docked_wide_1x.png"), 96, widthDip: 460);

        // "Jump to next session" landing highlight: the blue selection wash + left bar on the cycled row.
        // Rendered immediately after triggering it, so the fade timer hasn't run and it's at full strength.
        var cycleProbe = new OverlayCanvas();
        cycleProbe.Update(SampleData.Sessions());
        cycleProbe.HighlightCycledSession(SampleData.Sessions()[1].SessionId);
        RenderControl(cycleProbe, Path.Combine(outDir, "overlay_cycle_1x.png"), 96);

        // PR state-change banner: the transient full-row banner flashed over a session's row on a PR event.
        // Rendered right after triggering (the fade timer hasn't run, so full strength) — one per colourway
        // (merged purple, closed red, approved green, changes-requested amber, reviewed blue) so the full-row
        // cover + label read can be eyeballed.
        (string id, string text, OverlayCanvas.PrBannerKind kind, string file)[] prBanners =
        [
            (SampleData.Sessions()[0].SessionId, "Merged",                 OverlayCanvas.PrBannerKind.Merged,           "overlay_pr_merged"),
            (SampleData.Sessions()[1].SessionId, "Closed",                 OverlayCanvas.PrBannerKind.Closed,           "overlay_pr_closed"),
            (SampleData.Sessions()[0].SessionId, "Approved by octocat",    OverlayCanvas.PrBannerKind.Approved,         "overlay_pr_approved"),
            (SampleData.Sessions()[1].SessionId, "octocat requested changes", OverlayCanvas.PrBannerKind.ChangesRequested, "overlay_pr_changes"),
            (SampleData.Sessions()[0].SessionId, "Reviewed by octocat",    OverlayCanvas.PrBannerKind.Reviewed,         "overlay_pr_reviewed"),
        ];
        foreach (var (id, text, kind, file) in prBanners)
        {
            var prProbe = new OverlayCanvas();
            prProbe.SetShowPullRequests(true);
            prProbe.Update(SampleData.Sessions());
            prProbe.ShowPrBanner(id, text, kind);
            RenderControl(prProbe, Path.Combine(outDir, $"{file}_1x.png"), 96);
        }

        // Replay branding: the light-blue "Perch - Replay" header label + 2px border shown under
        // `perch replay`, so a recording can't be mistaken for live sessions.
        var replayProbe = new OverlayCanvas { ReplayMode = true };
        replayProbe.Update(SampleData.Sessions());
        RenderControl(replayProbe, Path.Combine(outDir, "overlay_replay_1x.png"), 96);
        RenderControl(replayProbe, Path.Combine(outDir, "overlay_replay_1.5x.png"), 144);

        // Replay timeline scrubber: the played track + a marker tick per notable frame (prompt / tool /
        // sub-agent / interrupt), coloured by kind, with the playhead partway along.
        var timeline = new ReplayTimelineBar { Width = 448 };
        timeline.SetDuration(300_000);
        timeline.SetMarkers(SampleMarkers());
        timeline.SetPosition(120_000);
        RenderControl(timeline, Path.Combine(outDir, "replay_timeline_1x.png"), 96);
        RenderControl(timeline, Path.Combine(outDir, "replay_timeline_1.5x.png"), 144);

        // Service-status outage footer: a major-impact reading with one unresolved incident, so the
        // severity-tinted banner + dot + description render at the panel bottom.
        canvas.UpdateStatus(SampleStatus());
        RenderControl(canvas, Path.Combine(outDir, "overlay_status_1x.png"), 96);
        RenderControl(canvas, Path.Combine(outDir, "overlay_status_1.5x.png"), 144);
        canvas.UpdateStatus(StatusInfo.Healthy);

        // QR card (5.2): render the window's content card so the code + chrome can be eyeballed.
        var qr = new Windows.QrWindow("perch", "https://claude.ai/code/bridge-xyz-1234");
        if (qr.Content is Control qrCard)
            RenderControl(qrCard, Path.Combine(outDir, "qr_1x.png"), 96);

        // Stats dashboard (5.5): synthetic "Today" report so the cards, bars, and histograms render.
        var stats = new Views.StatsDashboard(showCost: true);
        stats.SetReport(SampleStatsReport(), null);
        RenderControl(stats, Path.Combine(outDir, "stats_1x.png"), 96);
        RenderControl(stats, Path.Combine(outDir, "stats_1.5x.png"), 144);

        // Stats dashboard, all-time scope: same control fed an "All time" range so the achievements grid
        // renders (it's gated to that scope) with a realistic mix of earned + locked trophies.
        var statsAll = new Views.StatsDashboard(showCost: true);
        var (allReport, allRange) = SampleAllTimeReport();
        statsAll.SetReport(allReport, allRange);
        RenderControl(statsAll, Path.Combine(outDir, "stats_alltime_1x.png"), 96);
        RenderControl(statsAll, Path.Combine(outDir, "stats_alltime_1.5x.png"), 144);

        // Resource monitor (docs/resource-diagnostics-plan.md): the charts with a finding selected and the cursor on
        // it, and the breakdown at that tick with the finding's group opened.
        var resourceAnalysis = Perch.Data.Resources.ResourceAnalysis.Build(SampleResourceRecording.Build());
        var resourceFinding = resourceAnalysis.Findings.FirstOrDefault();
        int resourceTick = resourceFinding?.PeakTick ?? resourceAnalysis.TickCount - 1;
        var resourceTimeline = new Views.ResourceTimelineView { Width = 1100 };
        resourceTimeline.SetAnalysis(resourceAnalysis);
        resourceTimeline.SetCursor(resourceTick);
        resourceTimeline.SetSelected(resourceFinding);
        RenderControl(resourceTimeline, Path.Combine(outDir, "resource_timeline_1x.png"), 96);
        RenderControl(resourceTimeline, Path.Combine(outDir, "resource_timeline_1.5x.png"), 144);
        var resourceBreakdown = new Views.ResourceBreakdownView { Width = 800 };
        resourceBreakdown.Highlight(resourceFinding?.GroupKey
            ?? (resourceFinding?.ProcId is { } rid ? resourceAnalysis.GroupOf(rid).Key : null), resourceFinding?.ProcId);
        resourceBreakdown.SetData(resourceAnalysis, resourceTick);
        RenderControl(resourceBreakdown, Path.Combine(outDir, "resource_breakdown_1x.png"), 96);
        RenderControl(resourceBreakdown, Path.Combine(outDir, "resource_breakdown_1.5x.png"), 144);
        // The Windows group opened on its busy service host, to check svchost rows read by the services they run.
        if (resourceAnalysis.Findings.FirstOrDefault(f => f.Kind == FindingKind.Runaway && f.Title.StartsWith("svchost")) is { ProcId: { } svcId } svcFinding)
        {
            var windowsBreakdown = new Views.ResourceBreakdownView { Width = 800 };
            windowsBreakdown.Highlight(resourceAnalysis.GroupOf(svcId).Key, svcId);
            windowsBreakdown.SetData(resourceAnalysis, svcFinding.PeakTick);
            RenderControl(windowsBreakdown, Path.Combine(outDir, "resource_breakdown_windows_1x.png"), 96);
        }
        File.WriteAllLines(Path.Combine(outDir, "resource_findings.txt"),
            resourceAnalysis.Findings.Select(f => $"[{f.Severity}] {f.Kind} @{f.PeakTick}: {f.Title} | {f.Detail} | {f.Advice}"));

        // A real recording, analysed with this machine's hooks and transcripts (PERCH_RESOURCE_RECORDING=<file>): the
        // way to check the analysis against what actually happened, without the window.
        if (Environment.GetEnvironmentVariable("PERCH_RESOURCE_RECORDING") is { Length: > 0 } realPath && File.Exists(realPath))
        {
            var real = ResourceRecording.Load(realPath);
            var realContext = ResourceContext.Load(real);
            var realAnalysis = ResourceAnalysis.Build(real, realContext);
            var lines = new List<string>
            {
                $"hooks in catalog: {realContext.Hooks?.Hooks.Count ?? 0}; sessions with activity: {realContext.Activity?.Count ?? 0} " +
                $"({string.Join(", ", realContext.Activity?.Values.Select(a => $"{a.SessionId[..8]} {a.Calls.Count} calls") ?? [])})",
                "hook sources: " + string.Join("; ", (realContext.Hooks?.Hooks ?? []).GroupBy(h => h.Source).Select(g => $"{g.Key} ×{g.Count()}")),
                "",
            };
            lines.AddRange(realAnalysis.Findings.Select(f =>
                $"[{f.Severity}] {f.Kind} @{f.PeakTick}: {f.Title}\n    {f.Detail}\n    → {f.Advice}\n    [{f.ActionLabel}] {f.ActionPath}"));
            lines.Add("");
            foreach (var s in real.Sessions.DistinctBy(s => s.Pid))
            {
                lines.Add($"causes for {s.Label}:");
                lines.AddRange(realAnalysis.CausesFor("session:" + s.Pid).Select(c =>
                    $"    {c.Cause.Kind,-14} {c.Cause.Label,-70} launches={c.Launches,4} procs={c.Processes,4} cpu-s={c.CpuSeconds,7:N1} " +
                    string.Join(",", c.Exes.OrderByDescending(e => e.Value).Take(4).Select(e => $"{e.Key}×{e.Value}"))));
            }
            lines.Add("");
            foreach (var report in HookActivity.Build(realAnalysis, realContext))
            {
                lines.Add($"hook {report.Cause.Label}: runs={report.Runs} seen={report.Seen} errors={report.Errors} cpu-s={report.CpuSecondsSeen:N1}");
                foreach (var e in report.Events)
                    lines.Add($"    {e.Event,-22} runs={e.Runs,4} seen={e.Seen,4} errors={e.Errors} avg={e.AverageMs?.ToString("0") ?? "-"}ms " +
                              $"matchers=[{string.Join("|", e.Matchers.Select(m => m == "" ? "(any)" : m))}] tools: " +
                              string.Join(", ", e.ByTool.Take(5).Select(t => $"{t.Name} {t.Runs}")) + " | by: " +
                              string.Join(", ", e.ByAgent.Take(4).Select(t => $"{t.Name} {t.Runs}")));
                lines.AddRange(report.ErrorMessages.Select(m => $"    error ×{m.Count}: {m.Message}"));
                lines.AddRange(report.Advice.Select(a => $"    → {a}"));
            }
            File.WriteAllLines(Path.Combine(outDir, "resource_real_analysis.txt"), lines);
            var hookReports = HookActivity.Build(realAnalysis, realContext);
            if (hookReports.Count > 0)
            {
                var hooksView = new Views.HookActivityView { Width = 1100 };
                hooksView.SetReports(hookReports, true);
                hooksView.FocusHook(hookReports[0].Cause.Key);
                RenderControl(hooksView, Path.Combine(outDir, "resource_real_hooks_1x.png"), 96);
            }
            var realTimeline = new Views.ResourceTimelineView { Width = 1100 };
            realTimeline.SetAnalysis(realAnalysis);
            realTimeline.SetCursor(realAnalysis.Findings.FirstOrDefault()?.PeakTick ?? 0);
            realTimeline.SetSelected(realAnalysis.Findings.FirstOrDefault());
            RenderControl(realTimeline, Path.Combine(outDir, "resource_real_timeline_1x.png"), 96);
            // Hovering: a band low in the CPU chart, the busiest session in the Claude lane, and the memory chart.
            var (cpuRect, laneRect, memRect) = realTimeline.ChartsForRender;
            realTimeline.HoverForRender(new Point(cpuRect.X + cpuRect.Width * 0.6, cpuRect.Bottom - 12));
            RenderControl(realTimeline, Path.Combine(outDir, "resource_real_hover_cpu_1x.png"), 96);
            realTimeline.HoverForRender(new Point(laneRect.X + laneRect.Width * 0.6, laneRect.Bottom - 8));
            RenderControl(realTimeline, Path.Combine(outDir, "resource_real_hover_lane_1x.png"), 96);
            realTimeline.HoverForRender(new Point(memRect.X + memRect.Width * 0.3, memRect.Bottom - 20));
            RenderControl(realTimeline, Path.Combine(outDir, "resource_real_hover_memory_1x.png"), 96);
            realTimeline.HoverForRender(null);
            var fanOut = realAnalysis.Findings.FirstOrDefault(f => f.Kind == FindingKind.SubagentFanOut) ?? realAnalysis.Findings.FirstOrDefault();
            if (fanOut is not null)
            {
                var realBreakdown = new Views.ResourceBreakdownView { Width = 1000 };
                realBreakdown.Highlight(fanOut.GroupKey, fanOut.ProcId);
                realBreakdown.SetData(realAnalysis, fanOut.PeakTick);
                RenderControl(realBreakdown, Path.Combine(outDir, "resource_real_breakdown_1x.png"), 96);
            }
        }
        // The live Summary (system-monitor-plan SM2): from the sample recording's last five minutes, then from this
        // machine's real processes through the file-less live sampler, plus the sensor column under real readings.
        {
            var sample = SampleResourceRecording.Build();
            sample.TrimTicksBefore(sample.Ticks[^1].AtUtc - Windows.ResourceMonitorWindow.LiveWindow);
            // A unified-memory machine like the dev one, scaled to the sample's 32 GB: 48 GB installed, 15 GB of it the
            // GPU's (4 GB in use), 1 GB firmware, 1.2 GB of system RAM borrowed by the GPU, and the browser and VS Code
            // holding GPU memory.
            var sampleAnalysis = ResourceAnalysis.Build(sample);
            var sampleGpu = new Dictionary<int, GpuProcessUsage>();
            foreach (var g in LiveSummary.Build(sampleAnalysis)?.Groups ?? [])
                if (g.Group.Label is "Chrome" or "VS Code" && g.Procs.FirstOrDefault() is { } top)
                    sampleGpu[top.Proc.Pid] = new GpuProcessUsage(g.Group.Label == "Chrome" ? 1_400_000_000 : 300_000_000, g.Group.Label == "Chrome" ? 18 : 3);
            var sampleSensors = SampleData.Sensors() with { InstalledRamBytes = 48L << 30 };
            sampleSensors = sampleSensors with
            {
                Adapters = [new GpuMemoryAdapter("luid_0x00000000_0x00023d20", "NVIDIA RTX Spark N1X", 15L << 30, 4L << 30, 16L << 30, 1_288_490_188, 7)],
                GpuProcesses = sampleGpu,
            };
            var sampleSummary = LiveSummary.Build(sampleAnalysis, sampleSensors, SampleData.LinuxVm());
            var summaryView = new LiveSummaryView { Width = 820 };
            summaryView.SetSummary(sampleSummary);
            // Open the sessions too: their processes are a tree (claude → node → …), each with its share of the whole group.
            foreach (var g in sampleSummary?.Groups.Where(g => g.Group.Kind == ResourceGroupKind.Session) ?? [])
                summaryView.Expand(g.Group.Key);
            // And Docker / WSL, for what's inside its VM (SM6).
            foreach (var g in sampleSummary?.Groups.Where(g => g.Vm is not null) ?? [])
                summaryView.Expand(g.Group.Key);
            RenderControl(summaryView, Path.Combine(outDir, "resource_summary_1x.png"), 96);
            RenderControl(summaryView, Path.Combine(outDir, "resource_summary_1.5x.png"), 144);
            var placeholder = new LiveSummaryView { Width = 820 };
            RenderControl(placeholder, Path.Combine(outDir, "resource_summary_measuring_1x.png"), 96);

            var liveRecording = new ResourceRecording();
            PlatformServices.SensorReader.Read(includeDisks: false, includeGpuDetail: true);   // primes the GPU engine rate
            using (var live = new ResourceRecorder(PlatformServices.ProcessTable, PlatformServices.SystemMetrics, null,
                       Environment.ProcessId, TimeSpan.FromSeconds(1)) { ManualTicks = true, KeepAllProcesses = true })
            {
                live.RecordWritten += liveRecording.Add;
                // This machine's running Claude sessions, as the app's session scan would tag them.
                live.SetSessions(LiveSessionTags());
                live.Start();
                for (int i = 0; i < 3; i++)
                {
                    live.SampleOnce();
                    Thread.Sleep(1000);
                }
                live.SampleOnce();
            }
            var liveSensors = PlatformServices.SensorReader.Read(includeDisks: false, includeGpuDetail: true);
            // Inside this machine's WSL VM and Docker, read twice a couple of seconds apart for the containers' CPU.
            var vmWatch = System.Diagnostics.Stopwatch.StartNew();
            var vmFirst = LinuxVmSnapshot.Parse(PlatformServices.LinuxVmReader.Read(wslVm: true));
            long vmFirstMs = vmWatch.ElapsedMilliseconds;
            Thread.Sleep(2000);
            vmWatch.Restart();
            var vmRaw = PlatformServices.LinuxVmReader.Read(wslVm: true);
            long vmSecondMs = vmWatch.ElapsedMilliseconds;
            var liveVm = LinuxVmSnapshot.Parse(vmRaw).WithCpuFrom(vmFirst, Environment.ProcessorCount);
            var liveSummary = LiveSummary.Build(ResourceAnalysis.Build(liveRecording), liveSensors, liveVm);
            var liveView = new LiveSummaryView { Width = 820 };
            liveView.SetSummary(liveSummary);
            // Real program icons, resolved up front (the window's worker would fill them in over a moment).
            var iconCache = new Services.ProcessIconCache(PlatformServices.ProcessTable, PlatformServices.AppIconProvider);
            var iconWatch = System.Diagnostics.Stopwatch.StartNew();
            var allLive = liveSummary is null ? [] : liveSummary.Groups.Concat(liveSummary.MoreGroups).ToList();
            var iconProcs = allLive.SelectMany(g => g.Procs.Take(3)).Concat(allLive.Take(2).SelectMany(g => g.Procs.Take(14))).Distinct().ToList();
            iconCache.Prime(iconProcs.Select(p => p.Proc));
            int withPath = iconProcs.Count(p => PlatformServices.ProcessTable.ReadImagePath(p.Proc.Pid) is not null);
            File.WriteAllLines(Path.Combine(outDir, "resource_summary_icons.txt"),
            [
                $"primed {iconProcs.Count} processes in {iconWatch.ElapsedMilliseconds} ms; image path for {withPath}",
                .. iconProcs.Take(25).Select(p => $"  {p.Proc.Pid,6} {p.Proc.Name,-28} {PlatformServices.ProcessTable.ReadImagePath(p.Proc.Pid) ?? "(none)"}"),
            ]);
            liveView.Icons = iconCache;
            liveView.PerchSessionPids = LiveSessionTags().Select(t => t.Pid).Take(1).ToHashSet();   // pretend the first is Perch-run
            // The list searched for "claude" (the box itself shows in the window probe; a posed TextBox raises its
            // TextChanged late, so the filter is set directly here).
            var searchView = new LiveSummaryView { Width = 820, Icons = iconCache, Filter = "claude" };
            searchView.SetSummary(liveSummary);
            RenderControl(searchView, Path.Combine(outDir, "resource_summary_search_1x.png"), 96);
            if (liveSummary?.Groups.FirstOrDefault(g => g.Vm is not null) is { } vmGroup)
            {
                var vmView = new LiveSummaryView { Width = 820 };
                vmView.SetSummary(liveSummary);
                vmView.Expand(vmGroup.Group.Key);
                RenderControl(vmView, Path.Combine(outDir, "resource_summary_live_vm_1x.png"), 96);
            }
            File.WriteAllLines(Path.Combine(outDir, "resource_summary_live_vm.txt"),
            [
                $"read ms: first {vmFirstMs}, second {vmSecondMs}",
                $"distros running: {string.Join(", ", vmRaw.RunningDistros)}; meminfo via {vmRaw.Distro ?? "-"}; docker info {(vmRaw.DockerInfo is null ? "no" : "yes")}; stats {vmRaw.DockerStats.Count}; wslconfig {(vmRaw.WslConfig is null ? "none" : "present")}",
                $"mem: {liveVm.Mem}",
                $"docker running {liveVm.DockerRunning}, in WSL {liveVm.DockerInWsl}, autoMemoryReclaim {liveVm.AutoMemoryReclaim ?? "(unset)"}",
                .. liveVm.Containers.Select(c => $"  {c.Name,-50} {c.Image,-32} mem {ResourceFormat.Bytes(c.Memory),8} cache {ResourceFormat.Bytes(c.Cache),8} cpu {(c.Cpu is { } p ? p.ToString("0.00") + "%" : "-")}"),
                .. (liveSummary?.Groups.Where(g => g.Vm is not null) ?? []).SelectMany(g => new[]
                {
                    $"group {g.Group.Label}: {g.Vm!.VmProcess} {ResourceFormat.Bytes(g.Vm.VmBytes)}",
                    "bands: " + string.Join(" | ", g.Vm.Bands.Select(b => $"{b.Label} {ResourceFormat.Bytes(b.Bytes)}")),
                    $"advice: {g.Vm.Advice ?? "-"}",
                }),
                $"verdict: {liveSummary?.Verdict.Headline} | {liveSummary?.Verdict.Detail}",
            ]);
            // The biggest group (flat, heaviest first) and the first small one with a tree, if any.
            if (liveSummary?.Groups.FirstOrDefault() is { } firstGroup) liveView.Expand(firstGroup.Group.Key);
            // A big group opened past "+N more", then closed again by "Show fewer" is the same as the first render.
            if (liveSummary?.Groups.FirstOrDefault(g => g.Procs.Count > 12) is { } bigGroup)
            {
                var allView = new LiveSummaryView { Width = 820 };
                allView.SetSummary(liveSummary);
                allView.ExpandAll(bigGroup.Group.Key);
                RenderControl(allView, Path.Combine(outDir, "resource_summary_live_all_1x.png"), 96);
            }
            if (liveSummary?.Groups.FirstOrDefault(g => g.Procs.Count is > 1 and <= 12 && g.Procs.Any(p => p.Depth > 0)) is { } treeGroup)
                liveView.Expand(treeGroup.Group.Key);
            RenderControl(liveView, Path.Combine(outDir, "resource_summary_live_1x.png"), 96);
            if (liveSummary is { } ls)
                File.WriteAllLines(Path.Combine(outDir, "resource_summary_live.txt"),
                [
                    $"{ls.Verdict.Headline} | {ls.Verdict.Detail}",
                    $"cpu {ls.Cpu:0.0}%  ram {ResourceFormat.Bytes(ls.RamUsed)} / {ResourceFormat.Bytes(ls.RamTotal)}  commit {ResourceFormat.Bytes(ls.CommitUsed)} / {ResourceFormat.Bytes(ls.CommitLimit)}  processes {ls.ProcessCount}",
                    "memory bar: " + string.Join(" | ", ls.Memory.Select(m => $"{m.Label} {ResourceFormat.Bytes(m.Bytes)}")),
                    $"layout: {ls.Layout}",
                    "adapters: " + string.Join(" | ", liveSensors.Adapters.Select(a =>
                        $"{a.Name} {a.Luid} dedicated {ResourceFormat.Bytes(a.DedicatedUsedBytes)}/{ResourceFormat.Bytes(a.DedicatedBytes)} shared {ResourceFormat.Bytes(a.SharedUsedBytes)}/{ResourceFormat.Bytes(a.SharedBytes)} util {a.UtilizationPercent}")),
                    "top GPU processes: " + string.Join(", ", liveSensors.GpuProcesses.OrderByDescending(kv => kv.Value.CommittedBytes).Take(6)
                        .Select(kv => $"{kv.Key} {ResourceFormat.Bytes(kv.Value.CommittedBytes)} {kv.Value.UtilizationPercent:0.0}%")),
                    .. ls.Groups.Select(g => $"  {g.Group.Label,-40} cpu {g.Cpu,6:0.0}%  mem {ResourceFormat.Bytes(g.Memory),8}  procs {g.Procs.Count}  gpu {ResourceFormat.Bytes(g.GpuMemory)} {g.GpuPercent:0.0}%"),
                ]);

            var sensorSettings = new AppSettings();
            sensorSettings.SensorLabels[@"tz:\_TZ.TS1P"] = "Big cores";
            sensorSettings.HiddenSensors.Add(@"tz:\_TZ.TGPU");
            sensorSettings.TemperatureChipSensor = "disk:0";
            var panel = new SensorsPanel(sensorSettings) { Width = 340 };
            panel.SetMachine(72, 0.8);   // gusty and humid, for the weather line
            for (int i = 0; i < 12; i++) panel.Update(sampleSensors with { Temperatures = SampleData.Sensors(socC: 74 + 6 * Math.Sin(i / 2.0)).Temperatures });
            RenderControl(new Border { Background = Palette.SurfaceSunkenBrush, Child = panel, Width = 340 },
                Path.Combine(outDir, "resource_sensors_1x.png"), 96);
        }

        // The process table's native reads, against this process only: proves the interop layouts on this head.
        var table = PlatformServices.ProcessTable;
        var self = table.Read(Environment.ProcessId);
        var (commitUsed, commitLimit) = table.ReadCommit();
        var snap = table.Snapshot();
        var (ramUsed, ramTotal) = PlatformServices.SystemMetrics.ReadMemory();
        var kmem = table.ReadKernelMemory();
        long snapPrivate = snap.Sum(s => s.Counters?.PrivateWorkingSet ?? 0);
        long kernelSum = kmem is { } km ? km.PagedPoolResident + km.NonPagedPool + km.SystemCacheResident + km.DriverResident + km.ModifiedList : 0;
        File.WriteAllLines(Path.Combine(outDir, "resource_selfcheck.txt"),
        [
            $"processes enumerated: {table.Enumerate().Count}",
            $"self entry: {table.Enumerate().FirstOrDefault(e => e.Pid == Environment.ProcessId)}",
            $"self counters (handle): {self}",
            $"self counters (snapshot): {snap.FirstOrDefault(s => s.Entry.Pid == Environment.ProcessId)}",
            $"self command line: {CommandLineRedactor.Redact(table.ReadCommandLine(Environment.ProcessId) ?? "(null)")}",
            $"commit: {ResourceFormat.Bytes(commitUsed)} of {ResourceFormat.Bytes(commitLimit)}",
            $"snapshot: {snap.Count} processes, {snap.Count(s => s.Counters is not null)} with counters, private WS sum {ResourceFormat.Bytes(snapPrivate)}",
            $"snapshot top: {string.Join(", ", snap.OrderByDescending(s => s.Counters?.WorkingSet ?? 0).Take(6).Select(s => $"{s.Entry.Name} ws={ResourceFormat.Bytes(s.Counters?.WorkingSet ?? 0)} pws={ResourceFormat.Bytes(s.Counters?.PrivateWorkingSet ?? 0)}"))}",
            $"kernel: {kmem}",
            $"processor: {table.ReadProcessorTimes()}",
            $"ram used {ResourceFormat.Bytes(ramUsed)} of {ResourceFormat.Bytes(ramTotal)}; processes {ResourceFormat.Bytes(snapPrivate)} + kernel {ResourceFormat.Bytes(kernelSum)} = residual {ResourceFormat.Bytes(ramUsed - snapPrivate - kernelSum)}",
            ServicesLine(table, snap),
        ]);

        // Change Review diff (git-review M1): a synthetic multi-file diff so the added/removed/context
        // colours, the file bars, and the monospace alignment can be eyeballed without a repo — in both
        // the unified and side-by-side split layouts.
        var diffUnified = new Views.DiffView { Width = 760 };
        diffUnified.SetDiff(SampleDiff(), null);
        RenderControl(diffUnified, Path.Combine(outDir, "change_review_unified_1x.png"), 96);
        RenderControl(diffUnified, Path.Combine(outDir, "change_review_unified_1.5x.png"), 144);

        var diffSplit = new Views.DiffView { Width = 760 };
        diffSplit.SetDiff(SampleDiff(), null);
        diffSplit.SetSplit(true);
        RenderControl(diffSplit, Path.Combine(outDir, "change_review_split_1x.png"), 96);
        RenderControl(diffSplit, Path.Combine(outDir, "change_review_split_1.5x.png"), 144);

        // Find state: every "the" match highlighted (yellow) with the current one prominent (orange).
        var diffFind = new Views.DiffView { Width = 760 };
        diffFind.SetDiff(SampleDiff(), null);
        diffFind.SetSearch("the");
        RenderControl(diffFind, Path.Combine(outDir, "change_review_find_1x.png"), 96);
        RenderControl(diffFind, Path.Combine(outDir, "change_review_find_1.5x.png"), 144);

        // Staging surfaces. Unified/Split modes (SetPerHunk false) put a whole-file "Stage file"/"Discard
        // file" button set on each file header; Hunk mode (SetPerHunk true) puts stage/discard buttons on
        // each hunk header instead. A stageable ("Unstaged") section drives which buttons show.
        var diffFileStage = new Views.DiffView { Width = 760 };
        diffFileStage.SetSections([new Views.DiffSection("Unstaged", SampleDiff(), Views.HunkStageAction.Stage)], null);
        RenderControl(diffFileStage, Path.Combine(outDir, "change_review_stage_file_1x.png"), 96);
        RenderControl(diffFileStage, Path.Combine(outDir, "change_review_stage_file_1.5x.png"), 144);

        var diffHunkStage = new Views.DiffView { Width = 760 };
        diffHunkStage.SetPerHunk(true);
        diffHunkStage.SetSplit(true);
        diffHunkStage.SetSections([new Views.DiffSection("Unstaged", SampleDiff(), Views.HunkStageAction.Stage)], null);
        RenderControl(diffHunkStage, Path.Combine(outDir, "change_review_stage_hunk_1x.png"), 96);
        RenderControl(diffHunkStage, Path.Combine(outDir, "change_review_stage_hunk_1.5x.png"), 144);

        // Plain content view (the floating bar's "Previous"/"Current"): a whole file as an all-context,
        // single-column numbered listing — no deltas, no bands, no staging buttons.
        string[] plainLines = ["using System;", "", "namespace Perch;", "", "class Sample", "{", "    public int N = 42;", "}"];
        var plainHunk = new GitDiffHunk($"@@ -1,{plainLines.Length} +1,{plainLines.Length} @@",
            [.. plainLines.Select(l => new GitDiffLine(GitDiffLineKind.Context, l))]);
        var plainFile = new GitDiffFile("src/Sample.cs", "src/Sample.cs", false, [plainHunk]);
        var diffPlain = new Views.DiffView { Width = 760 };
        diffPlain.SetSections([new Views.DiffSection(null, new GitDiff([plainFile]))], null, plain: true);
        RenderControl(diffPlain, Path.Combine(outDir, "change_review_plain_1x.png"), 96);
        RenderControl(diffPlain, Path.Combine(outDir, "change_review_plain_1.5x.png"), 144);

        // Git tree window: the three panes — the commit-graph nodes (WIP knot + lane rail + HEAD tag + the
        // terminal base node), the files the selected node touched, and the diff — composed as a static
        // surface (the live window's async loads + ListBox virtualisation don't realise in a one-shot bitmap).
        // Rendered in both the window's own dark and light modes (the per-window light toggle).
        RenderControl(BuildTreeSurface(light: false), Path.Combine(outDir, "git_tree_1x.png"), 96);
        RenderControl(BuildTreeSurface(light: false), Path.Combine(outDir, "git_tree_1.5x.png"), 144);
        RenderControl(BuildTreeSurface(light: true), Path.Combine(outDir, "git_tree_light_1x.png"), 96);

        // The git graph canvas: lanes, merges, ref pills, worktree rings and two dirty worktrees' WIP rows with their
        // dashed tethers, selected on a commit, in both of the Tree window's polarities.
        RenderControl(BuildGraphCanvas(light: false), Path.Combine(outDir, "git_graph_1x.png"), 96);
        RenderControl(BuildGraphCanvas(light: false), Path.Combine(outDir, "git_graph_1.5x.png"), 144);
        RenderControl(BuildGraphCanvas(light: true), Path.Combine(outDir, "git_graph_light_1x.png"), 96);
        // The same with the three-ref row's pills stacked open over the other columns, as a hover does.
        RenderControl(BuildGraphCanvas(light: false, stack: true), Path.Combine(outDir, "git_graph_stack_1x.png"), 96);
        RenderControl(BuildGraphCanvas(light: true, stack: true), Path.Combine(outDir, "git_graph_stack_light_1x.png"), 96);

        // The real Tree window on the repo the render runs in (when it runs in one): the whole load path (graph,
        // rail, files, diff) with its background work let finish. Live data, so it changes run to run.
        if (GitCheckoutScanner.FindRoot(Environment.CurrentDirectory) is { } liveRepo)
        {
            // Author pictures without gh or the network: no lookups, and every noreply author (Dependabot) gets a drawn
            // stand-in, so the picture path paints as well as the initials.
            var fakeAvatar = FakeAvatarPng();
            Views.AvatarImages.FetcherOverride = () => new Perch.Data.GitGraph.AvatarFetcher(
                Path.Combine(outDir, "_avatar-cache"), graphql: _ => null, download: _ => fakeAvatar);
            var tw = new Windows.GitTreeWindow(new AppSettings()) { Width = 1700, Height = 860 };
            tw.Show();
            tw.Retarget(liveRepo, Path.GetFileName(liveRepo), null, isActive: false);
            for (var until = DateTime.UtcNow.AddSeconds(6); DateTime.UtcNow < until; Thread.Sleep(50))
                Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (tw.CaptureRenderedFrame() is { } liveFrame)
            {
                using var fs = File.Create(Path.Combine(outDir, "git_tree_live_1x.png"));
                liveFrame.Save(fs);
            }
            Console.WriteLine($"git graph avatars: {tw.PreviewAvatars}");

            // The selected node's first file, opened over the graph as a file click would.
            tw.PreviewDiff(open: true);
            for (var until = DateTime.UtcNow.AddSeconds(2); DateTime.UtcNow < until; Thread.Sleep(50))
                Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (tw.CaptureRenderedFrame() is { } diffFrame)
            {
                using var fs = File.Create(Path.Combine(outDir, "git_tree_diff_open_1x.png"));
                diffFrame.Save(fs);
            }
            tw.PreviewDiff(open: false);

            // The commit search with matches washed, then the busy cover with the files pane collapsed.
            void Snap(string name)
            {
                for (var until = DateTime.UtcNow.AddSeconds(1); DateTime.UtcNow < until; Thread.Sleep(50))
                    Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                if (tw.CaptureRenderedFrame() is { } f) { using var fs = File.Create(Path.Combine(outDir, name)); f.Save(fs); }
            }
            tw.PreviewFind("git graph");
            Snap("git_tree_find_1x.png");
            tw.PreviewFind(null);
            tw.PreviewBusyCollapsed(true);
            Snap("git_tree_busy_collapsed_1x.png");
            tw.PreviewBusyCollapsed(false);

            // A remote branch hidden: dimmed in the rail with its eye struck through, gone from the graph.
            tw.PreviewHideFirstRemote();
            for (var until = DateTime.UtcNow.AddSeconds(4); DateTime.UtcNow < until; Thread.Sleep(50))
                Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (tw.CaptureRenderedFrame() is { } hiddenFrame)
            {
                using var fs = File.Create(Path.Combine(outDir, "git_tree_hidden_branch_1x.png"));
                hiddenFrame.Save(fs);
            }

            // Clicks with synthetic pointer input: empty space under a file list opens nothing; the Files heading collapses
            // the pane and a click on the strip brings it back.
            void Click(Point p)
            {
                tw.MouseMove(p);
                tw.MouseDown(p, global::Avalonia.Input.MouseButton.Left);
                tw.MouseUp(p, global::Avalonia.Input.MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }
            if (tw.PreviewBlankListSpot() is { } blank)
            {
                Click(blank);
                Console.WriteLine($"git graph files: after a click below the rows, diff open = {tw.PreviewDiffOpen}, shown = {tw.PreviewShownFile}");
                tw.PreviewDiff(open: false);
            }
            else Console.WriteLine("git graph files: no blank space under a file list to click");
            if (tw.PreviewFilesHeading() is { } heading)
            {
                Click(heading);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                bool collapsed = tw.PreviewFilesCollapsed;
                if (tw.PreviewFilesStrip() is { } strip) Click(strip);
                Console.WriteLine($"git graph files: heading click collapsed = {collapsed}, strip click expanded = {!tw.PreviewFilesCollapsed}");
            }

            // Both "⋯" menus as text, then the rail's edge dragged 120 px right (framed) and back.
            Console.WriteLine("git graph Local ⋯ menu:\n  " + tw.PreviewVisibilityMenu(Perch.Data.GitGraph.GraphRefKind.LocalBranch).Replace("\n", "\n  "));
            Console.WriteLine("git graph Remotes ⋯ menu:\n  " + tw.PreviewVisibilityMenu(Perch.Data.GitGraph.GraphRefKind.RemoteBranch).Replace("\n", "\n  "));
            if (tw.PreviewRailEdge() is { } edge)
            {
                void DragEdge(Point a, double dx)
                {
                    tw.MouseMove(a);
                    tw.MouseDown(a, global::Avalonia.Input.MouseButton.Left);
                    for (int i = 1; i <= 6; i++)
                        tw.MouseMove(new Point(a.X + dx * i / 6, a.Y), global::Avalonia.Input.RawInputModifiers.LeftMouseButton);
                    tw.MouseUp(new Point(a.X + dx, a.Y), global::Avalonia.Input.MouseButton.Left);
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Dispatcher.UIThread.RunJobs();
                }
                var before = tw.PreviewRailWidth;
                DragEdge(edge, 120);
                var after = tw.PreviewRailWidth;
                if (tw.CaptureRenderedFrame() is { } wideRail) { using var fs = File.Create(Path.Combine(outDir, "git_tree_rail_wide_1x.png")); wideRail.Save(fs); }
                if (tw.PreviewRailEdge() is { } back) DragEdge(back, -120);
                Console.WriteLine($"git graph rail: edge drag {before:0} → {after:0} px, back to {tw.PreviewRailWidth:0}");
            }
            else Console.WriteLine("git graph rail: no edge to drag");

            // A confirmation (Drop stash) in the window's own modal, centred, rather than its own window. Taken before the
            // drag probes below, whose menus stay open over everything after.
            tw.PreviewConfirm();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (tw.CaptureRenderedFrame() is { } confirmFrame)
            {
                using var fs = File.Create(Path.Combine(outDir, "git_tree_confirm_1x.png"));
                confirmFrame.Save(fs);
            }
            tw.PreviewCloseNameDialog();

            // A real drag through synthetic pointer input: press a branch pill, carry it over another, then over the
            // rail's New worktree zone, release (the drop menu opens). Nothing in the menu is clicked, so no git operation
            // runs on the repo.
            tw.PreviewShowPills();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            // Hover probes first: the drag below ends with its drop menu open, and an open menu takes the pointer.
            if (tw.PreviewPill(0) is { } pill)
            {
                tw.MouseMove(pill);
                Dispatcher.UIThread.RunJobs();
                Console.WriteLine($"git graph cursors (pointer on a pill): {tw.PreviewCursors()}");
            }
            if (tw.PreviewNode() is { } node)
            {
                tw.MouseMove(node);
                Dispatcher.UIThread.RunJobs();
                Console.WriteLine($"git graph node tooltip: {tw.PreviewGraphTip?.Replace('\n', '|') ?? "(none)"}");
            }
            if (tw.PreviewPill(0) is not { } from || tw.PreviewPill(1) is not { } to)
                Console.WriteLine("git graph drag: skipped, fewer than two other branch pills on screen");
            else
            {
                void Settle() { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
                void Frame(string name)
                {
                    Settle();
                    if (tw.CaptureRenderedFrame() is { } f) { using var fs = File.Create(Path.Combine(outDir, name)); f.Save(fs); }
                }
                const global::Avalonia.Input.RawInputModifiers held = global::Avalonia.Input.RawInputModifiers.LeftMouseButton;
                tw.MouseMove(from);
                tw.MouseDown(from, global::Avalonia.Input.MouseButton.Left);
                for (int i = 1; i <= 8; i++)
                {
                    tw.MouseMove(new Point(from.X + (to.X - from.X) * i / 8, from.Y + (to.Y - from.Y) * i / 8), held);
                    Settle();
                }
                Console.WriteLine($"git graph drag: dragging={tw.PreviewDragging}, hint over a pill: {tw.PreviewGhostHint}");
                Frame("git_tree_drag_pill_1x.png");
                if (tw.PreviewNewWorktreeZone() is { } zone)
                {
                    tw.MouseMove(zone, held);
                    Console.WriteLine($"git graph drag: hint over New worktree: {tw.PreviewGhostHint}");
                    Frame("git_tree_drag_newworktree_1x.png");
                    tw.MouseUp(zone, global::Avalonia.Input.MouseButton.Left);
                    Frame("git_tree_drop_menu_1x.png");
                    // Over the commit rows, clear of the first menu, so the second opens beside it.
                    tw.MouseMove(new Point(tw.Bounds.Width * 0.45, tw.Bounds.Height * 0.45));
                    tw.PreviewLongDropMenu();
                    Frame("git_tree_drop_menu_long_1x.png");
                }
                else
                {
                    tw.MouseUp(to, global::Avalonia.Input.MouseButton.Left);
                }
                Settle();
            }
            tw.PreviewCheckoutChrome();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (tw.CaptureRenderedFrame() is { } chromeFrame)
            {
                using var fs = File.Create(Path.Combine(outDir, "git_tree_checkout_1x.png"));
                chromeFrame.Save(fs);
            }
            // The new-branch dialog with a taken name typed, so its live check shows.
            tw.PreviewBranchDialog("main");
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (tw.CaptureRenderedFrame() is { } dialogFrame)
            {
                using var fs = File.Create(Path.Combine(outDir, "git_tree_branch_dialog_1x.png"));
                dialogFrame.Save(fs);
            }
            tw.PreviewCloseNameDialog();
            // The rail with Worktrees and Local collapsed to their headers.
            tw.PreviewRailOpen(false);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (tw.CaptureRenderedFrame() is { } railFrame)
            {
                using var fs = File.Create(Path.Combine(outDir, "git_tree_rail_collapsed_1x.png"));
                railFrame.Save(fs);
            }
            tw.PreviewRailOpen(true);
            // The newest stash with a row, scrolled to: it sits among the commits of when it was made.
            Console.WriteLine($"git graph stashes: {tw.PreviewJumpToStash()}");
            for (var until = DateTime.UtcNow.AddSeconds(1); DateTime.UtcNow < until; Thread.Sleep(50))
                Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (tw.CaptureRenderedFrame() is { } stashFrame)
            {
                using var fs = File.Create(Path.Combine(outDir, "git_tree_stash_row_1x.png"));
                stashFrame.Save(fs);
            }

            // The rail's Local rows (lead marks, ahead/behind column) over the tags grouped by name, one group open; the
            // Tags ⋯ menu as text; Pull spinning with the rest of the toolbar off; a commit's right-click menu.
            void Frame11(string name)
            {
                for (var until = DateTime.UtcNow.AddSeconds(0.6); DateTime.UtcNow < until; Thread.Sleep(50))
                    Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                if (tw.CaptureRenderedFrame() is { } f) { using var fs = File.Create(Path.Combine(outDir, name)); f.Save(fs); }
            }
            // Remotes under the filter box: filtered to "site" (its ⋯ menu then offers to hide the matches), then
            // unfiltered with origin folded to its header.
            tw.PreviewRailOpen(false);
            tw.PreviewRemoteFilter("site");
            Frame11("git_tree_rail_remote_filter_1x.png");
            Console.WriteLine("git graph Remotes ⋯ menu, filtered:\n  " + tw.PreviewVisibilityMenu(Perch.Data.GitGraph.GraphRefKind.RemoteBranch).Replace("\n", "\n  "));
            tw.PreviewRemoteFilter("");
            tw.PreviewFoldRemote("origin", true);
            Frame11("git_tree_rail_remote_folded_1x.png");
            tw.PreviewFoldRemote("origin", false);
            tw.PreviewRailOpen(true);
            // Every row's first pill at the column's left edge with "+N" beside it, then one row's refs stacked open
            // in full over the other columns, as a hover does.
            Frame11("git_tree_pills_left_1x.png");
            // The newest commit selected: author, times, co-authors and the whole message above its files.
            Console.WriteLine($"git graph commit details: {tw.PreviewSelectCommit()}");
            Frame11("git_tree_commit_details_1x.png");
            Console.WriteLine($"git graph pill stack: {tw.PreviewOpenStack()}");
            Frame11("git_tree_pills_stack_1x.png");
            Console.WriteLine("git graph Tags ⋯ menu:\n  " + tw.PreviewVisibilityMenu(Perch.Data.GitGraph.GraphRefKind.Tag).Replace("\n", "\n  "));
            tw.PreviewTags();
            tw.PreviewSpinner(true);
            Frame11("git_tree_rail_tags_busy_1x.png");
            tw.PreviewSpinner(false);
            tw.PreviewCommitMenu();
            Frame11("git_tree_commit_menu_1x.png");
            // Three files picked in Changes: the header reads "Stage (3)", the rows lose their +, and the shared menu opens.
            tw.PreviewSelectWip();
            Frame11("git_tree_wip_selected_1x.png");
            tw.PreviewFilesAsTree(true);
            Frame11("git_tree_wip_tree_1x.png");
            tw.PreviewCollapseFolder();
            Frame11("git_tree_wip_tree_collapsed_1x.png");
            tw.PreviewFilesAsTree(false);
            Console.WriteLine($"git graph multi-pick: {tw.PreviewPickFiles(3)}");
            Frame11("git_tree_files_multi_1x.png");
            tw.Close();
        }

        // Markdown viewer window: the file tree (session produced/referenced groups + the project folder
        // tree) beside the rendered preview. Unlike the owner-drawn surfaces this uses templated controls
        // (TreeView/ScrollViewer/SelectableTextBlock) that only realise inside a shown window, so it's
        // captured via CaptureRenderedFrame rather than a detached one-shot bitmap.
        RenderMarkdownWindow(outDir);

        // Mermaid diagrams in the Markdown preview: flowcharts (TD with a decision, a loop and a subgraph; LR with
        // nested subgraphs, an edge to a subgraph and every link style), a sequence diagram (actor, autonumber,
        // activations, loop/alt blocks, notes, a self-message) and an unsupported type falling back to its source.
        RenderMermaid(outDir);

        // History viewer's readable transcript view (session-control M1): markdown-rendered prose,
        // dimmed thinking, and tool expanders (one collapsed, one expanded with a stitched result).
        RenderHistoryReadable(outDir);

        // The Roost pane's compact thread density (docs/roost-plan.md CP5): a tighter, full-width column at the
        // pane's layout scale, every tool card (even an edit's diff) collapsed, in dark and light.
        RenderRoostThreadCompact(outDir);

        // The Roost window (docs/roost-tabs-plan.md): rail + tab strip + the active tab's regions over the sample
        // roster — every status, Perch and terminal/IDE origins, tab lights, empty regions and the Focus tab.
        RenderRoost(outDir);

        // The rich Perch-controlled session window (docs/session-ui-plan.md): composed turns — user bubble,
        // Claude prose under the bird mark, collapsed thinking, tool cards, a pending permission card — in
        // the window's own warm dark and light palettes, plus the launcher with its recents list.
        RenderSessionWindow(outDir);

        // The project-wide Markdown quick-open palette (VS Code-style fuzzy search), populated with a query so
        // the ranked results and their highlighted matches show.
        RenderMarkdownProjectSearch(outDir);

        // Dedicated Achievements window (the "trophy cabinet"): the roomy grid variant with per-badge
        // criteria lines, fed the same all-time sample so earned + locked tiles both show.
        var cabinet = new Views.AchievementsDashboard { Width = 840 };
        cabinet.SetBadges(AchievementCatalog.Evaluate(allReport, allRange, includeCost: true),
            "your lifetime trophies · since Jan 2026");
        RenderControl(cabinet, Path.Combine(outDir, "achievements_1x.png"), 96);
        RenderControl(cabinet, Path.Combine(outDir, "achievements_1.5x.png"), 144);

        // Achievement unlock reveal, single card: the vignette + coin-flip card (frozen at its settled,
        // face-up frame) under the "Achievement Unlocked!" heading with the OK / Don't-show-again buttons.
        var reveal = Windows.AchievementCardWindow.BuildStaticSurface(
            [new AchievementUnlock("Token Titan", "🏆", "Tokens · Lvl 5", "1B input tokens", AchievementTier.Gold)], 900, 680);
        RenderControl(reveal, Path.Combine(outDir, "achievement_reveal_1x.png"), 96);
        RenderControl(reveal, Path.Combine(outDir, "achievement_reveal_1.5x.png"), 144);

        // Achievement unlock reveal, batch: four unlocks → three cards side by side plus a "+1 more" card.
        var revealBatch = Windows.AchievementCardWindow.BuildStaticSurface(
        [
            new AchievementUnlock("Token Titan", "🏆", "Tokens · Lvl 5", "1B input tokens", AchievementTier.Gold),
            new AchievementUnlock("Tool Master", "🛠", "Tools · Lvl 4", "100,000 tool calls", AchievementTier.Gold),
            new AchievementUnlock("Night Owl", "🦉", "Sessions · Lvl 3", "100 sessions", AchievementTier.Silver),
            new AchievementUnlock("Streak Keeper", "🔥", "Streak · Lvl 2", "7-day streak", AchievementTier.Bronze),
        ], 1280, 680);
        RenderControl(revealBatch, Path.Combine(outDir, "achievement_reveal_batch_1x.png"), 96);
        RenderControl(revealBatch, Path.Combine(outDir, "achievement_reveal_batch_1.5x.png"), 144);

        // The secret Space Invaders clone: the title frame (full swarm + prompt) and a posed in-play frame
        // (a shot rising, bombs falling, a few invaders cleared). Timers don't tick headless, so both frames
        // are static poses.
        RenderControl(new Windows.InvadersField(), Path.Combine(outDir, "invaders_title_1x.png"), 96);
        var invadersPlay = new Windows.InvadersField();
        invadersPlay.SnapshotPlaying();
        RenderControl(invadersPlay, Path.Combine(outDir, "invaders_play_1x.png"), 96);

        // The arcade chooser that now fronts both toys, plus the second toy: Perch Crossing (a bird-themed
        // Frogger) — its title frame (full board) and a posed in-play frame (bird riding a river log, two
        // perches already filled). Timers don't tick headless, so both game frames are static poses.
        RenderControl(new Windows.ArcadeMenu(), Path.Combine(outDir, "arcade_menu_1x.png"), 96);
        RenderControl(new Windows.FroggerField(), Path.Combine(outDir, "crossing_title_1x.png"), 96);
        var crossingPlay = new Windows.FroggerField();
        crossingPlay.SnapshotPlaying();
        RenderControl(crossingPlay, Path.Combine(outDir, "crossing_play_1x.png"), 96);

        // The third toy: the daily Perch Wordle — a posed mid-play board (two scored guesses + a half-typed
        // row) so the grid, keyboard colouring and message line all appear. Fed a throwaway settings object.
        var wordle = new Windows.WordleBoard(new Perch.Data.AppSettings());
        wordle.SnapshotPlaying();
        RenderControl(wordle, Path.Combine(outDir, "wordle_play_1x.png"), 96);

        // The fourth toy: Perch Connect 4 — a posed mid-game board (a few discs down, a column hovered so the
        // drop-preview ghost + column wash show) in its default vs-Computer mode. Timers don't tick headless,
        // so this is a static pose with no disc in flight.
        var connect4 = new Windows.Connect4Board();
        connect4.SnapshotPlaying();
        RenderControl(connect4, Path.Combine(outDir, "connect4_play_1x.png"), 96);

        // Connect 4 online mode: the "play a friend" board — a posed mid-game between two accounts (seeded via
        // the in-memory FakeSocialClient), from the local player's point of view, so the "vs @handle" header,
        // the Resign pill, the turn line and the drop preview all render. It's the caller's turn here.
        var fakeSocial = new Perch.Social.FakeSocialClient();
        var meP = fakeSocial.SignInAs("you");
        var oppP = fakeSocial.SeedUser("rival");
        fakeSocial.SimulateAccept(oppP.Id);
        var gsummary = fakeSocial.CreateGameAsync(oppP.Id).GetAwaiter().GetResult();
        fakeSocial.DropAsync(gsummary.Id, 3).GetAwaiter().GetResult();   // you (red)
        fakeSocial.SimulateOpponentDrop(gsummary.Id, 3);                 // rival (yellow)
        fakeSocial.DropAsync(gsummary.Id, 4).GetAwaiter().GetResult();   // you
        fakeSocial.SimulateOpponentDrop(gsummary.Id, 2);                 // rival → back to your turn
        var gstate = fakeSocial.GetGameAsync(gsummary.Id).GetAwaiter().GetResult();
        var connect4Online = new Windows.Connect4Board();
        connect4Online.SnapshotOnline(gstate, meP.Id);
        RenderControl(connect4Online, Path.Combine(outDir, "connect4_online_1x.png"), 96);

        // Connect 4 compose: challenging a friend — you've dropped the opening disc and the invite is out, so the
        // "Challenge @rival", the settled first disc, the "waiting to accept" line and the Cancel pill all render.
        var connect4Compose = new Windows.Connect4Board();
        connect4Compose.SnapshotCompose(oppP, meP.Id);
        RenderControl(connect4Compose, Path.Combine(outDir, "connect4_compose_1x.png"), 96);

        // Connect 4 online, waiting on the opponent: one more of your moves so it's the rival's turn — this is
        // when the "Nudge" pill (top-left) appears alongside the "Waiting for @rival" line.
        fakeSocial.DropAsync(gsummary.Id, 5).GetAwaiter().GetResult();   // you → now it's the rival's turn
        var waitState = fakeSocial.GetGameAsync(gsummary.Id).GetAwaiter().GetResult();
        var connect4Waiting = new Windows.Connect4Board();
        connect4Waiting.SnapshotOnline(waitState, meP.Id);
        RenderControl(connect4Waiting, Path.Combine(outDir, "connect4_online_waiting_1x.png"), 96);

        // The "your turn" nudge bubble (what your opponent's nudge floats beside your board / the overlay).
        RenderControl(Windows.NudgeBubbleWindow.CreateForRender(tailRight: false, "@rival nudged you — your turn!"),
            Path.Combine(outDir, "connect4_nudge_1x.png"), 96);

        // Connect 4 online, finished: you win a fresh game (vertical four in column 0), so the end verdict and
        // the "Rematch" pill (which replaces "Resign" once the game is over) render.
        var wonSummary = fakeSocial.CreateGameAsync(oppP.Id).GetAwaiter().GetResult();
        for (int i = 0; i < 3; i++)
        {
            fakeSocial.DropAsync(wonSummary.Id, 0).GetAwaiter().GetResult();   // you (red)
            fakeSocial.SimulateOpponentDrop(wonSummary.Id, 1);                 // rival parks in column 1
        }
        fakeSocial.DropAsync(wonSummary.Id, 0).GetAwaiter().GetResult();       // fourth red → you win
        var wonState = fakeSocial.GetGameAsync(wonSummary.Id).GetAwaiter().GetResult();
        var connect4Over = new Windows.Connect4Board();
        connect4Over.SnapshotOnline(wonState, meP.Id);
        RenderControl(connect4Over, Path.Combine(outDir, "connect4_online_over_1x.png"), 96);

        // The sixth toy: Draw with Perch. Compose screens first (no server needed) — the word picker and the
        // drawing canvas with a doodle in progress + the tool palette.
        var drawWordPick = new Windows.DrawBoard();
        drawWordPick.SnapshotWordPick(meP.Id, oppP);
        RenderControl(drawWordPick, Path.Combine(outDir, "drawwithperch_wordpick_1x.png"), 96);

        var drawDraw = new Windows.DrawBoard();
        drawDraw.SnapshotDraw(meP.Id, oppP);
        RenderControl(drawDraw, Path.Combine(outDir, "drawwithperch_draw_1x.png"), 96);

        // Online: @rival challenged you (seeded as round 1), so it's your turn to guess their drawing — blanks
        // from the letter hint, the typed-guess field and the drawing all render (the word stays hidden).
        var iceStrokes = new[]
        {
            new Perch.Games.DrawStroke(0, 1, new List<Perch.Games.DrawPoint>
                { new(280, 520), new(360, 300), new(500, 240), new(640, 300), new(720, 520) }),   // cone/scoop outline
            new Perch.Games.DrawStroke(3, 0, new List<Perch.Games.DrawPoint> { new(360, 300), new(500, 360), new(640, 300) }),
            new Perch.Games.DrawStroke(0, 1, new List<Perch.Games.DrawPoint> { new(360, 300), new(500, 700), new(640, 300) }),
        };
        var drawReq = fakeSocial.SimulateIncomingDrawRequest(oppP.Id, Perch.Games.DrawDifficulty.Medium, "ice cream", iceStrokes);
        var drawState = fakeSocial.AcceptDrawRequestAsync(drawReq.Id).GetAwaiter().GetResult();
        var drawGuess = new Windows.DrawBoard();
        drawGuess.SnapshotGuess(drawState, meP.Id);
        RenderControl(drawGuess, Path.Combine(outDir, "drawwithperch_guess_1x.png"), 96);

        // Review: you solved it — the word is revealed, the points land, and "Draw next" shows.
        var drawSolved = fakeSocial.SubmitDrawGuessAsync(drawState.Current!.Id, "ice cream").GetAwaiter().GetResult();
        var drawReview = new Windows.DrawBoard();
        drawReview.SnapshotReview(drawSolved, meP.Id);
        RenderControl(drawReview, Path.Combine(outDir, "drawwithperch_review_1x.png"), 96);

        // Perch Wrapped poster: a shareable Spotify-Wrapped-style card built from the sample report.
        // Rendered with the bundled bird icon so the header/footer icon paths are exercised too.
        IImage? brandIcon = null;
        try { brandIcon = new Bitmap(AssetLoader.Open(new Uri("avares://perch/Assets/icon.png"))); }
        catch { /* no icon — the poster just omits it */ }
        var wrapped = WrappedSummary.Build(SampleStatsReport(), null, "All Time", "since Jan 2026", showCost: true);
        RenderControl(new Views.WrappedPoster(wrapped, brandIcon), Path.Combine(outDir, "wrapped_1x.png"), 96);

        // The reveal card that hosts the poster (scaled) plus the Copy / Save / Close buttons.
        var wrappedCard = new Windows.WrappedWindow(wrapped, brandIcon, "perch-wrapped-all-time");
        if (wrappedCard.Content is Control card)
            RenderControl(card, Path.Combine(outDir, "wrapped_card_1x.png"), 96);

        // Overlay tooltips: the context-pressure hint (figure, then the model and how its window was
        // worked out) and the multi-line usage panel, over the dark backdrop they float on — so the text
        // centering can be eyeballed.
        var tipSingle = new Views.OverlayTooltip.Body
        {
            Lines =
            [
                new Views.OverlayTooltip.Line("128k/200k (64%)", Views.OverlayTooltip.FgColor, false),
                new Views.OverlayTooltip.Line("Sonnet 4.6 · from /model line", Views.OverlayTooltip.FgColor, false),
            ],
        };
        RenderOnBackdrop(tipSingle, Path.Combine(outDir, "tooltip_single_1x.png"), Color.FromRgb(40, 40, 52));
        var tipUsage = new Views.OverlayTooltip.Body
        {
            Lines =
            [
                new Views.OverlayTooltip.Line("Plan usage", Views.OverlayTooltip.FgColor, true),
                new Views.OverlayTooltip.Line("Session  62%  ·  resets 3:40pm", Views.OverlayTooltip.FgColor, false),
                new Views.OverlayTooltip.Line("Weekly   28%  ·  resets Thu", Views.OverlayTooltip.FgColor, false),
                new Views.OverlayTooltip.Line("Fable    41%  ·  resets Thu", Views.OverlayTooltip.FgColor, false),
                // The sign-in lines, under a divider (mirrors OverlayCanvas.AddAuthTooltipLines): an idle account's
                // lapsed access token (which stands in for the usage section's "Token expired" reason, never beside
                // it), then a close login in the alert red.
                Views.OverlayTooltip.Line.Divider,
                new Views.OverlayTooltip.Line("Access token  expired 5 h 39 min ago — usage paused until Claude Code runs", Color.FromRgb(239, 68, 68), false),
                new Views.OverlayTooltip.Line("Login  expires in 30 h 12 min (Mon 12 Oct 3:12 PM)", Color.FromRgb(239, 68, 68), false),
                new Views.OverlayTooltip.Line("Run /login in Claude Code before then to avoid interruption", Views.OverlayTooltip.MutedColor, false),
            ],
        };
        RenderOnBackdrop(tipUsage, Path.Combine(outDir, "tooltip_usage_1x.png"), Color.FromRgb(40, 40, 52));
        // PR hover tooltip: a bold header with each CI check listed beneath it as a status-coloured child
        // (green pass / red fail / blue running) — mirrors OverlayCanvas.ShowPrTooltip.
        var tipPr = new Views.OverlayTooltip.Body
        {
            Lines =
            [
                new Views.OverlayTooltip.Line("#1135 · Open · Surface PRs on the overlay", Views.OverlayTooltip.FgColor, true),
                new Views.OverlayTooltip.Line("    ✓  build",          Color.FromRgb(74, 222, 128), false),
                new Views.OverlayTooltip.Line("    ✗  unit-tests",     Color.FromRgb(248, 113, 113), false),
                new Views.OverlayTooltip.Line("    •  deploy-preview", Color.FromRgb(96, 165, 250), false),
                new Views.OverlayTooltip.Line("    ✓  lint",           Color.FromRgb(74, 222, 128), false),
            ],
        };
        RenderOnBackdrop(tipPr, Path.Combine(outDir, "tooltip_pr_1x.png"), Color.FromRgb(40, 40, 52));

        // Reaction hover tooltip: who reacted, one line per emoji, the glyph drawn through the colour-emoji
        // face (not a monochrome outline) — mirrors OverlayCanvas.ShowReactionSummaryTooltip.
        var tipReact = new Views.OverlayTooltip.Body
        {
            Lines =
            [
                new Views.OverlayTooltip.Line("you, @grace, @linus", Views.OverlayTooltip.FgColor, false, "🔥"),
                new Views.OverlayTooltip.Line("@ada, @grace, +8 more", Views.OverlayTooltip.FgColor, false, "❤️"),
                new Views.OverlayTooltip.Line("@ada", Views.OverlayTooltip.FgColor, false, "👍"),
            ],
        };
        RenderOnBackdrop(tipReact, Path.Combine(outDir, "tooltip_react_1x.png"), Color.FromRgb(40, 40, 52));

        // Flight path (5.6): synthetic day with active / waiting / stuck segments across a few lanes.
        var flight = new Views.FlightPathTimeline();
        flight.SetReport(SampleFlightReport());
        RenderControl(flight, Path.Combine(outDir, "flightpath_1x.png"), 96);

        // Markdown transcript rendering (5.7b): headings, emphasis, inline code, code block, list, link.
        var md = new SelectableTextBlock { Width = 520, Margin = new Thickness(16), TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        var mdInlines = new InlineCollection();
        MarkdownRender.Append(mdInlines,
            "## Plan\nHere's the **bold** and *italic* and `inline code`, plus a [link](https://x).\n\n"
            + "- first item\n- second item with `code`\n\n```\nvar x = 42;\nreturn x;\n```\n",
            new SolidColorBrush(Theming.Palette.Fg), new SolidColorBrush(Theming.Palette.Muted),
            new SolidColorBrush(Color.FromRgb(56, 189, 248)), new SolidColorBrush(Theming.Palette.Accent),
            new SolidColorBrush(Theming.Palette.Title));
        md.Inlines = mdInlines;
        var mdPanel = new Panel { Width = 520, Background = new SolidColorBrush(Color.FromRgb(18, 18, 24)) };
        mdPanel.Children.Add(md);
        RenderControl(mdPanel, Path.Combine(outDir, "markdown_1x.png"), 96);

        // Row note glyph with the notes indicator on: s1 and s2 ("api") both carry a project note, so
        // both surface the amber note glyph.
        var noteProbe = new OverlayCanvas();
        noteProbe.SetShowNoteLine(true);
        noteProbe.Update(SampleData.Sessions());
        RenderControl(noteProbe, Path.Combine(outDir, "overlay_notes_1x.png"), 96);

        // Sticky notes: the global scratch pad and a project note, each a single section, over a dark
        // backdrop so the paper, tape strip and shadow read.
        RenderOnBackdrop(Windows.StickyNoteWindow.BuildPreviewSurface(projectNote: false),
            Path.Combine(outDir, "note_scratch_1x.png"), Color.FromRgb(30, 30, 38));
        RenderOnBackdrop(Windows.StickyNoteWindow.BuildPreviewSurface(projectNote: true),
            Path.Combine(outDir, "note_row_1x.png"), Color.FromRgb(30, 30, 38));

        // Settings surface (Phase 3 remainder): a factory-built sample page exercising the new custom
        // controls — the pill toggles, the owner-drawn usage bars, the permission-mode legend, and the
        // context-pressure slider — over synthetic state (no subprocess, no real settings).
        RenderControl(SampleSettingsPage(), Path.Combine(outDir, "settings_1x.png"), 96);
        RenderControl(SampleSettingsPage(), Path.Combine(outDir, "settings_1.5x.png"), 144);

        // Settings live-preview chain (M0 spike): drive a fresh canvas purely through
        // OverlaySettingsGates.Apply with a *cloned* AppSettings — exactly the mechanism the Settings
        // preview pane will use. One frame with the opt-in glyphs turned on (git churn, burn rate, metrics,
        // notes), one with the row glyphs gated off, to prove a mutated clone re-gates what renders.
        var previewOn = new OverlayCanvas();
        previewOn.Update(SampleData.Sessions());
        previewOn.UpdateUsage(SampleData.OrgUsages());
        previewOn.UpdateSystemMetrics(SampleData.SystemMetrics());
        previewOn.UpdateSessionMetrics(SampleData.SessionMetrics());
        OverlaySettingsGates.Apply(previewOn, PreviewSettings(allGlyphsOn: true));
        RenderControl(previewOn, Path.Combine(outDir, "overlay_preview_on_1x.png"), 96);

        var previewOff = new OverlayCanvas();
        previewOff.Update(SampleData.Sessions());
        previewOff.UpdateUsage(SampleData.OrgUsages());
        OverlaySettingsGates.Apply(previewOff, PreviewSettings(allGlyphsOn: false));
        RenderControl(previewOff, Path.Combine(outDir, "overlay_preview_off_1x.png"), 96);

        // The actual Settings live-preview control (M1): a Viewbox-scaled OverlayCanvas in its framed pane,
        // applied a busy snapshot, at both DPIs — to confirm the miniature renders crisply and reflects the
        // settings clone it's handed.
        var pane = new PreviewPane();
        pane.Apply(PreviewSettings(allGlyphsOn: true));
        RenderControl(pane, Path.Combine(outDir, "preview_pane_1x.png"), 96);
        RenderControl(pane, Path.Combine(outDir, "preview_pane_1.5x.png"), 144);

        // Settings search page (M2): the registry-driven filter over every setting, captured with a query
        // applied so the result rows, breadcrumbs, live toggles and the "matched keyword" hint all render.
        RenderControl(SampleSearchPage("chime"), Path.Combine(outDir, "settings_search_1x.png"), 96);
        RenderControl(SampleSearchPage(""),      Path.Combine(outDir, "settings_search_index_1x.png"), 96);

        // Settings feature catalogue (M3): surface-grouped cards with previews, live toggles/steppers, and
        // the surface chip row. Rendered wide enough to show the cards flowing into columns.
        RenderControl(SampleCatalogPage(), Path.Combine(outDir, "settings_catalog_1x.png"), 96);

        // Unified Settings shell (M4): the two-pane Features view — the catalogue on the left with the live
        // overlay preview docked on the right, at a representative window size.
        RenderControl(SampleShellPage(), Path.Combine(outDir, "settings_shell_1x.png"), 96);

        // First-run onboarding Quick Start (M1): the five wizard steps (Welcome, layout tour, placement,
        // tier chooser, summary). Templated controls (Button/ContentControl) only get their styles inside a
        // shown window, so these are captured via CaptureRenderedFrame rather than a detached bitmap.
        for (int s = 0; s <= 4; s++)
        {
            var w = new Windows.OnboardingWindow(new AppSettings(), dockedSupported: true, static () => { })
            {
                Width = 940, Height = 660,
            };
            w.ShowStepForRender(s);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, $"onboarding_{s}_1x.png"));
                frame.Save(fs);
            }
            w.Close();
        }

        // Quiet-mode variant of the tier chooser: Kitchen sink pre-selected (so playful features are on) with
        // Quiet active, so the "playful features switch on when it ends" note renders.
        {
            var wq = new Windows.OnboardingWindow(
                new AppSettings { OnboardingTierChosen = OnboardingTier.KitchenSink },
                dockedSupported: true, static () => { }, quietActive: true) { Width = 940, Height = 660 };
            wq.ShowStepForRender(3);
            wq.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = wq.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, "onboarding_quiet_1x.png"));
                frame.Save(fs);
            }
            wq.Close();
        }

        // macOS variant (no edge reservation): the placement step is dropped, so the rail shows four steps.
        {
            var wm = new Windows.OnboardingWindow(new AppSettings(), dockedSupported: false, static () => { })
            {
                Width = 940, Height = 660,
            };
            wm.ShowStepForRender(0);
            wm.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = wm.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, "onboarding_mac_1x.png"));
                frame.Save(fs);
            }
            wm.Close();
        }

        // Statusline designer (M2): the profile rail, the mustache editor with its insert chips, the live
        // ANSI-coloured preview, and the data explorer beside it. Templated controls (TextBox/Button/
        // ScrollViewer) only pick up their styles inside a shown window, so it's captured via
        // CaptureRenderedFrame like the onboarding window rather than a detached one-shot bitmap.
        foreach (var (profile, height, file) in new[]
                 {
                     ((string?)null, 640, "statusline_designer_1x.png"),                    // default (Perch Default)
                     ("Rate-aware verbose", 1180, "statusline_designer_rateaware_1x.png"),  // pace-coloured rate windows
                     ("Account-aware", 700, "statusline_designer_accountaware_1x.png"),     // ctxcolor bar + guardrail warning
                 })
        {
            var w = new Windows.StatuslineDesignerWindow(Perch.Statusline.StatuslineStore.Seeded())
            {
                Width = 1000, Height = height,
            };
            if (profile is not null) w.SelectForRender(profile);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
            w.Close();
        }

        // Caret-driven preview highlight + a soft break: the caret sits inside the context bar token, which
        // lights up in the live preview; the "\" wraps the editor line without splitting the rendered line.
        {
            var w = new Windows.StatuslineDesignerWindow(Perch.Statusline.StatuslineStore.Seeded())
            {
                Width = 1000, Height = 640,
            };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            var tpl = "{{model.display_name|color:#e0a84e}}{{sep}}\\\n"
                    + "ctx {{context_window.used_percentage|bar:10|color:teal}}{{sep}}\\\n"
                    + "{{#if pr.number}}PR#{{pr.number}}{{/if}}{{sep}}\\\n"
                    + "${{cost.total_cost_usd|money}}";
            w.PoseTemplateForRender(tpl, tpl.IndexOf("bar:10", StringComparison.Ordinal));
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, "statusline_designer_carethl_1x.png"));
                frame.Save(fs);
            }
            w.Close();
        }

        // Dirty-aware Save row under the editor: an edited profile lights the "Save changes" button + shows
        // the amber "unsaved changes" note, so it's obvious the on-disk script is stale until you save.
        {
            var w = new Windows.StatuslineDesignerWindow(Perch.Statusline.StatuslineStore.Seeded())
            {
                Width = 1000, Height = 640,
            };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            w.PoseTemplateForRender("{{model.display_name}}{{sep}}ctx {{context_window.used_percentage|bar:10|ctxcolor}}", 0);
            w.MarkDirtyForRender();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, "statusline_designer_dirty_1x.png"));
                frame.Save(fs);
            }
            w.Close();
        }

        // Autocomplete posed open (editor mid-token) so the completion rows render: a field path, a filter
        // name, and a colour arg (drawn as swatches). Syntax highlighting shows in the editor text too.
        foreach (var (partial, file) in new[]
                 {
                     ("{{context_win", "statusline_designer_autocomplete_1x.png"),
                     ("{{model.display_name|co", "statusline_designer_autocomplete_filter_1x.png"),
                     ("{{context_window.used_percentage|color:te", "statusline_designer_autocomplete_color_1x.png"),
                 })
        {
            var w = new Windows.StatuslineDesignerWindow(Perch.Statusline.StatuslineStore.Seeded())
            {
                Width = 1000, Height = 640,
            };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            w.ShowCompletionsForRender(partial);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
            w.Close();
        }

        // Config-dir per-dir apply list (a multi-org setup). One detected dir has the selected profile
        // pre-applied so its button shows the dimmed "✓ Active" state; the other doesn't, so it shows the
        // solid "Set active" — the at-a-glance applied/not-applied contrast. Uses a real temp dir so the
        // status read (settings.json + script header) resolves; cleaned up and the set reset afterwards.
        {
            var primary = ClaudeConfigSet.Instance.Primary;
            var appliedDir = Path.Combine(Path.GetTempPath(), "perch-render-cfgdir-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(appliedDir);
            try
            {
                var seeded = Perch.Statusline.StatuslineStore.Seeded();
                var applied = new ClaudeConfigDir(appliedDir, slug: "work") { Provenance = ConfigDirProvenance.Declared };
                var notApplied = new ClaudeConfigDir(Path.Combine(ClaudeConfigSet.Home, ".claude-play"), slug: "play")
                {
                    Provenance = ConfigDirProvenance.Declared,
                };
                Perch.Statusline.StatuslineInstaller.Apply(seeded.Find("Minimal")!, applied, out _);
                ClaudeConfigSet.SetForTesting(new[] { primary, applied, notApplied });

                var w = new Windows.StatuslineDesignerWindow(seeded) { Width = 1000, Height = 640 };
                w.SelectForRender("Minimal");
                w.Show();
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                var frame = w.CaptureRenderedFrame();
                if (frame != null)
                {
                    using var fs = File.Create(Path.Combine(outDir, "statusline_designer_configdir_1x.png"));
                    frame.Save(fs);
                }
                w.Close();
            }
            finally
            {
                ClaudeConfigSet.ResetForTesting();
                try { Directory.Delete(appliedDir, recursive: true); } catch { }
            }
        }

#if DEBUG
        RenderSettingsDebugPage(outDir);
#endif

        Console.WriteLine($"Rendered PNGs to {Path.GetFullPath(outDir)}");
        return 0;
    }

#if DEBUG
    // The real Settings window opened on its Debug page (debug builds only): the warning-tinted nav entry at
    // the bottom of the nav, selected, and the page's actions. Then on About, to show the entry's resting
    // tint. Nothing here is clicked.
    private static void RenderSettingsDebugPage(string outDir)
    {
        try
        {
            var usage = new Services.UsageMonitorHost(_ => { }, PlatformServices.ClaudeCredentials);
            var w = new Windows.SettingsWindow(new AppSettings(), usage, new Windows.SettingsHooks(), new NoIconProvider());
            w.Show();
            foreach (var (page, file) in new[] { ("debug", "settings_debug_1x.png"), ("about", "settings_debug_unselected_1x.png") })
            {
                w.NavigateTo(page);
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                if (w.CaptureRenderedFrame() is { } frame)
                {
                    using var fs = File.Create(Path.Combine(outDir, file));
                    frame.Save(fs);
                }
            }
            w.Close();
        }
        catch (Exception ex) { Console.Error.WriteLine($"settings_debug render failed: {ex}"); }
    }
#endif

    private static Control SampleSettingsPage()
    {
        static Windows.PerchToggle Toggle(bool on) { var t = new Windows.PerchToggle(); t.SetCheckedSilent(on); return t; }

        var stack = new StackPanel { Width = 560, Margin = new Thickness(16) };
        stack.Children.Add(Windows.SettingsUi.TitleRow("Usage limits", Toggle(true)));
        stack.Children.Add(Windows.SettingsUi.BodyText("Your account-wide 5-hour and weekly rate-limit usage, plus any per-model weekly limits."));
        var bars = new Windows.UsageBarsView();
        bars.SetOn(true);
        bars.SetUsage(SampleData.Usage());
        stack.Children.Add(bars);

        stack.Children.Add(Windows.SettingsUi.Separator());

        stack.Children.Add(Windows.SettingsUi.TitleRow("Permission mode badges", Toggle(true)));
        stack.Children.Add(new Windows.ModeLegendView());

        stack.Children.Add(Windows.SettingsUi.Separator());

        stack.Children.Add(Windows.SettingsUi.TitleRow("Context pressure", Toggle(true)));
        var slider = new Windows.ContextThresholdSliderView();
        slider.SetValues(50, 65, 80);
        stack.Children.Add(slider);
        stack.Children.Add(Windows.SettingsUi.SubRow("Show a green indicator below the first threshold", Toggle(false), out _));

        stack.Children.Add(Windows.SettingsUi.Separator());
        stack.Children.Add(Windows.SettingsUi.TitleRow("Stuck detection (off)", Toggle(false)));

        var panel = new Panel { Width = 592, Background = new SolidColorBrush(Color.FromRgb(24, 24, 32)) };
        panel.Children.Add(stack);
        return panel;
    }

    // The Settings search page with a query applied, framed the way the content area presents it, so the
    // registry-driven results can be eyeballed. Uses default settings + empty hooks (no live wiring needed
    // to render).
    private static Control SampleSearchPage(string query)
    {
        var view = new Windows.SettingsSearchView(new AppSettings(), new Windows.SettingsHooks())
        {
            Width = 620, Margin = new Thickness(16),
        };
        view.SetQuery(query);
        return new Panel { Width = 652, Background = new SolidColorBrush(Color.FromRgb(24, 24, 32)), Children = { view } };
    }

    // The feature catalogue, framed the way the content area presents it, wide enough for two card columns.
    private static Control SampleCatalogPage()
    {
        var view = new Windows.SettingsCatalogView(new AppSettings(), new Windows.SettingsHooks())
        {
            Width = 700, Margin = new Thickness(16),
        };
        return new Panel { Width = 732, Background = new SolidColorBrush(Color.FromRgb(24, 24, 32)), Children = { view } };
    }

    // The M4 two-pane Features shell: catalogue on the left, the live overlay preview docked on the right.
    // Composed without the window's ScrollViewers (a one-shot RenderTargetBitmap doesn't realise scrolled
    // content), so the split and the docked preview read in a single frame.
    private static Control SampleShellPage()
    {
        var catalog = new Windows.SettingsCatalogView(new AppSettings(), new Windows.SettingsHooks())
        {
            Margin = new Thickness(16), VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetColumn(catalog, 0);

        var preview = new PreviewPane();
        // Turn on the opt-in strips so the daemon/mic/now-playing sections all render in the probe.
        var seeded = new AppSettings { ShowMediaController = true, ShowMicPresence = true };
        preview.Apply(seeded);
        var dockStack = new StackPanel { Margin = new Thickness(14, 16, 16, 16) };
        dockStack.Children.Add(new TextBlock
        {
            Text = "LIVE PREVIEW", FontSize = 11, FontWeight = FontWeight.SemiBold,
            Foreground = Theming.Palette.MutedBrush, Margin = new Thickness(2, 0, 0, 8),
        });
        dockStack.Children.Add(preview);
        var dock = new Border
        {
            Width = 300, BorderThickness = new Thickness(1, 0, 0, 0), BorderBrush = Theming.Palette.BorderBrush,
            VerticalAlignment = VerticalAlignment.Stretch, Child = dockStack,
        };
        Grid.SetColumn(dock, 1);

        // The content area at the real default window width (1220) minus the 178-wide nav rail, so the
        // two-column fit and leftover gap read as they will in the app. (The probe has no scrollbar, so the
        // real cards column is ~18px narrower — still comfortably two columns.)
        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"), Width = 1220 - 178,
            Background = Theming.Palette.FormBgBrush, Children = { catalog, dock },
        };
    }

    // A cloned settings snapshot for the live-preview render probe. `allGlyphsOn` flips the opt-in
    // indicators on (git churn, burn rate, notes, metrics) for a busy overlay; otherwise it gates the
    // common row glyphs off for a stripped-back one. Goes through Clone() to exercise the snapshot path
    // the preview pane relies on.
    private static AppSettings PreviewSettings(bool allGlyphsOn)
    {
        var s = new AppSettings().Clone();
        if (allGlyphsOn)
        {
            s.ShowGitStats = true;
            s.ShowBurnRate = true;
            s.ShowNotes = true;
            s.ShowPullRequests = true;
            s.ShowSystemMetrics = true;
            s.ShowSessionMetrics = true;
            s.ShowMediaController = true;
            s.ShowMicPresence = true;
            s.ShowMonthlySpend = true;
        }
        else
        {
            s.ShowUsage = false;
            s.ShowPermissionModeBadges = false;
            s.ShowTaskProgress = false;
            s.ShowContextPressure = false;
            s.ShowWaitingTimer = false;
            s.ShowArtifacts = false;
            s.ShowServiceStatus = false;
        }
        return s;
    }

    // Renders a control centred on a padded solid backdrop, so a self-contained panel (e.g. a tooltip
    // that draws its own dark card) can be eyeballed against a contrasting background.
    private static void RenderOnBackdrop(Control control, string path, Color backdrop)
    {
        var panel = new Panel { Background = new SolidColorBrush(backdrop) };
        control.Margin = new Thickness(20);
        panel.Children.Add(control);
        RenderControl(panel, path, 96);
    }

    // Renders a docked column: a canvas put into Docked mode, arranged inside a fixed-height host so the
    // full-height flush column paints (the live window is sized to the work area). collapsed → the narrow
    // status-count strip; otherwise the full 280px panel.
    private static void RenderDockedColumn(bool collapsed, HAnchor side, string path, double dpi, double? widthDip = null,
        bool attention = false, double heightDip = 900)
    {
        var canvas = new OverlayCanvas();
        canvas.Update(SampleData.Sessions());
        canvas.UpdateUsage(SampleData.OrgUsages());
        canvas.UpdateSystemMetrics(SampleData.SystemMetrics());
        // Seed the docked side before entering docked mode (only the horizontal anchor matters here).
        canvas.SetInitialPlacements(null, null, new OverlayPlacement { HAnchor = side });
        // The docked column is resizable (drag its open edge); a width override exercises the widened reflow.
        if (widthDip is { } wd) canvas.SetDockedWidth(wd);
        canvas.SetOverlayMode(OverlayPresentationMode.Docked);
        if (collapsed) canvas.ToggleDockedCollapsed();
        if (attention) canvas.TriggerAttention();

        var host = new Panel
        {
            Width = collapsed ? 56 : (widthDip ?? 280), Height = heightDip, // taller than content, so the bottom toggle tab shows
            Background = new SolidColorBrush(Color.FromRgb(18, 18, 24)), // the desktop behind the column
            Children = { canvas },
        };
        RenderControl(host, path, dpi);
    }

    // Resolves the real host-app icons for the sample sessions (synchronously — the render is one-shot and
    // can't wait on the app's background resolve) and hands them to the canvas. IDE rows with a fake/relative
    // Executable resolve to nothing and fall back to the vector mark; the Claude Desktop icon resolves by
    // Start-Menu name when the app is installed.
    private static void ResolveIdeIcons(OverlayCanvas c)
    {
        var provider = PlatformServices.AppIconProvider;
        foreach (var s in SampleData.Sessions())
        {
            var exe = s.IdeHost?.Executable;
            if (!string.IsNullOrEmpty(exe))
                c.SetOriginIcon(exe, provider.GetIconFile("", null, exe, 32));
        }
        if (SampleData.Sessions().Any(s => s.IsDesktop))
            c.SetOriginIcon(OverlayCanvas.DesktopOriginKey, provider.GetIconFile("Claude", null, null, 32));    }

    // ~/.claude/sessions/{pid}.json: pid, session id and folder, labelled by the folder's name.
    private static SessionTag[] LiveSessionTags()
    {
        var tags = new List<SessionTag>();
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "sessions");
            foreach (var file in Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json") : [])
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("pid", out var pid) || !pid.TryGetInt32(out var p)) continue;
                    string id = root.TryGetProperty("sessionId", out var sid) ? sid.GetString() ?? "" : "";
                    string cwd = root.TryGetProperty("cwd", out var c) ? c.GetString() ?? "" : "";
                    tags.Add(new SessionTag(p, id, Path.GetFileName(cwd.TrimEnd('\\', '/')), cwd, null));
                }
                catch { }
            }
        }
        catch { }
        return tags.ToArray();
    }

    private static void RenderResourceWindow(string outDir)
    {
        var log = new List<string>();
        try
        {
            // NVML loads only while the Resource monitor is open (detail reads) and is freed after: check this
            // process's own module list before any sensor read, then around a plain, a detail and another plain read.
            var nvmlInspector = PlatformServices.ProcessInspector;
            bool NvmlLoaded() => nvmlInspector.ReadDeep(Environment.ProcessId).Read?.Modules.Any(m => m.Name.Equals("nvml.dll", StringComparison.OrdinalIgnoreCase)) == true;
            bool initially = NvmlLoaded();
            PlatformServices.SensorReader.Read(includeDisks: false);
            bool afterPlain = NvmlLoaded();
            var detailRead = PlatformServices.SensorReader.Read(includeDisks: false, includeGpuDetail: true);
            bool afterDetail = NvmlLoaded();
            PlatformServices.SensorReader.Read(includeDisks: false);
            bool afterRelease = NvmlLoaded();
            log.Add($"nvml loaded: before any read {initially}, after a plain read {afterPlain}, after a detail read {afterDetail} ({detailRead.Gpus.Count} NVML devices), after the next plain read {afterRelease}");

            // The sample Summary at 1.5×, which once drew everything below the memory bar at 2.25×.
            var sample = SampleResourceRecording.Build();
            sample.TrimTicksBefore(sample.Ticks[^1].AtUtc - Windows.ResourceMonitorWindow.LiveWindow);
            var scaled = new LiveSummaryView { Width = 820 };
            scaled.SetSummary(LiveSummary.Build(ResourceAnalysis.Build(sample)));
            RenderControl(scaled, Path.Combine(outDir, "resource_window_summary_scaled_1.5x.png"), 144);

            var sensors = new SensorMonitorHost(PlatformServices.SensorReader);
            var w = new Windows.ResourceMonitorWindow(sensors, new AppSettings(), () => { }) { Width = 1180, Height = 880 };
            w.Show();
            void Pump(double seconds, string png)
            {
                for (var until = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < until; Thread.Sleep(50))
                    Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                if (w.CaptureRenderedFrame() is { } frame)
                {
                    using var fs = File.Create(Path.Combine(outDir, png));
                    frame.Save(fs);
                }
                log.Add($"{png}: ok");
            }
            Pump(7, "resource_window_summary_1x.png");
            w.SetPausedForRender(true);
            Pump(3, "resource_window_paused_1x.png");
            w.SetPausedForRender(false);
            w.ShowPageForRender("Recording");
            Pump(2, "resource_window_recording_1x.png");
            w.ShowPageForRender("Summary");
            Pump(3, "resource_window_summary_again_1x.png");
            // Start a recording (it switches to the Recording page), then go back to Live while it runs.
            w.ToggleRecordingForRender();
            Pump(6, "resource_window_recording_live_1x.png");
            w.ShowPageForRender("Summary");
            Pump(5, "resource_window_live_while_recording_1x.png");
            w.ToggleRecordingForRender();
            w.Close();
            sensors.Dispose();

            // The process inspector on this very process (one the user owns): threads, memory and modules for real.
            var inspector = PlatformServices.ProcessInspector;
            var threads = inspector.ReadThreads(Environment.ProcessId);
            var (deep, deepError) = inspector.ReadDeep(Environment.ProcessId);
            log.Add($"inspector: {threads?.Count ?? -1} threads, {threads?.Count(t => t.StartAddress != 0) ?? 0} with start addresses; deep error: {deepError ?? "none"}");
            if (deep is not null)
            {
                var ws = ProcessMemoryMath.Compose(deep.WorkingSet, deep.PageSize);
                log.Add($"  modules {deep.Modules.Count}, regions {deep.Regions.Count}, ws pages {deep.WorkingSet.Length}: private {ResourceFormat.Bytes(ws.Private)}, sole {ResourceFormat.Bytes(ws.ShareableSole)}, shared {ResourceFormat.Bytes(ws.Shared)}, proportional {ResourceFormat.Bytes(ws.Proportional)}");
                foreach (var g in ProcessMemoryMath.Group(deep.Regions, deep.WorkingSet, deep.PageSize).Take(6))
                    log.Add($"  {g.Kind,-8} {g.Name,-60} committed {ResourceFormat.Bytes(g.Committed),8} resident {ResourceFormat.Bytes(g.Resident),8} regions {g.Regions}");
                foreach (var r in ProcessMemoryMath.Threads(threads ?? [], null, 0, 1, deep.Modules).Take(5))
                    log.Add($"  thread {r.Thread.Tid} cpu {r.Thread.Cpu.TotalSeconds:0.00}s start {r.StartModule}+0x{r.StartOffset:x} {ProcessMemoryMath.StateText(r.Thread.State, r.Thread.WaitReason)}");
            }
            log.Add($"refused lsass: {ProcessInspection.Refuses(700, "lsass.exe") is not null}");


            var iw = new Windows.ProcessInspectorWindow(inspector) { Width = 900, Height = 760 };
            iw.Show();
            iw.Inspect(Environment.ProcessId, "perch", Environment.CommandLine);
            foreach (var (tab, png, seconds) in new[] { (0, "process_inspector_threads_1x.png", 5.0), (1, "process_inspector_memory_1x.png", 1.0), (2, "process_inspector_modules_1x.png", 1.0) })
            {
                iw.ShowTabForRender(tab);
                for (var until = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < until; Thread.Sleep(50))
                    Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                if (iw.CaptureRenderedFrame() is { } frame)
                {
                    using var fs = File.Create(Path.Combine(outDir, png));
                    frame.Save(fs);
                }
                log.Add($"{png}: ok");
            }
            iw.Close();
        }
        catch (Exception ex)
        {
            log.Add(ex.ToString());
        }
        File.WriteAllLines(Path.Combine(outDir, "resource_window.txt"), log);
    }

    private static void RenderControl(Control control, string path, double dpi)
    {
        control.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = control.DesiredSize;
        control.Arrange(new Rect(size));

        double scale = dpi / 96.0;
        var pixelSize = new PixelSize(
            (int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale));
        using var rtb = new RenderTargetBitmap(pixelSize, new Vector(dpi, dpi));
        rtb.Render(control);
        using var fs = File.Create(path);
        rtb.Save(fs);
    }

    // CP23: with PERCH_BENCH=1, repaints the full sample overlay (attention chase on, one account-mismatch row, so
    // the pulse path is live) as the pulse/chase timers would, and prints the per-frame paint cost, the bytes
    // the UI thread allocates per frame, and how many org lookups (file stats, at runtime) each frame makes.
    private static void BenchOverlayPaint()
    {
        if (Environment.GetEnvironmentVariable("PERCH_BENCH") != "1") return;
        int lookups = 0;
        var bench = new OverlayCanvas();
        bench.SetShowPullRequests(true);
        bench.SetShowJiraTickets(true);
        bench.SetShowMarkdown(true);
        bench.SetOrgProvider(new OrgProvider(
            _ => new Org("contoso-uuid") { Name = "Contoso" }, _ => { lookups++; return 0L; }));
        bench.Update(SampleData.Sessions());
        bench.UpdateUsage(SampleData.OrgUsages());
        bench.SetAccountRules(new[]
        {
            new AccountRule { Path = @"C:\src\perch", Allowed = new() { new AccountRef { Uuid = "acme-uuid", Name = "Acme Corp" } } },
        });
        bench.TriggerAttention();
        bench.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        bench.Arrange(new Rect(bench.DesiredSize));
        var px = new PixelSize((int)Math.Ceiling(bench.DesiredSize.Width), (int)Math.Ceiling(bench.DesiredSize.Height));
        using var rtb = new RenderTargetBitmap(px, new Vector(96, 96));

        for (int i = 0; i < 30; i++) rtb.Render(bench);   // warm-up: JIT, font load, first shaping
        const int Frames = 300;
        var ms = new List<double>(Frames);
        lookups = 0;
        long bytes0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Frames; i++)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            rtb.Render(bench);
            ms.Add(sw.Elapsed.TotalMilliseconds);
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - bytes0;
        var sorted = ms.OrderBy(x => x).ToList();
        double P(double q) => sorted[Math.Min(sorted.Count - 1, (int)(q * sorted.Count))];
        Console.WriteLine($"overlay paint bench: {Frames} frames - mean {ms.Average():N2} ms, p50 {P(0.5):N2}, " +
                          $"p95 {P(0.95):N2}, max {sorted[^1]:N2} ms; {bytes / Frames / 1024.0:N1} KB allocated/frame; " +
                          $"{lookups / (double)Frames:N1} org lookups/frame");

        // The same frames split up: the canvas's own draw calls into a 1x1 target (Skia culls nearly all the
        // rasterising, so this is roughly what the overlay's code costs), and the measure pass (layout), so the
        // rasteriser's share of the total is visible.
        (double Ms, double Kb) Time(Action a)
        {
            for (int i = 0; i < 10; i++) a();
            long b0 = GC.GetAllocatedBytesForCurrentThread();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < Frames; i++) a();
            return (sw.Elapsed.TotalMilliseconds / Frames, (GC.GetAllocatedBytesForCurrentThread() - b0) / Frames / 1024.0);
        }
        using var tiny = new RenderTargetBitmap(new PixelSize(1, 1), new Vector(96, 96));
        var record = Time(() => tiny.Render(bench));
        var measure = Time(() =>
        {
            bench.InvalidateMeasure();
            bench.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        });
        Console.WriteLine($"  draw calls only (1x1 target): {record.Ms:N2} ms, {record.Kb:N1} KB/frame; " +
                          $"measure pass: {measure.Ms:N2} ms, {measure.Kb:N1} KB/frame");
    }

    // With PERCH_BENCH=1: what the system metrics strip costs. The samplers' reads (what each 2 s metrics tick and 5 s
    // sensor tick does, timed and as CPU time), then the canvas: a still frame in each mode, a frame after a new reading
    // (the CPU/RAM or temperature graph rebuilds over a full fifteen minutes), and a burning temperature frame (rebuilt every
    // frame). Each figure is turned into a share of one core at the rate it actually happens.
    private static void BenchSystemStrip()
    {
        if (Environment.GetEnvironmentVariable("PERCH_BENCH") != "1") return;
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        (double WallMs, double CpuMs) Cost(int n, Action a)
        {
            for (int i = 0; i < Math.Min(3, n); i++) a();
            proc.Refresh();
            var cpu0 = proc.TotalProcessorTime;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < n; i++) a();
            double wall = sw.Elapsed.TotalMilliseconds / n;
            proc.Refresh();
            return (wall, (proc.TotalProcessorTime - cpu0).TotalMilliseconds / n);
        }
        static string Core(double cpuMs, double perSecond) => $"{cpuMs * perSecond / 10:0.000}% of a core";

        var metrics = PlatformServices.SystemMetrics;
        var tick = Cost(2000, () => { metrics.ReadCpuTimes(); metrics.ReadMemory(); });
        Console.WriteLine($"system strip bench: metrics tick (CPU times + memory) {tick.WallMs * 1000:N1} us wall, " +
                          $"{tick.CpuMs * 1000:N1} us CPU -> {Core(tick.CpuMs, 0.5)} at 2 s");
        var reader = PlatformServices.SensorReader;
        // Enough reads that the process CPU clock (15.6 ms ticks on Windows) resolves them.
        var plain = Cost(300, () => reader.Read(includeDisks: false));
        var disks = Cost(60, () => reader.Read(includeDisks: true));
        // The overlay's demand reads disks every 6th tick (30 s).
        double sensorCpu = (Math.Max(plain.CpuMs, plain.WallMs) * 5 + Math.Max(disks.CpuMs, disks.WallMs)) / 6;
        Console.WriteLine($"  sensor tick (overlay demand): {plain.WallMs:N2} ms wall / {plain.CpuMs:N2} ms CPU, with disks " +
                          $"{disks.WallMs:N2} ms / {disks.CpuMs:N2} ms -> at most {Core(sensorCpu, 0.2)} at 5 s");

        var canvas = new OverlayCanvas();
        canvas.Update([]);
        canvas.SetSystemMetricsTimeline(true);
        var history = SampleData.SystemMetricsHistory();
        foreach (var m in history) canvas.UpdateSystemMetrics(m.Metrics, m.AtUtc);
        foreach (var r in SampleData.SensorHistory(80)) canvas.UpdateSensors(r);
        canvas.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        canvas.Arrange(new Rect(canvas.DesiredSize));
        using var tiny = new RenderTargetBitmap(new PixelSize(1, 1), new Vector(96, 96));
        using var full = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(canvas.DesiredSize.Width),
            (int)Math.Ceiling(canvas.DesiredSize.Height)), new Vector(96, 96));
        (double Ms, double Kb) Frame(int n, RenderTargetBitmap target, Action? before = null)
        {
            for (int i = 0; i < 10; i++) { before?.Invoke(); target.Render(canvas); }
            long b0 = GC.GetAllocatedBytesForCurrentThread();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < n; i++) { before?.Invoke(); target.Render(canvas); }
            return (sw.Elapsed.TotalMilliseconds / n, (GC.GetAllocatedBytesForCurrentThread() - b0) / n / 1024.0);
        }
        var still = Frame(300, full);
        var stillCode = Frame(300, tiny);
        canvas.SetSystemMetricsTimeline(false);
        var simple = Frame(300, full);
        var simpleCode = Frame(300, tiny);
        canvas.SetShowSystemMetrics(false);
        var none = Frame(300, tiny);
        canvas.SetShowSystemMetrics(true);
        canvas.SetSystemMetricsTimeline(true);
        Frame(5, full);
        var at = history[^1].AtUtc;
        var last = history[^1].Metrics;
        var reading = Frame(300, tiny, () => { at = at.AddSeconds(2); canvas.UpdateSystemMetrics(last, at); });
        var sensorAt = DateTime.UtcNow.AddMinutes(1);
        var tempReading = Frame(100, tiny, () => { sensorAt = sensorAt.AddSeconds(5); canvas.UpdateSensors(SampleData.Sensors(80) with { AtUtc = sensorAt }); });
        Console.WriteLine($"  still frame: timeline {still.Ms:N2} ms ({stillCode.Ms:N2} ms draw calls), {stillCode.Kb:N1} KB; " +
                          $"simple bars {simple.Ms:N2} ms, {simpleCode.Kb:N1} KB; strip off {none.Kb:N1} KB (the rest of the canvas)");
        Console.WriteLine($"  new CPU+RAM reading (both graphs rebuilt over {MetricHistory.Capacity} readings): {reading.Ms:N2} ms, " +
                          $"{reading.Kb:N1} KB -> {Core(reading.Ms, 0.5)} at 2 s");
        Console.WriteLine($"  new temperature reading (graph rebuilt over {TemperatureHistory.Capacity}): {tempReading.Ms:N2} ms, " +
                          $"{tempReading.Kb:N1} KB -> {Core(tempReading.Ms, 0.2)} at 5 s");
        canvas.SetTemperatureFire(70);   // past the threshold: the edge and sparks rebuild every frame
        var burning = Frame(300, tiny);
        Console.WriteLine($"  burning temperature frame: {burning.Ms:N2} ms, {burning.Kb:N1} KB (per-frame while it burns)");
    }

    // A spread of marker kinds across a 5-minute scene, so the timeline shows each tick colour.
    private static IReadOnlyList<ReplayMarker> SampleMarkers() =>
    [
        new(0,       ReplayMarkerKind.Prompt,        "prompt"),
        new(28_000,  ReplayMarkerKind.ToolUse,       "Bash"),
        new(45_000,  ReplayMarkerKind.ToolUse,       "Read"),
        new(90_000,  ReplayMarkerKind.SubagentSpawn, "sub-agent"),
        new(150_000, ReplayMarkerKind.Interrupt,     "interrupt"),
        new(210_000, ReplayMarkerKind.Prompt,        "prompt"),
        new(240_000, ReplayMarkerKind.ToolUse,       "Edit"),
        new(300_000, ReplayMarkerKind.Prompt,        "prompt"),
    ];

    // A visible outage: major impact with one unresolved incident, so the footer's severity colour,
    // description, and click-menu content are all exercised.
    private static StatusInfo SampleStatus() =>
        new(StatusLevel.Major, "Partial System Outage",
            [new StatusIncident("Elevated errors on the Messages API", "major", "investigating",
                "We are investigating elevated error rates.", "https://status.claude.com/incidents/abc123")],
            StatusInfo.DefaultPageUrl, DateTime.Now, true, null);

    // A Hypertree stack as its tray would publish one: two branches around the main timeline, the cursor
    // sitting on main. Cursors point at a non-first desktop so the trailing "where a jump lands" label is
    // visibly the resume point rather than just the first entry.
    private static HypertreeStatus SampleHypertree() => new()
    {
        Schema = 1,
        Version = "0.2.0",
        Pid = Environment.ProcessId,
        Rows =
        [
            new HypertreeRow
            {
                Kind = "branch", Id = Guid.NewGuid(), Name = "perch", Cursor = 1,
                Desktops = [new() { Label = "code" }, new() { Label = "docs" }],
            },
            new HypertreeRow
            {
                Kind = "main", Name = "main", Cursor = 4,
                Desktops =
                [
                    new() { Label = "1 - Admin" }, new() { Label = "2 - Git+Jira" },
                    new() { Label = "3 - Spa" },   new() { Label = "4 - Api" },
                    new() { Label = "5 - Mobile" },
                ],
            },
            new HypertreeRow
            {
                Kind = "branch", Id = Guid.NewGuid(), Name = "hypertree-cli-spike", Cursor = 0,
                Desktops = [new() { Label = "a rather long desktop label" }],
            },
        ],
        Current = new HypertreePosition { Row = 1, Desktop = 4 },
    };

    private static (IReadOnlyList<QuickLink> links, IReadOnlyList<string?> icons) SampleQuickLinks(string outDir)
    {
        // Write the bundled brand icon to a PNG file so the icon-drawing path (decode + draw) is exercised;
        // the other two links carry no icon, so they draw initials.
        string brandPng = Path.Combine(outDir, "sample_quicklink.png");
        try
        {
            using var s = AssetLoader.Open(new Uri("avares://perch/Assets/icon.png"));
            using var fs = File.Create(brandPng);
            s.CopyTo(fs);
        }
        catch { brandPng = null!; }

        var links = new List<QuickLink>
        {
            new() { Name = "GitKraken" },
            new() { Name = "Slack" },
            new() { Name = "Microsoft Teams" },
        };
        var icons = new string?[] { brandPng, null, null };
        return (links, icons);
    }

    // A synthetic unified diff for the Change Review surface: a modified file (context + add + remove),
    // an added file (all-green), and a binary file — enough to exercise every DiffView branch.
    // How many service hosts the service manager could name, and a few of them, to prove that read unelevated.
    private static string ServicesLine(Perch.Platform.IProcessTable table, IReadOnlyList<Perch.Platform.ProcessSnapshot> snap)
    {
        var services = table.ReadServices();
        var hosts = snap.Where(s => ProcessFamilies.Stem(s.Entry.Name).Equals("svchost", StringComparison.OrdinalIgnoreCase)).ToList();
        int named = hosts.Count(h => services.ContainsKey(h.Entry.Pid));
        var sample = hosts.Where(h => services.ContainsKey(h.Entry.Pid))
            .OrderByDescending(h => h.Counters?.PrivateWorkingSet ?? 0).Take(5)
            .Select(h => $"{h.Entry.Pid}={string.Join("+", services[h.Entry.Pid].Select(s => s.Name))}");
        return $"services: {services.Values.Sum(v => v.Count)} running in {services.Count} processes; svchost named {named} of {hosts.Count}; largest: {string.Join(", ", sample)}";
    }

    private static GitDiff SampleDiff()
    {
        GitDiffLine C(string t) => new(GitDiffLineKind.Context, t);
        GitDiffLine A(string t) => new(GitDiffLineKind.Added, t);
        GitDiffLine R(string t) => new(GitDiffLineKind.Removed, t);

        var modified = new GitDiffFile("src/Overlay/SessionRow.cs", "src/Overlay/SessionRow.cs", false,
        [
            new GitDiffHunk("@@ -18,7 +18,8 @@ internal sealed class SessionRow",
            [
                C("    public string Title { get; init; }"),
                C(""),
                R("    private int _height = 24;"),
                A("    private int _height = 28;"),
                A("    private bool _dense;"),
                C(""),
                C("    public void Measure()"),
            ]),
        ]);

        var added = new GitDiffFile(null, "docs/change-review.md", false,
        [
            new GitDiffHunk("@@ -0,0 +1,4 @@",
            [
                A("# Change review"),
                A(""),
                A("Read-only git review, launched from a session's right-click menu. This line is intentionally long so the wrap-text option and the aligned line-number gutter can both be eyeballed when it soft-wraps across several visual rows."),
                A("Experimental."),
            ]),
        ]);

        var binary = new GitDiffFile("assets/icon.png", "assets/icon.png", true, []);

        return new GitDiff([modified, added, binary]);
    }

    // Shows a real MarkdownWindow seeded with sample data (session file groups + a project folder tree on
    // the left, a rendered preview on the right) and captures its rendered frame.
    // The history viewer's readable transcript body over synthetic events — the "rich mirror" reading
    // surface for live sessions (session-control M1). Markdown-heavy assistant prose so the block-level
    // MarkdownView styling (heading, fenced code, table) can be eyeballed alongside thinking + tools.
    private const string HistorySamplePrompt =
        "Why is the `PlacementMath` test flaky? Show me the fix as a diff and summarise the causes in a table.";

    private static void RenderHistoryReadable(string outDir)
    {
        const string prompt = HistorySamplePrompt;
        var events = HistorySampleEvents();

        // The read-only thread realises its templated controls only inside a shown window, so this is captured
        // via CaptureRenderedFrame like the markdown viewer, not a detached one-shot bitmap.
        var w = new Windows.HistoryWindow { Width = 780, Height = 900 };
        w.ShowSampleForRender(@"C:\src\perch", prompt, events);
        w.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = w.CaptureRenderedFrame();
        if (frame != null)
        {
            using var fs = File.Create(Path.Combine(outDir, "history_readable_1x.png"));
            frame.Save(fs);
        }
        w.Close();

        RenderHistorySearch(outDir);
    }

    // A compact SessionThreadView as a Roost pane body shows it: the history sample plus an Edit (its diff
    // collapsed under compact) and a pending permission, scaled by CompactScale in a pane-sized window.
    // The Recent button's flyout body under each filter, in a real window so its ScrollViewer is templated (the live
    // flyout's presenter adds its own padding and surface around it).
    private static void RenderRecentFlyout(string outDir)
    {
        var lines = SampleData.RecentLines();
        foreach (var (filter, name, shown) in new[]
                 {
                     (RecentFilter.All, "all", lines), (RecentFilter.Interrupted, "interrupted", lines),
                     (RecentFilter.BeforeShutdown, "shutdown", lines),
                     (RecentFilter.BeforeShutdown, "empty", (IReadOnlyList<Perch.Data.RecentLine>)[lines[3]]),   // the empty note
                 })
        {
            var view = new RecentListView(filter);
            view.SetLines(shown);
            var w = new Window
            {
                SizeToContent = SizeToContent.WidthAndHeight, Background = Palette.FormBgBrush,
                Content = new Border { Padding = new Thickness(12), Child = view },
            };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, $"overlay_recent_flyout_{name}_1x.png"));
                frame.Save(fs);
            }
            w.Close();
        }
    }

    private static void RenderRoostThreadCompact(string outDir)
    {
        foreach (var dark in new[] { true, false })
        {
            var p = SessionPalette.For(dark);
            var conv = new Perch.Data.Control.SessionConversation();
            conv.AddUserPrompt(HistorySamplePrompt);
            foreach (var ev in HistorySampleEvents()) conv.Apply(ev);
            conv.Apply(new Perch.Data.Control.ToolUseEvent("t3", "Edit", "Editing PlacementMath.cs",
                "{\"file_path\":\"src/Perch.Core/Data/PlacementMath.cs\",\"old_string\":\"var dip = px / scale;\",\"new_string\":\"var dip = Math.Round(px / scale);\"}"));
            conv.Apply(new Perch.Data.Control.ToolResultEvent("t3", "The file has been updated.", false));
            conv.Apply(new Perch.Data.Control.PermissionRequestEvent("r1", "Bash", "dotnet test --filter PlacementMathTests",
                "{\"command\":\"dotnet test --filter PlacementMathTests\"}", null));

            var thread = new SessionThreadView(p, compact: true) { Cwd = @"C:\src\perch" };
            var w = new Window
            {
                Width = 460, Height = 620, Background = p.Surface,
                Content = new LayoutTransformControl
                {
                    LayoutTransform = new ScaleTransform(SessionThreadView.CompactScale, SessionThreadView.CompactScale),
                    Child = thread,
                },
            };
            thread.Bind(conv);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, dark ? "roost_thread_compact_1x.png" : "roost_thread_compact_light_1x.png"));
                frame.Save(fs);
            }
            w.Close();
        }
    }

    // The sample roster as the Roost sees it (autonomous runs excluded), with "api" made a Perch-driven session
    // blocked on a permission, and live timers so the pills read like the real thing.
    internal static IReadOnlyList<ClaudeSession> RoostSampleSessions()
    {
        var now = Clock.Now;
        return SampleData.Sessions()
            .Where(s => !s.IsBackground)
            .Select(s => s.ProjectName switch
            {
                "api" => s with { PerchControlled = true, AwaitingSince = now.AddMinutes(-2), Model = "claude-opus-5" },
                "service" => s with { AwaitingSince = now.AddMinutes(-5) },
                "perch" => s with { RunningSince = now.AddSeconds(-41), Model = "claude-sonnet-5" },
                "docs-site" => s with { LastUpdated = now.AddMinutes(-4) },
                "extension" => s with { RunningSince = now.AddSeconds(-12) },
                _ => s,
            })
            .ToList();
    }

    // A small, per-session sample conversation so each pane (expanded thread or mini card) has something real.
    internal static Perch.Data.Control.SessionConversation RoostSampleConversation(ClaudeSession s)
    {
        var c = new Perch.Data.Control.SessionConversation();
        void Tool(string id, string name, string summary, string input, string? result, bool error = false)
        {
            c.Apply(new Perch.Data.Control.ToolUseEvent(id, name, summary, input));
            if (result is not null) c.Apply(new Perch.Data.Control.ToolResultEvent(id, result, error));
        }
        var done = new Perch.Data.Control.TurnResultEvent(false, "success", 0.12, 1200, 800, 42_000);
        switch (s.ProjectName)
        {
            case "api":
                c.AddUserPrompt("Run the integration tests and fix whatever breaks.");
                Tool("a1", "Read", "Reading Routes.cs", "{\"file_path\":\"src/Api/Routes.cs\"}", "line\nline\nline\nline");
                Tool("a2", "Edit", "Editing Routes.cs", "{\"file_path\":\"src/Api/Routes.cs\",\"old_string\":\"MapGet(\\\"/v1\\\")\",\"new_string\":\"MapGet(\\\"/v2\\\")\"}", "The file has been updated.");
                c.Apply(new Perch.Data.Control.AssistantTextEvent("Routes updated. Running the suite next."));
                c.Apply(new Perch.Data.Control.PermissionRequestEvent("r1", "Bash", "dotnet test tests/Api.Tests",
                    "{\"command\":\"dotnet test tests/Api.Tests\"}", null));
                break;
            case "perch":
                c.AddUserPrompt("Port the overlay's section order to the Roost rail.");
                Tool("p1", "Grep", "Searching for SectionOrder", "{\"pattern\":\"SectionOrder\"}", "a.cs\nb.cs\nc.cs");
                Tool("p2", "Edit", "Editing OverlayForm.cs", "{\"file_path\":\"OverlayForm.cs\",\"old_string\":\"a\",\"new_string\":\"b\"}", "ok");
                Tool("p3", "Bash", "Running dotnet build", "{\"command\":\"dotnet build\"}", null);
                break;
            case "docs-site":
                c.AddUserPrompt("Restructure the docs nav.");
                Tool("d1", "Glob", "Finding docs/**/*.md", "{\"pattern\":\"docs/**/*.md\"}", "a.md\nb.md\nc.md\nd.md\ne.md");
                c.Apply(new Perch.Data.Control.AssistantTextEvent("Moved the guides under **/guides** and fixed every broken link.\n\nThe nav now has three sections."));
                c.Apply(done);
                break;
            case "web":
                c.AddUserPrompt("Why does the landing page flash on load?");
                Tool("w1", "Read", "Reading index.html", "{\"file_path\":\"index.html\"}", "l\nl");
                c.Apply(new Perch.Data.Control.AssistantTextEvent("API Error: 529 Overloaded."));
                c.Apply(done);
                break;
            case "service":
                c.AddUserPrompt("Bump the worker pool size.");
                Tool("s1", "Edit", "Editing config.yaml", "{\"file_path\":\"config.yaml\",\"old_string\":\"4\",\"new_string\":\"8\"}", "ok");
                Tool("s2", "Bash", "Running kubectl apply -f deploy/", "{\"command\":\"kubectl apply -f deploy/\"}", null);
                break;
            case "extension":
                c.AddUserPrompt("Add the status bar item.");
                Tool("e1", "Read", "Reading extension.ts", "{\"file_path\":\"src/extension.ts\"}", "l\nl\nl");
                Tool("e2", "Bash", "Running npm run compile", "{\"command\":\"npm run compile\"}", null);
                break;
            default:
                c.AddUserPrompt("Tidy up the scratch notes.");
                c.Apply(new Perch.Data.Control.AssistantTextEvent("Done — merged the duplicates."));
                c.Apply(done);
                break;
        }
        return c;
    }

    // Lets a Roost window settle before a capture or a hit-test: queued jobs then a render tick, three times over (a
    // tab switch lays the stage out, its panes measure, then they render).
    private static void PumpRoost()
    {
        for (int i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
    }

    private static void RenderRoost(string outDir)
    {
        foreach (var dark in new[] { true, false })
        {
            // Seed the roster, then rescan without "scratch" so it lingers as an ended (greyed) pane.
            var roster = new Perch.Data.Roost.RoostRoster();
            var sessions = RoostSampleSessions();
            roster.Update(sessions, Clock.Now.AddMinutes(-3));
            roster.Update(sessions.Where(s => s.ProjectName != "scratch").ToList(), Clock.Now);
            // Tabs: "Main" as the first run makes it (the six live sessions, 3×2), and "Infra" (one + two) holding
            // only "extension" — two empty regions. "agent" is in no tab.
            var tabs = new Perch.Data.Roost.RoostTabSet();
            tabs.Sync(roster.Panes);
            var main = tabs.CreateDefault(roster.Panes.Where(p => p.Key != "8801" && p.Key != "8802").ToList(), 1.6)!;
            var infra = tabs.AddTab("Infra", Perch.Data.Roost.RoostGridLayout.FromTemplate(Perch.Data.Roost.RoostSnapTemplate.MainPlusTwo))!;
            tabs.Assign(infra.Id, 0, "8801");
            tabs.Activate(main.Id);
            var convs = new Dictionary<string, Perch.Data.Control.SessionConversation>();
            var w = new Windows.RoostWindow(roster, tabs,
                pane => RoostFeed.ForFixed(convs[pane.Session.SessionId] = RoostSampleConversation(pane.Session),
                    pane.Session.SessionId, controlled: pane.Session.IsPerchControlled),
                SessionPalette.For(dark))
            { Width = 1280, Height = 800 };
            // CP13: plain terminal panes offer "Take over in Perch" (the sample has no entrypoints, so stand in
            // for App.CanElevate's "cli" check).
            w.CanTakeOver = s => !s.IsPerchControlled && !s.IsDesktop && s.IdeHost is null;
            w.Show();
            void Capture(string name)
            {
                PumpRoost();
                var frame = w.CaptureRenderedFrame();
                if (frame == null) return;
                using var fs = File.Create(Path.Combine(outDir, name));
                frame.Save(fs);
            }
            // Main active: six panes; the strip lights Main (an API error, three wanting you) and Infra (working);
            // the rail tags the Infra session, "agent" reads "new", and the bottom bar says "1 not in a tab".
            Capture(dark ? "roost_tabs_main_1x.png" : "roost_tabs_main_light_1x.png");
            if (dark)
            {
                // The rail sorted A–Z (T1): one flat list by name, the ended scratch last.
                w.SetRailSort(Perch.Data.Roost.RoostRailSort.Alphabetical);
                Capture("roost_rail_alpha_1x.png");
                w.SetRailSort(Perch.Data.Roost.RoostRailSort.Status);

                // The whole Roost zoomed to 125% (Ctrl+= twice): the stage re-lays out at the scaled size.
                w.SetZoom(1.25);
                Capture("roost_zoomed_1x.png");
                w.SetZoom(Perch.Data.ViewZoom.Default);

                // Infra: one pane and two empty regions; "need you in other tabs" points back at Main.
                w.ActivateTab(infra.Id);
                Capture("roost_tabs_infra_1x.png");
                // Clicking an empty region: the picker (sessions in no tab first, then the ones elsewhere).
                w.OpenPickerForRender(1);
                Capture("roost_tabs_picker_1x.png");
                w.CloseFlyoutForRender();

                // A rail click on "agent", which is in no tab: it opens in Focus.
                w.FocusPane("8802");
                Capture("roost_tabs_focus_1x.png");

                // Back in Infra, drag "agent" from the rail over the top-right region (ghost + drop mark), and
                // let go: it moves out of Focus into that region.
                w.ActivateTab(infra.Id);
                PumpRoost();   // lay Infra out before hit-testing its regions
                w.DragForRender("8802", 1);
                Capture("roost_tabs_drag_1x.png");
                w.DropForRender();
                Capture("roost_tabs_dropped_1x.png");

                // "+ New session": the Perch session it starts opens in Focus when it appears.
                w.StartNewSessionForRender();
                sessions = [.. sessions, sessions.First(s => s.ProjectName == "api") with
                {
                    Pid = "7777", SessionId = "s-new", ProjectName = "new-session", Status = SessionStatus.Running,
                    AwaitingSince = null, RunningSince = Clock.Now.AddSeconds(-2),
                }];
                roster.Update(sessions.Where(s => s.ProjectName != "scratch").ToList(), Clock.Now);
                tabs.Sync(roster.Panes, roster.Adopted);
                w.RosterChanged();
                Capture("roost_tabs_started_1x.png");

                // Main, the Perch "api" pane zoomed to fill the tab.
                w.ActivateTab(main.Id);
                w.ZoomForRender("5678");
                Capture("roost_tabs_zoom_1x.png");

                // CP10: the permission answered (as PerchSession.AnswerPermission resolves it) — the card turns
                // into a receipt in place, through conversation state.
                if (convs.TryGetValue("s2", out var api) && api.PendingPermission is { } pending)
                {
                    api.ResolvePermission(pending, allowed: true);
                    Capture("roost_zoom_answered_1x.png");
                }
                w.ZoomForRender("5678");

                // The keys cheat-sheet (the rail footer's "⌨ Keys").
                w.OpenKeysForRender();
                Capture("roost_tabs_keys_1x.png");
                w.CloseFlyoutForRender();

                // CP16: close two panes from their menus — their regions empty, and the rail footer grows a
                // "2 hidden" row that reopens them.
                w.ClosePaneForRender("9012");   // docs-site
                w.ClosePaneForRender("1234");   // perch
                Capture("roost_tabs_hidden_1x.png");
            }
            w.Close();
        }
        RenderRoostTabStrip(outDir);
        RenderRoostDormant(outDir);
    }

    // Session recovery R6: dormant panes. "Main" (two columns) keeps "perch" live beside "docs-site", whose process has
    // gone, so it's dormant in its region and stays in the rail (NOT RUNNING); the rail footer's Recent flyout lists it
    // with a session Perch had open, one a restart interrupted and one that ended just before a shutdown. Then the
    // interrupted one, clicked: dormant in Focus (and so back in the rail while Focus holds it).
    private static void RenderRoostDormant(string outDir)
    {
        foreach (var dark in new[] { true, false })
        {
            var now = Clock.Now;
            var sessions = RoostSampleSessions().Where(s => s.ProjectName is "perch" or "api" or "service" or "docs-site").ToList();
            var docs = sessions.Single(s => s.ProjectName == "docs-site");
            var roster = new Perch.Data.Roost.RoostRoster();
            roster.Update(sessions, now.AddMinutes(-3));
            var tabs = new Perch.Data.Roost.RoostTabSet();
            tabs.Sync(roster.Panes);
            var main = tabs.AddTab("Main", Perch.Data.Roost.RoostGridLayout.FromTemplate(Perch.Data.Roost.RoostSnapTemplate.Columns2))!;
            tabs.Assign(main.Id, 0, sessions.Single(s => s.ProjectName == "perch").Pid);
            tabs.Assign(main.Id, 1, docs.Pid);
            tabs.Activate(main.Id);

            const string Proj = @"C:\src\";
            Perch.Data.Roost.RoostDormant Dormant(string sid, string project, string? title, TimeSpan ago,
                Perch.Data.Roost.RoostDormantKind kind, bool perch = false) =>
                new(sid, Proj + project, project, title, now - ago, kind, perch);
            var dormant = new List<Perch.Data.Roost.RoostDormant>
            {
                Dormant("d-billing", "billing", "Invoice export", TimeSpan.FromHours(14), Perch.Data.Roost.RoostDormantKind.WasOpenInPerch, perch: true),
                Dormant(docs.SessionId, "docs-site", null, TimeSpan.FromMinutes(1), Perch.Data.Roost.RoostDormantKind.Ended),
                Dormant("d-gateway", "gateway", "Retry storm fix", TimeSpan.FromHours(15), Perch.Data.Roost.RoostDormantKind.Interrupted) with { JustBeforeShutdown = true },
                Dormant("d-notes", "notes", null, TimeSpan.FromHours(15.2), Perch.Data.Roost.RoostDormantKind.BeforeShutdown),
            };
            // The docs-site process ends; the app now names it dormant, and it takes the ended pane's region.
            var live = sessions.Where(s => s != docs).ToList();
            roster.Update(live, now, dormant);
            tabs.Sync(roster.Panes, roster.Adopted);

            var w = new Windows.RoostWindow(roster, tabs,
                pane => RoostFeed.ForFixed(RoostSampleConversation(pane.Session), pane.Session.SessionId,
                    controlled: pane.Session.IsPerchControlled && pane.IsLive),
                SessionPalette.For(dark))
            {
                Width = 1280, Height = 800,
                WakeAndSend = (_, _) => Task.FromResult(false),
            };
            w.Show();
            void Capture(string name)
            {
                PumpRoost();
                var frame = w.CaptureRenderedFrame();
                if (frame == null) return;
                using var fs = File.Create(Path.Combine(outDir, name));
                frame.Save(fs);
            }
            Capture(dark ? "roost_dormant_1x.png" : "roost_dormant_light_1x.png");
            // The rail footer's "Recent" flyout: every dormant pane (docs-site, which Main holds, is also in the rail).
            w.OpenRecentForRender(RecentFilter.All);
            Capture(dark ? "roost_recent_flyout_1x.png" : "roost_recent_flyout_light_1x.png");
            w.CloseFlyoutForRender();
            if (dark)
            {
                w.OpenRecentForRender(RecentFilter.BeforeShutdown);
                Capture("roost_recent_flyout_shutdown_1x.png");
                w.CloseFlyoutForRender();
                w.FocusPane(Perch.Data.Roost.RoostToken.DormantKey("d-gateway"));
                Capture("roost_dormant_focus_1x.png");
            }
            w.Close();
        }
    }

    // roost-tabs T5: the tab strip in every light state, a rename in progress, the tab menu, a session dropped on a
    // tab header, and a tab dragged to a new place.
    private static void RenderRoostTabStrip(string outDir)
    {
        var roster = new Perch.Data.Roost.RoostRoster();
        roster.Update(RoostSampleSessions(), Clock.Now);
        var tabs = new Perch.Data.Roost.RoostTabSet();
        tabs.Sync(roster.Panes);
        var two = Perch.Data.Roost.RoostGridLayout.FromTemplate(Perch.Data.Roost.RoostSnapTemplate.Columns2);
        Perch.Data.Roost.RoostTab Tab(string name, params string[] keys)
        {
            var t = tabs.AddTab(name, two)!;
            for (int i = 0; i < keys.Length; i++) tabs.Assign(t.Id, i, keys[i]);
            return t;
        }
        // Main (active, working) · API (an API error) · Waiting (two awaiting input) · Review (done) · Notes (quiet)
        // · Empty (no light). The background error and awaiting tabs breathe.
        var main = Tab("Main", "1234", "8801");
        var api = Tab("API", "6543");
        Tab("Waiting", "8803", "5678");
        var review = Tab("Review", "9012");
        var notes = Tab("Notes", "3456");
        var empty = Tab("Empty");
        tabs.Activate(main.Id);
        var w = new Windows.RoostWindow(roster, tabs,
            pane => RoostFeed.ForFixed(RoostSampleConversation(pane.Session), pane.Session.SessionId, controlled: pane.Session.IsPerchControlled),
            SessionPalette.For(true))
        { Width = 1280, Height = 800 };
        w.Show();
        void Capture(string name)
        {
            PumpRoost();
            var frame = w.CaptureRenderedFrame();
            if (frame == null) return;
            using var fs = File.Create(Path.Combine(outDir, name));
            frame.Save(fs);
        }
        Capture("roost_tabs_lights_1x.png");

        // Renaming "Empty" in place (double-click / F2), part-way through typing.
        w.RenameForRender(empty.Id, "Scratch work");
        Capture("roost_tabs_rename_1x.png");
        w.EndRenameForRender(commit: true);

        // Review's right-click menu.
        w.OpenTabMenuForRender(review.Id);
        Capture("roost_tabs_menu_1x.png");
        w.CloseFlyoutForRender();

        // "agent" (in no tab) dragged from the rail onto Review's header, then dropped: it fills Review's empty
        // region and Main stays active.
        w.DragOntoTabForRender("8802", null, review.Id);
        Capture("roost_tabs_droptab_1x.png");
        w.DropForRender();
        Capture("roost_tabs_droptab_done_1x.png");

        // The renamed tab dragged onto API's header: it takes API's place.
        w.DragOntoTabForRender(null, empty.Id, api.Id);
        Capture("roost_tabs_reorder_1x.png");
        w.DropForRender();
        Capture("roost_tabs_reordered_1x.png");

        // "claude-thoughts" held over Notes' header until the tab opens, then carried down onto its empty region.
        w.DragOntoTabForRender("5566", null, notes.Id);
        w.HoverSwitchForRender();
        PumpRoost();   // lay Notes out before hit-testing
        w.MoveDragForRender(1);
        Capture("roost_tabs_hoverswitch_1x.png");
        w.DropForRender();
        Capture("roost_tabs_hoverswitch_done_1x.png");

        // T6: the painter on Main (two columns: perch | extension) — the preset strip lights "Two columns".
        var painter = w.EditLayoutForRender(main.Id)!;
        Capture("roost_painter_1x.png");
        // Hovering the right region's "split top and bottom", then clicking it: three regions, the new one empty.
        painter.HoverForRender(1, Views.RoostPaintButton.SplitRows);
        Capture("roost_painter_hover_1x.png");
        painter.ClickForRender(1, Views.RoostPaintButton.SplitRows);
        PumpRoost();
        // The middle divider mid-drag to 8/12: the unit gridlines show and the regions follow.
        painter.DragForRender(painter.Working.Dividers.First(d => d.Axis == Perch.Data.Roost.RoostAxis.Vertical), 8, release: false);
        Capture("roost_painter_drag_1x.png");
        painter.DragForRender(painter.Working.Dividers.First(d => d.Axis == Perch.Data.Roost.RoostAxis.Vertical), 8, release: true);
        // A pinwheel: no region shares a whole side with a neighbour, so × is refused (dimmed) everywhere.
        var pinwheel = Perch.Data.Roost.RoostGridLayout.Create(
        [
            new(0, 0, 0, 4, 8), new(1, 0, 8, 8, 4), new(2, 8, 4, 4, 8), new(3, 4, 0, 8, 4), new(4, 4, 4, 4, 4),
        ])!;
        painter.UseForRender(pinwheel);
        PumpRoost();
        painter.HoverForRender(painter.Working.ReadingOrder[3].Id, Views.RoostPaintButton.Remove);
        Capture("roost_painter_refused_1x.png");
        // Saved as "Pinwheel": it joins the strip's saved list, lit as the current layout.
        painter.TypeSaveNameForRender("Pinwheel");
        painter.SaveForRender();
        Capture("roost_painter_saved_1x.png");
        // Done: Main takes the pinwheel; perch and extension keep the first two reading positions.
        painter.Done();
        Capture("roost_tabs_painted_1x.png");
        w.Close();
    }

    private static List<Perch.Data.Control.SessionEvent> HistorySampleEvents() =>
        new()
        {
            new Perch.Data.Control.SessionInitEvent("f1a2b3c4-0000-4000-8000-000000000000", "claude-opus-5", "default", 18),
            new Perch.Data.Control.AssistantThinkingEvent(
                "The failure only reproduces at 1.5× DPI — the offset rounds twice, once in Snap and once in ToDip. Reading the test first."),
            new Perch.Data.Control.ToolUseEvent("t1", "Read", "Reading PlacementMath.cs",
                "{\"file_path\":\"src/Perch.Core/Data/PlacementMath.cs\"}"),
            new Perch.Data.Control.ToolResultEvent("t1",
                "public static PixelPoint Snap(PixelPoint p, double scale)\n{\n    …\n}", false),
            new Perch.Data.Control.ToolUseEvent("t2", "Bash", "Running: dotnet test --filter PlacementMathTests",
                "{\"command\":\"dotnet test --filter PlacementMathTests\"}"),
            new Perch.Data.Control.ToolResultEvent("t2", "Passed!  - Failed: 0, Passed: 41", false),
            new Perch.Data.Control.AssistantTextEvent(
                "Found it — a **double-rounding** bug.\n\n### The fix\n\n```csharp\n// round once, at the edge\nvar dip = Math.Round(px / scale, MidpointRounding.AwayFromZero);\nreturn new PixelPoint((int)(dip * scale), p.Y);\n```\n\n### Causes\n\n| Cause | Effect |\n|-------|--------|\n| `Snap` rounds pixels | off-by-one at 1.5× |\n| `ToDip` rounds again | drift accumulates |\n\n> Only one of the two conversions may round; the other must stay exact."),
        };

    private static void RenderHistorySearch(string outDir)
    {
        // The session search palette: a command-palette modal over a list of rich session rows
        // (project/title, cwd, when · size, a live dot).
        var now = DateTime.Now;
        var picker = new Windows.HistorySearchWindow(new List<HistoryEntry>
        {
            new("s2", "acme-api", @"C:\src\acme-api", "", now.AddMinutes(-1), true, 12 * 1024),
            new("s1", "perch", @"C:\src\perch", "", now.AddHours(-2), false, 84 * 1024, "git-tree refactor"),
            new("s4", "perch", @"C:\src\perch", "", now.AddHours(-6), false, 240 * 1024, "history viewer facelift"),
            new("s3", "landing-site", @"C:\src\personal\landing-site", "", now.AddDays(-1), false, 1400 * 1024, "copy tweaks"),
            new("s5", "acme-mobile", @"C:\src\acme-mobile", "", now.AddDays(-3), false, 52 * 1024),
        }, "s1")
        { Width = 580 };
        picker.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var pickerFrame = picker.CaptureRenderedFrame();
        if (pickerFrame != null)
        {
            using var fs = File.Create(Path.Combine(outDir, "history_selector_1x.png"));
            pickerFrame.Save(fs);
        }
        picker.Close();

        RenderTranscriptSearch(outDir);
    }

    // Full-text transcript search: canned results (no disk scan) — sessions grouped with their hit excerpts, the
    // match lit, a live dot, a capped count — then the history viewer landed on a hit with the find bar lit.
    private static void RenderTranscriptSearch(string outDir)
    {
        var now = DateTime.Now;
        static TranscriptSnippet Snip(string text, string match) =>
            new(text, text.IndexOf(match, StringComparison.OrdinalIgnoreCase), match.Length);
        var results = new List<(HistoryEntry, TranscriptMatches)>
        {
            (new HistoryEntry("s2", "acme-api", @"C:\src\acme-api", "", now.AddMinutes(-3), true, 12 * 1024),
                new TranscriptMatches(2, false,
                [
                    new("u1", TranscriptHitKind.Prompt, now.AddMinutes(-20), Snip("why does the rate limiter drop requests after a deploy?", "rate limiter")),
                    new("a1", TranscriptHitKind.Reply, now.AddMinutes(-19), Snip("…the rate limiter keeps its buckets in memory, so a deploy resets every client's allowance at once. Moving the buckets to Redis keeps…", "rate limiter")),
                ])),
            (new HistoryEntry("s1", "perch", @"C:\Users\someone\Documents\git\personal\perch", "", now.AddDays(-2), false, 840 * 1024, "git-tree refactor"),
                new TranscriptMatches(14, false,
                [
                    new("a2", TranscriptHitKind.Reply, now.AddDays(-2), Snip("…a token bucket is the simplest rate limiter that still allows short bursts, which is what the poller…", "rate limiter")),
                    new("t1", TranscriptHitKind.Tool, now.AddDays(-2), Snip("Grep · RateLimiter · src", "RateLimiter")),
                    new("th1", TranscriptHitKind.Thinking, now.AddDays(-2), Snip("…the rate limiter here is per-host, so two sessions polling the same repo share one…", "rate limiter")),
                ])),
            (new HistoryEntry("s3", "landing-site", @"C:\src\personal\landing-site", "", now.AddDays(-40), false, 1400 * 1024, "copy tweaks"),
                new TranscriptMatches(TranscriptSearch.CountCap, true,
                [
                    new("u9", TranscriptHitKind.Prompt, now.AddDays(-40), Snip("add a rate limiter to the contact form endpoint", "rate limiter")),
                ])),
        };
        var w = new Windows.TranscriptSearchWindow { Width = 760, Height = 560 };
        w.Show();
        w.ShowSampleForRender("rate limiter", results);
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = w.CaptureRenderedFrame();
        if (frame != null)
        {
            using var fs = File.Create(Path.Combine(outDir, "transcript_search_1x.png"));
            frame.Save(fs);
        }
        w.Close();

        // The history viewer landed on a hit: the shared find bar open over the thread, the match lit.
        var h = new Windows.HistoryWindow { Width = 780, Height = 900 };
        h.ShowSampleForRender(@"C:\src\perch", HistorySamplePrompt, HistorySampleEvents());
        h.Show();
        Dispatcher.UIThread.RunJobs();
        h.ShowFindForRender("rounding");
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var hitFrame = h.CaptureRenderedFrame();
        if (hitFrame != null)
        {
            using var fs = File.Create(Path.Combine(outDir, "history_find_1x.png"));
            hitFrame.Save(fs);
        }
        h.Close();
    }

    // The rich session window over synthetic events (no process): the same scene as the design mockup —
    // a user bubble, thinking, an edit tool card with its result, a test-run card, prose, and a pending
    // Bash permission card with the CLI's suggested mode switch. Dark + light (the window's own palette
    // sides), plus the launcher.
    // Background work (docs/background-tasks-plan.md): a dev server and a Monitor still running (live cards + the amber
    // RUNNING chips with Stop), and a test run in the background that failed (its card settled, plus the notice).
    // One shot with the cards collapsed, one with the dev server's chip clicked open to its live output tail.
    private static void RenderBackgroundTasks(string outDir, string cwd)
    {
        var tasksDir = Directory.CreateDirectory(Path.Combine(outDir, "bg-sample-tasks")).FullName;
        string Output(string id, string text)
        {
            var path = Path.Combine(tasksDir, id + ".output");
            File.WriteAllText(path, text);
            return path;
        }
        var devOut = Output("bdev01", string.Join("\n",
            "> perch-site@1.4.0 dev", "> vite --port 5173", "",
            "  VITE v6.2.1  ready in 412 ms", "",
            "  ➜  Local:   http://localhost:5173/", "  ➜  Network: use --host to expose",
            "12:04:31 [vite] page reload src/App.tsx", "12:05:02 [vite] hmr update /src/components/Overlay.tsx"));
        var testOut = Output("btest02", string.Join("\n",
            "Starting test execution, please wait...",
            "  Failed PlacementMathTests.Clamp_KeepsCorner [12 ms]",
            "  Error Message: Assert.Equal() Failure: Expected 24, Actual 0",
            "Failed!  - Failed: 1, Passed: 2283, Skipped: 1", "", "[exited with code 1]"));

        static Perch.Data.Control.BackgroundLaunch Launch(string id, Perch.Data.BackgroundTaskKind kind, string? output = null) =>
            new(id, kind, Persistent: kind == Perch.Data.BackgroundTaskKind.Monitor ? false : null, OutputFile: output);
        var events = new List<Perch.Data.Control.SessionEvent>
        {
            new Perch.Data.Control.SessionInitEvent("a1b2c3d4-0000-4000-8000-000000000000", "claude-opus-5", "acceptEdits", 18),
            new Perch.Data.Control.AssistantTextEvent("I'll start the dev server, watch the build log for errors, and run the slow tests alongside."),
            new Perch.Data.Control.ToolUseEvent("u1", "Bash", "Running: npm run dev",
                "{\"command\":\"npm run dev\",\"description\":\"Start the dev server\",\"run_in_background\":true}"),
            new Perch.Data.Control.TaskStartedEvent("bdev01", "u1", "local_bash", "Start the dev server", true, false),
            new Perch.Data.Control.ToolResultEvent("u1", "Command running in background with ID: bdev01.", false,
                Launch("bdev01", Perch.Data.BackgroundTaskKind.Shell, devOut)),
            new Perch.Data.Control.ToolUseEvent("u2", "Monitor", "Watching: build errors",
                "{\"command\":\"tail -f build.log | grep --line-buffered error\",\"description\":\"build errors\",\"timeout_ms\":600000,\"persistent\":false}"),
            new Perch.Data.Control.TaskStartedEvent("bmon03", "u2", "local_bash", "build errors", true, false),
            new Perch.Data.Control.ToolResultEvent("u2", "Monitor started (task bmon03, expires in 600s).", false,
                Launch("bmon03", Perch.Data.BackgroundTaskKind.Monitor)),
            new Perch.Data.Control.ToolUseEvent("u3", "Bash", "Running: dotnet test --filter Category=Slow",
                "{\"command\":\"dotnet test --filter Category=Slow\",\"description\":\"Run the slow tests\",\"run_in_background\":true}"),
            new Perch.Data.Control.TaskStartedEvent("btest02", "u3", "local_bash", "Run the slow tests", true, false),
            new Perch.Data.Control.ToolResultEvent("u3", "Command running in background with ID: btest02.", false,
                Launch("btest02", Perch.Data.BackgroundTaskKind.Shell, testOut)),
            new Perch.Data.Control.AssistantTextEvent("All three are going. I'll pick the test results up when they land."),
            new Perch.Data.Control.TurnResultEvent(false, "success", 0.21, InputTokens: 900, OutputTokens: 240, DurationMs: 6100),
            new Perch.Data.Control.TaskUpdatedEvent("btest02", "failed", null),
            new Perch.Data.Control.TaskNotificationEvent(new Perch.Data.TaskNotification("btest02", "u3", "failed", testOut,
                "Background command \"Run the slow tests\" failed with exit code 1"), Delivered: false),
        };

        foreach (var dark in new[] { true, false })
        {
            var w = new Windows.SessionWindow(Theming.SessionPalette.For(dark)) { Width = 880, Height = 980 };
            w.FeedSampleForRender(cwd, "Start the dev server and watch the build, then run the slow tests.", events);
            // Pose the tasks as running for a while, so the elapsed labels read like a real session.
            var tracker = w.ConversationForRender.BackgroundTasks;
            var now = DateTime.UtcNow;
            tracker.Get("bdev01")!.StartedUtc = now.AddSeconds(-134);
            tracker.Get("bmon03")!.StartedUtc = now.AddSeconds(-121);
            tracker.Get("bmon03")!.EventCount = 2;
            tracker.Get("btest02")!.StartedUtc = now.AddSeconds(-118);
            tracker.Get("btest02")!.EndedUtc = now.AddSeconds(-31);
            w.ShowTasksForRender();
            w.Show();
            void Shot(string file)
            {
                // The cards read their output tails off the UI thread; let those land before capturing.
                for (int i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(15); }
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                if (w.CaptureRenderedFrame() is { } frame)
                {
                    using var fs = File.Create(Path.Combine(outDir, file));
                    frame.Save(fs);
                }
            }
            Shot(dark ? "session_bgtasks_1x.png" : "session_bgtasks_light_1x.png");
            w.RevealBackgroundTaskForRender("bdev01");
            Shot(dark ? "session_bgtasks_open_1x.png" : "session_bgtasks_open_light_1x.png");
            w.Close();
        }
    }

    // An async agent that finished and handed back its report (docs/agent-report-notice-plan.md): the notice as a
    // collapsed card showing the report's gist, then clicked open to the report itself. The parent's reply follows.
    private static void RenderAgentReport(string outDir, string cwd)
    {
        const string report =
            "## Safety.Mobile: safety events and feature flags\n\n" +
            "Short answer: mobile only uses the V1 `/safety-events` API. There is no reference to V2 anywhere, and no " +
            "feature-flag system; it learns about the org from `GET /me`.\n\n" +
            "### Where a setting would go\n\n" +
            "- `src/composables/api/meApi/types.ts` holds the `/me` response, next to `impersonationEnabled`.\n" +
            "- `src/composables/useCurrentUser.ts` caches it per profile, so it works offline.\n\n" +
            "| Area | Uses |\n|---|---|\n| Events | V1 only |\n| Actions | V1 and V2 owners |\n\n" +
            "### Navigation entry points\n\n" +
            "- The tab bar's Events tab, and the centre **New** button when the user can submit events or actions.\n" +
            "- Home's \"report an event\" tile, and the Needs-attention row.\n" +
            "- Routes `/tabs/events`, `/submit/:eventTypeId`, `/events/:id` and its actions and linked items.\n\n" +
            "None of the routes have flag or permission guards today. Gating is done in the UI with `can()`, so a new " +
            "event-model setting would gate the same entry points the permissions already do.\n\n" +
            "### Offline sync\n\n" +
            "The events outbox, the sync status page and the local-data clear all touch events, and the home page " +
            "preloads the event collections. A V2 switch would need each of them to pick the right collection.";
        var events = new List<Perch.Data.Control.SessionEvent>
        {
            new Perch.Data.Control.SessionInitEvent("a1b2c3d4-0000-4000-8000-000000000000", "claude-opus-5", "auto", 18),
            new Perch.Data.Control.AssistantTextEvent("I'll survey the mobile app in the background while I read the API side."),
            new Perch.Data.Control.ToolUseEvent("u1", "Agent", "Survey Mobile event usage",
                "{\"description\":\"Survey Mobile event usage\",\"subagent_type\":\"Explore\",\"run_in_background\":true}"),
            new Perch.Data.Control.TaskStartedEvent("a362b6a7", "u1", "local_agent", "Survey Mobile event usage", true, false),
            new Perch.Data.Control.ToolResultEvent("u1", "Async agent launched successfully.", false,
                new Perch.Data.Control.BackgroundLaunch("a362b6a7", Perch.Data.BackgroundTaskKind.Agent)),
            new Perch.Data.Control.AssistantTextEvent("The survey is running. I'll write the plan once it reports back."),
            new Perch.Data.Control.TurnResultEvent(false, "success", 0.12, InputTokens: 600, OutputTokens: 120, DurationMs: 4200),
            new Perch.Data.Control.AgentReportEvent(null, "u1", report),
            new Perch.Data.Control.TaskUpdatedEvent("a362b6a7", "completed", null),
            new Perch.Data.Control.TaskNotificationEvent(new Perch.Data.TaskNotification("a362b6a7", "u1", "completed", null,
                "Agent finished"), Delivered: false),
            new Perch.Data.Control.SessionInitEvent("a1b2c3d4-0000-4000-8000-000000000000", "claude-opus-5", "auto", 18),
            new Perch.Data.Control.AssistantTextEvent(
                "The Mobile survey is back: it only uses V1 and has no flag system, so a new `/me` field is the natural switch."),
            new Perch.Data.Control.TurnResultEvent(false, "success", 0.09, InputTokens: 700, OutputTokens: 90, DurationMs: 3100),
        };

        foreach (var dark in new[] { true, false })
        {
            var w = new Windows.SessionWindow(Theming.SessionPalette.For(dark)) { Width = 880, Height = 900 };
            w.FeedSampleForRender(cwd, "Survey the mobile app's event usage in the background, then plan the flags.", events);
            var task = w.ConversationForRender.BackgroundTasks.Get("a362b6a7")!;
            task.StartedUtc = DateTime.UtcNow.AddSeconds(-85);
            task.EndedUtc = DateTime.UtcNow;
            w.Show();
            void Shot(string file)
            {
                for (int i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(15); }
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                if (w.CaptureRenderedFrame() is { } frame)
                {
                    using var fs = File.Create(Path.Combine(outDir, file));
                    frame.Save(fs);
                }
            }
            Shot(dark ? "session_agent_report_1x.png" : "session_agent_report_light_1x.png");
            w.OpenReportsForRender();
            Shot(dark ? "session_agent_report_open_1x.png" : "session_agent_report_open_light_1x.png");
            // Scrolled into the open report: its header pins to the top of the view, like any tall card's.
            Dispatcher.UIThread.RunJobs();
            if (w.ScrollIntoReportForRender(260))
                Shot(dark ? "session_agent_report_sticky_1x.png" : "session_agent_report_sticky_light_1x.png");
            w.Close();
        }
    }

    private static void RenderSessionWindow(string outDir)
    {
        const string cwd = @"C:\src\perch";
        const string prompt = "Add the {sessionId}.perch-lock sidecar so a normal claude can't hijack a session Perch already controls.";
        var events = new List<Perch.Data.Control.SessionEvent>
        {
            new Perch.Data.Control.SessionInitEvent("a1b2c3d4-0000-4000-8000-000000000000", "claude-opus-5", "acceptEdits", 18),
            new Perch.Data.Control.AssistantThinkingEvent(
                "The one place every owned session passes through is ControlledSessions.Register — writing the lock there " +
                "(and deleting on unregister) keeps it in lock-step with in-process ownership, and the hook's SessionStart can read it cross-process."),
            // A short burst of read-only exploration — folds into one "Searched for 2 patterns, read 1 file"
            // summary line (collapsed by default), demonstrating the terminal-style tool fold.
            new Perch.Data.Control.ToolUseEvent("e1", "Grep", "Searching SessionLock|Acquire",
                "{\"pattern\":\"SessionLock|Acquire\"}"),
            new Perch.Data.Control.ToolResultEvent("e1", "3 files", false),
            new Perch.Data.Control.ToolUseEvent("e2", "Glob", "Finding **/*Lock*.cs",
                "{\"pattern\":\"**/*Lock*.cs\"}"),
            new Perch.Data.Control.ToolResultEvent("e2", "2 files", false),
            new Perch.Data.Control.ToolUseEvent("e3", "Read", "Reading SessionLock.cs",
                "{\"file_path\":\"src/Perch.Core/Data/Control/SessionLock.cs\"}"),
            new Perch.Data.Control.ToolResultEvent("e3",
                "     1\tnamespace Perch.Data.Control;\n     2\t\n     3\tinternal static class SessionLock\n     4\t{\n     5\t}", false),
            new Perch.Data.Control.AssistantTextEvent(
                "Two small pieces. First, ownership becomes visible on disk — a sidecar beside the session JSON, " +
                "written when Perch takes a session and removed when it lets go:"),
            new Perch.Data.Control.ToolUseEvent("t0", "Read", "Reading ControlledSessions.cs",
                "{\"file_path\":\"src/Perch.Core/Data/Control/ControlledSessions.cs\"}"),
            new Perch.Data.Control.ToolResultEvent("t0",
                "     1\tusing System.Collections.Concurrent;\n     2\t\n     3\tnamespace Perch.Data.Control;\n     4\t\n" +
                "     5\tinternal static class ControlledSessions\n     6\t{\n     7\t    private static readonly ConcurrentDictionary<string, string> _owned = new();\n     8\t}", false),
            new Perch.Data.Control.ToolUseEvent("t1", "Edit", "Editing ControlledSessions.cs",
                "{\"file_path\":\"src/Perch.Core/Data/Control/ControlledSessions.cs\",\"old_string\":\"public static void Register(string id, string cwd)\\n{\\n    _owned[id] = cwd;\\n}\",\"new_string\":\"public static void Register(string id, string cwd)\\n{\\n    _owned[id] = cwd;\\n    SessionLock.Acquire(id, cwd);   // writes {id}.perch-lock\\n}\"}"),
            new Perch.Data.Control.ToolResultEvent("t1", "The file ControlledSessions.cs has been updated.", false),
            new Perch.Data.Control.AssistantTextEvent(
                "Then the hook checks it at `SessionStart` and warns — fail-open, so it never wedges a session:"),
            new Perch.Data.Control.ToolUseEvent("t2", "Bash", "Running: dotnet test", "{\"command\":\"dotnet test\"}"),
            new Perch.Data.Control.ToolResultEvent("t2",
                "Passed!  -  Failed: 0, Passed: 950, Skipped: 1  ·  19s\n\nRestored Perch.Core.csproj (in 412 ms).\nPerch.Tests -> bin/Debug/net10.0/Perch.Tests.dll\nDuration: 19.2s", false),
            new Perch.Data.Control.AssistantTextEvent(
                "Lock lifecycle is wired: written on ownership, deleted on exit, and swept by `perch-hook cleanup`. " +
                "Want me to commit it?\n\n```csharp\npublic static bool Acquire(string sessionId, string cwd)\n{\n    if (HeldByOther(sessionId) is not null) return false;\n    File.WriteAllText(PathFor(sessionId), Describe(cwd));\n    return true;\n}\n```"),
            new Perch.Data.Control.ToolUseEvent("t3", "Bash", "Running: git commit -am \"Add {sessionId}.perch-lock ownership sidecar\"",
                "{\"command\":\"git commit -am \\\"Add {sessionId}.perch-lock ownership sidecar\\\"\"}"),
            new Perch.Data.Control.PermissionRequestEvent("req-1", "Bash", "git commit",
                "{\"command\":\"git commit -am \\\"Add {sessionId}.perch-lock ownership sidecar\\\"\"}", "acceptEdits"),
            // The latest message's prompt size (occupancy is read per message, not off the result), so the
            // context bar has something to show: ~62% of a 1M window, past the default yellow threshold.
            new Perch.Data.Control.AssistantUsageEvent(620_200),
            // A completed turn's usage: a big cached prefix with a little fresh input and output.
            new Perch.Data.Control.TurnResultEvent(false, "success", 0.42, InputTokens: 1200, OutputTokens: 820,
                DurationMs: 5400, CacheReadTokens: 617_000, CacheCreationTokens: 2_000),
        };

        // Sample attachments on the user's message (a pasted image + a dropped file) and a couple of the
        // overlay's enabled quick actions, so the composer toolbar and the attachment chips are captured.
        var sampleAttachments = new List<Perch.Data.Control.MessageAttachment>
        {
            new() { Kind = Perch.Data.Control.AttachmentKind.Image, Path = @"C:\shots\error-dialog.png", MediaType = "image/png" },
            new() { Kind = Perch.Data.Control.AttachmentKind.File, Path = @"C:\src\perch\build.log" },
        };
        var sampleActions = new List<Windows.ComposerAction>
        {
            new("", "Project note", _ => { }, GlyphFactory: brush => new Views.NoteGlyph(brush)),
            new("", "PR #128 · Open — open on GitHub", _ => { },
                GlyphFactory: _ => new Views.PrGlyph(Perch.Data.PrState.Open, Perch.Data.PrChecksRollup.Passing)),
            new("", "SFTY-1234 — open in Jira", _ => { }, GlyphFactory: _ => new Views.JiraGlyph()),
            new("", "External notifications on for this session — click to turn off", _ => { },
                GlyphFactory: _ => new Views.MailGlyph()),
            new("", "Remote-controlled — click for the QR code", _ => { }, GlyphFactory: _ => new Views.RemoteGlyph()),
            new("", "Artifacts (2) — open on claude.ai", _ => { }, GlyphFactory: _ => new Views.ArtifactGlyph()),
            new("", "Markdown files this session produced", _ => { }, GlyphFactory: _ => new Views.MarkdownGlyph()),
        };

        Capture(Theming.SessionPalette.For(dark: true), "session_window_1x.png", events);
        Capture(Theming.SessionPalette.For(dark: false), "session_window_light_1x.png", events);
        // Ctrl+= twice: the whole window at 125%, re-laid out to the scaled size.
        Capture(Theming.SessionPalette.For(dark: true), "session_zoomed_1x.png", events, zoom: 1.25);

        // Background sub-agents: the header tabs and the chips at the foot of the chat, then one agent's tab open —
        // its transcript read-only, the composer swapped for the note.
        var agents = new List<Perch.Data.SubAgent>
        {
            new("a1", "Explore the auth flow", "Explore", Activity: "Reading OAuthCallback.cs"),
            new("t1", "teammate", "general-purpose", IsTeammate: true, Name: "arch-explorer", Color: "blue",
                Activity: "Searching: TokenRefresh"),
            new("a2", "Map the test fixtures", "general-purpose", Activity: "Running: dotnet test"),
        };
        var agentScene = new List<Perch.Data.Control.SessionEvent>
        {
            new Perch.Data.Control.AssistantTextEvent("I'll start from the callback handler and follow the token through."),
            new Perch.Data.Control.ToolUseEvent("g1", "Grep", "Searching OAuthCallback", "{\"pattern\":\"OAuthCallback\"}"),
            new Perch.Data.Control.ToolResultEvent("g1", "4 files", false),
            new Perch.Data.Control.ToolUseEvent("g2", "Read", "Reading OAuthCallback.cs",
                "{\"file_path\":\"src/Perch.Core/Data/Social/OAuthCallback.cs\"}"),
        };
        foreach (var dark in new[] { true, false })
        {
            var w = new Windows.SessionWindow(Theming.SessionPalette.For(dark)) { Width = 880, Height = 980 };
            w.FeedSampleForRender(cwd, prompt, events);
            w.SetComposerActions(sampleActions);
            w.ShowAgentsForRender(agents);
            w.Show();
            void Shot(string file)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                if (w.CaptureRenderedFrame() is { } frame)
                {
                    using var fs = File.Create(Path.Combine(outDir, file));
                    frame.Save(fs);
                }
            }
            Shot(dark ? "session_agents_1x.png" : "session_agents_light_1x.png");
            w.OpenAgentSampleForRender("a1", "Explore the auth flow: trace how the OAuth callback stores the token.", agentScene);
            Shot(dark ? "session_agent_tab_1x.png" : "session_agent_tab_light_1x.png");
            w.Close();
        }

        RenderBackgroundTasks(outDir, cwd);
        RenderAgentReport(outDir, cwd);

        // A resumed session opened dormant (session recovery D4): its history shows, the composer takes input, and
        // the note above it says Claude starts on the first send — with what that send re-sends (cold cache).
        var dormantEstimate = Perch.Data.Control.ResumeEstimate.Compute(
            142_000, new Perch.Data.ContextWindowInfo(1_000_000, "claude-opus-5-5", Perch.Data.ContextWindowSource.Assumed),
            TimeSpan.FromHours(14));
        // A finished turn, as a transcript would hold it (permission prompts aren't recorded, so a dormant session
        // never shows a live card).
        var dormantScene = new List<Perch.Data.Control.SessionEvent>
        {
            new Perch.Data.Control.SessionInitEvent("a1b2c3d4-0000-4000-8000-000000000000", "claude-opus-5", "acceptEdits", 18),
            new Perch.Data.Control.ToolUseEvent("d1", "Read", "Reading SessionLock.cs",
                "{\"file_path\":\"src/Perch.Core/Data/Control/SessionLock.cs\"}"),
            new Perch.Data.Control.ToolResultEvent("d1", "     1\tnamespace Perch.Data.Control;", false),
            new Perch.Data.Control.AssistantTextEvent(
                "The lock lifecycle is wired: written on ownership, deleted on exit, and swept by `perch-hook cleanup`. " +
                "Next up is the SessionStart warning — want me to carry on?"),
            new Perch.Data.Control.TurnResultEvent(false, "success", 0.42, InputTokens: 3200, OutputTokens: 820, DurationMs: 19000),
        };
        foreach (var dark in new[] { true, false })
        {
            var w = new Windows.SessionWindow(Theming.SessionPalette.For(dark)) { Width = 880, Height = 980 };
            w.FeedDormantSampleForRender(cwd, "a1b2c3d4-0000-4000-8000-000000000000", prompt, dormantScene, dormantEstimate);
            w.SetComposerActions(sampleActions);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (w.CaptureRenderedFrame() is { } frame)
            {
                using var fs = File.Create(Path.Combine(outDir, dark ? "session_dormant_1x.png" : "session_dormant_light_1x.png"));
                frame.Save(fs);
            }
            w.Close();
        }

        // A short scene so the user's message — with its attachment chips (a pasted image + a dropped file) —
        // sits in view at the top rather than scrolled off a long thread.
        var attachScene = new List<Perch.Data.Control.SessionEvent>
        {
            new Perch.Data.Control.SessionInitEvent("a1b2c3d4-0000-4000-8000-000000000000", "claude-opus-5", "acceptEdits", 18),
            new Perch.Data.Control.AssistantTextEvent(
                "Got it — I can see the crash in the screenshot and the stack trace in build.log. " +
                "It's a null deref in the placement math; I'll patch `PlacementMath.Normalize` and add a guard."),
            new Perch.Data.Control.TurnResultEvent(false, "success", 0.08, InputTokens: 900, OutputTokens: 120, DurationMs: 1800),
        };
        Capture(Theming.SessionPalette.For(dark: true), "session_attachments_1x.png", attachScene, "Here's the crash and the log:", sampleAttachments);

        // Claude asking the user something (AskUserQuestion) — a question card with pickable options, not a
        // permission gate — plus an already-answered one above it as its receipt.
        const string askInput =
            """{"questions":[{"question":"How much version history do you want? V1 actually only keeps a two-slot model, so a full browsable timeline would be new ground.","header":"History depth","options":[{"label":"Full browsable history","description":"A version timeline: v1..vN all viewable, with an active draft. You can open/preview any past published version and roll a new draft from it."},{"label":"V1 two-slot model","description":"Exactly like V1: latest-published + one draft, shown as chips and a non-interactive version badge. Simpler; no timeline browser."}],"multiSelect":false},{"question":"Any toppings?","header":"Extras","options":[{"label":"Nuts","description":""},{"label":"Honey","description":""},{"label":"Yoghurt","description":""}],"multiSelect":true}]}""";
        var askEvents = new List<Perch.Data.Control.SessionEvent>
        {
            new Perch.Data.Control.SessionInitEvent("a1b2c3d4-0000-4000-8000-000000000000", "claude-opus-5", "default", 18),
            new Perch.Data.Control.AssistantTextEvent("Happy to. Quick check first:"),
            new Perch.Data.Control.ToolUseEvent("q1", "AskUserQuestion", "Asking: Which would you like, an apple or a banana?", askInput),
            new Perch.Data.Control.PermissionRequestEvent("req-q1", "AskUserQuestion", "", askInput, null),
        };
        Capture(Theming.SessionPalette.For(dark: true), "session_question_1x.png", askEvents, "Ask me to pick between an apple and a banana");

        // Plan mode (ExitPlanMode) — Claude presenting a plan to carry out, as a first-class approval card
        // (Approve / Approve & accept-edits / Keep planning), the plan rendered as markdown.
        const string planInput =
            """{"plan":"## Plan\n\nAdd the `{sessionId}.perch-lock` ownership sidecar:\n\n1. **Write the lock** in `ControlledSessions.Register` (delete on unregister) so ownership is visible on disk.\n2. **Guard at `SessionStart`** in `perch-hook`: if a normal `claude` opens a locked id, warn (fail-open).\n3. **Sweep stale locks** in `perch-hook cleanup` and at tray start.\n\nI'll add unit tests for `SessionLock.Acquire`/`HeldByOther` alongside."}""";
        var planEvents = new List<Perch.Data.Control.SessionEvent>
        {
            new Perch.Data.Control.SessionInitEvent("a1b2c3d4-0000-4000-8000-000000000000", "claude-opus-5", "plan", 18),
            new Perch.Data.Control.AssistantTextEvent("Here's how I'd approach the ownership sidecar."),
            new Perch.Data.Control.ToolUseEvent("p1", "ExitPlanMode", "Presenting a plan", planInput),
            new Perch.Data.Control.PermissionRequestEvent("req-p1", "ExitPlanMode", "", planInput, "acceptEdits"),
        };
        Capture(Theming.SessionPalette.For(dark: true), "session_plan_1x.png", planEvents, "Plan out the perch-lock sidecar");

        // The /usage overlay: account rate-limit windows as labelled bars with reset countdowns — 5-hour
        // session, weekly (all models), a model-scoped weekly bucket, and monthly extra-usage spend.
        var usageNow = DateTime.Now;
        var usage = new Perch.Data.UsageInfo(
            FiveHourPercent: 47, SevenDayPercent: 72,
            FiveHourResetsAt: usageNow.AddHours(2).AddMinutes(38), SevenDayResetsAt: usageNow.AddDays(3).AddHours(5),
            LastUpdated: usageNow.AddMinutes(-1), Ok: true, Error: null)
        {
            Scoped = new[] { new Perch.Data.ScopedUsage("Opus", 88, usageNow.AddDays(3).AddHours(5)) },
            ExtraUsage = new Perch.Data.ExtraUsageInfo(true, 12.5m, 100m, "AUD", 2, false),
        };
        CaptureUsage(Theming.SessionPalette.For(dark: true), "session_usage_1x.png", usage);
        CaptureUsage(Theming.SessionPalette.For(dark: false), "session_usage_light_1x.png", usage);

        // Rewind mode (docs/session-rewind-plan.md, R3): two later turns, the middle prompt picked, so the line sits
        // above it and the last turn is dimmed; the bar shows a dry-run code preview. Then one where code can't rewind.
        var rewindTurns = new List<(string, IReadOnlyList<Perch.Data.Control.SessionEvent>)>
        {
            ("Now add a test for the empty transcript case", new Perch.Data.Control.SessionEvent[]
            {
                new Perch.Data.Control.TurnResultEvent(false, "success", 0.01, InputTokens: 10, OutputTokens: 5, DurationMs: 100),
                new Perch.Data.Control.AssistantTextEvent("Added `ActiveLines_EmptyFile_KeepsNothing` beside the other chain tests."),
                new Perch.Data.Control.TurnResultEvent(false, "success", 0.02, InputTokens: 10, OutputTokens: 5, DurationMs: 100),
            }),
            ("Rename the helper to ReadLink and update the callers", new Perch.Data.Control.SessionEvent[]
            {
                new Perch.Data.Control.AssistantTextEvent("Renamed it and updated the three callers."),
                new Perch.Data.Control.TurnResultEvent(false, "success", 0.02, InputTokens: 10, OutputTokens: 5, DurationMs: 100),
            }),
        };
        CaptureRewind(Theming.SessionPalette.For(dark: true), "session_rewind_1x.png",
            new Perch.Data.Control.RewindFilesEvent("r", true, null, [@"C:\src\perch\src\Perch.Core\Data\TranscriptChain.cs", @"C:\src\perch\tests\Perch.Tests\TranscriptChainTests.cs"], 24, 6));
        CaptureRewind(Theming.SessionPalette.For(dark: false), "session_rewind_light_1x.png",
            new Perch.Data.Control.RewindFilesEvent("r", false, "No file checkpoint found for this message."));

        // A one-word prompt hovered: its copy and rewind buttons must sit outside the bubble, not over the word.
        {
            var w = new Windows.SessionWindow(Theming.SessionPalette.For(dark: true)) { Width = 880, Height = 600 };
            w.FeedSampleForRender(cwd, "again", [new Perch.Data.Control.AssistantTextEvent("Running it again now.")]);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var word = global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w)
                .OfType<SelectableTextBlock>().FirstOrDefault(t => t.Text == "again");
            if (word?.TranslatePoint(new Point(word.Bounds.Width / 2, word.Bounds.Height / 2), w) is { } at)
            {
                global::Avalonia.Headless.HeadlessWindowExtensions.MouseMove(w, at, global::Avalonia.Input.RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, "session_prompt_hover_1x.png"));
                frame.Save(fs);
            }
            w.Close();
        }

        void CaptureRewind(Theming.SessionPalette palette, string file, Perch.Data.Control.RewindFilesEvent preview)
        {
            var w = new Windows.SessionWindow(palette) { Width = 880, Height = 980 };
            w.FeedSampleForRender(cwd, prompt, events);
            w.ShowRewindForRender(rewindTurns, preview, selectFromEnd: 1);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
            w.Close();
        }

        // The /resume overlay: this project's sessions, one resumable under two accounts (its row carries the account
        // chip), then the same with every project shown.
        var resumeNow = DateTime.Now;
        var resumeRows = new List<Perch.Data.HistoryEntry>
        {
            new("11111111-0000-4000-8000-000000000001", "perch", cwd, "", resumeNow.AddMinutes(-40), false, 2_400_000, "Resume account switch"),
            new("11111111-0000-4000-8000-000000000002", "perch", cwd, "", resumeNow.AddHours(-5), false, 640_000),
            new("11111111-0000-4000-8000-000000000003", "acme-api", @"C:\work\acme-api", "", resumeNow.AddDays(-1), false, 1_100_000, "Billing webhook retries"),
        };
        var acmeAccount = new Perch.Data.AccountChoice(new Perch.Data.ClaudeConfigDir(@"C:\Users\me\.claude"),
            new Perch.Data.Org("acme") { Name = "Acme Corp" });
        // A second dir on the same org, so the chip reads "Acme Corp | work".
        var acmeWorkAccount = new Perch.Data.AccountChoice(new Perch.Data.ClaudeConfigDir(@"C:\Users\me\.claude-work") { CustomLabel = "work" },
            new Perch.Data.Org("acme") { Name = "Acme Corp" });
        var personalAccount = new Perch.Data.AccountChoice(new Perch.Data.ClaudeConfigDir(@"C:\Users\me\.claude-personal"),
            null, "me@example.com");
        var resumeAccounts = new Dictionary<string, Perch.Data.ResumeAccountSet>
        {
            [resumeRows[0].SessionId] = new(new[] { acmeAccount, acmeWorkAccount, personalAccount }, acmeWorkAccount)
                { All = new[] { acmeAccount, acmeWorkAccount, personalAccount } },
        };
        CaptureResume(Theming.SessionPalette.For(dark: true), "session_resume_1x.png", resumeRows, resumeAccounts, allProjects: false);
        CaptureResume(Theming.SessionPalette.For(dark: false), "session_resume_all_light_1x.png", resumeRows, resumeAccounts, allProjects: true);

        // The sign-in banner above the composer: amber while the process's access token and the account's login are
        // close, red once the access token has lapsed.
        {
            var at = DateTime.Now;
            CaptureAuthBanner(Theming.SessionPalette.For(dark: true), "session_auth_soon_1x.png",
                new Perch.Data.AuthExpiry(at.AddMinutes(3), at.AddDays(20)), new Perch.Data.AuthExpiry(at.AddHours(7), at.AddHours(30)));
            CaptureAuthBanner(Theming.SessionPalette.For(dark: true), "session_auth_expired_1x.png",
                new Perch.Data.AuthExpiry(at.AddMinutes(-40), at.AddDays(20)), new Perch.Data.AuthExpiry(at.AddHours(7), at.AddDays(20)));
            CaptureAuthBanner(Theming.SessionPalette.For(dark: false), "session_auth_soon_light_1x.png",
                new Perch.Data.AuthExpiry(at.AddMinutes(3), at.AddDays(20)), new Perch.Data.AuthExpiry(at.AddHours(7), at.AddHours(30)));
        }

        // The Ctrl+F find bar: a query washing the matching messages/tool cards, the current one outlined.
        CaptureFind(Theming.SessionPalette.For(dark: true), "session_find_1x.png", "session");
        CaptureFind(Theming.SessionPalette.For(dark: false), "session_find_light_1x.png", "session");

        // The composer holding a long, wrapping draft — the transparent-TextBox + coloured-overlay control has
        // regressed before (caret drift, then clipped lines), so capture it filled to eyeball that every line
        // renders, aligns, and the surface scrolls at its cap rather than growing without bound.
        var longDraft = string.Concat(System.Linq.Enumerable.Repeat(
            "asdf aj3eha3klh ak3jhakjfh 3kahe3kljhaf 3ejhalefh al3wjfhawl j3fhalwjhf h asdflhjsa dflhasdlf asdfha sdhfl this is a log. ", 12));
        CaptureComposer(Theming.SessionPalette.For(dark: true), "session_composer_long_1x.png", longDraft);
        // Slash-command drafts: a bare "/", a partial name, a known command (highlighted) and one with arguments.
        CaptureComposer(Theming.SessionPalette.For(dark: true), "session_composer_slash_bare_1x.png", "/");
        CaptureComposer(Theming.SessionPalette.For(dark: true), "session_composer_slash_partial_1x.png", "/con");
        CaptureComposer(Theming.SessionPalette.For(dark: true), "session_composer_slash_known_1x.png", "/context");
        CaptureComposer(Theming.SessionPalette.For(dark: true), "session_composer_slash_args_1x.png", "/compact keep the tests");
        // The same, typed keystroke by keystroke into the focused box so its caret shows: the caret must sit right
        // after the last glyph — a highlight run laid out wider than the box's own text (it once drew commands
        // semi-bold) pulls the caret back into the word. "image_backspace" then presses Backspace once: the whole
        // "[Image #1]" marker must go, leaving "see ".
        foreach (var (name, typed, backspaces) in new[]
                 {
                     ("bare", "/", 0), ("bare2", "/c", 0), ("command", "/release-notes", 0),
                     ("image", "see [Image #1] and /context", 0), ("image_backspace", "see [Image #1]", 1),
                 })
        {
            var w = new Windows.SessionWindow(Theming.SessionPalette.For(dark: true)) { Width = 880, Height = 980 };
            w.FeedSampleForRender(cwd, prompt, events);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            w.FocusComposerForRender();
            Dispatcher.UIThread.RunJobs();
            foreach (var ch in typed)
            {
                global::Avalonia.Headless.HeadlessWindowExtensions.KeyTextInput(w, ch.ToString());
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
            for (int i = 0; i < backspaces; i++)
            {
                global::Avalonia.Headless.HeadlessWindowExtensions.KeyPress(w, global::Avalonia.Input.Key.Back,
                    global::Avalonia.Input.RawInputModifiers.None, global::Avalonia.Input.PhysicalKey.Backspace, null);
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, $"session_composer_typed_{name}_1x.png"));
                frame.Save(fs);
            }
            w.Close();
        }

        // The launcher: folder chosen, model picker, and a recents list including a "live elsewhere" row.
        var now = DateTime.Now;
        var launcher = new Windows.SessionWindow(Theming.SessionPalette.For(dark: true)) { Width = 880, Height = 640 };
        launcher.ShowLauncherSampleForRender(cwd, new List<HistoryEntry>
        {
            new("s1", "perch", @"C:\src\perch", "", now.AddHours(-2), false, 84 * 1024, "git-tree refactor"),
            new("s2", "acme-api", @"C:\src\acme-api", "", now.AddMinutes(-1), true, 12 * 1024),
            new("s3", "landing-site", @"C:\src\landing-site", "", now.AddDays(-1), false, 1400 * 1024, "copy tweaks"),
        });
        launcher.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var launcherFrame = launcher.CaptureRenderedFrame();
        if (launcherFrame != null)
        {
            using var fs = File.Create(Path.Combine(outDir, "session_launcher_1x.png"));
            launcherFrame.Save(fs);
        }
        launcher.Close();

        RenderStreaming(outDir, cwd);
        RenderLongThread(outDir, cwd);
        ResumeBench.Run(outDir, cwd);
        RenderStickyHeaders(outDir, cwd);
        RenderDiffWrap(outDir, cwd);

        void Capture(Theming.SessionPalette palette, string file, List<Perch.Data.Control.SessionEvent> scene,
            string? userPrompt = prompt, IReadOnlyList<Perch.Data.Control.MessageAttachment>? attach = null,
            double zoom = Perch.Data.ViewZoom.Default)
        {
            var w = new Windows.SessionWindow(palette) { Width = 880, Height = 980 };
            w.FeedSampleForRender(cwd, userPrompt, scene, attach);
            w.SetComposerActions(sampleActions);
            w.SetZoom(zoom);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
            w.Close();
        }

        void CaptureUsage(Theming.SessionPalette palette, string file, Perch.Data.UsageInfo info)
        {
            var w = new Windows.SessionWindow(palette) { Width = 880, Height = 980 };
            w.FeedSampleForRender(cwd, prompt, events);
            w.ShowUsageOverlayForRender(info);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
            w.Close();
        }

        void CaptureResume(Theming.SessionPalette palette, string file, IReadOnlyList<Perch.Data.HistoryEntry> rows,
            IReadOnlyDictionary<string, Perch.Data.ResumeAccountSet> accounts, bool allProjects)
        {
            var w = new Windows.SessionWindow(palette) { Width = 880, Height = 980 };
            w.FeedSampleForRender(cwd, prompt, events);
            w.ShowResumeOverlayForRender(rows, accounts, allProjects);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
            w.Close();
        }

        void CaptureAuthBanner(Theming.SessionPalette palette, string file, Perch.Data.AuthExpiry process,
                               Perch.Data.AuthExpiry account)
        {
            var w = new Windows.SessionWindow(palette) { Width = 880, Height = 980 };
            w.FeedSampleForRender(cwd, prompt, events);
            w.UsageProvider = () => Perch.Data.UsageInfo.Empty with { Auth = account };
            w.ShowAuthBannerForRender(process, account);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
            w.Close();
        }

        void CaptureComposer(Theming.SessionPalette palette, string file, string draft)
        {
            var w = new Windows.SessionWindow(palette) { Width = 880, Height = 980 };
            w.FeedSampleForRender(cwd, prompt, events);
            w.SetComposerActions(sampleActions);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            w.SetComposerTextForRender(draft);   // after Show, so the box's template (and presenter) is up
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
            w.Close();
        }

        void CaptureFind(Theming.SessionPalette palette, string file, string query)
        {
            var w = new Windows.SessionWindow(palette) { Width = 880, Height = 980 };
            w.FeedSampleForRender(cwd, prompt, events);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            // Open find only after layout, so the search sees real effective-visibility (a collapsed thinking
            // body reads as hidden → one collapsed hit, a visible paragraph → a selected occurrence).
            w.ShowFindForRender(query);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
            w.Close();
        }
    }

    // A long assistant reply streamed live into the session window (CP22): captured mid-way through an open
    // fenced code block, so the streaming tail's rendering can be eyeballed. With PERCH_BENCH=1 it also streams
    // the whole reply in small deltas, one paced frame each, and prints the per-frame cost.
    private static void RenderStreaming(string outDir, string cwd)
    {
        var reply = LongStreamingReply();
        var init = new List<Perch.Data.Control.SessionEvent>
        {
            new Perch.Data.Control.SessionInitEvent("a1b2c3d4-0000-4000-8000-000000000000", "claude-opus-5", "default", 18),
        };

        // The capture: coarse deltas up to the middle of the trailing code block, then catch the reveal up.
        int codeMid = reply.IndexOf("```csharp", StringComparison.Ordinal) + 2400;
        var coarse = Chunk(reply[..codeMid], 400);
        var w = new Windows.SessionWindow(Theming.SessionPalette.For(dark: true)) { Width = 880, Height = 980 };
        w.FeedSampleForRender(cwd, "Walk me through the scan worker, step by step.", init);
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.StreamSampleForRender(coarse);
        w.StreamSampleForRender(Enumerable.Repeat("", 40).ToList());   // no new text: lets the reveal catch up
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        if (w.CaptureRenderedFrame() is { } frame)
        {
            using var fs = File.Create(Path.Combine(outDir, "session_streaming_1x.png"));
            frame.Save(fs);
        }
        w.Close();

        if (Environment.GetEnvironmentVariable("PERCH_BENCH") != "1") return;
        var fine = Chunk(reply, 24);
        var bench = new Windows.SessionWindow(Theming.SessionPalette.For(dark: true)) { Width = 880, Height = 980 };
        bench.FeedSampleForRender(cwd, "Walk me through the scan worker, step by step.", init);
        bench.Show();
        Dispatcher.UIThread.RunJobs();
        var ms = bench.StreamSampleForRender(fine);
        bench.Close();
        var sorted = ms.OrderBy(x => x).ToList();
        double P(double q) => sorted[Math.Min(sorted.Count - 1, (int)(q * sorted.Count))];
        Console.WriteLine($"streaming bench: {reply.Length:N0} chars in {ms.Count} frames - total {ms.Sum():N0} ms, " +
                          $"mean {ms.Average():N2} ms, p50 {P(0.5):N2}, p95 {P(0.95):N2}, p99 {P(0.99):N2}, max {sorted[^1]:N2} ms");
        // The frames spent inside the open code block (the last stretch) are the worst case for a naive tail.
        int fenceAt = reply.IndexOf("```csharp", StringComparison.Ordinal) / 24;
        var fence = ms.Skip(fenceAt).ToList();
        Console.WriteLine($"  inside the open fence: {fence.Count} frames - mean {fence.Average():N2} ms, max {fence.Max():N2} ms");

        // The leak check: the session outlives its windows by design, so opening and closing a window onto a
        // live (still-streaming) session ten times must leave none of those windows reachable from it.
        var session = Services.PerchSession.ForRender(cwd);
        session.Conversation.AddUserPrompt("Walk me through the scan worker, step by step.");
        session.Conversation.Apply(new Perch.Data.Control.TextDeltaEvent("Here's the whole pipeline, "));
        var windows = new List<WeakReference>();
        for (int i = 0; i < 10; i++) OpenAndClose(session, windows);
        // Avalonia keeps the most recently closed window reachable until another window opens (observed: without
        // this, exactly the last one survives, however many were opened), so open one more, untracked, first.
        OpenAndClose(session, new List<WeakReference>());
        session.Conversation.Apply(new Perch.Data.Control.TextDeltaEvent("one step at a time."));   // a delta after every close
        Dispatcher.UIThread.RunJobs();
        for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        var alive = Enumerable.Range(0, windows.Count).Where(i => windows[i].IsAlive).ToList();
        Console.WriteLine($"leak check: {alive.Count}/{windows.Count} closed session windows still reachable" +
                          (alive.Count > 0 ? $" (#{string.Join(", #", alive)})" : ""));

        // PF1: an open session window keeps several spinners under hidden ancestors; none of them may tick.
        var open = new Windows.SessionWindow(Theming.SessionPalette.For(dark: true)) { Width = 880, Height = 980 };
        open.Attach(session);
        open.Show();
        Dispatcher.UIThread.RunJobs();
        var spinners = open.GetVisualDescendants().OfType<Views.LoadingSpinner>().ToList();
        int hiddenTicking = spinners.Count(s => s.IsSpinning && !s.IsEffectivelyVisible);
        Console.WriteLine($"spinners: {spinners.Count} in an open session window, {spinners.Count(s => s.IsSpinning)} animating, " +
                          $"{hiddenTicking} animating while hidden");
        open.Close();

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void OpenAndClose(Services.PerchSession s, List<WeakReference> refs)
        {
            var win = new Windows.SessionWindow(Theming.SessionPalette.For(dark: true)) { Width = 880, Height = 980 };
            win.Attach(s);
            win.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            refs.Add(new WeakReference(win));
            win.Close();
            Dispatcher.UIThread.RunJobs();
        }

        static List<string> Chunk(string s, int n)
        {
            var list = new List<string>();
            for (int i = 0; i < s.Length; i += n) list.Add(s.Substring(i, Math.Min(n, s.Length - i)));
            return list;
        }
    }

    // A long controlled session (120 agentic turns) in the thread, scrolled to the middle: items far from the
    // viewport are dehydrated to placeholders and rebuilt as they come near, so the capture must show a fully
    // drawn thread (no blank gaps). With PERCH_BENCH=1 it also prints how much of the thread is built, the heap
    // with and without virtualization, and the cost of a streamed delta in a 200-tool turn (each flush used to
    // rebuild every tool card in the turn).
    private static void RenderLongThread(string outDir, string cwd)
    {
        bool bench = Environment.GetEnvironmentVariable("PERCH_BENCH") == "1";
        var p = SessionPalette.For(dark: true);

        var (w, thread) = Host(LongConversation(120));
        thread.Offset = new Vector(0, thread.Extent.Height / 2);
        Settle(w);
        if (w.CaptureRenderedFrame() is { } frame)
        {
            using var fs = File.Create(Path.Combine(outDir, "session_long_thread_1x.png"));
            frame.Save(fs);
        }
        if (bench)
        {
            Console.WriteLine($"long thread: mid-scroll built {Built(thread)}, extent {thread.Extent.Height:N0}");
            double extent = thread.Extent.Height;
            thread.JumpToTop();
            Settle(w);
            Console.WriteLine($"  after jump to top: built {Built(thread)}, extent {thread.Extent.Height:N0} (was {extent:N0})");
            thread.JumpToBottom();
            Settle(w);
            Console.WriteLine($"  after jump to bottom: built {Built(thread)}");

            // Ctrl+F in the long thread: a phrase from a few turns, and a one-letter query that matches everywhere.
            // Search time includes rebuilding what it must walk; a scroll frame repaints the highlights.
            foreach (var q in new[] { "Turn 7 is green", "e" })
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                int n = thread.Search(q);
                double searchMs = sw.Elapsed.TotalMilliseconds;
                string built = Built(thread);
                Settle(w);
                sw.Restart();
                for (int i = 0; i < 10; i++)
                {
                    thread.Offset = new Vector(0, Math.Max(0, thread.Offset.Y - 37));
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                }
                Console.WriteLine($"  find \"{q}\": {n} matches, search {searchMs:N0} ms (built {built}), " +
                                  $"scroll frame with matches {sw.Elapsed.TotalMilliseconds / 10:N1} ms");
                thread.ClearSearch();
                thread.JumpToBottom();
                Settle(w);
            }
        }
        Close(w, thread);
        if (!bench) return;

        // Heap held by a bound 120-turn thread at the tail, virtualized vs every item kept.
        foreach (var on in new[] { true, false })
        {
            SessionThreadView.VirtualizationEnabled = on;
            long before = GC.GetTotalMemory(forceFullCollection: true);
            var (hw, ht) = Host(LongConversation(120));
            long held = GC.GetTotalMemory(forceFullCollection: true) - before;
            Console.WriteLine($"  heap held, virtualization {(on ? "on " : "off")}: {held / 1024.0 / 1024.0:N1} MB, built {Built(ht)}");
            Close(hw, ht);
        }
        SessionThreadView.VirtualizationEnabled = true;

        // One assistant turn of 200 finished tool calls, then text deltas streaming into it: each delta's flush
        // walks the turn's parts, which must be near-free for the cards that didn't change.
        var conv = new Perch.Data.Control.SessionConversation();
        conv.AddUserPrompt("Run the whole migration.");
        for (int i = 0; i < 200; i++)
        {
            conv.Apply(new Perch.Data.Control.ToolUseEvent($"m{i}", "Bash", $"Running: step {i}", $"{{\"command\":\"step {i}\"}}"));
            conv.Apply(new Perch.Data.Control.ToolResultEvent($"m{i}", $"step {i} ok\nwrote {i * 3} rows\ntook {i % 9}ms", false));
        }
        var (dw, dt) = Host(conv);
        var ms = new List<double>();
        for (int i = 0; i < 200; i++)
        {
            conv.Apply(new Perch.Data.Control.TextDeltaEvent("word "));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Dispatcher.UIThread.RunJobs();
            ms.Add(sw.Elapsed.TotalMilliseconds);
        }
        Console.WriteLine($"  delta flush in a 200-tool turn: mean {ms.Average():N3} ms, max {ms.Max():N3} ms over {ms.Count} deltas");
        Close(dw, dt);

        (Window, SessionThreadView) Host(Perch.Data.Control.SessionConversation c)
        {
            var t = new SessionThreadView(p) { Cwd = cwd };
            var win = new Window { Width = 880, Height = 980, Background = p.Surface, Content = t };
            t.Bind(c);
            win.Show();
            Settle(win);
            return (win, t);
        }

        static void Settle(Window win)
        {
            for (int i = 0; i < 6; i++)
            {
                Dispatcher.UIThread.RunJobs();
                win.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
        }

        static void Close(Window win, SessionThreadView t)
        {
            t.Unbind();
            win.Close();
            Dispatcher.UIThread.RunJobs();
        }

        static string Built(SessionThreadView t) => $"{t.BuiltItems.Built}/{t.BuiltItems.Total} items";
    }

    // Sticky card headers (docs/sticky-card-headers-plan.md): the thread scrolled into the middle of a long Write diff
    // (one pinned row, dark and light), and into a Read card inside an opened fold (the fold's row with the card's under
    // it).
    private static void RenderStickyHeaders(string outDir, string cwd)
    {
        var content = string.Join("\\n", Enumerable.Range(1, 120).Select(i => $"    public static int Step{i}(int x) => x * {i};"));
        var read = string.Join("\n", Enumerable.Range(1, 40).Select(i => $"{i,6}\t    var line{i} = Compute(screen, {i});"));
        foreach (var (dark, suffix) in new[] { (true, ""), (false, "_light") })
        {
            var p = SessionPalette.For(dark);
            var conv = new Perch.Data.Control.SessionConversation();
            conv.AddUserPrompt("Generate the step table and check the placement maths.");
            conv.Apply(new Perch.Data.Control.ToolUseEvent("g1", "Grep", "Searching PlacementMath", "{\"pattern\":\"PlacementMath\"}"));
            conv.Apply(new Perch.Data.Control.ToolResultEvent("g1", "6 files", false));
            conv.Apply(new Perch.Data.Control.ToolUseEvent("r1", "Read", "Reading PlacementMath.cs",
                "{\"file_path\":\"src/Perch.Core/Data/PlacementMath.cs\"}"));
            conv.Apply(new Perch.Data.Control.ToolResultEvent("r1", read, false));
            conv.Apply(new Perch.Data.Control.AssistantTextEvent("The table is mechanical, so I'll write it in one go."));
            conv.Apply(new Perch.Data.Control.ToolUseEvent("w1", "Write", "Writing src/Perch.Core/Data/StepTable.cs",
                "{\"file_path\":\"src/Perch.Core/Data/StepTable.cs\",\"content\":\"" + content + "\"}"));
            conv.Apply(new Perch.Data.Control.ToolResultEvent("w1", "File created successfully.", false));
            conv.Apply(new Perch.Data.Control.AssistantTextEvent("Done: 120 steps, one per line."));
            conv.Apply(new Perch.Data.Control.TurnResultEvent(false, "success", 0.02, InputTokens: 1000, OutputTokens: 400, DurationMs: 9000));

            var thread = new SessionThreadView(p) { Cwd = cwd };
            var w = new Window { Width = 880, Height = 760, Background = p.Surface, Content = thread };
            thread.Bind(conv);
            w.Show();
            Settle(w);

            if (thread.ScrollIntoToolForRender("Write", 900)) Capture(w, $"session_thread_sticky{suffix}_1x.png");
            if (dark)
            {
                thread.ExpandAllForRender();
                Settle(w);
                if (thread.ScrollIntoToolForRender("Read", 160)) Capture(w, "session_thread_sticky_nested_1x.png");
            }
            thread.Unbind();
            w.Close();
            Dispatcher.UIThread.RunJobs();
        }

        void Capture(Window win, string file)
        {
            Settle(win);
            if (win.CaptureRenderedFrame() is not { } frame) return;
            using var fs = File.Create(Path.Combine(outDir, file));
            frame.Save(fs);
        }

        static void Settle(Window win)
        {
            for (int i = 0; i < 6; i++)
            {
                Dispatcher.UIThread.RunJobs();
                win.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
        }
    }

    // An Edit diff whose lines wrap, in dark and light: the +/- markers and change bands are painted beside and
    // behind one text block (DiffText), so each changed line must keep one marker and a band over every row it
    // wraps onto, a blank changed line must still get its band, and context and the MultiEdit separator get none.
    private static void RenderDiffWrap(string outDir, string cwd)
    {
        var input = new System.Text.Json.Nodes.JsonObject
        {
            ["file_path"] = "src/Perch.Core/Data/PlacementMath.cs",
            ["edits"] = new System.Text.Json.Nodes.JsonArray(
                new System.Text.Json.Nodes.JsonObject
                {
                    ["old_string"] = "public static Rect Place(Rect screen, Size size)\n{\n    var x = screen.Right - size.Width;\n\n    return new Rect(x, screen.Top, size.Width, size.Height);\n}",
                    ["new_string"] = "public static Rect Place(Rect screen, Size size)\n{\n    // Anchor to the nearest corner of the target monitor, keeping the distance from both edges the user chose, so a resolution change neither drifts the window inward nor pushes it off screen.\n    var x = Math.Clamp(screen.Right - size.Width - Margin, screen.Left, screen.Right - size.Width);\n    return new Rect(x, screen.Top + Margin, size.Width, size.Height);\n}",
                },
                new System.Text.Json.Nodes.JsonObject { ["old_string"] = "const double Margin = 8;", ["new_string"] = "const double Margin = 12;" }),
        }.ToJsonString();
        foreach (var (dark, suffix) in new[] { (true, ""), (false, "_light") })
        {
            var p = SessionPalette.For(dark);
            var conv = new Perch.Data.Control.SessionConversation();
            conv.AddUserPrompt("Keep the corner distance when the monitor changes.");
            conv.Apply(new Perch.Data.Control.ToolUseEvent("m1", "MultiEdit", "Editing PlacementMath.cs", input));
            conv.Apply(new Perch.Data.Control.ToolResultEvent("m1", "Applied 2 edits.", false));
            conv.Apply(new Perch.Data.Control.AssistantTextEvent("Done: the window keeps its corner distance."));
            conv.Apply(new Perch.Data.Control.TurnResultEvent(false, "success", 0.01, InputTokens: 1000, OutputTokens: 200, DurationMs: 4000));

            var thread = new SessionThreadView(p) { Cwd = cwd };
            var w = new Window { Width = 700, Height = 640, Background = p.Surface, Content = thread };
            thread.Bind(conv);
            w.Show();
            for (int i = 0; i < 6; i++)
            {
                Dispatcher.UIThread.RunJobs();
                w.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
            if (w.CaptureRenderedFrame() is { } frame)
            {
                using var fs = File.Create(Path.Combine(outDir, $"session_diff_wrap{suffix}_1x.png"));
                frame.Save(fs);
            }
            thread.Unbind();
            w.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    // A long agentic session: each turn a prompt, a thought, a folded Grep+Read, prose, an edit with its diff, a
    // test run, and a closing line — the shape that made long controlled sessions heavy.
    private static Perch.Data.Control.SessionConversation LongConversation(int turns)
    {
        const string edit = "{\"file_path\":\"src/Perch.Core/Data/PlacementMath.cs\",\"old_string\":\"var dip = px / scale;\\nreturn Clamp(dip);\",\"new_string\":\"var dip = Math.Round(px / scale);\\nreturn Clamp(dip, bounds);\"}";
        var read = string.Join("\n", Enumerable.Range(1, 40).Select(i => $"{i,6}\t    var line{i} = Compute(screen, {i});"));
        var tests = "Passed!  -  Failed: 0, Passed: 2238, Skipped: 1  ·  58s\n\n" +
                    string.Join("\n", Enumerable.Range(1, 12).Select(i => $"  PlacementMathTests.Case{i} [OK]"));
        var conv = new Perch.Data.Control.SessionConversation();
        for (int t = 1; t <= turns; t++)
        {
            conv.AddUserPrompt($"Turn {t}: tighten the placement maths for monitor {t % 4} and re-run the tests.");
            conv.Apply(new Perch.Data.Control.AssistantThinkingEvent(
                $"Turn {t}: the clamp runs before the DPI conversion, so a shrunken screen pulls the window inward; " +
                "converting first and clamping against the target bounds keeps the corner distance."));
            conv.Apply(new Perch.Data.Control.ToolUseEvent($"g{t}", "Grep", "Searching PlacementMath", "{\"pattern\":\"PlacementMath\"}"));
            conv.Apply(new Perch.Data.Control.ToolResultEvent($"g{t}", "6 files", false));
            conv.Apply(new Perch.Data.Control.ToolUseEvent($"r{t}", "Read", "Reading PlacementMath.cs",
                "{\"file_path\":\"src/Perch.Core/Data/PlacementMath.cs\"}"));
            conv.Apply(new Perch.Data.Control.ToolResultEvent($"r{t}", read, false));
            conv.Apply(new Perch.Data.Control.AssistantTextEvent(
                $"**Turn {t}.** The drift comes from `PlacementMath.Normalize` rounding late. Two changes:\n\n" +
                "1. Round the DIP offset as soon as it's converted.\n2. Clamp against the target monitor's bounds, not the primary's.\n\n" +
                "```csharp\nvar dip = Math.Round(px / scale);\nreturn Clamp(dip, bounds);\n```"));
            conv.Apply(new Perch.Data.Control.ToolUseEvent($"e{t}", "Edit", "Editing PlacementMath.cs", edit));
            conv.Apply(new Perch.Data.Control.ToolResultEvent($"e{t}", "The file has been updated.", false));
            conv.Apply(new Perch.Data.Control.ToolUseEvent($"b{t}", "Bash", "Running: dotnet test", "{\"command\":\"dotnet test\"}"));
            conv.Apply(new Perch.Data.Control.ToolResultEvent($"b{t}", tests, false));
            conv.Apply(new Perch.Data.Control.AssistantTextEvent($"Turn {t} is green — the corner distance now survives a resolution change."));
            conv.Apply(new Perch.Data.Control.TurnResultEvent(false, "success", 0.01 * t, InputTokens: 1000, OutputTokens: 400, DurationMs: 9000));
        }
        return conv;
    }

    // ~30 KB of typical assistant prose: headed steps with inline code and file references, a few lists and
    // tables, and a long fenced code block last (the case that used to be re-highlighted on every frame).
    private static string LongStreamingReply()
    {
        var sb = new System.Text.StringBuilder("Here's the whole pipeline, one step at a time.\n\n");
        for (int i = 1; i <= 40; i++)
        {
            sb.Append($"### Step {i}\n\n");
            sb.Append($"Step {i} hands its batch to `TranscriptFold.Advance`, which reads only `[offset, EOF)` and feeds " +
                      "every registered folder once. A folder that throws is skipped for that line so it can't starve " +
                      "the others, and the consumed offset only moves past whole lines. See `src/Perch.Core/Data/TranscriptFold.cs` " +
                      "for the details, and **don't** re-read the file from the start.\n\n");
            if (i % 8 == 0)
                sb.Append("- the watcher requests a scan\n- the trigger coalesces the burst\n- the worker scans once\n" +
                          "- alerts post to the UI thread in order\n- the overlay updates last\n\n");
            if (i % 10 == 0)
            {
                sb.Append("| Reader | Before | After |\n|---|---:|---:|\n");
                for (int r = 0; r < 12; r++) sb.Append($"| reader {r} | {700 + r * 13} ms | {2 + r * 0.1:0.0} ms |\n");
                sb.Append('\n');
            }
        }
        sb.Append("And the worker itself:\n\n```csharp\n");
        for (int l = 0; l < 250; l++)
            sb.Append($"    if (_pending.TryDequeue(out var job{l})) {{ job{l}.Run(); Interlocked.Increment(ref _done); }} // {l}\n");
        sb.Append("```\n\nThat's the lot.\n");
        return sb.ToString();
    }

    internal const string MermaidSample =
        "## Flowchart\n\n" +
        "```mermaid\nflowchart TD\n" +
        "    A[Prompt arrives] --> B{Needs a tool?}\n" +
        "    B -->|yes| C[Ask for permission]\n" +
        "    B -->|no| D([Reply])\n" +
        "    C --> E[(Transcript)]\n" +
        "    C -. denied .-> D\n" +
        "    E --> F((Done))\n" +
        "    F -->|next turn| A\n" +
        "    subgraph Hooks\n" +
        "        H1[/PreToolUse/] --> H2[\\PostToolUse\\]\n" +
        "    end\n" +
        "    C --> H1\n" +
        "    H2 --> E\n" +
        "```\n\n" +
        "## Left to right\n\n" +
        "```mermaid\ngraph LR\n" +
        "    subgraph Perch\n" +
        "        direction LR\n" +
        "        tray[Tray app] ==> overlay{{Overlay}}\n" +
        "        subgraph Core\n" +
        "            reader[Readers] --- stats[Stats]\n" +
        "        end\n" +
        "    end\n" +
        "    hook>perch-hook] --> tray & reader\n" +
        "    claude[Claude Code] -- writes --> hook\n" +
        "    claude --o Core\n" +
        "    overlay --x user((You))\n" +
        "```\n\n" +
        "## Sequence\n\n" +
        "```mermaid\nsequenceDiagram\n" +
        "    autonumber\n" +
        "    actor U as You\n" +
        "    participant P as Perch\n" +
        "    participant C as Claude Code\n" +
        "    U->>+P: Open a session\n" +
        "    P->>+C: stream-json start\n" +
        "    loop every turn\n" +
        "        C-->>P: assistant record\n" +
        "        P->>P: render thread\n" +
        "    end\n" +
        "    alt needs permission\n" +
        "        C->>U: permission card\n" +
        "        Note right of U: Approve or deny\n" +
        "    else auto-approved\n" +
        "        C-)P: tool result\n" +
        "    end\n" +
        "    Note over P,C: The session stays open after the window closes\n" +
        "    C-->>-P: result\n" +
        "    P-->>-U: done\n" +
        "```\n\n" +
        "## Not drawn yet\n\n" +
        "```mermaid\npie title Tokens\n    \"Input\" : 42\n    \"Output\" : 58\n```\n";

    internal const string MermaidErSample =
        "## Attributes\n\n" +
        "```mermaid\nerDiagram\n" +
        "    CUSTOMER ||--o{ ORDER : places\n" +
        "    ORDER ||--|{ LINE-ITEM : contains\n" +
        "    PRODUCT ||..o{ LINE-ITEM : \"ordered in\"\n" +
        "    CUSTOMER {\n" +
        "        string id PK\n" +
        "        string name\n" +
        "        string email UK \"login\"\n" +
        "    }\n" +
        "    ORDER {\n" +
        "        int number PK\n" +
        "        string customerId FK\n" +
        "        date placed\n" +
        "    }\n" +
        "    LINE-ITEM {\n" +
        "        int orderNumber PK, FK\n" +
        "        string productCode PK, FK\n" +
        "        int quantity\n" +
        "    }\n" +
        "    CUSTOMER only one to zero or more ADDRESS : \"ships to\"\n" +
        "```\n\n" +
        "## Relationships only\n\n" +
        "```mermaid\n" + MermaidChecklistEr + "```\n";

    // A relationship-heavy schema with a self-relationship: the ER page's second block and the fullscreen viewer's capture.
    internal const string MermaidChecklistEr =
        "erDiagram\n" +
        "    CHECKLIST ||--o{ CHECKLIST_ITEM : contains\n" +
        "    CHECKLIST }o--|| RESPONSE_TYPE : \"default response type\"\n" +
        "    CHECKLIST_ITEM }o--o| RESPONSE_TYPE : \"per-item type (multi-response mode)\"\n" +
        "    CHECKLIST_ITEM }o--o| CHECKLIST_ITEM : \"parent (activation condition)\"\n" +
        "    RESPONSE_TYPE ||--o{ RESPONSE_TYPE_OPTION : offers\n" +
        "    CHECKLIST_ITEM ||--o{ RESPONSE_ACTION : \"default corrective action\"\n" +
        "    CHECKLIST_ITEM }o--o{ CONDITION : \"tagged with\"\n" +
        "    CHECKLIST_ITEM }o--o| SHARED_DOCUMENT : \"supporting document\"\n" +
        "    EVENT }o--o| CHECKLIST : \"assigned (at most one)\"\n" +
        "    EVENT ||--o{ EVENT_CHECKLIST_ROW : \"instantiated rows\"\n" +
        "    EVENT_CHECKLIST_ROW }o--|| CHECKLIST_ITEM : \"answers\"\n" +
        "    EVENT_CHECKLIST_ROW }o--o| RESPONSE_TYPE_OPTION : \"selected option\"\n" +
        "    EVENT_CHECKLIST_ROW ||--o{ EVENT_CHECKLIST_DOCUMENT : attachments\n" +
        "    EVENT_CHECKLIST_ROW ||--o{ ACTION_CHECKLIST_LINK : \"actions raised\"\n" +
        "    ACTION_CHECKLIST_LINK }o--|| EVENT_ACTION : links\n" +
        "    ACTION_CHECKLIST_LINK }o--o| RESPONSE_ACTION : \"triggered by\"\n";

    private static void RenderMermaid(string outDir)
    {
        RenderMermaidPage(outDir, MermaidSample, "mermaid", 760, 2150);
        // Wide enough that the relationship-heavy chart renders at full size rather than scaled to the column.
        RenderMermaidPage(outDir, MermaidErSample, "mermaid_er", 1150, 1420);
        RenderMermaidViewer(outDir);
    }

    // The markdown viewer's preview style, light or dark, and the paper it sits on.
    private static (MarkdownStyle Style, IBrush Paper) MermaidPreviewStyle(bool light)
    {
        var p = light ? Windows.MarkdownWindow.MdTheme.Light() : Windows.MarkdownWindow.MdTheme.Dark();
        return (new MarkdownStyle(
            Fg: p.Fg, Muted: p.Muted, Title: p.Title, Link: p.Accent,
            CodeFg: p.Code, CodeBg: p.CodeBg, QuoteBar: p.Border, Rule: p.Separator,
            TableBorder: p.Border, TableHeaderBg: p.CodeBg,
            Syntax: light ? CodeSyntax.Light() : CodeSyntax.Dark()), p.Paper);
    }

    // The fullscreen diagram viewer: fitted on open, then zoomed in about a point (the toolbar's readout follows), in
    // light and dark.
    private static void RenderMermaidViewer(string outDir)
    {
        var diagram = Perch.Data.Mermaid.MermaidParser.Parse(MermaidChecklistEr).Diagram!;
        foreach (var light in new[] { true, false })
        {
            var (style, paper) = MermaidPreviewStyle(light);
            var w = new Windows.MermaidViewerWindow(MermaidDiagramView.TryCreate(diagram, style)!, style, paper, "ER diagram")
            {
                Width = 1100, Height = 700,
            };
            w.Show();
            Capture(w, light ? "mermaid_viewer_1x.png" : "mermaid_viewer_dark_1x.png");
            if (light)
            {
                w.ZoomAtForRender(new Point(420, 330), 2.2);
                Capture(w, "mermaid_viewer_zoomed_1x.png");
            }
            w.Close();
        }

        void Capture(Window w, string file)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (w.CaptureRenderedFrame() is { } frame)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
        }
    }

    private static void RenderMermaidPage(string outDir, string sample, string name, double width, double height)
    {
        foreach (var light in new[] { true, false })
        {
            var (style, paper) = MermaidPreviewStyle(light);
            // Shown in a window rather than rendered detached: the fallback's code panel is a templated ScrollViewer,
            // which only realises its content once it's in a live tree.
            var w = new Window
            {
                Width = width, Height = height, Background = paper,
                Content = MarkdownView.Build(sample, style),
            };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (w.CaptureRenderedFrame() is { } frame)
            {
                using var fs = File.Create(Path.Combine(outDir, light ? $"{name}_1x.png" : $"{name}_dark_1x.png"));
                frame.Save(fs);
            }
            w.Close();
        }
    }

    private static void RenderMarkdownWindow(string outDir)
    {
        const string cwd = @"C:\src\perch";
        var sets = new MarkdownFileSets(
            [@"C:\src\perch\docs\markdown-viewer-plan.md"],
            [@"C:\src\perch\README.md", @"C:\src\perch\CLAUDE.md"]);
        var project = new MarkdownProjectFiles(
            ["CHANGELOG.md", "README.md", "docs/distribution-plan.md", "docs/macos-port-plan.md",
             "docs/markdown-viewer-plan.md", "docs/theming-plan.md"],
            Truncated: false);
        const string sampleMd =
            // A SKILL.md-style YAML frontmatter header: shown verbatim in the source editor, hidden from the
            // rendered preview (the GitHub/VS Code convention — see MarkdownView's UseYamlFrontMatter).
            "---\nname: markdown-viewer\ndescription: A rich, VS Code-style view of Markdown files with real block styling, syntax-highlighted code, tables and a live preview that carries its own light and dark theme\n---\n" +
            "# Markdown viewer\n\nA **rich**, VS Code-style view of `*.md` with real block styling — " +
            "headings, code panels, tables and quotes.\n\n" +
            "## Features\n\n" +
            "- the files this session *produced* or *referenced*\n" +
            "- a `.gitignore`-aware project tree\n" +
            "- a live rendered preview with its own light/dark theme\n\n" +
            "> Rendered through the in-house MarkdownView, so it no longer reads as flat text.\n\n" +
            "### A checklist\n\n" +
            "- [x] walk the AST into real controls\n- [x] syntax-highlight code blocks\n- [ ] ship it\n\n" +
            "### Code blocks\n\n" +
            "```csharp\npublic static Control Build(string md, MarkdownStyle style)\n{\n    // walk the AST\n    return new MarkdownView(style).Document(md);\n}\n```\n\n" +
            "```bash\n# build and run the tests\ndotnet test \"$REPO/tests\" && echo \"passed\"\nfor f in *.md; do\n  wc -l \"$f\"   # count lines\ndone\n```\n\n" +
            "### A table\n\n" +
            "| Block   | Rendered as            |\n|---------|------------------------|\n" +
            "| Heading | sized + underlined rule |\n| Code    | rounded panel          |\n| Quote   | left bar + muted text  |\n";

        // Default: dark window chrome with a light "paper" preview. Plus the inverse (light window, dark
        // preview) to eyeball both per-window palettes and the independent preview override.
        Capture("markdown_window_1x.png", windowLight: false, previewLight: true);
        Capture("markdown_window_light_1x.png", windowLight: true, previewLight: false);
        // Find-in-page (Ctrl+F): the current match stands out with an outline, the rest carry a subtle wash.
        // Over the rendered preview…
        Capture("markdown_find_1x.png", windowLight: false, previewLight: true, findQuery: "code", findPreview: true);
        Capture("markdown_find_light_1x.png", windowLight: true, previewLight: false, findQuery: "code", findPreview: true);
        // …and over the source editor.
        Capture("markdown_find_editor_1x.png", windowLight: false, previewLight: true, findQuery: "code", findPreview: false);
        // Find + Replace (Ctrl+H): the two-row widget with the replacement field and Match Case / Regex toggles.
        Capture("markdown_replace_1x.png", windowLight: false, previewLight: true, replaceQuery: "code", replaceWith: "SNIPPET");
        Capture("markdown_replace_light_1x.png", windowLight: true, previewLight: false, replaceQuery: "code", replaceWith: "SNIPPET");
        // Replace All with Preserve Case actually applied, so the source shows code→snippet / Code→Snippet — proof
        // the edit path (not just the UI) works. The "1/n" reads 0 afterwards since every match was consumed.
        Capture("markdown_replace_done_1x.png", windowLight: false, previewLight: true,
            replaceQuery: "code", replaceWith: "snippet", replacePreserveCase: true, runReplaceAll: true);

        void Capture(string file, bool windowLight, bool previewLight, string? findQuery = null, bool findPreview = true,
            string? replaceQuery = null, string? replaceWith = null, bool replacePreserveCase = false, bool runReplaceAll = false)
        {
            var w = new MarkdownWindow(new AppSettings()) { Width = 1000, Height = 620 };
            w.SeedForRender(cwd, sets, project, @"C:\src\perch\docs\markdown-viewer-plan.md", sampleMd,
                windowLight, previewLight);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (findQuery != null)
            {
                // Open + run find only once the pane is laid out (matches need visible text + a text layout).
                w.OpenFindForRender(findQuery, findPreview);
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
            if (replaceQuery != null)
            {
                w.OpenReplaceForRender(replaceQuery, replaceWith ?? "", preserveCase: replacePreserveCase);
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                if (runReplaceAll)
                {
                    w.ReplaceAllForRender();
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                }
            }
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
            w.Close();
        }
    }

    // The GitHub dashboard seeded with the sample poll, in its "Needs you" (default), "All open" and "Dismissed"
    // views, plus each grouping and an age window. The host is seeded directly (no gh, no timer) over in-memory seen
    // and dismiss stores, so the render touches no files.
    private static void RenderGitHubAlertsWindow(string outDir)
    {
        Capture("github_alerts_1x.png", GhView.NeedsYou);
        Capture("github_alerts_all_1x.png", GhView.All);
        // A search narrowing the list (tab counts follow it), and one that matches nothing needing you.
        Capture("github_alerts_search_1x.png", GhView.All, search: "api");
        Capture("github_alerts_search_empty_1x.png", GhView.NeedsYou, search: "json");
        // The other groupings, and a row order by time.
        Capture("github_alerts_by_reason_1x.png", GhView.All, options: new(GhGroupBy.Reason));
        Capture("github_alerts_by_role_1x.png", GhView.All, options: new(GhGroupBy.Role));
        Capture("github_alerts_flat_oldest_1x.png", GhView.All, options: new(GhGroupBy.None, GhSortBy.Oldest));
        // A "last day" age window: the two older PRs drop out and the foot says so.
        Capture("github_alerts_last_day_1x.png", GhView.All, options: new(MaxAgeDays: 1));
        // Two PRs dismissed: gone from Needs you, listed under Dismissed with Restore.
        string[] dismiss = ["https://github.com/acme/web/pull/418", "https://github.com/acme/api/pull/69"];
        Capture("github_alerts_after_dismiss_1x.png", GhView.NeedsYou, dismiss: dismiss);
        Capture("github_alerts_dismissed_1x.png", GhView.Dismissed, dismiss: dismiss);
        // Hunting a dismissed PR: a search that only a dismissed PR matches offers "Include them"; with the toggle on,
        // dismissed rows rejoin All open, marked "dismissed" with Restore.
        Capture("github_alerts_search_dismissed_hint_1x.png", GhView.All, search: "dashboard", dismiss: dismiss);
        Capture("github_alerts_include_dismissed_1x.png", GhView.All, dismiss: dismiss, includeDismissed: true);

        void Capture(string file, GhView view, string? search = null, GhListOptions? options = null, string[]? dismiss = null,
            bool includeDismissed = false)
        {
            using var host = new GitHubAlertsMonitorHost(GitHubAlertsSeenStore.InMemory(), GitHubAlertsDismissStore.InMemory(), _ => { }, null);
            host.SeedForRender(SampleData.GitHubAlerts());
            if (options is not null) host.SeedOptions(options);
            foreach (var url in dismiss ?? []) host.Dismiss(url);
            var w = new GitHubAlertsWindow(host) { StartSessionRequested = _ => { } };
            w.SetViewForRender(view, search, includeDismissed);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
            w.Close();
        }
    }

    // "Start a session" on a dashboard card: new comments + failing checks with the clone found and a new worktree
    // placed beside it (the strategy picker showing); a review request with two clones found, two accounts and the
    // full-prompt preview open; your own PR whose branch is already in a worktree (Existing is the default); no clone
    // found (a fresh clone, empty task so Launch is off); No checkout; and No worktree. Seeded, so it reads no files
    // and shows no real accounts.
    private static void RenderPrSessionWindow(string outDir)
    {
        var sample = SampleData.GitHubAlerts();
        var items = GitHubAlertsClassifier.Build(sample, new Dictionary<string, DateTime>()).Items;
        GhPrItem Item(int n) => items.First(i => i.Pr.Number == n);
        string src = OperatingSystem.IsWindows() ? @"C:\Users\me\Documents\git\work\clients" : "/Users/me/Documents/git/work/clients";

        // Worktree pictures: a repo whose worktrees sit beside it ("acme-api-<branch>"), and one where the PR's own
        // branch is already checked out in a worktree (your own PR), which becomes the default.
        var api = Path.Combine(src, "acme-api");
        var siblings = new PrWorktreeContext(
            new GitWorktreeSet(api, false, "main", [new GitWorktree(Path.Combine(src, "acme-api-spike"), "spike")]),
            new WorktreeLayout("{parent}/{repo}-{name}", WorktreeLayoutSource.Detected, 1));
        var web = Path.Combine(src, "web");
        var ownBranch = new PrWorktreeContext(
            new GitWorktreeSet(web, false, "main", [new GitWorktree(Path.Combine(web, ".claude", "worktrees", "checkout"), "feature/checkout-form")]),
            new WorktreeLayout(WorktreeLayout.DefaultTemplate, WorktreeLayoutSource.Detected, 1));
        var mine = Item(412) with { Pr = Item(412).Pr with { HeadBranch = "feature/checkout-form" } };

        Capture("pr_session_1x.png", Item(77), new CheckoutMatch(api, [api]), context: siblings);
        Capture("pr_session_choice_1x.png", Item(418),
            new CheckoutMatch(null, [web, Path.Combine(src, "forks", "web")]), ["Acme Corp (default)", "me@example.com"],
            showPreview: true);
        Capture("pr_session_existing_worktree_1x.png", mine, new CheckoutMatch(web, [web]), context: ownBranch);
        Capture("pr_session_not_found_1x.png", Item(5), CheckoutMatch.None, template: "free");
        // A review of a fork's PR: its branch name means nothing locally, so the worktree on that name isn't offered
        // as the PR's own.
        var fork = Item(418) with { Pr = Item(418).Pr with { IsCrossRepository = true, HeadBranch = "patch-1" } };
        Capture("pr_session_fork_review_1x.png", fork, new CheckoutMatch(web, [web]), context: ownBranch);
        Capture("pr_session_no_checkout_1x.png", Item(418), new CheckoutMatch(web, [web]), context: ownBranch, noCheckout: true);
        // No worktree on a checkout that's on main: the warning shows with the row collapsed.
        Capture("pr_session_no_worktree_1x.png", Item(77), new CheckoutMatch(api, [api]), context: siblings, worktree: "none");
        // The editors opened in place: the worktree's New | Existing | None with its Location, and the clone search.
        Capture("pr_session_worktree_open_1x.png", Item(77), new CheckoutMatch(api, [api]), context: siblings, editWorktree: true);
        Capture("pr_session_clone_open_1x.png", Item(77), new CheckoutMatch(api, [api]), context: siblings, editClone: true);
        // The prompt's {variables}: highlighted (an unknown one in the warning colour) with the suggestions open on "{b".
        Capture("pr_session_variables_1x.png", Item(77), new CheckoutMatch(api, [api]), context: siblings,
            type: "Rebase {head} onto {base} and rerun the checks for {pr}. Ask {reviewer} first. Then {b");
        // A template of the user's own selected, and Save as… naming another.
        var customs = new List<PrCustomTemplate>
        {
            new() { Id = "custom-1", Name = "Security review", Task = "Review {pr} for secrets and injection.", Mode = PrSessionMode.Plan },
        };
        Capture("pr_session_custom_template_1x.png", Item(418), new CheckoutMatch(web, [web]), context: ownBranch,
            template: "custom-1", customs: customs);
        Capture("pr_session_save_as_1x.png", Item(77), new CheckoutMatch(api, [api]), context: siblings, saveAs: true);

        void Capture(string file, GhPrItem item, CheckoutMatch match, IReadOnlyList<string>? accounts = null,
            bool showPreview = false, string? template = null, PrWorktreeContext? context = null, bool noCheckout = false,
            string? worktree = null, bool editWorktree = false, bool editClone = false, string? type = null,
            List<PrCustomTemplate>? customs = null, bool saveAs = false)
        {
            var w = new PrSessionWindow(item, () => [], null, null, (_, _) => { }, (_, _) => { }, () => null, _ => null, customs);
            w.SeedForRender(match, accounts, showPreview, template, context, noCheckout, worktree, editWorktree, editClone);
            if (type is not null) w.TypeForRender(type);
            if (saveAs) w.SaveAsForRender();
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
            w.Close();
        }
    }

    // The "where does this link go?" popup: link text that isn't its address, and text naming another site (the
    // warning). Shown over a plain host window, the way a click on a link in the story or a session shows it.
    private static void RenderLinkPopup(string outDir)
    {
        Capture("link_popup_1x.png", "the release notes", "https://github.com/anthropics/claude-code/releases/tag/v2.1.0");
        Capture("link_popup_other_site_1x.png", "github.com/anthropics", "https://github-login.evil.example/session?next=%2Fanthropics");

        void Capture(string file, string label, string url)
        {
            var tb = new SelectableTextBlock { Text = label, Foreground = Palette.FgBrush, Margin = new Thickness(16) };
            var w = new Window
            {
                Width = 480, Height = 240, Background = Palette.FormBgBrush, Content = tb,
                WindowDecorations = WindowDecorations.None,
            };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            LinkText.ShowConfirmForRender(tb, label, url);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
            LinkText.DismissPopup();
            w.Close();
        }
    }

    // The quick-link dialog in each kind: a new app link, an old app link whose "program" is a picture (offering
    // the switch to a file link), a file link, a web link, and a web link with an address that isn't one. The icon
    // seam is stubbed so the app-name lookup never touches the shell.
    private static void RenderQuickLinkDialog(string outDir)
    {
        Capture("quicklink_dialog_app_1x.png", null);
        Capture("quicklink_dialog_app_convert_1x.png",
            new QuickLink { Name = "Office Layout", ExePath = @"C:\Users\me\Documents\office-layout.png" });
        Capture("quicklink_dialog_file_1x.png",
            new QuickLink { Name = "Office Layout", Kind = QuickLinkKind.File, Target = @"C:\Users\me\Documents\files\office-layout.png" });
        Capture("quicklink_dialog_url_1x.png",
            new QuickLink { Name = "Perch docs", Kind = QuickLinkKind.Url, Target = "https://arcticgizmo.github.io/perch/" });
        Capture("quicklink_dialog_url_invalid_1x.png",
            new QuickLink { Name = "Calc", Kind = QuickLinkKind.Url, Target = "javascript:alert(1)" });
        // An imported icon (the Perch mark, through the real fit-and-encode step).
        byte[]? icon = null;
        try
        {
            using var s = AssetLoader.Open(new Uri("avares://perch/Assets/icon.png"));
            using var mark = new Bitmap(s);
            icon = QuickLinkIconImport.Fit(mark);
        }
        catch { /* the capture below just shows the default */ }
        Capture("quicklink_dialog_custom_icon_1x.png",
            new QuickLink { Name = "Perch docs", Kind = QuickLinkKind.Url, Target = "https://arcticgizmo.github.io/perch/" }, icon);

        void Capture(string file, QuickLink? link, byte[]? seedIcon = null)
        {
            var w = new QuickLinkDialog(link, new NoIconProvider());
            if (seedIcon is not null) w.SeedIconForRender(seedIcon);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
            w.Close();
        }
    }

    private sealed class NoIconProvider : Perch.Platform.IAppIconProvider
    {
        public string? GetIconFile(string name, string? explicitPath, string? resolvedPath, int pixelSize) => null;
        public bool TryLaunchByName(string name) => false;
    }

    // The Add feed dialog after a check: a good feed, a web page given by mistake (with its hint), plain http (the
    // warning), and an address already followed. Seeded directly, so nothing touches the network.
    private static void RenderFeedDialog(string outDir)
    {
        var existing = new List<Perch.Feeds.FeedSubscription>
        {
            new() { Id = "taken", Url = "https://github.com/AvaloniaUI/Avalonia/releases.atom" },
        };
        Capture("feed_dialog_ok_1x.png", "https://github.com/dotnet/runtime/releases.atom", SampleData.FeedDoc(), null);
        Capture("feed_dialog_webpage_1x.png", "https://blog.example.com/", null, "Not a feed (looks like a web page)");
        Capture("feed_dialog_http_1x.png", "http://intranet.example/news.atom", SampleData.FeedDoc(), null);
        Capture("feed_dialog_duplicate_1x.png", "https://github.com/AvaloniaUI/Avalonia/releases.atom", null, null);
        // A web page that advertises feeds (autodiscovery): each is offered with "Use this feed".
        Capture("feed_dialog_discovered_1x.png", "https://devblogs.microsoft.com/dotnet/", null,
            "Not a feed (looks like a web page)",
            [
                new(new Uri("https://devblogs.microsoft.com/dotnet/feed/"), ".NET Blog", "RSS"),
                new(new Uri("https://devblogs.microsoft.com/dotnet/comments/feed/"), ".NET Blog » Comments Feed", "RSS"),
                new(new Uri("https://devblogs.microsoft.com/dotnet/feed/atom/"), null, "Atom"),
            ]);
        // Adding: the address box doubles as a search over the known feeds (a typed name isn't flagged).
        Capture("feed_dialog_add_1x.png", "", null, null, adding: true);
        Capture("feed_dialog_add_search_1x.png", "julia", null, null, adding: true);

        void Capture(string file, string url, Perch.Feeds.FeedDoc? doc, string? error,
            IReadOnlyList<Perch.Feeds.FeedCandidate>? discovered = null, bool adding = false)
        {
            var w = adding
                ? new FeedDialog(null, existing)
                : new FeedDialog(new Perch.Feeds.FeedSubscription { Id = "edit", Url = url }, existing);
            if (adding) w.SeedTextForRender(url);
            w.SeedForRender(doc, error, discovered);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
            w.Close();
        }
    }

    // The feeds story player over a seeded host (no engine, no network, no read state written): the first card of an
    // unread story, a long post mid-story (and scrolled), the "All caught up" end card, a failing feed's error card, a
    // replay, and a card built from the hostile corpus through the real parser — dark and light where it matters.
    private static void RenderFeedStory(string outDir)
    {
        var story = SampleData.FeedStory();
        Capture("feed_story_first_1x.png", story, "rt", 0, dark: true);
        Capture("feed_story_mid_1x.png", story, "av", 0, dark: true, start: "rt");
        Capture("feed_story_mid_light_1x.png", story, "av", 0, dark: false, start: "rt");
        Capture("feed_story_scrolled_1x.png", story, "av", 0, dark: true, start: "rt", scroll: 520);
        Capture("feed_story_end_1x.png", story, null, 4, dark: true, start: "rt");
        Capture("feed_story_error_1x.png", story, "st", 0, dark: true);
        Capture("feed_story_replay_1x.png", story, "hn", 0, dark: false);
        Capture("feed_story_hostile_1x.png", SampleData.FeedStoryHostile(), "ev", 0, dark: true);
        Capture("feed_story_hostile_light_1x.png", SampleData.FeedStoryHostile(), "ev", 0, dark: false);
        // xkcd with images on (the comic, its hover text as the caption), and off (a stub plus the offer to turn them on).
        Capture("feed_story_xkcd_1x.png", SampleData.FeedStoryXkcd(showImages: true), "xk", 0, dark: true);
        Capture("feed_story_xkcd_light_1x.png", SampleData.FeedStoryXkcd(showImages: true), "xk", 0, dark: false);
        Capture("feed_story_xkcd_off_1x.png", SampleData.FeedStoryXkcd(showImages: false), "xk", 0, dark: true);

        // A stand-in comic (the render never touches the network): white panel, black border, a stick figure.
        static Bitmap Comic()
        {
            var rtb = new RenderTargetBitmap(new PixelSize(360, 220), new Vector(96, 96));
            using (var ctx = rtb.CreateDrawingContext())
            {
                var ink = new Pen(Brushes.Black, 2);
                ctx.DrawRectangle(Brushes.White, ink, new Rect(1, 1, 358, 218));
                ctx.DrawEllipse(null, ink, new Point(110, 70), 16, 16);
                ctx.DrawLine(ink, new Point(110, 86), new Point(110, 150));
                ctx.DrawLine(ink, new Point(110, 105), new Point(150, 120));
                ctx.DrawLine(ink, new Point(110, 105), new Point(80, 125));
                ctx.DrawLine(ink, new Point(110, 150), new Point(90, 195));
                ctx.DrawLine(ink, new Point(110, 150), new Point(130, 195));
                ctx.DrawRectangle(null, ink, new Rect(160, 95, 120, 70));
                ctx.DrawEllipse(null, new Pen(Brushes.Black, 3), new Point(220, 130), 18, 18);
            }
            return rtb;
        }

        // Plays `start` (or `play`) and steps forward; for `start`, steps until `play`'s feed is on screen.
        void Capture(string file, Perch.Feeds.FeedsSnapshot snap, string? play, int steps, bool dark, string? start = null, double scroll = 0)
        {
            var root = Path.Combine(Path.GetTempPath(), "perch-render-feeds-" + Guid.NewGuid().ToString("N"));
            using var host = new FeedsMonitorHost(
                new Perch.Feeds.FeedsService(new Perch.Feeds.FeedStore(root), new Perch.Feeds.FeedFetcher()), null);
            host.SeedForRender(snap);
            var w = new FeedStoryWindow(host, _ => null, SessionPalette.For(dark)) { RenderImage = _ => Comic() };
            w.PrepareForRender();
            w.Show();
            w.Play(start ?? play);
            if (start is not null && play is not null)
            {
                for (int i = 0; i < 20 && !w.ShowingFeedForRender(play); i++) w.StepForRender(1);
            }
            w.StepForRender(steps);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (scroll > 0)
            {
                w.ScrollForRender(scroll);
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
            w.Close();
        }
    }

    // Shows the project-search quick-open palette seeded with a file list and a query, capturing the ranked,
    // highlighted results in both the dark and light window palettes.
    private static void RenderMarkdownProjectSearch(string outDir)
    {
        var project = new MarkdownProjectFiles(
            ["CHANGELOG.md", "README.md", "docs/distribution-plan.md", "docs/macos-port-plan.md",
             "docs/markdown-viewer-plan.md", "docs/theming-plan.md", "src/Perch.Core/README.md",
             "tools/IconGen/notes.md"],
            Truncated: false);

        Capture("markdown_search_1x.png", MarkdownWindow.MdTheme.Dark());
        Capture("markdown_search_light_1x.png", MarkdownWindow.MdTheme.Light());

        void Capture(string file, MarkdownWindow.MdTheme theme)
        {
            var w = new MarkdownProjectSearchWindow(theme, @"C:\src\perch");
            w.SeedForRender(project, "plan");
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = w.CaptureRenderedFrame();
            if (frame != null)
            {
                using var fs = File.Create(Path.Combine(outDir, file));
                frame.Save(fs);
            }
            w.Close();
        }
    }

    // A sample history shaped like docs/git-graph-design.html: main with tags, three feature branches (one merged
    // from main, one left behind), worktrees on two of them (both dirty) and a clean one on a third.
    private static Control BuildGraphCanvas(bool light, double width = 1180, double? height = null, bool stack = false)
    {
        var snap = SampleGraph();
        var canvas = new Views.GraphCanvas { Width = width };
        canvas.Height = height ?? snap.Rows.Length * canvas.RowHeight;
        canvas.SetColors(Views.GraphCanvas.Colors.For(light));
        canvas.SetSnapshot(snap, keepPlace: false);
        canvas.SetSessions(SampleGraphSessions());
        canvas.Measure(new Size(canvas.Width, canvas.Height));
        canvas.Arrange(new Rect(0, 0, canvas.Width, canvas.Height));
        canvas.Select(snap.RowOf("9083893".PadRight(40, '0')), scrollIntoView: false);
        if (stack) Console.WriteLine($"git graph sample pill stack: {canvas.PreviewOpenStack()}");
        return canvas;
    }

    // A stand-in avatar for the live render: a blue square with a pale head and shoulders, as PNG bytes.
    private static byte[] FakeAvatarPng()
    {
        using var rtb = new RenderTargetBitmap(new PixelSize(64, 64));
        using (var ctx = rtb.CreateDrawingContext())
        {
            ctx.FillRectangle(new SolidColorBrush(Color.FromRgb(0x3B, 0x6E, 0xC8)), new Rect(0, 0, 64, 64));
            var pale = new SolidColorBrush(Color.FromRgb(0xE8, 0xEE, 0xF8));
            ctx.DrawEllipse(pale, null, new Point(32, 25), 11, 11);
            ctx.DrawEllipse(pale, null, new Point(32, 62), 22, 18);
        }
        using var ms = new MemoryStream();
        rtb.Save(ms);
        return ms.ToArray();
    }

    private static Dictionary<string, Views.GraphRail.WorktreeSession> SampleGraphSessions() => new(StringComparer.OrdinalIgnoreCase)
    {
        [Path.Combine(@"C:\src", "perch--roost-tabs")] = new("Roost tabs: rail sort", "Running", Color.FromRgb(0x3F, 0xB9, 0x50)),
        [Path.Combine(@"C:\src", "perch--feeds")] = new("Feeds: OPML import", "Needs you", Color.FromRgb(0xE3, 0xB3, 0x41)),
    };

    private static Perch.Data.GitGraph.GraphSnapshot SampleGraph()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int age = 0;
        Perch.Data.GitGraph.GraphCommit C(string hash, string subject, params string[] parents) =>
            new(hash.PadRight(40, '0'), parents.Select(p => p.PadRight(40, '0')).ToArray(), "Jon Howell", "jon@x", now - (age += 2700), subject);
        var log = new[]
        {
            C("a1f3c9e", "Roost tabs: rail sort survives a restart", "e02d5b1"),
            C("7be0d42", "Graph: lane allocator + topo-order reader", "9083893"),
            C("4c19a07", "Feeds: OPML import, per-feed images", "b7d2e90"),
            C("e02d5b1", "Merge branch 'main' into roost-tabs", "31ac6f8", "9083893"),
            C("9083893", "PR glyph: green approval tick beside the CI dot; bump to 0.6.1 (#94)", "ea56d6d"),
            C("ea56d6d", "Slim perch-hook to native signals; bump to 0.6.0 (#93)", "58cc471"),
            C("b7d2e90", "Feeds: story player + injection guard", "926a009"),
            C("31ac6f8", "Roost tabs: Focus tab + tab painter", "926a009"),
            C("58cc471", "Idle compaction toggle, per-directory Edit in search (#92)", "926a009"),
            C("3c51d94", "GitHub dashboard: card redesign + simpler dialog", "d81f2aa"),
            C("926a009", "Keep sign-ins fresh (experimental), Login required (#91)", "309e0f1"),
            C("309e0f1", "PR glyph: emoji in check names, terminal-started trays (#90)", "6fa0b3c"),
            C("d81f2aa", "GitHub alerts: dismiss + filters", "6fa0b3c"),
            C("6fa0b3c", "Per-dir expected account; drift warning (#89)", "0e7c4d5"),
            C("0e7c4d5", "Mermaid diagrams: flowchart, sequence, ER (#85)"),
        };
        Perch.Data.GitGraph.GraphRef R(string name, Perch.Data.GitGraph.GraphRefKind kind, string at) =>
            new(name, name, kind, at.PadRight(40, '0'));
        var refs = new[]
        {
            R("main", Perch.Data.GitGraph.GraphRefKind.LocalBranch, "9083893"),
            R("roost-tabs", Perch.Data.GitGraph.GraphRefKind.LocalBranch, "a1f3c9e"),
            R("feeds", Perch.Data.GitGraph.GraphRefKind.LocalBranch, "4c19a07"),
            R("git-graph", Perch.Data.GitGraph.GraphRefKind.LocalBranch, "7be0d42"),
            R("github-dashboard", Perch.Data.GitGraph.GraphRefKind.LocalBranch, "3c51d94"),
            // Three on one commit, one of them long: the row folds to its first pill and "+2", and stacks open on hover.
            R("NO-TICKET-feeds-opml-import-per-feed-images", Perch.Data.GitGraph.GraphRefKind.LocalBranch, "4c19a07"),
            R("origin/feeds-spike", Perch.Data.GitGraph.GraphRefKind.RemoteBranch, "4c19a07"),
            // A GitHub merge-queue branch: shown as "queue #145 → main" rather than its machine-made name.
            R("origin/gh-readonly-queue/main/pr-145-7e82118f122a946187618176cb52402fc023f909", Perch.Data.GitGraph.GraphRefKind.RemoteBranch, "b7d2e90"),
            R("origin/main", Perch.Data.GitGraph.GraphRefKind.RemoteBranch, "9083893"),
            R("origin/roost-tabs", Perch.Data.GitGraph.GraphRefKind.RemoteBranch, "31ac6f8"),
            R("origin/github-dashboard", Perch.Data.GitGraph.GraphRefKind.RemoteBranch, "3c51d94"),
            R("v0.6.1", Perch.Data.GitGraph.GraphRefKind.Tag, "9083893"),
            R("v0.6.0", Perch.Data.GitGraph.GraphRefKind.Tag, "ea56d6d"),
            R("v0.5.46", Perch.Data.GitGraph.GraphRefKind.Tag, "926a009"),
        };
        string P(string name) => Path.Combine(@"C:\src", name);
        var worktrees = new[]
        {
            new Perch.Data.GitGraph.GraphWorktree(P("perch"), "main", "9083893".PadRight(40, '0'), 0, IsCurrent: true),
            new Perch.Data.GitGraph.GraphWorktree(P("perch--roost-tabs"), "roost-tabs", "a1f3c9e".PadRight(40, '0'), 3, false),
            new Perch.Data.GitGraph.GraphWorktree(P("perch--feeds"), "feeds", "4c19a07".PadRight(40, '0'), 1, false),
            new Perch.Data.GitGraph.GraphWorktree(P("perch--git-graph"), "git-graph", "7be0d42".PadRight(40, '0'), 0, false),
        };
        return Perch.Data.GitGraph.GraphSnapshot.Build(P("perch"), Perch.Data.GitGraph.GraphScope.All,
            Perch.Data.GitGraph.GraphLogQuery.Everything, log, refs, worktrees, "main", 2000);
    }

    // Composes the git Tree window's three panes into one static surface for eyeballing: the graph (the real
    // GraphCanvas over the sample history), a sample files list, and the diff view. Painted from the window's own
    // light/dark palette so both modes can be eyeballed.
    private static Control BuildTreeSurface(bool light)
    {
        var pal = light ? GitTreeWindow.TreePalette.Light() : GitTreeWindow.TreePalette.Dark();
        var rail = new Views.GraphRail { Width = 210, [DockPanel.DockProperty] = Dock.Left };
        rail.SetColors(Views.GraphCanvas.Colors.For(light));
        rail.SetSnapshot(SampleGraph());
        rail.SetSessions(SampleGraphSessions());
        var graph = new DockPanel
        {
            Children =
            {
                rail,
                new Border { Width = 1, Background = pal.Separator, [DockPanel.DockProperty] = Dock.Left },
                BuildGraphCanvas(light, width: 690, height: 360),
            },
        };

        var mono = new FontFamily("Cascadia Code, Consolas, Menlo, monospace");
        TextBlock FileRow(string t, IBrush c) => new()
        {
            Text = t, FontFamily = mono, FontSize = 12, Margin = new Thickness(12, 6, 12, 6),
            Foreground = c, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var files = new StackPanel();
        files.Children.Add(FileRow("M  src/Perch.App/Views/OverlayCanvas.cs", pal.Orange));
        files.Children.Add(FileRow("A  src/Perch.App/Windows/GitTreeWindow.cs", pal.Green));
        files.Children.Add(FileRow("A  docs/git-tree-window-design.html", pal.Green));

        var diff = new Views.DiffView { Width = 600 };
        diff.SetLight(light);
        // A working-tree ("Unstaged") section so the whole-file "Stage file"/"Discard file" buttons show on
        // the file header in the eyeball (the default Unified mode; Hunk mode moves them onto each hunk).
        diff.SetSections([new Views.DiffSection("Unstaged", SampleDiff(), Views.HunkStageAction.Stage)], null);

        // Each pane is a rounded "card" (PaneBg + Border), a section label at its top — mirroring the window's
        // real card-on-page layout.
        Control Pane(string title, Control body)
        {
            var label = new TextBlock
            {
                Text = title, Foreground = pal.Muted, FontSize = 11, FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(12, 10, 12, 6),
            };
            var dp = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(label, Dock.Top);
            dp.Children.Add(label);
            dp.Children.Add(body);
            return new Border
            {
                Background = pal.PaneBg, BorderBrush = pal.Border, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), ClipToBounds = true, Child = dp,
            };
        }

        // The splitter gutters are transparent — the page shows through them.
        Control Gutter() => new Border { Background = Brushes.Transparent };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("903,16,254,16,*"),
            Margin = new Thickness(14, 12, 14, 14),   // the padded "page"
        };
        void Add(Control c, int col) { c.SetValue(Grid.ColumnProperty, col); grid.Children.Add(c); }
        Add(Pane("Graph · all branches", graph), 0);
        Add(Gutter(), 1);
        Add(Pane("Files", files), 2);
        Add(Gutter(), 3);
        Add(Pane("Diff", diff), 4);

        return new Border { Width = 1800, Height = 420, Background = pal.WindowBg, Child = grid };
    }

    private static StatsReport SampleStatsReport()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var tk = new TokenTotals(Input: 120_000, Output: 45_000, CacheWrite: 30_000, CacheRead: 900_000);
        var hourly = new int[24];
        hourly[9] = 900; hourly[10] = 2400; hourly[11] = 1800; hourly[14] = 3000; hourly[15] = 2100; hourly[20] = 1200;
        return new StatsReport(
            Day: today, SessionCount: 7, ActiveTime: TimeSpan.FromHours(3) + TimeSpan.FromMinutes(42),
            Prompts: 58, Swears: 12, Whoops: 6, ToolCalls: 214, SubAgents: 4, Teammates: 2,
            Tokens: tk, TeammateTokens: new TokenTotals(5_000, 2_000, 0, 10_000),
            EstimatedCost: 4.37m, CostComplete: true,
            Projects:
            [
                new ProjectStat("perch", 4, TimeSpan.FromHours(2), 800_000),
                new ProjectStat("api", 3, TimeSpan.FromMinutes(90), 400_000),
            ],
            Tools:
            [
                new ToolStat("Edit", 92), new ToolStat("Bash", 64), new ToolStat("Read", 58), new ToolStat("Grep", 30),
            ],
            Models: [new ModelStat("claude-opus-4-8", tk, 4.37m)],
            Branches:
            [
                new ProjectStat("main", 5, TimeSpan.FromHours(2), 700_000),
                new ProjectStat("feature-x", 2, TimeSpan.FromHours(1), 200_000),
            ],
            HourlyActiveSeconds: hourly);
    }

    // A beefy all-time report + range, tuned so a spread of achievements land on both sides of their
    // thresholds — enough earned to look rewarding, enough locked to show the aspirational greyed tiles.
    private static (StatsReport report, RangeReport range) SampleAllTimeReport()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var tk = new TokenTotals(Input: 5_000_000, Output: 6_000_000, CacheWrite: 4_000_000, CacheRead: 30_000_000);
        var hourly = new int[24];
        for (int h = 8; h <= 23; h++) hourly[h] = 1000 + h * 40;   // busy days, peak late — not all 24 hours
        hourly[23] = 40_000;                                       // clear late-night peak → Night Owl
        var report = new StatsReport(
            Day: today, SessionCount: 340, ActiveTime: TimeSpan.FromHours(126),
            Prompts: 3400, Swears: 140, Whoops: 120, ToolCalls: 12_000, SubAgents: 140, Teammates: 3,
            Tokens: tk, TeammateTokens: TokenTotals.Zero, EstimatedCost: 260m, CostComplete: true,
            Projects: Enumerable.Range(1, 12).Select(i => new ProjectStat($"proj-{i}", 4, TimeSpan.FromHours(3), 1_000_000)).ToList(),
            Tools:
            [
                new ToolStat("Edit", 2000), new ToolStat("Read", 1500), new ToolStat("Bash", 700),
                new ToolStat("Grep", 600), new ToolStat("Glob", 260), new ToolStat("Task", 140),
                new ToolStat("WebSearch", 40), new ToolStat("WebFetch", 30),
            ],
            Models:
            [
                new ModelStat("claude-opus-4-8", tk, 260m),
                new ModelStat("claude-sonnet-4-5", TokenTotals.Zero, 0m),
                new ModelStat("claude-haiku-4-5", TokenTotals.Zero, 0m),
            ],
            Branches: Enumerable.Range(1, 14).Select(i => new ProjectStat($"branch-{i}", 2, TimeSpan.FromHours(1), 200_000)).ToList(),
            HourlyActiveSeconds: hourly);
        var range = new RangeReport("All time", "Active per day (last 30 days)", report,
            Trend: [], ActiveDays: 140, StreakDays: 9, BusiestDay: today.AddDays(-3),
            BusiestDayActive: TimeSpan.FromHours(7), LongestSession: TimeSpan.FromHours(5),
            FirstActiveDay: today.AddDays(-300), MaxSessionWhoops: 5);
        return (report, range);
    }

    private static FlightPathReport SampleFlightReport()
    {
        var day = DateOnly.FromDateTime(DateTime.Now);
        DateTime At(int h, int m) => day.ToDateTime(new TimeOnly(h, m));
        var lanes = new List<FlightLane>
        {
            new("s1", "perch", "avalonia-port", At(9, 10), At(12, 30), TimeSpan.FromHours(2), TimeSpan.FromMinutes(30), TimeSpan.Zero,
            [
                new FlightSegment(At(9, 10), At(10, 20), FlightState.Active),
                new FlightSegment(At(10, 20), At(10, 50), FlightState.AwaitingInput),
                new FlightSegment(At(10, 50), At(12, 30), FlightState.Active),
            ],
            []),
            new("s2", "api", "main", At(11, 0), At(15, 0), TimeSpan.FromMinutes(90), TimeSpan.Zero, TimeSpan.FromMinutes(30),
            [
                new FlightSegment(At(11, 0), At(11, 40), FlightState.Active),
                new FlightSegment(At(13, 0), At(13, 30), FlightState.Stuck),
                new FlightSegment(At(14, 0), At(14, 30), FlightState.Active),
                new FlightSegment(At(14, 30), At(15, 0), FlightState.Idle),
            ],
            [new ApiErrorMark(At(13, 0), 529), new ApiErrorMark(At(13, 15), 429)]),
            new("s3", "docs-site", "", At(16, 0), At(17, 30), TimeSpan.FromMinutes(45), TimeSpan.Zero, TimeSpan.FromMinutes(45),
            [
                new FlightSegment(At(16, 0), At(16, 45), FlightState.Active),
                new FlightSegment(At(16, 45), At(17, 30), FlightState.Idle),
            ],
            []),
        };
        return new FlightPathReport(day, At(9, 0), At(18, 0), lanes);
    }

    // Seven daemon workers mirroring the real roster shapes — a dispatched task (named, with a project),
    // a pre-warmed spare, and enough more to push past the strip's five-row cap so the "show +N more"
    // overflow line renders.
    private static IReadOnlyList<DaemonWorker> SampleDaemonWorkers()
    {
        var now = DateTime.Now;
        var workers = new List<DaemonWorker>
        {
            new("f7d0b5fc", "f7d0b5fc-e679-492f-9fee-18a29f41602a", 61112, @"C:\src\hypertree", "hypertree",
                "slash", "Implement streamlined PowerShell install pathway", now.AddMinutes(-12)),
            new("b98bfb1f", "b98bfb1f-c540-4dcf-9997-d12deb9e341d", 62548, @"C:\src\hypertree", "hypertree",
                "spare", null, now.AddMinutes(-11)),
        };
        for (int i = 0; i < 5; i++)
            workers.Add(new($"c0ffee0{i}", $"c0ffee0{i}-0000-4000-8000-00000000000{i}", 70000 + i,
                @"C:\src\api", "api", "slash", $"Sweep flaky test batch {i + 1}", now.AddMinutes(-10 + i)));
        return workers;
    }

    // Three sample to-do lines for the overlay Todo strip's tooltip and next-due label: an overdue item,
    // one due soon, and an undated one.
    private static IReadOnlyList<OverlayCanvas.TodoLine> SampleTodoLines() =>
    [
        new("t1", "Cut the v1.0 release", "overdue 20m", Overdue: true),
        new("t2", "Reply to the design review", "in 2h", Overdue: false),
        new("t3", "Water the office ficus", null, Overdue: false),
    ];

}
