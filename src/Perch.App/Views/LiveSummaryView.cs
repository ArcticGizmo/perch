using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Perch.Avalonia.Rendering;
using Perch.Avalonia.Services;
using Perch.Avalonia.Theming;
using Perch.Data.Resources;

namespace Perch.Avalonia.Views;

/// <summary>
/// The Resource monitor's live Summary (docs/system-monitor-plan.md SM2), owner-drawn through one measure-or-paint
/// <see cref="Draw"/>: the verdict ("Chrome is using most of your memory"), CPU / memory / commit cards with the last
/// few minutes, the whole-memory bar, and the applications using the machine now, each with sparklines and its
/// processes on click.
/// </summary>
internal sealed class LiveSummaryView : Control
{
    private const double Pad = 18, Size = 12.5, SmallSize = 11, Gap = 12;
    private const double SparkW = 96, CpuValueW = 52, MemValueW = 72;

    private LiveSummary? _summary;
    private readonly HashSet<string> _expanded = new();
    // Lists opened past their first rows by a click on "+N more" (keys: "procs:<group>", "containers:<group>").
    private readonly HashSet<string> _showAll = new();
    private const string MoreKey = "more:";
    private const string MoreGroupsKey = "groups";
    private readonly List<(Rect hit, string key)> _rowHits = new();
    private readonly List<(Rect hit, ResourceProc proc)> _procHits = new();

    /// <summary>"Inspect process…" from a process row's right-click menu.</summary>
    public event Action<ResourceProc>? InspectRequested;
    private Point? _hover;

    // Only the groups named on the memory bar get a series colour, so a colour always means "that slice of the bar";
    // the rest draw neutral. A group keeps its colour while it stays on the bar, so a re-ranking doesn't repaint
    // Chrome in Docker's colour; a newcomer takes the lowest colour no current bar group holds.
    private readonly Dictionary<string, int> _colorIndex = new();
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    /// <summary>Shown above the verdict before the first sample, and when the sampler couldn't start.</summary>
    public string? Placeholder { get; set; } = "Measuring… the first reading lands in a couple of seconds.";

    /// <summary>When set, the view is frozen on its last summary (the window's Pause): a strip above the verdict says
    /// since when.</summary>
    public DateTime? PausedAt { get; set; }

    public void SetSummary(LiveSummary? summary)
    {
        _summary = summary;
        if (summary is not null)
        {
            var onBar = summary.Memory.Where(m => m.Kind == MemorySegmentKind.Group).Select(m => m.Key).ToHashSet();
            foreach (var gone in _colorIndex.Keys.Where(k => !onBar.Contains(k)).ToList()) _colorIndex.Remove(gone);
            foreach (var key in onBar)
            {
                if (_colorIndex.ContainsKey(key)) continue;
                int free = 0;
                while (_colorIndex.ContainsValue(free)) free++;
                _colorIndex[key] = free;
            }
        }
        InvalidateMeasure();
        InvalidateVisual();
    }

    private Color GroupColor(string key) =>
        _colorIndex.TryGetValue(key, out var i) ? Palette.SeriesColor(i) : Palette.Muted;

    /// <summary>Opens a group's process list (the render harness uses it to check the expanded rows).</summary>
    internal void Expand(string groupKey)
    {
        _expanded.Add(groupKey);
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>Opens a group and its whole process list, past "+N more" (the render harness).</summary>
    internal void ExpandAll(string groupKey)
    {
        _showAll.Add("procs:" + groupKey);
        Expand(groupKey);
    }

    private static Color SegmentColor(MemorySegment s, Func<string, Color> group) => s.Kind switch
    {
        MemorySegmentKind.Group => group(s.Key),
        MemorySegmentKind.OtherApps => Palette.Active.TeamGray.ToColor(),
        MemorySegmentKind.Kernel => Palette.Idle,
        MemorySegmentKind.Overhead => Palette.Muted,
        MemorySegmentKind.GpuShared or MemorySegmentKind.GpuInUse or MemorySegmentKind.GpuReserved => Palette.Accent,
        MemorySegmentKind.FirmwareReserved => Palette.Muted,
        _ => Palette.Active.Track.ToColor(),
    };

    private static double SegmentOpacity(MemorySegmentKind kind) => kind switch
    {
        MemorySegmentKind.Overhead => 0.45,
        MemorySegmentKind.GpuShared => 0.6,
        MemorySegmentKind.GpuReserved => 0.22,
        MemorySegmentKind.FirmwareReserved => 0.18,
        _ => 0.9,
    };

    // The GPU's slices are hatched so they never read as an application whose series colour happens to match.
    private static bool Hatched(MemorySegmentKind kind) =>
        kind is MemorySegmentKind.GpuShared or MemorySegmentKind.GpuInUse or MemorySegmentKind.GpuReserved;

    private static void FillSegment(DrawingContext ctx, Rect r, MemorySegment m, Func<string, Color> group)
    {
        ctx.FillRectangle(OverlayDraw.Brush(SegmentColor(m, group), SegmentOpacity(m.Kind)), r);
        if (Hatched(m.Kind)) Hatch(ctx, r, OverlayDraw.Pen(OverlayDraw.Brush(Palette.Accent, 0.9), 1.2));
    }

    // 45° lines every 6 px, cut to the rectangle by hand (a clip's pop has misbehaved at non-100% scaling).
    private static void Hatch(DrawingContext ctx, Rect r, IPen pen)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        for (double k = r.Left - r.Height; k < r.Right; k += 6)
        {
            double x0 = k, y0 = r.Bottom, x1 = k + r.Height, y1 = r.Top;
            if (x0 < r.Left) { y0 -= r.Left - x0; x0 = r.Left; }
            if (x1 > r.Right) { y1 += x1 - r.Right; x1 = r.Right; }
            if (x1 > x0) ctx.DrawLine(pen, new Point(x0, y0), new Point(x1, y1));
        }
    }

