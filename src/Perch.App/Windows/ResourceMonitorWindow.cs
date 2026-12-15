using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Perch.Avalonia.Theming;
using Perch.Avalonia.Views;
using Perch.Data;
using Perch.Data.Resources;
using Perch.Avalonia.Services;
using Perch.Platform;

namespace Perch.Avalonia.Windows;

/// <summary>
/// "Analyse resource usage" (docs/resource-diagnostics-plan.md): opens on the live <b>Summary</b>
/// (docs/system-monitor-plan.md SM2) — what is using the machine right now, from a file-less sampler over the last
/// five minutes, plus every temperature sensor. <b>Recording</b> Start/Stops a whole-machine recording to scrub
/// through; the window owns the recorder, so closing it ends a running recording (the file is kept). <b>Hooks</b>
/// explains a recording's hook runs.
/// </summary>
internal sealed class ResourceMonitorWindow : Window
{
    private readonly ResourceTimelineView _timeline = new();
    private readonly ResourceBreakdownView _breakdown = new();
    private readonly StackPanel _findings = new() { Spacing = 6, Margin = new Thickness(12, 0, 12, 12) };
    private readonly Button _startStop;
    private readonly Button _live;
    private readonly Button _pause;
    private readonly Button _recordings;
    private readonly TextBlock _status;
    private readonly DispatcherTimer _clock;

    private ResourceRecorder? _recorder;
    private ResourceRecording? _recording;
    private ResourceAnalysis? _analysis;
    private int _analysedVersion = -1;
    private ResourceContext _context = ResourceContext.None;
    private ResourceContext? _analysedContext;

    // The analysis is built on a worker from a snapshot (it grows with the recording, and was rebuilt on the UI thread
    // every 5 s tick). One build at a time; a request meanwhile reruns once it lands. While recording, the next build
    // waits at least four times as long as the last took, so analysis stays under a fifth of a core.
    private bool _analysing, _analyseAgain;
    private long _nextAnalysisAt;
    private DispatcherTimer? _analysisRetry;
    private DateTime _contextLoadedAt;
    private bool _contextLoading;
    private int _cursor = -1;
    private bool _follow = true;
    private ResourceFinding? _selected;
    private IReadOnlyList<ResourceFinding>? _shownFindings;
    private SessionTag[] _sessions = [];

    // The Hooks page: built from the current analysis when shown, and again when the analysis changes while it is.
    private readonly HookActivityView _hookView = new();
    private readonly ScrollViewer _hooksScroll;
    private readonly DockPanel _overviewPage;
    private readonly Button _overviewTab;
    private readonly Button _hooksTab;
    private ResourceAnalysis? _hooksBuiltFor;

    private enum Page { Summary, Recording, Hooks }
    private Page _page = Page.Summary;
    private readonly Button _summaryTab;
    private readonly Grid _summaryPage;

    // The live Summary: a file-less recorder sampling every LiveInterval while the Summary page shows, its records kept
    // in a rolling window and analysed on a worker (one build at a time; a tick that lands meanwhile waits for the next).
    public static readonly TimeSpan LiveInterval = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan LiveWindow = TimeSpan.FromMinutes(5);
    public const string SensorDemand = "resource-monitor";
    private readonly LiveSummaryView _summaryView = new();
    private readonly LiveSummaryHost _summaryHost;
    private readonly SensorsPanel? _sensorsPanel;
    private readonly SensorMonitorHost? _sensors;
    private ResourceRecorder? _liveRecorder;
    private ResourceRecording? _liveRecording;
    private bool _liveAnalysing, _liveAgain;
    private int _liveTicks;
    private ProcessInspectorWindow? _inspector;

    // Inside the WSL VM and Docker (SM6): read on a worker at most every VmInterval, and only while the Summary shows a
    // VM process. A reading older than VmStale (the VM stopped, or the Summary went away) is dropped.
    public static readonly TimeSpan VmInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan VmStale = TimeSpan.FromMinutes(2);
    private LinuxVmSnapshot? _vm;
    private DateTime _vmAskedAt = DateTime.MinValue;
    private bool _vmReading;

    public ResourceMonitorWindow() : this(null, null, null) { }

    private readonly Func<AppSettings>? _effectiveSettings;

