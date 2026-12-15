using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Perch.Avalonia.Rendering;
using Perch.Avalonia.Theming;
using Perch.Data;
using Perch.Data.Sensors;

namespace Perch.Avalonia.Views;

// Timeline mode of the system metrics strip (AppSettings.SystemMetricsTimeline, also switched from the strip's
// right-click menu): CPU and RAM drawn like the temperature row, as a bed of heat over the last fifteen minutes
// (TimelineAxis, linear), but over a fixed 0–100%
// range so a quiet machine reads low rather than being stretched to fill the row. Simple mode (the
// default) keeps the bars. Readings are recorded in both modes, so switching shows the past at once. Each graph's
// geometry is built once per reading or size change, never per frame.
public partial class OverlayCanvas
{
    private bool _sysTimeline;
    private readonly LoadTimeline _cpuTimeline = new(), _ramTimeline = new();

    /// <summary>Raised from the strip's right-click menu: timeline (true) or simple bars (false).</summary>
    public event Action<bool>? SystemMetricsTimelineChanged;

    /// <summary>Draw CPU and RAM as timelines (true) or simple bars (false). Changes the strip's height.</summary>
    public void SetSystemMetricsTimeline(bool timeline)
    {
        if (_sysTimeline == timeline) return;
        _sysTimeline = timeline;
        RemeasurePanel();
        InvalidateVisual();
    }

    // One CPU or RAM row's height: a bar row in simple mode, a graph row (the temperature row's height) as a timeline.
    private double SysRowH => _sysTimeline ? TempRowH : BarRowHeight;

    /// <summary>The CPU and RAM rows plus the strip's padding (the temperature row comes on top of this).</summary>
    private double SysBarsHeight => SysMetricsStripHeight + 2 * (SysRowH - BarRowHeight);

    private void RecordSystemMetrics(SystemMetrics metrics, DateTime atUtc)
    {
        if (!metrics.HasData) return;
        _cpuTimeline.Add(metrics.CpuPercent, atUtc);
        _ramTimeline.Add(metrics.RamPercent, atUtc);
    }

    // Caption | graph | percentage, in the bars' columns, so the graph spans exactly what the bar's track would.
    private void DrawSysTimeline(DrawingContext ctx, double width, double top, string caption, double? percent, LoadTimeline timeline)
    {
        double midY = top + TempRowH / 2, right = width - HorizPad;
        OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text(caption, 10, MutedBrush), HorizPad, midY);

        Color color = percent is { } p ? Palette.UsageColor(Math.Clamp(p, 0, 100)) : MutedColor;
        string text = percent is { } q ? UsageBarRenderer.PercentLabels[(int)Math.Round(Math.Clamp(q, 0, 100))] : "—";
        var value = OverlayDraw.Text(text, 10, OverlayDraw.Brush(color), FontWeight.Bold);
        OverlayDraw.TextLeftMid(ctx, value, right - value.Width, midY);