    protected override global::Avalonia.Size MeasureOverride(global::Avalonia.Size availableSize)
    {
        double w = double.IsFinite(availableSize.Width) && availableSize.Width > 0 ? availableSize.Width : 760;
        return new global::Avalonia.Size(w, Draw(null, w));
    }

    public override void Render(DrawingContext ctx)
    {
        // A hidden page's view still gets Render calls before it has ever been laid out (Avalonia paints dirty
        // visuals whether or not they show): nothing to paint at zero width, and the layout maths assumes room.
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        ctx.FillRectangle(Palette.FormBgBrush, new Rect(Bounds.Size));
        Draw(ctx, Bounds.Width);
    }

    private double Draw(DrawingContext? ctx, double width)
    {
        if (ctx is not null) { _rowHits.Clear(); _procHits.Clear(); }
        double y = Pad;
        double inner = Math.Max(200, width - Pad * 2);

        if (_summary is not { } s)
        {
            SearchSlot = default;   // no list yet, so no search box
            var intro = Wrapped(Placeholder ?? "", 13, Palette.MutedBrush, inner);
            ctx?.DrawText(intro, new Point(Pad, y));
            return y + intro.Height + Pad;
        }

        if (PausedAt is { } at) y = DrawPaused(ctx, at, s, y, inner) + 10;
        y = DrawVerdict(ctx, s, y, inner);
        y += Gap + 4;
        y = DrawCards(ctx, s, y, inner);
        y += Gap + 6;
        y = DrawMemoryBar(ctx, s, y, inner);
        y += Gap + 8;
        y = DrawGroups(ctx, s, y, width);
        return y + Pad;
    }

    // ── Paused strip ────────────────────────────────────────────────────────────

    private static double DrawPaused(DrawingContext? ctx, DateTime pausedAt, LiveSummary s, double y, double inner)
    {
        var text = OverlayDraw.Text(
            $"⏸  Paused at {pausedAt:HH:mm:ss}, showing {s.AtUtc.ToLocalTime():HH:mm:ss}  ·  Space or Resume to go live",
            Size, Palette.AccentBrush, FontWeight.SemiBold);
        double h = text.Height + 10;
        if (ctx is not null)
        {
            OverlayDraw.Panel(ctx, new Rect(Pad, y, inner, h), OverlayDraw.Brush(Palette.Accent, 0.10),
                OverlayDraw.Pen(OverlayDraw.Brush(Palette.Accent, 0.45), 1), 6);
            OverlayDraw.TextLeftMid(ctx, text, Pad + 10, y + h / 2);
        }
        return y + h;
    }

    // ── Verdict ─────────────────────────────────────────────────────────────────

    private double DrawVerdict(DrawingContext? ctx, LiveSummary s, double y, double inner)
    {
        var v = s.Verdict;
        var color = v.Resource == VerdictResource.None ? Palette.Active.StatusRunning.ToColor() : Palette.Active.StatusWarn.ToColor();
        var headline = OverlayDraw.Text(v.Headline, 18, Palette.TitleBrush, FontWeight.Bold);
        var detail = Wrapped(v.Detail, 13, Palette.FgBrush, inner - 28);
        double h = 12 + headline.Height + 4 + detail.Height + 12;
        if (ctx is not null)
        {
            var box = new Rect(Pad, y, inner, h);
            OverlayDraw.Panel(ctx, box, OverlayDraw.Brush(color, 0.08), OverlayDraw.Pen(OverlayDraw.Brush(color, 0.35), 1), 8);
            OverlayDraw.Panel(ctx, new Rect(Pad, y, 4, h), OverlayDraw.Brush(color), null, 2);
            ctx.DrawText(headline, new Point(Pad + 16, y + 12));
            ctx.DrawText(detail, new Point(Pad + 16, y + 12 + headline.Height + 4));
        }
        return y + h;
    }

    // ── Cards ───────────────────────────────────────────────────────────────────

