using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Perch.Avalonia.Theming;
using Perch.Data.Resources;
using Perch.Platform;

namespace Perch.Avalonia.Windows;

/// <summary>
/// Looks inside one process (docs/system-monitor-plan.md SM5): its threads with their CPU now and where each started,
/// what its working set is made of, its memory map grouped by image / mapped file / private data, and its modules.
/// Opened from a process row's right-click menu in the Resource monitor, which owns it (one at a time, retargeted).
/// Threads refresh every 2 s; the memory map is read once on open and again on Refresh (it walks every region).
/// </summary>
internal sealed class ProcessInspectorWindow : Window
{
    private const int MaxThreadRows = 40, MaxRegionRows = 60;

    private readonly IProcessInspector _inspector;
    private readonly TextBlock _title = new() { FontSize = 16, FontWeight = FontWeight.Bold, Foreground = Palette.TitleBrush };
    private readonly TextBlock _command = new()
    {
        FontSize = 11.5, Foreground = Palette.MutedBrush, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0),
    };
    private readonly TextBlock _summary = new() { FontSize = 12.5, Foreground = Palette.FgBrush, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _notice = new()
    {
        FontSize = 12, Foreground = Palette.WarnBrush, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 6, 0, 0),
    };
    private readonly StackPanel _threads = new() { Spacing = 0 };
    private readonly StackPanel _memory = new() { Spacing = 0 };
    private readonly StackPanel _modules = new() { Spacing = 0 };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Button _threadsTab, _memoryTab, _modulesTab, _refresh;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };

    private int _pid;
    private string? _refused;
    private IReadOnlyList<ThreadSample>? _prevThreads;
    private IReadOnlyList<ThreadRow> _threadRows = [];
    private DateTime _prevAt;
    private ProcessDeepRead? _deep;
    private string? _deepError;
    private bool _threadsBusy, _deepBusy;
    private double _cpuNow;
    private int _threadCount;

    public ProcessInspectorWindow(IProcessInspector inspector)
    {
        _inspector = inspector;
        Title = "Process inspector";
        Width = 900;
        Height = 760;
        MinWidth = 560;
        MinHeight = 420;
        Background = Palette.SurfaceSunkenBrush;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _threadsTab = Tab("Threads", 0);
        _memoryTab = Tab("Memory", 1);
        _modulesTab = Tab("Modules", 2);
        _refresh = new Button { Content = "Refresh memory", Height = 28, FontSize = 12, Padding = new Thickness(10, 0), VerticalContentAlignment = VerticalAlignment.Center };
        _refresh.Click += (_, _) => ReadDeep();
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _threadsTab, _memoryTab, _modulesTab } };
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 12, 0, 0), Children = { tabs, _refresh } };
        Grid.SetColumn(_refresh, 1);

        var header = new Border
        {
            Background = Palette.FormBgBrush, Padding = new Thickness(16, 12), [DockPanel.DockProperty] = Dock.Top,
            Child = new StackPanel { Children = { _title, _command, _summary, _notice, bar } },
        };
        _scroll.Content = new Border { Padding = new Thickness(16, 10), Child = new Panel { Children = { _threads, _memory, _modules } } };
        Content = new DockPanel { Children = { header, _scroll } };
        _timer.Tick += (_, _) => ReadThreads();
        ShowTab(0);
    }

    /// <summary>Points the window at a process and reads it.</summary>
    public void Inspect(int pid, string name, string? commandLine)
    {
        _pid = pid;
        _prevThreads = null;
        _deep = null;
        _deepError = null;
        _cpuNow = 0;
        _threadCount = 0;
        Title = $"{name} ({pid}) · Process inspector";
        _title.Text = $"{name}  ({pid})";
        _command.Text = commandLine ?? "";
        _command.IsVisible = !string.IsNullOrEmpty(commandLine);
        ToolTip.SetTip(_command, commandLine);
        _refused = ProcessInspection.Refuses(pid, name);
        _threads.Children.Clear();
        _memory.Children.Clear();
        _modules.Children.Clear();
        UpdateHeader();
        if (_refused is not null) { _timer.Stop(); return; }
        ReadThreads();
        ReadDeep();
        _timer.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        base.OnClosed(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        base.OnKeyDown(e);
    }

    // ── Reading ─────────────────────────────────────────────────────────────

    private void ReadThreads()
    {
        if (_threadsBusy || _refused is not null) return;
        _threadsBusy = true;
        int pid = _pid;
        Task.Run(() => _inspector.ReadThreads(pid)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            _threadsBusy = false;
            if (!IsVisible || pid != _pid) return;
            if (!t.IsCompletedSuccessfully || t.Result is not { } threads)
            {
                _timer.Stop();
                _notice.Text = "The process has exited.";
                _notice.IsVisible = true;
                return;
            }
            var now = DateTime.UtcNow;
            var rows = ProcessMemoryMath.Threads(threads, _prevThreads, (now - _prevAt).TotalSeconds,
                Environment.ProcessorCount, _deep?.Modules ?? []);
            _prevThreads = threads;
            _prevAt = now;
            _cpuNow = rows.Sum(r => r.CpuPercent);
            _threadCount = threads.Count;
            _threadRows = rows;
            RenderThreads(rows);
            UpdateHeader();
        }));
    }

    private void ReadDeep()
    {
        if (_deepBusy || _refused is not null) return;
        _deepBusy = true;
        _refresh.IsEnabled = false;
        int pid = _pid;
        Task.Run(() => _inspector.ReadDeep(pid)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            _deepBusy = false;
            _refresh.IsEnabled = true;
            if (!IsVisible || pid != _pid) return;
            (_deep, _deepError) = t.IsCompletedSuccessfully ? t.Result : (null, "Couldn't read the process.");
            // The first thread read usually lands before the modules: name the start addresses now.
            if (_deep is { } deep && _threadRows.Count > 0)
            {
                _threadRows = _threadRows.Select(r =>
                {
                    var (module, offset) = ProcessMemoryMath.ModuleAt(r.Thread.StartAddress, deep.Modules);
                    return r with { StartModule = module, StartOffset = offset };
                }).ToList();
                RenderThreads(_threadRows);
            }
            RenderMemory();
            RenderModules();
            UpdateHeader();
        }));
    }

    // ── Rendering ───────────────────────────────────────────────────────────

    private void UpdateHeader()
    {
        if (_refused is not null)
        {
            _summary.Text = "";
            _notice.Text = _refused;
            _notice.IsVisible = true;
            return;
        }
        var parts = new List<string> { $"CPU {ResourceFormat.Percent(_cpuNow)}", $"{_threadCount} threads" };
        if (_deep is { } d)
        {
            var ws = ProcessMemoryMath.Compose(d.WorkingSet, d.PageSize);
            parts.Add($"working set {ResourceFormat.Bytes(ws.Total)} (private {ResourceFormat.Bytes(ws.Private)}, proportional share {ResourceFormat.Bytes(ws.Proportional)})");
            parts.Add($"{d.Modules.Count} modules");
        }
        _summary.Text = string.Join("  ·  ", parts);
        _notice.Text = _deepError ?? "";
        _notice.IsVisible = _deepError is not null;
    }

    private void RenderThreads(IReadOnlyList<ThreadRow> rows)
    {
        _threads.Children.Clear();
        _threads.Children.Add(Row(true, ("Thread", 80, false), ("CPU", 64, true), ("CPU time", 90, true), ("Started in", 0, false), ("State", 150, false)));
        foreach (var r in rows.Take(MaxThreadRows))
        {
            string start = r.StartModule is { } m ? $"{m}+0x{r.StartOffset:x}" : r.Thread.StartAddress != 0 ? $"0x{r.Thread.StartAddress:x}" : "—";
            _threads.Children.Add(Row(false,
                (r.Thread.Tid.ToString(), 80, false),
                (ResourceFormat.Percent(r.CpuPercent), 64, true),
                (Time(r.Thread.Cpu), 90, true),
                (start, 0, false),
                (ProcessMemoryMath.StateText(r.Thread.State, r.Thread.WaitReason), 150, false)));
        }
        if (rows.Count > MaxThreadRows)
            _threads.Children.Add(Note($"+{rows.Count - MaxThreadRows} more threads, all quieter than these."));
        if (_prevThreads is null || rows.All(r => r.CpuPercent == 0))
            _threads.Children.Add(Note("CPU per thread appears from the second reading (2 s)."));
    }

    private void RenderMemory()
    {
        _memory.Children.Clear();
        if (_deep is not { } d)
        {
            _memory.Children.Add(Note(_deepError ?? "Reading…"));
            return;
        }
        var ws = ProcessMemoryMath.Compose(d.WorkingSet, d.PageSize);
        _memory.Children.Add(Heading("Working set"));
        _memory.Children.Add(CompositionBar(ws));
        _memory.Children.Add(Note(
            $"Private {ResourceFormat.Bytes(ws.Private)}: only this process has these pages.  ·  Shareable but unshared {ResourceFormat.Bytes(ws.ShareableSole)}: " +
            $"DLL or file pages only it maps right now.  ·  Shared {ResourceFormat.Bytes(ws.Shared)}: mapped by others too. " +
            $"Its proportional share, counting shared pages split between their users, is about {ResourceFormat.Bytes(ws.Proportional)}."));

        var groups = ProcessMemoryMath.Group(d.Regions, d.WorkingSet, d.PageSize);
        _memory.Children.Add(Heading("Memory map"));
        _memory.Children.Add(Note("Committed is memory set aside for the process; resident is the part in RAM now. Reserved is only address space claimed for later, not memory."));
        foreach (var kind in new[] { RegionKind.Private, RegionKind.Image, RegionKind.Mapped })
        {
            var of = groups.Where(g => g.Kind == kind).ToList();
            if (of.Count == 0) continue;
            _memory.Children.Add(Note($"{KindText(kind)}: {ResourceFormat.Bytes(of.Sum(g => g.Committed))} committed, " +
                                      $"{ResourceFormat.Bytes(of.Sum(g => g.Resident))} resident, {ResourceFormat.Bytes(of.Sum(g => g.Reserved))} reserved"
                                      + (kind == RegionKind.Private ? "" : $" across {of.Count} {(kind == RegionKind.Image ? "images" : "files")}")));
        }
        _memory.Children.Add(Row(true, ("Kind", 90, false), ("What", 0, false), ("Committed", 96, true), ("Resident", 96, true), ("Regions", 70, true)));
        foreach (var g in groups.Take(MaxRegionRows))
            _memory.Children.Add(Row(false,
                (KindText(g.Kind), 90, false), (g.Name, 0, false),
                (ResourceFormat.Bytes(g.Committed), 96, true), (ResourceFormat.Bytes(g.Resident), 96, true), (g.Regions.ToString(), 70, true)));
        if (groups.Count > MaxRegionRows) _memory.Children.Add(Note($"+{groups.Count - MaxRegionRows} smaller groups."));
    }

    private void RenderModules()
    {
        _modules.Children.Clear();
        if (_deep is not { } d)
        {
            _modules.Children.Add(Note(_deepError ?? "Reading…"));
            return;
        }
        _modules.Children.Add(Note($"{d.Modules.Count} modules, {ResourceFormat.Bytes(d.Modules.Sum(m => m.Size))} of images (their resident pages are on the Memory tab)."));
        _modules.Children.Add(Row(true, ("Module", 220, false), ("Path", 0, false), ("Size", 90, true)));
        foreach (var m in d.Modules.OrderByDescending(m => m.Size))
            _modules.Children.Add(Row(false, (m.Name, 220, false), (m.Path, 0, false), (ResourceFormat.Bytes(m.Size), 90, true)));
    }

    private static string KindText(RegionKind kind) => kind switch
    {
        RegionKind.Image => "Image",
        RegionKind.Mapped => "Mapped file",
        _ => "Private",
    };

    private static string Time(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : t.TotalMinutes >= 1 ? $"{t.Minutes}m {t.Seconds:00}s" : $"{t.TotalSeconds:0.0}s";

    // A table row: fixed-width cells, one star cell (width 0) that takes the rest. Paths in a star cell keep their
    // file name and lose the leading directory (CLAUDE.md: never trim the name off a path).
    private static Control Row(bool header, params (string text, double width, bool right)[] cells)
    {
        var grid = new Grid { Margin = new Thickness(0, header ? 8 : 0, 0, header ? 2 : 0) };
        for (int i = 0; i < cells.Length; i++)
        {
            var (text, width, right) = cells[i];
            grid.ColumnDefinitions.Add(width > 0 ? new ColumnDefinition(width, GridUnitType.Pixel) : new ColumnDefinition(1, GridUnitType.Star));
            var tb = new TextBlock
            {
                Text = text, FontSize = header ? 11 : 12, FontWeight = header ? FontWeight.SemiBold : FontWeight.Normal,
                Foreground = header ? Palette.MutedBrush : Palette.FgBrush, VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = right ? TextAlignment.Right : TextAlignment.Left,
                Margin = new Thickness(right ? 8 : i > 0 ? 16 : 0, 3, right ? 0 : 8, 3),
                TextTrimming = width > 0 ? TextTrimming.CharacterEllipsis : TextTrimming.PrefixCharacterEllipsis,
            };
            if (!header && width == 0) ToolTip.SetTip(tb, text);
            Grid.SetColumn(tb, i);
            grid.Children.Add(tb);
        }
        return new Border
        {
            Child = grid, BorderBrush = Palette.SeparatorBrush, BorderThickness = new Thickness(0, 0, 0, 1),
            Background = header ? Brushes.Transparent : null,
        };
    }

    private static Control CompositionBar(WorkingSetComposition ws)
    {
        var grid = new Grid { Height = 14, Margin = new Thickness(0, 4, 0, 6) };
        long total = Math.Max(1, ws.Total);
        foreach (var (bytes, color, opacity) in new[]
                 {
                     (ws.Private, Palette.Accent, 0.9), (ws.ShareableSole, Palette.Accent, 0.45), (ws.Shared, Palette.Muted, 0.5),
                 })
        {
            if (bytes <= 0) continue;
            grid.ColumnDefinitions.Add(new ColumnDefinition((double)bytes / total, GridUnitType.Star));
            var cell = new Border { Background = new SolidColorBrush(color, opacity) };
            Grid.SetColumn(cell, grid.ColumnDefinitions.Count - 1);
            grid.Children.Add(cell);
        }
        return new Border { CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = grid };
    }

    private static TextBlock Heading(string text) => new()
    {
        Text = text, FontSize = 14, FontWeight = FontWeight.Bold, Foreground = Palette.TitleBrush, Margin = new Thickness(0, 10, 0, 2),
    };

    private static TextBlock Note(string text) => new()
    {
        Text = text, FontSize = 12, Foreground = Palette.MutedBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 2),
    };

    private Button Tab(string text, int index)
    {
        var b = new Button { Content = text, Height = 28, FontSize = 12.5, Padding = new Thickness(12, 0), CornerRadius = new CornerRadius(6), VerticalContentAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => ShowTab(index);
        return b;
    }

    private void ShowTab(int index)
    {
        _threads.IsVisible = index == 0;
        _memory.IsVisible = index == 1;
        _modules.IsVisible = index == 2;
        foreach (var (b, i) in new[] { (_threadsTab, 0), (_memoryTab, 1), (_modulesTab, 2) })
        {
            b.Background = i == index ? Palette.AccentBrush : Palette.ButtonBgBrush;
            b.Foreground = i == index ? Palette.OnAccentBrush : Palette.FgBrush;
        }
        _scroll.Offset = default;
    }

    /// <summary>The render harness switches tabs.</summary>
    internal void ShowTabForRender(int index) => ShowTab(index);
}