        var graph = SysGraphRect(width, top);
        if (graph.Width < 20) return;
        if (timeline.Count < 2)
        {
            // One reading so far: a level tick where the graph will start, at that reading's height.
            double y = graph.Bottom - (percent ?? 0) / 100 * graph.Height;
            ctx.DrawLine(OverlayDraw.Pen(OverlayDraw.Brush(color, 0.6), 1.2), new Point(graph.Right - 6, y), new Point(graph.Right, y));
            return;
        }
        timeline.Draw(ctx, graph);
    }

    // The graph's rectangle in a 26 px row: the bars' track columns (caption 46 px, percentage 34 px), 3 px in from
    // the row's top and bottom. Shared by the CPU/RAM timelines and the temperature row, so all three line up.
    private static Rect SysGraphRect(double width, double top)
    {
        double left = HorizPad + 46, right = width - HorizPad - 34;
        return new Rect(left, top + 3, Math.Max(0, right - left), TempRowH - 6);
    }

    // The graph's colour at a load: the temperature row's heat hues (cool, normal, warm, hot) blended between anchor
    // percentages, so the fill shades from one into the next up its height and a given load is always the same colour.
    private static Color LoadHeatAt(double percent)
    {
        Color cool = Palette.Idle, normal = RunningColor, warm = WarnColor, hot = ApiErrorColor;
        if (percent <= 10) return cool;
        if (percent <= 50) return Palette.Blend(cool, normal, (float)((percent - 10) / 40));
        if (percent <= 75) return Palette.Blend(normal, warm, (float)((percent - 50) / 25));
        if (percent <= 90) return Palette.Blend(warm, hot, (float)((percent - 75) / 15));
        return hot;
    }

    // The strip's right-click menu: "Simple bars" / "Timeline", the current one ticked.
    private void AddSysModeMenuItems(List<Control> items)
    {
        var simple = MenuItem("Simple bars", () => SystemMetricsTimelineChanged?.Invoke(false));
        simple.Icon = _sysTimeline ? null : CheckGlyph();
        var timeline = MenuItem("Timeline", () => SystemMetricsTimelineChanged?.Invoke(true));
        timeline.Icon = _sysTimeline ? CheckGlyph() : null;
        items.Add(simple);
        items.Add(timeline);
    }

    // One metric's fifteen minutes and its cached graph: the per-pixel-column readings and the fill and edge geometry,
    // rebuilt when a reading lands or the rectangle changes, and the brushes (gradient points are absolute, so they
    // belong to one rectangle), rebuilt only when the rectangle or the theme changes. The readings are copied into
    // buffers reused from build to build, so a reading every 2 s allocates little beyond the two geometries.
    private sealed class LoadTimeline
    {
        private readonly MetricHistory _history = new();
        private readonly double[] _ages = new double[MetricHistory.Capacity], _values = new double[MetricHistory.Capacity],
            _smoothed = new double[MetricHistory.Capacity];
        private double[] _cols = [];
        private int _version, _builtVersion = -1;
        private Rect _builtRect, _brushRect;
        private object? _brushTheme;
        private StreamGeometry? _area, _line;
        private IBrush? _fill;
        private IPen? _edge;

        public int Count => _history.Count;

        public void Add(double percent, DateTime atUtc)
        {
            _history.Add(percent, atUtc);
            _version++;
        }

        public void Draw(DrawingContext ctx, Rect r)
        {
            if (_builtVersion != _version || _builtRect != r) Build(r);
            if (_area is null) return;
            ctx.DrawGeometry(_fill, null, _area);
            ctx.DrawGeometry(null, _edge, _line!);
        }

        private void Build(Rect r)
        {
            _builtVersion = _version;
            _builtRect = r;
            int count = _history.Count;
            _history.CopyTo(_ages, _values);
            var ages = new ArraySegment<double>(_ages, 0, count);
            var smoothed = new ArraySegment<double>(TemperatureHistory.Smooth(new ArraySegment<double>(_values, 0, count), _smoothed), 0, count);
            _cols = TimelineAxis.Columns(ages, smoothed, Math.Max(2, (int)Math.Round(r.Width) + 1), _cols);
            if (_cols.Length < 2) { _area = _line = null; return; }
            if (_brushRect != r || !ReferenceEquals(_brushTheme, Palette.Active)) BuildBrushes(r);

            var cols = _cols;
            int n = cols.Length;
            double step = r.Width / (n - 1);
            // A reading of 0 still shows a hairline of edge just above the bottom.
            double Y(int x) => Math.Min(r.Bottom - 0.65, r.Bottom - cols[x] / 100 * r.Height);
            var line = new StreamGeometry();
            using (var g = line.Open())
            {
                g.BeginFigure(new Point(r.Left, Y(0)), false);
                for (int x = 1; x < n; x++) g.LineTo(new Point(r.Left + x * step, Y(x)));
                g.EndFigure(false);
            }
            var area = new StreamGeometry();
            using (var g = area.Open())
            {
                g.BeginFigure(new Point(r.Left, r.Bottom), true);
                for (int x = 0; x < n; x++) g.LineTo(new Point(r.Left + x * step, Y(x)));
                g.LineTo(new Point(r.Right, r.Bottom));
                g.EndFigure(true);
            }
            _line = line;
            _area = area;
        }

        private void BuildBrushes(Rect r)
        {
            _brushRect = r;
            _brushTheme = Palette.Active;
            var fill = new GradientStops();
            var edge = new GradientStops();
            for (int k = 0; k <= 6; k++)
            {
                double f = k / 6.0;
                var c = LoadHeatAt(100 - 100 * f);
                fill.Add(new GradientStop(Color.FromArgb((byte)Math.Round(255 * (0.95 - 0.7 * f)), c.R, c.G, c.B), f));
                edge.Add(new GradientStop(c, f));
            }
            var start = new RelativePoint(r.Left, r.Top, RelativeUnit.Absolute);
            var end = new RelativePoint(r.Left, r.Bottom, RelativeUnit.Absolute);
            _fill = new LinearGradientBrush { StartPoint = start, EndPoint = end, GradientStops = fill };
            _edge = new Pen(new LinearGradientBrush { StartPoint = start, EndPoint = end, GradientStops = edge }, 1.3,
                lineJoin: PenLineJoin.Round);
        }
    }
}