    private double DrawCards(DrawingContext? ctx, LiveSummary s, double y, double inner)
    {
        double ramPct = s.RamTotal > 0 ? 100.0 * s.RamUsed / s.RamTotal : 0;
        double commitPct = s.CommitLimit > 0 ? 100.0 * s.CommitUsed / s.CommitLimit : 0;
        var cards = new (string title, string value, string sub, IReadOnlyList<double>? series, double max, Color color)[]
        {
            ("CPU", ResourceFormat.Percent(s.Cpu), $"{s.ProcessCount} processes", s.CpuSeries, 100, LoadColor(s.Cpu)),
            ("Memory", ResourceFormat.Bytes(s.RamUsed), s.RamTotal > 0 ? $"of {ResourceFormat.Bytes(s.RamTotal)} ({ResourceFormat.Percent(ramPct)})" : "",
                s.RamSeries.Select(r => (double)r).ToList(), Math.Max(1, s.RamTotal), LoadColor(ramPct)),
            ("Commit", ResourceFormat.Bytes(s.CommitUsed), s.CommitLimit > 0 ? $"of {ResourceFormat.Bytes(s.CommitLimit)} limit" : "",
                null, 0, LoadColor(commitPct)),
        };
        double cardW = (inner - Gap * (cards.Length - 1)) / cards.Length;
        var titleProbe = OverlayDraw.Text("Ag", SmallSize, Palette.MutedBrush, FontWeight.SemiBold);
        var valueProbe = OverlayDraw.Text("Ag", 20, Palette.TitleBrush, FontWeight.Bold);
        var subProbe = OverlayDraw.Text("Ag", SmallSize, Palette.MutedBrush);
        const double sparkH = 26;
        double h = 10 + titleProbe.Height + 2 + valueProbe.Height + subProbe.Height + 6 + sparkH + 10;
        if (ctx is null) return y + h;

        for (int i = 0; i < cards.Length; i++)
        {
            var (title, value, sub, series, max, color) = cards[i];
            double x = Pad + i * (cardW + Gap);
            OverlayDraw.Panel(ctx, new Rect(x, y, cardW, h), Palette.SurfaceSunkenBrush, OverlayDraw.Pen(Palette.BorderBrush, 1), 8);
            double cy = y + 10;
            ctx.DrawText(OverlayDraw.Text(title.ToUpperInvariant(), SmallSize, Palette.MutedBrush, FontWeight.SemiBold), new Point(x + 12, cy));
            cy += titleProbe.Height + 2;
            ctx.DrawText(OverlayDraw.Text(value, 20, OverlayDraw.Brush(color), FontWeight.Bold), new Point(x + 12, cy));
            cy += valueProbe.Height;
            ctx.DrawText(OverlayDraw.Text(OverlayDraw.Truncate(sub, SmallSize, cardW - 24), SmallSize, Palette.MutedBrush), new Point(x + 12, cy));
            cy += subProbe.Height + 6;
            var area = new Rect(x + 12, cy, cardW - 24, sparkH);
            if (series is { Count: > 1 })
                Sparkline(ctx, area, series, max, color, fill: true);
            else if (s.CommitLimit > 0)
            {
                // Commit has no history in the window worth charting; a gauge says how close to the limit it is.
                var track = new Rect(area.X, area.Y + area.Height / 2 - 4, area.Width, 8);
                OverlayDraw.Pill(ctx, Palette.TrackBrush, track);
                OverlayDraw.Pill(ctx, OverlayDraw.Brush(color), track.WithWidth(Math.Max(8, area.Width * Math.Clamp(commitPct / 100, 0, 1))));
            }
        }
        return y + h;
    }

    private static Color LoadColor(double percent) =>
        percent >= 90 ? Palette.Active.StatusError.ToColor()
        : percent >= 75 ? Palette.Active.StatusWarn.ToColor()
        : Palette.Active.StatusRunning.ToColor();

    // ── Memory bar ──────────────────────────────────────────────────────────────

    private double DrawMemoryBar(DrawingContext? ctx, LiveSummary s, double y, double inner)
    {
        var caption = OverlayDraw.Text("Where your memory is", 14, Palette.TitleBrush, FontWeight.Bold);
        long total = Math.Max(1, s.Memory.Sum(m => m.Bytes));
        string installed = s.Layout is { InstalledBytes: > 0 } l && l.InstalledBytes > s.RamTotal
            ? $"  ·  {ResourceFormat.Bytes(l.InstalledBytes)} installed" : "";
        var right = OverlayDraw.Text($"{ResourceFormat.Bytes(s.RamUsed)} in use of {ResourceFormat.Bytes(s.RamTotal)}{installed}", Size, Palette.MutedBrush);
        if (ctx is not null)
        {
            ctx.DrawText(caption, new Point(Pad, y));
            ctx.DrawText(right, new Point(Pad + inner - right.Width, y + (caption.Height - right.Height) / 2));
        }
        y += caption.Height + 8;

        const double barH = 22;
        if (ctx is not null)
        {
            // No rounded clip: popping PushClip(RoundedRect) re-applied the DPI scale in a 1.5× render, drawing
            // everything after the bar at 2.25×. Plain segments over a rounded track instead.
            var bar = new Rect(Pad, y, inner, barH);
            OverlayDraw.Panel(ctx, bar, Palette.TrackBrush, null, 4);
            double x = Pad;
            foreach (var m in s.Memory)
            {
                double w = inner * m.Bytes / total;
                if (m.Kind != MemorySegmentKind.Free && w > 0)
                {
                    FillSegment(ctx, new Rect(x, y, w, barH), m, GroupColor);
                    if (w > 2) ctx.FillRectangle(Palette.FormBgBrush, new Rect(x + w - 1, y, 1, barH));
                }
                x += w;
                // Where Windows' RAM ends and the memory it never sees (the GPU's carve-out, firmware) begins.
                if (m.Kind < MemorySegmentKind.GpuInUse && NextIsHidden(s.Memory, m))
                    ctx.FillRectangle(Palette.FgBrush, new Rect(x - 1, y - 3, 2, barH + 6));
            }
        }
        y += barH + 10;

        // Legend: swatch, label, size; flowing onto as many lines as it needs.
        var probe = OverlayDraw.Text("Ag", SmallSize, Palette.FgBrush);
        double lineH = probe.Height + 6, lx = Pad;
        foreach (var m in s.Memory)
        {
            string text = $"{m.Label}  {ResourceFormat.Bytes(m.Bytes)}";
            var ft = OverlayDraw.Text(text, SmallSize, m.Kind == MemorySegmentKind.Free ? Palette.MutedBrush : Palette.FgBrush);
            double w = 14 + ft.Width + 18;
            if (lx > Pad && lx + w > Pad + inner) { lx = Pad; y += lineH; }
            if (ctx is not null)
            {
                double mid = y + lineH / 2;
                var swatch = new Rect(lx, mid - 5, 10, 10);
                if (m.Kind == MemorySegmentKind.Free)
                    OverlayDraw.Panel(ctx, swatch, Palette.TrackBrush, OverlayDraw.Pen(Palette.BorderBrush, 1), 2);
                else
                    FillSegment(ctx, swatch, m, GroupColor);
                OverlayDraw.TextLeftMid(ctx, ft, lx + 14, mid);
            }
            lx += w;
        }
        y += lineH;

        // A discrete card's memory is its own, never part of installed RAM: one line under the legend.
        if (s.Layout is { UnifiedGpu: false, DiscreteVramBytes: > 0 } d)
        {
            var vram = OverlayDraw.Text($"Graphics card memory: {ResourceFormat.Bytes(d.DiscreteVramUsedBytes)} in use of {ResourceFormat.Bytes(d.DiscreteVramBytes)} (on the card, not in RAM)",
                SmallSize, Palette.MutedBrush);
            ctx?.DrawText(vram, new Point(Pad, y + 2));
            y += vram.Height + 6;
        }
        return y;
    }