    /// <param name="sensors">The app's sensor sampler; the window holds a demand on it while open.</param>
    /// <param name="settings">The live settings, for the sensor labels, hidden list and chip choice.</param>
    /// <param name="sensorPrefsChanged">Saves and re-gates the overlay after a sensor edit here.</param>
    /// <param name="effectiveSettings">The Quiet-mode-masked settings, for the playful extras.</param>
    public ResourceMonitorWindow(SensorMonitorHost? sensors, AppSettings? settings, Action? sensorPrefsChanged,
        Func<AppSettings>? effectiveSettings = null)
    {
        _effectiveSettings = effectiveSettings;
        Title = "Resource monitor";
        Width = 1180;
        Height = 880;
        MinWidth = 760;
        MinHeight = 560;
        Background = Palette.SurfaceSunkenBrush;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _startStop = ToolbarButton("Start recording", ToggleRecording, accent: true);
        _startStop.MinWidth = 140;
        _status = new TextBlock
        {
            Foreground = Palette.FgBrush, FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
        };
        // Pause freezes the Summary (and its sensors) for a look in a pinch; sampling carries on underneath, so Resume
        // lands on a current five-minute window rather than a gap. Space toggles it too.
        _pause = ToolbarButton("Pause", TogglePause);
        _pause.MinWidth = 86;
        ToolTip.SetTip(_pause, "Freeze the live view to inspect it (Space). Perch keeps sampling underneath.");
        _live = ToolbarButton("Follow live", () =>
        {
            _follow = true;
            Refresh();
        });
        _recordings = ToolbarButton("Recordings ▾", ShowRecordingsMenu);

        // "Live", not "Summary": starting a recording switches to the Recording page, and the way back to the live view
        // has to read as one.
        _summaryTab = ToolbarButton("Live", () => ShowPage(Page.Summary));
        ToolTip.SetTip(_summaryTab, "What's using the machine right now. Keeps running while you record.");
        _overviewTab = ToolbarButton("Recording", () => ShowPage(Page.Recording));
        _hooksTab = ToolbarButton("Hooks", () => ShowPage(Page.Hooks));
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _summaryTab, _overviewTab, _hooksTab } };

        var left = new StackPanel { Orientation = Orientation.Horizontal, Children = { _startStop, _status } };
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { _pause, _live, tabs, _recordings },
        };
        var toolbar = new Grid
        {
            Margin = new Thickness(12, 9),
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children = { left, right },
        };
        Grid.SetColumn(right, 1);
        var toolbarPanel = new Border { Background = Palette.FormBgBrush, Child = toolbar, [DockPanel.DockProperty] = Dock.Top };

        var timelinePanel = new Border
        {
            Child = _timeline, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 1, 0, 1),
            [DockPanel.DockProperty] = Dock.Top,
        };

        var breakdownScroll = new ScrollViewer { Content = _breakdown, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var findingsHeader = new TextBlock
        {
            Text = "Points of interest", FontSize = 14, FontWeight = FontWeight.Bold, Foreground = Palette.TitleBrush,
            Margin = new Thickness(12, 14, 12, 8), [DockPanel.DockProperty] = Dock.Top,
        };
        var findingsScroll = new ScrollViewer { Content = _findings, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var findingsPanel = new Border
        {
            Background = Palette.SurfaceSunkenBrush, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(1, 0, 0, 0),
            Child = new DockPanel { Children = { findingsHeader, findingsScroll } },
        };
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,360"), Children = { breakdownScroll, findingsPanel } };
        Grid.SetColumn(findingsPanel, 1);

        _overviewPage = new DockPanel { Children = { timelinePanel, body }, IsVisible = false };
        _hooksScroll = new ScrollViewer { Content = _hookView, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsVisible = false };

        // Summary: the live view on the left, the sensors on the right.
        _sensors = sensors;
        // Program icons for the rows (resolved in the background, cached per executable) and a search box over the list.
        _summaryView.Icons = new ProcessIconCache(PlatformServices.ProcessTable, PlatformServices.AppIconProvider);
        _summaryHost = new LiveSummaryHost(_summaryView);
        var summaryScroll = new ScrollViewer { Content = _summaryHost, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _summaryPage = new Grid { ColumnDefinitions = new ColumnDefinitions("*,340"), Children = { summaryScroll } };
        if (settings is not null)
        {
            _sensorsPanel = new SensorsPanel(settings, effectiveSettings);
            _sensorsPanel.PrefsChanged += () => sensorPrefsChanged?.Invoke();
            var sensorsColumn = new Border
            {
                Background = Palette.SurfaceSunkenBrush, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(1, 0, 0, 0),
                Child = new ScrollViewer { Content = _sensorsPanel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
            };
            Grid.SetColumn(sensorsColumn, 1);
            _summaryPage.Children.Add(sensorsColumn);
        }
        else Grid.SetColumnSpan(summaryScroll, 2);
        _hookView.OpenFileRequested += path =>
        {
            try { PlatformServices.FileRevealer.OpenInEditor(path); } catch { }
        };
        Content = new DockPanel { Children = { toolbarPanel, new Grid { Children = { _summaryPage, _overviewPage, _hooksScroll } } } };
        StyleTabs();

        _timeline.CursorMoved += tick =>
        {
            _cursor = tick;
            _follow = _recorder is { IsRecording: true } && _analysis is { } a && tick == a.TickCount - 1;
            _breakdown.SetData(_analysis, _cursor);
            UpdateChrome();
        };
        _timeline.FindingPicked += SelectFinding;
        _summaryView.InspectRequested += proc => OpenInspector(proc, checkStillRunning: false);
        _breakdown.InspectRequested += proc => OpenInspector(proc, checkStillRunning: true);

        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) => UpdateChrome();

        UpdateChrome();
        RebuildFindings();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (ResourceRecordingStore.List().FirstOrDefault() is { } newest)
            Load(newest.FullName, switchPage: false);
        if (_sensors is not null)
        {
            _sensors.Updated += OnSensors;
            if (_sensors.Latest.AtUtc != DateTime.MinValue) OnSensors(_sensors.Latest);
            _sensors.SetDemand(SensorDemand, true, gpuDetail: true);
        }
        ShowPage(Page.Summary);
    }

    protected override void OnClosed(EventArgs e)
    {
        _clock.Stop();
        _inspector?.Close();
        StopLive();
        if (_sensors is not null)
        {
            _sensors.Updated -= OnSensors;
            _sensors.SetDemand(SensorDemand, false);
        }
        StopRecording("closed");
        base.OnClosed(e);
    }

    private void OnSensors(SensorSnapshot snapshot)
    {
        if (IsVisible) _sensorsPanel?.Update(snapshot);   // a frozen panel records the reading without redrawing
    }

    // ── Live summary ────────────────────────────────────────────────────────

    private void StartLive()
    {
        if (_liveRecorder is not null) return;
        var recording = new ResourceRecording();
        var recorder = new ResourceRecorder(PlatformServices.ProcessTable, PlatformServices.SystemMetrics, null,
            Environment.ProcessId, LiveInterval) { KeepAllProcesses = true };
        recorder.SetSessions(_sessions);
        recorder.RecordWritten += record => Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_liveRecording, recording)) return;
            recording.Add(record);
            if (record is not ResourceTick tick) return;
            recording.TrimTicksBefore(tick.AtUtc - LiveWindow);
            // Every minute, forget the processes that have left the window (the sampler keeps every process).
            if (++_liveTicks % 30 == 0) recording.PruneUnreferencedProcs();
            AnalyseLive();
        });
        _liveRecording = recording;
        _liveRecorder = recorder;
        try
        {
            recorder.Start();
        }
        catch (Exception ex)
        {
            StopLive();
            _summaryView.Placeholder = "Couldn't start the live view: " + ex.Message;
            _summaryView.SetSummary(null);
        }
    }

    private void StopLive()
    {
        var recorder = _liveRecorder;
        _liveRecorder = null;
        _liveRecording = null;
        _vmAskedAt = DateTime.MinValue;   // the next live start reads the VM at once
        if (recorder is null) return;
        recorder.Stop("closed");
        recorder.Dispose();
    }

    private void AnalyseLive()
    {
        if (_liveRecording is not { } recording) return;
        if (_liveAnalysing) { _liveAgain = true; return; }
        _liveAnalysing = true;
        var snapshot = recording.Snapshot();
        var sensors = _sensors?.Latest;   // installed RAM, the GPU's memory and its use per process
        var vm = _vm is { } v && DateTime.UtcNow - v.AtUtc < VmStale ? v : null;
        Task.Run(() => LiveSummary.Build(ResourceAnalysis.Build(snapshot), sensors, vm)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            _liveAnalysing = false;
            if (IsVisible && ReferenceEquals(_liveRecording, recording) && t.IsCompletedSuccessfully && t.Result is { } summary)
            {
                _latestLive = summary;
                MaybeReadVm(summary);
                _sensorsPanel?.SetMachine(summary.Cpu, summary.RamTotal > 0 ? (double)summary.RamUsed / summary.RamTotal : 0);
                if (_pausedAt is null) _summaryView.SetSummary(summary);
            }
            if (_liveAgain)
            {
                _liveAgain = false;
                AnalyseLive();
            }
        }));
    }

    private void MaybeReadVm(LiveSummary summary)
    {
        bool vmShown = summary.Groups.Concat(summary.MoreGroups).Any(g => g.Procs.Any(p => LinuxVm.IsVmProcess(p.Proc.Name)));
        if (!vmShown)
        {
            _vm = null;
            return;
        }
        if (_vmReading || DateTime.UtcNow - _vmAskedAt < VmInterval) return;
        _vmReading = true;
        _vmAskedAt = DateTime.UtcNow;
        var previous = _vm;
        var recording = _liveRecording;
        Task.Run(() => LinuxVmSnapshot.Parse(PlatformServices.LinuxVmReader.Read(wslVm: true))
                .WithCpuFrom(previous, Environment.ProcessorCount))
            .ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                _vmReading = false;
                if (!IsVisible || !ReferenceEquals(_liveRecording, recording) || !t.IsCompletedSuccessfully) return;
                _vm = t.Result;
                AnalyseLive();   // show it now rather than at the next tick
            }));
    }

    // ── Process inspector ───────────────────────────────────────────────────

    // One inspector, retargeted. A process picked from a recording may have exited, or its pid been reused by another
    // process since: only inspect it when a live process with that pid started when the recorded one did.
    private void OpenInspector(ResourceProc proc, bool checkStillRunning)
    {
        if (checkStillRunning)
        {
            var live = PlatformServices.ProcessTable.Read(proc.Pid);
            bool same = live is { StartUtc: { } started } && proc.StartUtc is { } recorded
                        && Math.Abs((started - recorded).TotalSeconds) < 2;
            if (!same)
            {
                _status.Text = $"{proc.Name} ({proc.Pid}) is no longer running, so there's nothing live to inspect.";
                _status.Foreground = Palette.WarnBrush;
                return;
            }
        }
        if (_inspector is null || !_inspector.IsVisible)
        {
            _inspector = new ProcessInspectorWindow(PlatformServices.ProcessInspector);
            _inspector.Closed += (_, _) => _inspector = null;
            _inspector.Show(this);
        }
        else _inspector.Activate();
        _inspector.Inspect(proc.Pid, proc.Name, proc.CommandLine);
    }

    // ── Pause ───────────────────────────────────────────────────────────────

    private DateTime? _pausedAt;
    private LiveSummary? _latestLive;

    private void TogglePause() => SetPaused(_pausedAt is null);

    private void SetPaused(bool paused)
    {
        if (paused == (_pausedAt is not null)) return;
        _pausedAt = paused ? DateTime.Now : null;
        _summaryView.PausedAt = _pausedAt;
        if (_sensorsPanel is not null) _sensorsPanel.Frozen = paused;
        // Resuming shows the newest analysis at once (sampling never stopped).
        if (!paused && _latestLive is not null) _summaryView.SetSummary(_latestLive);
        else _summaryView.InvalidateMeasure();
        _summaryView.InvalidateVisual();
        UpdateChrome();
    }

    /// <summary>The live sessions from the latest scan, so the recorder can keep their trees and label them.</summary>
    public void SetSessions(IEnumerable<ClaudeSession> sessions)
    {
        var list = sessions.ToList();
        // Sessions Perch runs itself wear the Perch mark on the Summary; the rest Claude's (claude.exe's own icon).
        _summaryView.PerchSessionPids = list.Where(s => s.IsPerchControlled && int.TryParse(s.Pid, out _))
            .Select(s => int.Parse(s.Pid)).ToHashSet();
        _sessions = list
            .Where(s => int.TryParse(s.Pid, out _))
            .Select(s => new SessionTag(int.Parse(s.Pid), s.SessionId, s.DisplayName, s.Cwd,
                (s.AttributedConfigDir ?? s.ConfigDir)?.Root))
            .ToArray();
        _recorder?.SetSessions(_sessions);
        _liveRecorder?.SetSessions(_sessions);
    }

    // ── Recording ───────────────────────────────────────────────────────────

    private void ToggleRecording()
    {
        if (_recorder is { IsRecording: true }) StopRecording("stopped");
        else
        {
            StartRecording();
            ShowPage(Page.Recording);
        }
    }

    private void StartRecording()
    {
        StopRecording("stopped");
        ResourceRecordingStore.Prune(ResourceRecordingStore.Keep - 1);

        var path = ResourceRecordingStore.NewFilePath(DateTime.Now);
        var recording = new ResourceRecording { FilePath = path };
        var recorder = new ResourceRecorder(PlatformServices.ProcessTable, PlatformServices.SystemMetrics, path, Environment.ProcessId)
        {
            HookSource = ResourceContext.HooksFor,
        };
        recorder.SetSessions(_sessions);
        recorder.RecordWritten += record => Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_recording, recording)) return;
            recording.Add(record);
            if (record is not (ResourceTick or ResourceEnd)) return;
            // Transcripts and hooks are re-read every half minute while recording: enough to keep the activity lane and
            // the causes current without re-reading every transcript every 5 s.
            if (DateTime.UtcNow - _contextLoadedAt >= TimeSpan.FromSeconds(30) || record is ResourceEnd) LoadContext();
            Refresh();
        });
        recorder.Stopped += _ => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_recorder, recorder)) _recorder = null;
            recorder.Dispose();
            _clock.Stop();
            UpdateChrome();
        });

        _recording = recording;
        _analysis = null;
        _analysedVersion = -1;
        _context = ResourceContext.None;
        _contextLoadedAt = DateTime.UtcNow;
        _cursor = -1;
        _follow = true;
        _selected = null;
        _recorder = recorder;
        try
        {
            recorder.Start();
        }
        catch (Exception ex)
        {
            _recorder = null;
            recorder.Dispose();
            _recording = null;
            Refresh();
            _status.Text = "Couldn't start recording: " + ex.Message;
            return;
        }
        _clock.Start();
        Refresh();
    }

    private void StopRecording(string reason)
    {
        var recorder = _recorder;
        if (recorder is null) return;
        _recorder = null;
        recorder.Stop(reason);
        recorder.Dispose();
        _clock.Stop();
        UpdateChrome();
    }

    private void Load(string path, bool switchPage = true)
    {
        if (switchPage) ShowPage(Page.Recording);
        if (_recorder is { IsRecording: true }) return;
        _status.Text = "Loading…";
        Task.Run(() =>
        {
            var recording = ResourceRecording.Load(path);
            var context = ResourceContext.Load(recording);
            return (recording, context, ResourceAnalysis.Build(recording, context));
        }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible || _recorder is { IsRecording: true }) return;
            if (!t.IsCompletedSuccessfully)
            {
                _status.Text = "Couldn't read that recording.";
                return;
            }
            var (recording, context, analysis) = t.Result;
            _recording = recording;
            _context = context;
            _analysedContext = context;
            _analysis = analysis;
            _analysedVersion = recording.Version;
            _follow = false;
            _selected = null;
            _cursor = analysis.Findings.FirstOrDefault()?.PeakTick ?? analysis.TickCount - 1;
            Refresh();
        }));
    }

    // ── View ────────────────────────────────────────────────────────────────

    // Reads the transcripts and hook settings for the current recording off the UI thread, from copies taken here.
    private void LoadContext()
    {
        if (_contextLoading || _recording is not { Ticks.Count: > 0 } recording) return;
        _contextLoading = true;
        _contextLoadedAt = DateTime.UtcNow;
        var sessions = recording.Sessions.ToList();
        var hooks = recording.Hooks.ToList();
        var first = recording.Ticks[0].AtUtc;
        var last = recording.Ticks[^1].AtUtc;
        Task.Run(() => ResourceContext.Load(sessions, hooks, first, last)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            _contextLoading = false;
            if (!IsVisible || !ReferenceEquals(_recording, recording) || !t.IsCompletedSuccessfully) return;
            _context = t.Result;
            Refresh();
        }));
    }

    private void Refresh()
    {
        if (_recording is { } r && (r.Version != _analysedVersion || !ReferenceEquals(_context, _analysedContext)))
            RequestAnalysis(r);
        else if (_recording is null)
            _analysis = null;
        ShowAnalysis();
    }

    private void RequestAnalysis(ResourceRecording recording)
    {
        if (_analysing) { _analyseAgain = true; return; }
        long wait = _nextAnalysisAt - Environment.TickCount64;
        if (wait > 0 && _recorder is { IsRecording: true })
        {
            _analysisRetry ??= new DispatcherTimer();
            _analysisRetry.Stop();
            _analysisRetry.Interval = TimeSpan.FromMilliseconds(wait);
            _analysisRetry.Tick -= OnAnalysisRetry;
            _analysisRetry.Tick += OnAnalysisRetry;
            _analysisRetry.Start();
            return;
        }

        _analysing = true;
        var snapshot = recording.Snapshot();
        var context = _context;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Task.Run(() => ResourceAnalysis.Build(snapshot, context)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            _analysing = false;
            _nextAnalysisAt = Environment.TickCount64 + 4 * sw.ElapsedMilliseconds;
            if (IsVisible && ReferenceEquals(_recording, recording) && t.IsCompletedSuccessfully)
            {
                _analysis = t.Result;
                _analysedVersion = snapshot.Version;
                _analysedContext = context;
                ShowAnalysis();
            }
            if (_analyseAgain)
            {
                _analyseAgain = false;
                Refresh();
            }
        }));
    }

    private void OnAnalysisRetry(object? sender, EventArgs e)
    {
        _analysisRetry?.Stop();
        if (IsVisible) Refresh();
    }

    // Puts the current analysis (possibly one tick behind the recording while the next builds) on screen.
    private void ShowAnalysis()
    {
        int count = _analysis?.TickCount ?? 0;
        if (count == 0) _cursor = -1;
        else if (_follow || _cursor < 0 || _cursor >= count) _cursor = count - 1;

        if (_selected is not null && _analysis is not null && !_analysis.Findings.Contains(_selected)) _selected = null;

        _timeline.SetAnalysis(_recording is null ? null : _analysis);
        _timeline.SetCursor(_cursor);
        _timeline.SetSelected(_selected);
        _breakdown.SetData(_recording is null ? null : _analysis, _cursor);
        RebuildFindings();
        RefreshHooks();
        UpdateChrome();
    }

    private void UpdateChrome()
    {
        bool recording = _recorder is { IsRecording: true };
        _startStop.Content = recording ? "Stop recording" : "Start recording";
        _live.IsVisible = recording && !_follow && _page == Page.Recording;
        _recordings.IsEnabled = !recording;

        int samples = _analysis?.TickCount ?? 0;
        _pause.IsVisible = _page == Page.Summary;
        _pause.Content = _pausedAt is null ? "Pause" : "Resume";
        if (!recording && _page == Page.Summary)
        {
            _status.Text = _pausedAt is { } at
                ? $"Paused at {at:HH:mm:ss}  ·  still sampling"
                : _liveRecorder is not null ? "Live  ·  every 2 s  ·  last 5 minutes" : "Live view stopped";
            _status.Foreground = _pausedAt is null ? Palette.MutedBrush : Palette.AccentBrush;
        }
        else if (recording && _recording?.Header is { } h)
        {
            _status.Text = $"● Recording  ·  {ResourceFormat.Duration(DateTime.UtcNow - h.StartedUtc)}  ·  {samples} samples every 5 s";
            _status.Foreground = Palette.ErrorBrush;
        }
        else if (_recording?.Header is { } loaded && samples > 0)
        {
            var ticks = _recording.Ticks;
            var length = ticks[^1].AtUtc - loaded.StartedUtc;
            _status.Text = $"{loaded.StartedUtc.ToLocalTime():ddd d MMM, HH:mm}  ·  {ResourceFormat.Duration(length)}  ·  {samples} samples"
                           + (_recording.End is null ? "  ·  cut off (Perch closed mid-recording)" : "");
            _status.Foreground = Palette.FgBrush;
        }
        else
        {
            _status.Text = "Not recording";
            _status.Foreground = Palette.MutedBrush;
        }
    }

    private void RebuildFindings()
    {
        var findings = _analysis?.Findings ?? [];
        if (_shownFindings is not null && findings.SequenceEqual(_shownFindings) && _findings.Children.Count > 0)
        {
            foreach (var child in _findings.Children.OfType<Button>())
                child.Background = Equals(child.Tag, _selected) ? Palette.ButtonBgBrush : Brushes.Transparent;
            return;
        }
        _shownFindings = findings;
        _findings.Children.Clear();

        if (findings.Count == 0)
        {
            _findings.Children.Add(new TextBlock
            {
                Text = _analysis is { TickCount: > 0 }
                    ? "Nothing stood out yet. Findings appear here as peaks, saturation, memory pressure, runaway or duplicated processes and orphans are spotted."
                    : "Findings appear here once there is a recording to look at.",
                TextWrapping = TextWrapping.Wrap, Foreground = Palette.MutedBrush, FontSize = 12.5,
            });
            return;
        }

        foreach (var f in findings)
            _findings.Children.Add(FindingCard(f));
    }

    private Button FindingCard(ResourceFinding f)
    {
        var a = _analysis!;
        var ticks = a.Recording.Ticks;
        string when = ticks.Count > f.PeakTick ? ticks[f.PeakTick].AtUtc.ToLocalTime().ToString("HH:mm:ss") : "";
        if (f.EndTick > f.StartTick) when += "  ·  " + ResourceFormat.Duration(a.TickInterval * (f.EndTick - f.StartTick + 1));

        var text = new StackPanel
        {
            Spacing = 3,
            Children =
            {
                new TextBlock { Text = f.Title, FontWeight = FontWeight.SemiBold, FontSize = 13, Foreground = Palette.TitleBrush, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = f.Detail, FontSize = 12, Foreground = Palette.FgBrush, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = when, FontSize = 11, Foreground = Palette.MutedBrush },
            },
        };
        if (f.Advice is { Length: > 0 } advice)
        {
            var adviceBody = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = "What you can do", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Palette.AccentBrush },
                    new TextBlock { Text = advice, FontSize = 12, Foreground = Palette.FgBrush, TextWrapping = TextWrapping.Wrap },
                },
            };
            if (LocalPath(f.ActionPath) is { } file)
            {
                var open = new Button
                {
                    Content = f.ActionLabel ?? "Open file", FontSize = 11.5, Padding = new Thickness(8, 3),
                    CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
                };
                ToolTip.SetTip(open, file);
                open.Click += (_, e) =>
                {
                    e.Handled = true;
                    try { PlatformServices.FileRevealer.OpenInEditor(file); } catch { }
                };
                adviceBody.Children.Add(open);
            }
            if (f.HookCauseKey is { } hookKey)
            {
                var runs = new Button
                {
                    Content = "See its runs by event", FontSize = 11.5, Padding = new Thickness(8, 3),
                    CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
                };
                runs.Click += (_, e) =>
                {
                    e.Handled = true;
                    ShowPage(Page.Hooks, focusHook: hookKey);
                };
                adviceBody.Children.Add(runs);
            }
            text.Children.Add(new Border
            {
                Child = adviceBody, Margin = new Thickness(0, 4, 0, 0), Padding = new Thickness(8, 6),
                CornerRadius = new CornerRadius(5), Background = OverlayDrawBrush(Palette.Accent, 0.08),
                BorderBrush = OverlayDrawBrush(Palette.Accent, 0.35), BorderThickness = new Thickness(1, 0, 0, 0),
            });
        }
        var bar = new Border
        {
            Width = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 10, 0),
            Background = new SolidColorBrush(ResourceTimelineView.SeverityColor(f.Severity)),
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { bar, text } };
        Grid.SetColumn(text, 1);

        var button = new Button
        {
            Content = grid, Tag = f, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8),
            Background = Equals(f, _selected) ? Palette.ButtonBgBrush : Brushes.Transparent,
            BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
        };
        button.Click += (_, _) => SelectFinding(f);
        return button;
    }

    private static IBrush OverlayDrawBrush(Color color, double opacity) => Rendering.OverlayDraw.Brush(color, opacity);

    // A finding's file, as a path on this machine: recorded paths have the profile folder masked as "~". Null when it
    // isn't here (a recording from another machine, or a plugin since removed).
    private static string? LocalPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var local = path.StartsWith('~')
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..]
            : path;
        return File.Exists(local) ? local : null;
    }

    /// <summary>The render harness switches pages by name (Summary, Recording, Hooks).</summary>
    internal void ShowPageForRender(string page) => ShowPage(Enum.Parse<Page>(page));

    /// <summary>The render harness pauses and resumes the Summary.</summary>
    internal void SetPausedForRender(bool paused) => SetPaused(paused);

    internal void ToggleRecordingForRender() => ToggleRecording();

    private void ShowPage(Page page, string? focusHook = null)
    {
        _page = page;
        _summaryPage.IsVisible = page == Page.Summary;
        _overviewPage.IsVisible = page == Page.Recording;
        _hooksScroll.IsVisible = page == Page.Hooks;
        StyleTabs();
        // The live sampler runs only while its page is on screen.
        if (page == Page.Summary && IsVisible) StartLive(); else StopLive();
        UpdateChrome();
        if (page != Page.Hooks) return;
        RefreshHooks();
        if (focusHook is null) return;
        _hookView.FocusHook(focusHook);
        // Scroll once the expanded card has been laid out.
        Dispatcher.UIThread.Post(() =>
        {
            if (_hookView.TopOf(focusHook) is { } top) _hooksScroll.Offset = new Vector(0, Math.Max(0, top - 8));
        }, DispatcherPriority.Background);
    }

    private void StyleTabs()
    {
        foreach (var (tab, on) in new[] { (_summaryTab, _page == Page.Summary), (_overviewTab, _page == Page.Recording), (_hooksTab, _page == Page.Hooks) })
        {
            tab.Background = on ? Palette.AccentBrush : Palette.ButtonBgBrush;
            tab.Foreground = on ? Palette.OnAccentBrush : Palette.FgBrush;
        }
    }

    private void RefreshHooks()
    {
        if (!_hooksScroll.IsVisible || _analysis is not { } a || ReferenceEquals(_hooksBuiltFor, a)) return;
        _hooksBuiltFor = a;
        IReadOnlyList<HookReport> reports;
        try { reports = HookActivity.Build(a, _analysedContext ?? _context); }
        catch { reports = []; }
        _hookView.SetReports(reports, (_analysedContext ?? _context).Activity is { Count: > 0 });
    }

    private void SelectFinding(ResourceFinding f)
    {
        if (_analysis is not { } a) return;
        _selected = f;
        _follow = false;
        _cursor = Math.Clamp(f.PeakTick, 0, Math.Max(0, a.TickCount - 1));
        string? group = f.GroupKey ?? (f.ProcId is { } id ? a.GroupOf(id).Key : null);
        _breakdown.Highlight(group, f.ProcId);
        Refresh();
    }

    private void ShowRecordingsMenu()
    {
        var items = new List<Control>();
        var files = ResourceRecordingStore.List();
        if (files.Count == 0)
            items.Add(new MenuItem { Header = "No saved recordings", IsEnabled = false });
        MenuFlyout? flyout = null;
        foreach (var file in files)
        {
            string started = ResourceRecordingStore.StartedAt(file) is { } at ? at.ToString("ddd d MMM, HH:mm:ss") : file.Name;
            bool current = string.Equals(file.FullName, _recording?.FilePath, StringComparison.OrdinalIgnoreCase);
            var path = file.FullName;

            // A "✕" at the row's end deletes it. It's a plain Border, not a Button, so the press reaches the menu item
            // as usual and the item's one Click decides: a press that started on the ✕ deletes, anywhere else loads.
            var glyph = new TextBlock { Text = "✕", FontSize = 11, Foreground = Palette.MutedBrush, VerticalAlignment = VerticalAlignment.Center };
            var delete = new Border
            {
                Child = glyph, Padding = new Thickness(6, 2), Margin = new Thickness(16, 0, 0, 0), CornerRadius = new CornerRadius(4),
                Background = Brushes.Transparent, [DockPanel.DockProperty] = Dock.Right,
            };
            ToolTip.SetTip(delete, "Delete this recording");
            delete.PointerEntered += (_, _) => { glyph.Foreground = Palette.ErrorBrush; delete.Background = Palette.OverlayRowHoverBrush; };
            delete.PointerExited += (_, _) => { glyph.Foreground = Palette.MutedBrush; delete.Background = Brushes.Transparent; };
            bool deletePressed = false;
            var item = new MenuItem
            {
                Header = new DockPanel
                {
                    LastChildFill = true,
                    Children = { delete, new TextBlock { Text = $"{started}  ({ResourceFormat.Bytes(file.Length)})", VerticalAlignment = VerticalAlignment.Center } },
                },
                ToggleType = MenuItemToggleType.Radio, IsChecked = current,
            };
            item.AddHandler(PointerPressedEvent, (_, e) => deletePressed = e.Source is Visual v && (ReferenceEquals(v, delete) || delete.IsVisualAncestorOf(v)),
                RoutingStrategies.Tunnel);
            item.Click += (_, _) =>
            {
                if (deletePressed)
                {
                    deletePressed = false;
                    flyout?.Hide();
                    _ = DeleteRecordingAsync(path, started);
                }
                else Load(path);
            };
            items.Add(item);
        }
        items.Add(new Separator());
        var folder = new MenuItem { Header = "Show folder" };
        folder.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(ResourceRecordingStore.Directory);
                PlatformServices.FileRevealer.RevealInFileManager(_recording?.FilePath ?? ResourceRecordingStore.Directory);
            }
            catch { }
        };
        items.Add(folder);
        flyout = new MenuFlyout { ItemsSource = items, Placement = PlacementMode.BottomEdgeAlignedRight };
        flyout.ShowAt(_recordings);
    }

    // Asks, then deletes one saved recording. The Recordings menu is disabled while recording, so the file being
    // written is never offered; the one open on the Recording page can be, and the page empties with it.
    private async Task DeleteRecordingAsync(string path, string started)
    {
        bool ok = await ConfirmDialog.ShowAsync(this, "Delete recording",
            $"Delete the recording from {started}? Its file is removed from disk; this can't be undone.", "Delete", "Keep");
        if (!ok || _recorder is { IsRecording: true }) return;
        if (!ResourceRecordingStore.Delete(path))
        {
            _status.Text = "Couldn't delete that recording.";
            _status.Foreground = Palette.WarnBrush;
            return;
        }
        if (string.Equals(path, _recording?.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            _recording = null;
            _analysis = null;
            _cursor = -1;
            _selected = null;
            Refresh();
        }
        _status.Text = $"Deleted the recording from {started}.";
        _status.Foreground = Palette.MutedBrush;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // Ctrl+F searches the Summary's list.
        if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control) && _page == Page.Summary)
        {
            _summaryHost.Search.Focus();
            _summaryHost.Search.SelectAll();
            e.Handled = true;
            base.OnKeyDown(e);
            return;
        }
        // Space pauses/resumes the Summary, unless a text box (a sensor being renamed) has the key.
        if (e.Key == Key.Space && _page == Page.Summary && e.Source is not TextBox)
        {
            TogglePause();
            e.Handled = true;
            base.OnKeyDown(e);
            return;
        }
        // The arrows scrub the recording's cursor, so only on its page.
        int count = _page == Page.Recording ? _analysis?.TickCount ?? 0 : 0;
        int? to = e.Key switch
        {
            Key.Left when count > 0 => Math.Max(0, _cursor - 1),
            Key.Right when count > 0 => Math.Min(count - 1, _cursor + 1),
            Key.Home when count > 0 => 0,
            Key.End when count > 0 => count - 1,
            _ => null,
        };
        if (to is { } tick)
        {
            _cursor = tick;
            _follow = _recorder is { IsRecording: true } && tick == count - 1;
            _timeline.SetCursor(tick);
            _breakdown.SetData(_analysis, tick);
            UpdateChrome();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _recorder is not { IsRecording: true })
        {
            Close();
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    private static Button ToolbarButton(string text, Action onClick, bool accent = false)
    {
        var b = new Button
        {
            Content = text, Height = 30, FontSize = 12.5, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        if (accent)
        {
            b.Background = Palette.AccentBrush;
            b.Foreground = Palette.OnAccentBrush;
        }
        b.Click += (_, _) => onClick();
        return b;
    }
}