    private static bool NextIsHidden(IReadOnlyList<MemorySegment> segments, MemorySegment m)
    {
        for (int i = 0; i + 1 < segments.Count; i++)
            if (ReferenceEquals(segments[i], m)) return segments[i + 1].Kind >= MemorySegmentKind.GpuInUse;
        return false;
    }

    /// <summary>"GPU 1.5 GB · 12%", or null when the use is negligible.</summary>
    internal static string? GpuText(long bytes, double percent)
    {
        if (bytes < 32L * 1024 * 1024 && percent < 1) return null;
        var parts = new List<string>();
        if (bytes >= 32L * 1024 * 1024) parts.Add(ResourceFormat.Bytes(bytes));
        if (percent >= 1) parts.Add(ResourceFormat.Percent(percent));
        return "GPU " + string.Join(" · ", parts);
    }

    // ── Groups ──────────────────────────────────────────────────────────────────

    private double DrawGroups(DrawingContext? ctx, LiveSummary s, double y, double width)
    {
        var caption = OverlayDraw.Text("What's using it now", 14, Palette.TitleBrush, FontWeight.Bold);
        double memX = width - Pad - MemValueW - 8 - SparkW;
        double cpuX = memX - 20 - CpuValueW - 8 - SparkW;
        // The heading row leaves room for the search box the host places in SearchSlot.
        double headH = Math.Max(caption.Height, SearchH);
        double searchX = Pad + caption.Width + 18;
        SearchSlot = new Rect(searchX, y + (headH - SearchH) / 2, Math.Max(0, Math.Min(280, cpuX - 24 - searchX)), SearchH);
        if (ctx is not null)
        {
            ctx.DrawText(caption, new Point(Pad, y + (headH - caption.Height) / 2));
            var cpuCap = OverlayDraw.Text("CPU", SmallSize, Palette.MutedBrush, FontWeight.SemiBold);
            var memCap = OverlayDraw.Text("MEMORY", SmallSize, Palette.MutedBrush, FontWeight.SemiBold);
            double capY = y + (headH + caption.Height) / 2 - cpuCap.Height;
            ctx.DrawText(cpuCap, new Point(cpuX, capY));
            ctx.DrawText(memCap, new Point(memX, capY));
        }
        y += headH + 8;

        if (s.Groups.Count == 0)
        {
            var none = OverlayDraw.Text("No applications sampled yet.", Size, Palette.MutedBrush);
            ctx?.DrawText(none, new Point(Pad, y));
            return y + none.Height;
        }

        double rowH = OverlayDraw.Text("Ag", Size, Palette.FgBrush).Height + 14;
        double procH = OverlayDraw.Text("Ag", SmallSize, Palette.FgBrush).Height + 6;
        // The busiest groups and every Claude session; the rest behind "+N more applications". A search looks
        // through all of them.
        bool filtering = !string.IsNullOrWhiteSpace(Filter);
        bool allGroups = _showAll.Contains(MoreGroupsKey);
        IReadOnlyList<LiveGroupRow> groups = filtering ? LiveSummary.Filter(s.Groups.Concat(s.MoreGroups), Filter)
            : allGroups ? s.Groups.Concat(s.MoreGroups).ToList() : s.Groups;
        if (groups.Count == 0)
        {
            var none = OverlayDraw.Text($"Nothing running matches “{Filter!.Trim()}”.", Size, Palette.MutedBrush);
            ctx?.DrawText(none, new Point(Pad, y));
            return y + none.Height;
        }
        double cpuMax = Math.Max(25, groups.Max(g => g.CpuSeries.Count > 0 ? g.CpuSeries.Max() : 0));
        long memMax = Math.Max(1, groups.Max(g => g.MemorySeries.Count > 0 ? g.MemorySeries.Max() : 0));

        foreach (var g in groups)
        {
            var row = new Rect(0, y, width, rowH);
            // A group a search matched only through some processes opens on them.
            bool open = _expanded.Contains(g.Group.Key) || g.FilteredFrom is not null;
            if (ctx is not null)
            {
                bool culprit = g.Group.Key == s.Verdict.GroupKey;
                if (culprit) ctx.FillRectangle(OverlayDraw.Brush(Palette.Accent, 0.10), row);
                else if (_hover is { } h && row.Contains(h)) ctx.FillRectangle(Palette.OverlayRowHoverBrush, row);
                ctx.FillRectangle(Palette.SeparatorBrush, new Rect(Pad, y + rowH - 1, width - Pad * 2, 1));

                double mid = y + rowH / 2;
                var color = GroupColor(g.Group.Key);
                OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(open ? "▾" : "▸", Size, Palette.MutedBrush), Pad, mid);
                OverlayDraw.Panel(ctx, new Rect(Pad + 14, mid - 5, 12, 10), OverlayDraw.Brush(color), null, 2);
                DrawIcon(ctx, GroupIcon(g), Pad + 32, mid, 15);
                string label = g.FilteredFrom is { } all ? $"{g.Group.Label}  ·  {g.Procs.Count} of {all}"
                    : g.Procs.Count > 1 ? $"{g.Group.Label}  ·  {g.Procs.Count}" : g.Group.Label;
                double labelW = Math.Max(60, cpuX - 16 - (Pad + LabelX));
                // The group's GPU use, after its name, when there's any worth saying.
                var gpu = GpuText(g.GpuMemory, g.GpuPercent) is { } gt ? OverlayDraw.Text(gt, SmallSize, Palette.AccentBrush) : null;
                if (gpu is not null && labelW > gpu.Width + 80) labelW -= gpu.Width + 12;
                else gpu = null;
                var labelText = OverlayDraw.Text(OverlayDraw.Truncate(label, Size, labelW, FontWeight.SemiBold), Size,
                    Palette.FgBrush, FontWeight.SemiBold);
                OverlayDraw.TextLeftMid(ctx, labelText, Pad + LabelX, mid);
                if (gpu is not null) OverlayDraw.TextLeftMid(ctx, gpu, Pad + LabelX + labelText.Width + 12, mid);

                var sparkRect = new Rect(cpuX, mid - 9, SparkW, 18);
                Sparkline(ctx, sparkRect, g.CpuSeries, cpuMax, color, fill: true);
                var cpu = OverlayDraw.Text(ResourceFormat.Percent(g.Cpu), Size, Palette.FgBrush);
                OverlayDraw.TextLeftMid(ctx, cpu, cpuX + SparkW + 8 + CpuValueW - cpu.Width, mid);

                var memRect = new Rect(memX, mid - 9, SparkW, 18);
                Sparkline(ctx, memRect, g.MemorySeries.Select(m => (double)m).ToList(), memMax, color, fill: true);
                var mem = OverlayDraw.Text(ResourceFormat.Bytes(g.Memory), Size, Palette.FgBrush);
                OverlayDraw.TextLeftMid(ctx, mem, memX + SparkW + 8 + MemValueW - mem.Width, mid);
                _rowHits.Add((row, g.Group.Key));
            }
            y += rowH;
            if (!open) continue;

            // A small group reads best as its tree; a big one (Windows, Chrome) as its heaviest processes first.
            const int maxProcs = 12;
            IEnumerable<BreakdownProc> procs = g.Procs.Count <= maxProcs
                ? g.Procs
                : g.Procs.OrderByDescending(p => p.Sample.Cpu / 100.0 + (s.RamTotal > 0 ? (double)p.Sample.Memory / s.RamTotal : 0))
                    .Select(p => p with { Depth = 0 });
            string procsKey = "procs:" + g.Group.Key;
            bool allProcs = _showAll.Contains(procsKey);
            foreach (var p in allProcs ? procs : procs.Take(maxProcs))
            {
                if (ctx is not null) _procHits.Add((new Rect(0, y, width, procH), p.Proc));
                if (ctx is not null) PaintProc(ctx, p, y, procH, cpuX, memX, g,
                    _colorIndex.ContainsKey(g.Group.Key) ? GroupColor(g.Group.Key) : Palette.Accent, s.GpuByPid, Icons?.For(p.Proc));
                y += procH;
            }
            if (g.Procs.Count > maxProcs)
                y = MoreRow(ctx, procsKey, allProcs ? "Show fewer" : $"+{g.Procs.Count - maxProcs} more", y, width, procH, Pad + 34);
            if (g.Vm is { } vm)
                y = DrawVm(ctx, vm, y, width, cpuX, memX, procH,
                    _colorIndex.ContainsKey(g.Group.Key) ? GroupColor(g.Group.Key) : Palette.Accent);
            y += 4;
        }
        if (s.MoreGroups.Count > 0 && !filtering)
            y = MoreRow(ctx, MoreGroupsKey, allGroups ? "Show fewer" : $"+{s.MoreGroups.Count} more applications", y, width, rowH, Pad + 14);
        return y;
    }

    // ── Icons and search ───────────────────────────────────────────────────────

    private const double LabelX = 52;   // a group's name, after its chevron, colour swatch and icon
    private const double SearchH = 28;

    /// <summary>Program icons for the rows (null: every row gets the generic square).</summary>
    public ProcessIconCache? Icons
    {
        get => _icons;
        set
        {
            if (_icons is not null) _icons.Changed -= InvalidateVisual;
            _icons = value;
            if (_icons is not null) _icons.Changed += InvalidateVisual;
        }
    }
    private ProcessIconCache? _icons;

    /// <summary>The pids of sessions Perch runs itself: their rows wear the Perch mark instead of Claude's.</summary>
    public IReadOnlySet<int> PerchSessionPids { get; set; } = new HashSet<int>();

    /// <summary>What the search box holds; blank shows everything.</summary>
    public string? Filter
    {
        get => _filter;
        set
        {
            if (_filter == value) return;
            _filter = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }
    private string? _filter;

    /// <summary>Where the search box goes, in the "What's using it now" heading row (set by each measure).</summary>
    public Rect SearchSlot { get; private set; }

    private static readonly IImage? PerchMark = LoadPerchMark();

    private static IImage? LoadPerchMark()
    {
        try { return new global::Avalonia.Media.Imaging.Bitmap(global::Avalonia.Platform.AssetLoader.Open(new Uri("avares://perch/Assets/icon.png"))); }
        catch { return null; }
    }

    // Perch's own processes and the sessions it runs wear the Perch mark; any other group its first process's icon
    // that has one (a group led by the kernel, say, falls through to the next).
    private IImage? GroupIcon(LiveGroupRow g)
    {
        if (g.Group.Kind == ResourceGroupKind.Perch) return PerchMark;
        if (g.Group.Kind == ResourceGroupKind.Session && g.Group.Key.StartsWith("session:", StringComparison.Ordinal)
            && int.TryParse(g.Group.Key.AsSpan("session:".Length), out var pid) && PerchSessionPids.Contains(pid))
            return PerchMark;
        if (_icons is null) return null;
        foreach (var p in g.Procs.Take(3))
            if (_icons.For(p.Proc) is { } icon) return icon;
        return null;
    }

    // The icon, or a generic square where there's none (yet).
    private static void DrawIcon(DrawingContext ctx, IImage? icon, double x, double mid, double size)
    {
        var r = new Rect(x, mid - size / 2, size, size);
        if (icon is not null)
        {
            ctx.DrawImage(icon, r);
            return;
        }
        var square = r.Deflate(1.5);
        OverlayDraw.Panel(ctx, square, OverlayDraw.Brush(Palette.Muted, 0.16), OverlayDraw.Pen(OverlayDraw.Brush(Palette.Muted, 0.55), 1), 3);
    }

    // ── Inside the WSL VM (SM6) ─────────────────────────────────────────────────

    private const int MaxContainers = 10;

    private static Color BandColor(VmBandKind kind, Color group) => kind switch
    {
        VmBandKind.Containers or VmBandKind.Processes => group,
        VmBandKind.FileCache => Palette.Idle,
        VmBandKind.Kernel => Palette.Muted,
        _ => Palette.Muted,
    };

    private static double BandOpacity(VmBandKind kind) => kind switch
    {
        VmBandKind.Processes => 0.5,
        VmBandKind.Kernel => 0.6,
        VmBandKind.Freed => 0.18,
        _ => 0.9,
    };

    private static void FillBand(DrawingContext ctx, Rect r, VmBandKind kind, Color group)
    {
        ctx.FillRectangle(OverlayDraw.Brush(BandColor(kind, group), BandOpacity(kind)), r);
        // Freed memory is hatched: it's held by the VM but used by nothing.
        if (kind == VmBandKind.Freed) Hatch(ctx, r, OverlayDraw.Pen(OverlayDraw.Brush(Palette.Muted, 0.8), 1));
    }

    // Under the open Docker / WSL row: the VM's memory as a bar (containers, other Linux processes, file cache, kernel,
    // freed but not returned), the containers with their CPU and memory, and the autoMemoryReclaim advice.
    // "+N more" / "Show fewer": a link-coloured line whose whole band toggles the list.
    private double MoreRow(DrawingContext? ctx, string key, string text, double y, double width, double h, double x)
    {
        if (ctx is not null)
        {
            var band = new Rect(0, y, width, h);
            bool hot = _hover is { } hv && band.Contains(hv);
            if (hot) ctx.FillRectangle(Palette.OverlayRowHoverBrush, band);
            OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(text, SmallSize, hot ? Palette.AccentBrush : Palette.MutedBrush), x, y + h / 2);
            _rowHits.Add((band, MoreKey + key));
        }
        return y + h;
    }

    private double DrawVm(DrawingContext? ctx, VmBreakdown vm, double y, double width, double cpuX, double memX,
        double rowH, Color color)
    {
        double x0 = Pad + 34, inner = width - Pad - x0;
        var snap = vm.Snapshot;
        y += 8;

        // Heading: what was read, and through which distro.
        string where = snap.Mem is { } m
            ? $"Linux uses {ResourceFormat.Bytes(m.Used)} of the VM's {ResourceFormat.Bytes(m.Total)}" + (snap.Distro is { } d ? $"  ·  read via {d}" : "")
            : "Perch couldn't read inside it: no running WSL distro answered";
        var title = OverlayDraw.Text($"INSIDE THE WSL VM ({vm.VmProcess})", SmallSize, Palette.MutedBrush, FontWeight.SemiBold);
        var sub = OverlayDraw.Text(OverlayDraw.Truncate(where, SmallSize, Math.Max(40, inner - title.Width - 12)), SmallSize, Palette.MutedBrush);
        if (ctx is not null)
        {
            ctx.DrawText(title, new Point(x0, y));
            ctx.DrawText(sub, new Point(x0 + title.Width + 12, y));
        }
        y += title.Height + 6;

        if (vm.Bands.Count > 0)
        {
            const double barH = 12;
            if (ctx is not null)
            {
                var bar = new Rect(x0, y, inner, barH);
                OverlayDraw.Panel(ctx, bar, Palette.TrackBrush, null, 3);
                double total = Math.Max(1, vm.Total), x = x0;
                foreach (var b in vm.Bands)
                {
                    double w = inner * b.Bytes / total;
                    if (w <= 0) continue;
                    FillBand(ctx, new Rect(x, y, w, barH), b.Kind, color);
                    if (w > 2) ctx.FillRectangle(Palette.FormBgBrush, new Rect(x + w - 1, y, 1, barH));
                    x += w;
                }
            }
            y += barH + 6;

            var probe = OverlayDraw.Text("Ag", SmallSize, Palette.FgBrush);
            double lineH = probe.Height + 4, lx = x0;
            foreach (var b in vm.Bands)
            {
                var ft = OverlayDraw.Text($"{b.Label}  {ResourceFormat.Bytes(b.Bytes)}", SmallSize, Palette.FgBrush);
                double w = 14 + ft.Width + 18;
                if (lx > x0 && lx + w > x0 + inner) { lx = x0; y += lineH; }
                if (ctx is not null)
                {
                    double mid = y + lineH / 2;
                    FillBand(ctx, new Rect(lx, mid - 5, 10, 10), b.Kind, color);
                    OverlayDraw.TextLeftMid(ctx, ft, lx + 14, mid);
                }
                lx += w;
            }
            y += lineH + 4;
        }

        if (snap.Containers.Count > 0)
        {
            long sum = snap.Containers.Sum(c => c.Memory);
            var head = OverlayDraw.Text($"DOCKER CONTAINERS  ·  {snap.Containers.Count} running, {ResourceFormat.Bytes(sum)}",
                SmallSize, Palette.MutedBrush, FontWeight.SemiBold);
            ctx?.DrawText(head, new Point(x0, y + 2));
            y += head.Height + 6;
            string containersKey = "containers:" + vm.VmProcess;
            bool allContainers = _showAll.Contains(containersKey);
            foreach (var c in allContainers ? snap.Containers : snap.Containers.Take(MaxContainers))
            {
                if (ctx is not null)
                {
                    double mid = y + rowH / 2;
                    // Compose names are project-service-n: cut the middle so both the project and the service show.
                    var name = OverlayDraw.Text(OverlayDraw.ElideMiddle(c.Name, SmallSize, Math.Max(40, (cpuX - 16 - x0) * 0.6)), SmallSize, Palette.FgBrush);
                    OverlayDraw.TextLeftMid(ctx, name, x0 + 14, mid);
                    double imageX = x0 + 14 + name.Width + 10;
                    if (c.Image.Length > 0 && cpuX - 16 - imageX > 40)
                        OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(OverlayDraw.Truncate(c.Image, SmallSize, cpuX - 16 - imageX), SmallSize,
                            Palette.MutedBrush), imageX, mid);
                    var cpu = OverlayDraw.Text(c.Cpu is { } pct ? ResourceFormat.Percent(pct) : "—", SmallSize, Palette.MutedBrush);
                    OverlayDraw.TextLeftMid(ctx, cpu, cpuX + SparkW + 8 + CpuValueW - cpu.Width, mid);
                    // Its share of the whole VM, in the column's graph slot like a process's share of its group.
                    ShareBar(ctx, new Rect(memX, mid - 3, SparkW, 6), vm.Total > 0 ? (double)c.Memory / vm.Total : null, color);
                    var mem = OverlayDraw.Text(ResourceFormat.Bytes(c.Memory), SmallSize, Palette.MutedBrush);
                    OverlayDraw.TextLeftMid(ctx, mem, memX + SparkW + 8 + MemValueW - mem.Width, mid);
                }
                y += rowH;
            }
            if (snap.Containers.Count > MaxContainers)
            {
                var rest = snap.Containers.Skip(MaxContainers).ToList();
                y = MoreRow(ctx, containersKey, allContainers ? "Show fewer" : $"+{rest.Count} more, {ResourceFormat.Bytes(rest.Sum(c => c.Memory))}",
                    y, width, rowH, x0 + 14);
            }
        }

        if (vm.Advice is { } advice)
        {
            var text = Wrapped(advice, SmallSize, Palette.FgBrush, inner - 20);
            double h = text.Height + 12;
            y += 6;
            if (ctx is not null)
            {
                OverlayDraw.Panel(ctx, new Rect(x0, y, inner, h), OverlayDraw.Brush(Palette.Accent, 0.08),
                    OverlayDraw.Pen(OverlayDraw.Brush(Palette.Accent, 0.35), 1), 6);
                ctx.DrawText(text, new Point(x0 + 10, y + 6));
            }
            y += h;
        }
        return y + 6;
    }

    private static void PaintProc(DrawingContext ctx, BreakdownProc p, double y, double h, double cpuX, double memX,
        LiveGroupRow group, Color color, IReadOnlyDictionary<int, Perch.Platform.GpuProcessUsage> gpuByPid, IImage? icon)
    {
        double mid = y + h / 2;
        double x = Pad + 34 + 14 * p.Depth;
        if (p.Depth > 0)
            ctx.DrawLine(OverlayDraw.Pen(Palette.TreeLineBrush, 1), new Point(x - 10, mid), new Point(x - 4, mid));
        DrawIcon(ctx, icon, x, mid, 13);
        x += 18;
        string name = $"{ResourceAnalysis.ToolLabel(p.Proc)} ({p.Proc.Pid})";
        if (gpuByPid.TryGetValue(p.Proc.Pid, out var gpu) && GpuText(gpu.CommittedBytes, gpu.UtilizationPercent) is { } gt)
            name += "  ·  " + gt;
        OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(OverlayDraw.Truncate(name, SmallSize, Math.Max(40, cpuX - 16 - x)), SmallSize,
            Palette.FgBrush), x, mid);
        // Each process's share of its whole group (not of its parent), in the column's graph slot, so the heaviest
        // child stands out at a glance however deep it sits in the tree.
        ShareBar(ctx, new Rect(cpuX, mid - 3, SparkW, 6), group.Cpu > 0 ? p.Sample.Cpu / group.Cpu : null, color);
        ShareBar(ctx, new Rect(memX, mid - 3, SparkW, 6), group.Memory > 0 ? (double)p.Sample.Memory / group.Memory : null, color);
        var cpu = OverlayDraw.Text(ResourceFormat.Percent(p.Sample.Cpu), SmallSize, Palette.MutedBrush);
        OverlayDraw.TextLeftMid(ctx, cpu, cpuX + SparkW + 8 + CpuValueW - cpu.Width, mid);
        var mem = OverlayDraw.Text(ResourceFormat.Bytes(p.Sample.Memory), SmallSize, Palette.MutedBrush);
        OverlayDraw.TextLeftMid(ctx, mem, memX + SparkW + 8 + MemValueW - mem.Width, mid);
    }

    // A share of the group: a thin track filled to the share, with the share as a percentage to its right. No share
    // (the group uses none of it) draws the empty track and a dash.
    private static void ShareBar(DrawingContext ctx, Rect slot, double? share, Color color)
    {
        string label = share is { } v ? ResourceFormat.Percent(v * 100) : "—";
        var text = OverlayDraw.Text(label, SmallSize - 0.5, share is >= 0.5 ? Palette.FgBrush : Palette.MutedBrush,
            share is >= 0.5 ? FontWeight.SemiBold : FontWeight.Normal);
        const double textW = 34;
        var track = new Rect(slot.X, slot.Y, Math.Max(10, slot.Width - textW), slot.Height);
        OverlayDraw.Pill(ctx, Palette.TrackBrush, track);
        if (share is > 0)
            OverlayDraw.Pill(ctx, OverlayDraw.Brush(color), track.WithWidth(Math.Max(track.Height, track.Width * Math.Min(1, share.Value))));
        OverlayDraw.TextLeftMid(ctx, text, slot.Right - text.Width, slot.Y + slot.Height / 2);
    }

    // ── Drawing helpers ─────────────────────────────────────────────────────────

    /// <summary>A sparkline over <paramref name="r"/>, 0 at the bottom and <paramref name="max"/> at the top, the
    /// newest value at the right edge. Shared with the sensors panel.</summary>
    internal static void Sparkline(DrawingContext ctx, Rect r, IReadOnlyList<double> values, double max, Color color, bool fill)
    {
        if (values.Count < 2 || r.Width <= 0 || max <= 0) return;
        double step = r.Width / (values.Count - 1);
        Point At(int i) => new(r.X + i * step, r.Bottom - Math.Clamp(values[i] / max, 0, 1) * r.Height);
        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(At(0), false);
            for (int i = 1; i < values.Count; i++) g.LineTo(At(i));
            g.EndFigure(false);
        }
        if (fill)
        {
            var area = new StreamGeometry();
            using (var g = area.Open())
            {
                g.BeginFigure(new Point(r.X, r.Bottom), true);
                for (int i = 0; i < values.Count; i++) g.LineTo(At(i));
                g.LineTo(new Point(r.Right, r.Bottom));
                g.EndFigure(true);
            }
            ctx.DrawGeometry(OverlayDraw.Brush(color, 0.18), null, area);
        }
        ctx.DrawGeometry(null, OverlayDraw.Pen(OverlayDraw.Brush(color), 1.4, lineJoin: PenLineJoin.Round), line);
    }

    private static FormattedText Wrapped(string text, double size, IBrush brush, double width)
    {
        var ft = OverlayDraw.NewText(text, size, brush);
        ft.MaxTextWidth = Math.Max(100, width);
        return ft;
    }

    // ── Input ───────────────────────────────────────────────────────────────────

    private void ShowProcMenu(ResourceProc proc)
    {
        var inspect = new MenuItem { Header = "Inspect process…" };
        inspect.Click += (_, _) => InspectRequested?.Invoke(proc);
        var items = new List<Control> { inspect, new Separator() };
        void Copy(string header, string text)
        {
            var item = new MenuItem { Header = header };
            item.Click += async (_, _) =>
            {
                try { if (TopLevel.GetTopLevel(this)?.Clipboard is { } clip) await clip.SetTextAsync(text); } catch { }
            };
            items.Add(item);
        }
        if (!string.IsNullOrEmpty(proc.CommandLine)) Copy("Copy command line", proc.CommandLine);
        Copy("Copy process ID", proc.Pid.ToString());
        Copy("Copy name", proc.Name);
        new MenuFlyout { ItemsSource = items }.ShowAt(this, true);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _hover = e.GetPosition(this);
        Cursor = _rowHits.Any(h => h.hit.Contains(_hover.Value)) ? HandCursor : Cursor.Default;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = null;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsRightButtonPressed)
        {
            foreach (var (hit, proc) in _procHits)
            {
                if (!hit.Contains(point.Position)) continue;
                ShowProcMenu(proc);
                e.Handled = true;
                return;
            }
            return;
        }
        if (!point.Properties.IsLeftButtonPressed) return;
        foreach (var (hit, key) in _rowHits)
        {
            if (!hit.Contains(point.Position)) continue;
            if (key.StartsWith(MoreKey, StringComparison.Ordinal))
            {
                var list = key[MoreKey.Length..];
                if (!_showAll.Remove(list)) _showAll.Add(list);
            }
            else if (!_expanded.Remove(key)) _expanded.Add(key);
            InvalidateMeasure();
            InvalidateVisual();
            e.Handled = true;
            return;
        }
    }
}
