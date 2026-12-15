using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Perch.Avalonia.Rendering;
using Perch.Avalonia.Theming;
using Perch.Data;
using Perch.Data.Sensors;
using Perch.Platform;

namespace Perch.Avalonia.Views;

// The temperature row on the system metrics strip (docs/system-monitor-plan.md, the feedback round after SM6; it was a
// chip beside the bars in SM1): under CPU and RAM, a "TEMP" caption, the last fifteen minutes as a bed of heat coloured by
// height (and burning past the fire threshold), and the reading at the right, tinted by heat level. (The sensor's short
// label sat beside the reading until the CPU/RAM timelines landed; it meant nothing to most people, and dropping it lets
// the graph span the bars' track, so the three rows line up. Hover still names every sensor.) (Flames behind the caption and the bird's heat badges came and went in review: the graph carries it.) While the reading is past the fire threshold, flames burn
// behind the TEMP caption (playful). Hover lists every sensor; click opens the Resource monitor; right-click picks the row's sensor or hides
// one. Every derived value (visible list, the row's reading and texts, the series and its geometry) is computed when
// data, preferences or size change, never in Render: paint only draws the cached line and the flames.
public partial class OverlayCanvas
{
    private const double TempRowH = 26;
    // The burning graph and the throttling wash animate at ~8 fps rather than the pulse's ~17: they show when the machine
    // is already hot, and every animation frame repaints the whole overlay, so Perch shouldn't add much heat of its own.
    private const int HeatFrameMs = 125;
    // Set while painting when the burning graph or the throttling wash is on screen (cleared at the start of each paint).
    private bool _anyHeatThisFrame;

    private bool _showTemperature = true;
    private SensorSnapshot _sensors = SensorSnapshot.Empty;
    private IReadOnlyDictionary<string, string> _sensorLabels = new Dictionary<string, string>();
    private IReadOnlyCollection<string> _hiddenSensors = [];
    private string? _chipSensorId;
    private IReadOnlyList<TemperatureReading> _visibleTemps = [];
    private TemperatureReading? _chipTemp;
    private string _chipValueText = "";
    private Rect _tempChipRect;
    private bool _hoveredTempChip;

    // The graph: readings kept for fifteen minutes, the row's series (with each reading's age, and its neighbour-blended
    // copy), and its fill, edge and the reading at each pixel column on the shared time axis (TimelineAxis), built once
    // per change of data or size.
    private readonly TemperatureHistory _tempHistory = new();
    private IReadOnlyList<double> _tempSeries = [];
    private double[] _tempAges = [];
    private double[] _tempSmoothed = [];
    private double[] _tempCols = [], _tempTops = [];
    private double? _fireAt;
    private bool _tempBurning;
    private StreamGeometry? _tempLine, _tempArea;
    private LinearGradientBrush? _tempFill;
    private IPen? _tempEdgePen;
    private Rect _tempGeometryRect;
    private int _tempSeriesVersion, _tempGeometryVersion = -1;
    private (double Low, double High) _tempRange;

    // Sparks off the burning stretch: a fixed pool, so a burning frame allocates nothing for them.
    private struct Spark
    {
        public double X, Y, Vx, Vy, Life, Ttl, R, Seed;
        public Color Color;
    }
    private readonly Spark[] _sparks = new Spark[40];
    private int _sparkCount;
    private long _fireLastTick;

    // SM4 whimsy: the forecast in the row's tooltip.
    private bool _showWeather = true;

    /// <summary>Raised from the row's right-click menu: the sensor the row should show (null = hottest).</summary>
    public event Action<string?>? TemperatureChipSensorChosen;
    /// <summary>Raised from the row's right-click menu: hide (true) or show (false) a sensor.</summary>
    public event Action<string, bool>? SensorHiddenChanged;

    /// <summary>Show/hide the temperature row. It only appears while the system metrics strip is on.</summary>
    public void SetShowTemperature(bool show)
    {
        if (_showTemperature == show) return;
        bool was = TempChipVisible;
        _showTemperature = show;
        if (was != TempChipVisible) RemeasurePanel();
        InvalidateVisual();
    }

    /// <summary>The weather line in the row's tooltip (playful).</summary>
    public void SetWeatherReport(bool weather) => _showWeather = weather;

    /// <summary>The graph burns at or past this many °C; null puts the fire out (the setting off, or Quiet mode).</summary>
    public void SetTemperatureFire(double? celsius)
    {
        if (_fireAt == celsius) return;
        _fireAt = celsius;
        RecomputeTemperatures();
    }

    /// <summary>The user's sensor preferences: labels, hidden ids and the row's chosen sensor.</summary>
    public void SetSensorPreferences(IReadOnlyDictionary<string, string> labels, IReadOnlyCollection<string> hidden, string? chipSensorId)
    {
        _sensorLabels = labels;
        _hiddenSensors = hidden;
        _chipSensorId = chipSensorId;
        RecomputeTemperatures();
    }

    /// <summary>Feeds the latest sensor reading (on the UI thread).</summary>
    internal void UpdateSensors(SensorSnapshot snapshot)
    {
        _sensors = snapshot;
        _tempHistory.Add(snapshot);
        RecomputeTemperatures();
    }

    private void RecomputeTemperatures()
    {
        bool wasVisible = TempChipVisible;
        _visibleTemps = ThermalZones.Visible(_sensors.Temperatures, _hiddenSensors);
        _chipTemp = ThermalZones.ChipReading(_visibleTemps, _chipSensorId);
        if (_chipTemp is { } t) _chipValueText = ThermalZones.FormatShort(t.Celsius);
        (_tempAges, var values) = _tempHistory.Timed(_chipSensorId, _hiddenSensors);
        _tempSeries = values;
        _tempSmoothed = TemperatureHistory.Smooth(_tempSeries);
        // The graph burns while the newest reading is at or past the threshold (the same test as the caption's fire).
        _tempBurning = _fireAt is { } fire && _tempSeries.Count > 1 && _tempSeries[^1] >= fire;
        if (!_tempBurning) { _sparkCount = 0; _fireLastTick = 0; }
        _tempRange = TemperatureHistory.Range(_tempSeries, flameRoom: _tempBurning);
        _tempSeriesVersion++;
        if (wasVisible != TempChipVisible) RemeasurePanel();
        if (_showSystemMetrics) InvalidateVisual();
    }

    private bool TempChipVisible => _showSystemMetrics && _showTemperature && _chipTemp is not null;

    /// <summary>The system strip's height: the CPU and RAM rows, plus the temperature row when it shows.</summary>
    private double SysMetricsHeight => SysBarsHeight + (TempChipVisible ? TempRowH : 0);

    // The CPU/RAM bars run the full width now that the temperature has its own row.
    private double SysBarsRight(double width) => width - HorizPad;

    private static Color HeatColor(HeatLevel level) => level switch
    {
        HeatLevel.Cool       => Palette.Idle,
        HeatLevel.Normal     => RunningColor,
        HeatLevel.Warm       => WarnColor,
        _                    => ApiErrorColor,
    };

    // Caption | graph | reading, in the bars' columns (SysGraphRect), so the graph spans the bars' track.
    private void DrawTemperatureChip(DrawingContext ctx, double width)
    {
        if (!TempChipVisible || _chipTemp is not { } t)
        {
            _tempChipRect = default;
            return;
        }
        double top = SystemInfoTop + 2 + SysRowH * 2 + 2;
        var row = new Rect(HorizPad - 4, top, width - HorizPad * 2 + 8, TempRowH);
        _tempChipRect = row;

        var level = ThermalZones.Level(t);
        var color = HeatColor(level);
        double washAlpha = _hoveredTempChip ? 0.12 : 0;
        if (level == HeatLevel.Throttling)
        {
            // Throttling breathes (the pulse timer runs while it's on screen, at the slower heat rate).
            washAlpha += 0.10 + 0.12 * Pulse.Intensity();
            _anyHeatThisFrame = true;
        }
        if (washAlpha > 0) OverlayDraw.Panel(ctx, row, OverlayDraw.Brush(color, washAlpha), null, 5);

        double midY = top + TempRowH / 2;
        OverlayDraw.TextLeftMid(ctx, OverlayDraw.Text("TEMP", 10, MutedBrush), HorizPad, midY);

        // Reading at the right, in the bars' percentage column.
        var value = OverlayDraw.Text(_chipValueText, 12, OverlayDraw.Brush(color), FontWeight.Bold);
        OverlayDraw.TextLeftMid(ctx, value, width - HorizPad - value.Width, midY);

        DrawTemperatureGraph(ctx, SysGraphRect(width, top), color);
    }

    // The graph's colour at a temperature: the theme's own heat hues (cool, normal, warm, hot) blended between anchor
    // temperatures, so the fill shades from one into the next up its height. A given temperature is always the same
    // colour, so an idle machine's graph stays cool all the way up.
    private static Color HeatAt(double celsius)
    {
        Color cool = Palette.Idle, normal = RunningColor, warm = WarnColor, hot = ApiErrorColor;
        if (celsius <= 40) return cool;
        if (celsius <= 62) return Palette.Blend(cool, normal, (float)((celsius - 40) / 22));
        if (celsius <= 80) return Palette.Blend(normal, warm, (float)((celsius - 62) / 18));
        if (celsius <= 92) return Palette.Blend(warm, hot, (float)((celsius - 80) / 12));
        return hot;
    }

    // The graph as a bed of heat (style "Heat map" from the design artifact): each pixel column filled up to its
    // (neighbour-blended) reading, coloured by height through HeatAt, strongest at the top and fading towards the bottom,
    // under an edge in the same colours. Built once per reading or size change and drawn as is, so a graph that isn't
    // burning never repaints on its own. While it burns (playful) the edge licks, flame tips rise where the readings are
    // past the threshold and sparks lift off them: the edge is rebuilt each frame then, on the per-frame timer, and holds
    // still under reduced motion.
    private void DrawTemperatureGraph(DrawingContext ctx, Rect r, Color color)
    {
        if (r.Width < 20) return;
        if (_tempSeries.Count < 2)
        {
            // One reading so far: a level tick where the graph will start.
            ctx.DrawLine(OverlayDraw.Pen(OverlayDraw.Brush(color, 0.6), 1.2), new Point(r.Right - 6, r.Y + r.Height / 2), new Point(r.Right, r.Y + r.Height / 2));
            return;
        }
        if (_tempGeometryVersion != _tempSeriesVersion || _tempGeometryRect != r) BuildTemperatureGeometry(r);
        if (_tempBurning && _fireAt is { } fire)
        {
            double seconds = Pulse.ReduceMotion ? 0 : Environment.TickCount64 / 1000.0;
            var (area, line) = TemperatureEdge(r, seconds, fire);
            ctx.DrawGeometry(_tempFill, null, area);
            ctx.DrawGeometry(null, _tempEdgePen, line);
            DrawSparks(ctx, r, fire);
            if (!Pulse.ReduceMotion) _anyHeatThisFrame = true;
            return;
        }
        ctx.DrawGeometry(_tempFill, null, _tempArea!);
        ctx.DrawGeometry(null, _tempEdgePen, _tempLine!);
    }

    // The readings across the row on the time axis (wide at first, tightening until the fifteen-minute window is full),
    // the colour brushes for this rectangle's height, and the still edge.
    private void BuildTemperatureGeometry(Rect r)
    {
        _tempCols = TimelineAxis.Columns(_tempAges, _tempSmoothed, Math.Max(2, (int)Math.Round(r.Width) + 1), _tempCols);
        if (_tempTops.Length != _tempCols.Length) _tempTops = new double[_tempCols.Length];
        // The brushes depend only on the rectangle, the vertical range and the theme: rebuilt only when one changes.
        if (_tempBrushRect != r || _tempBrushRange != _tempRange || !ReferenceEquals(_tempBrushTheme, Palette.Active))
            BuildTemperatureBrushes(r);
        (_tempArea, _tempLine) = TemperatureEdge(r, 0, null);
        _tempGeometryRect = r;
        _tempGeometryVersion = _tempSeriesVersion;
    }

    private Rect _tempBrushRect;
    private (double, double) _tempBrushRange;
    private object? _tempBrushTheme;

    private void BuildTemperatureBrushes(Rect r)
    {
        _tempBrushRect = r;
        _tempBrushRange = _tempRange;
        _tempBrushTheme = Palette.Active;
        var (lo, hi) = _tempRange;
        var fill = new GradientStops();
        var edge = new GradientStops();
        for (int k = 0; k <= 6; k++)
        {
            double f = k / 6.0;
            var c = HeatAt(hi - (hi - lo) * f);
            fill.Add(new GradientStop(Color.FromArgb((byte)Math.Round(255 * (0.95 - 0.7 * f)), c.R, c.G, c.B), f));
            edge.Add(new GradientStop(c, f));
        }
        // Absolute points: the colour belongs to a height in the graph, whatever shape the fill has.
        var start = new RelativePoint(r.Left, r.Top, RelativeUnit.Absolute);
        var end = new RelativePoint(r.Left, r.Bottom, RelativeUnit.Absolute);
        _tempFill = new LinearGradientBrush { StartPoint = start, EndPoint = end, GradientStops = fill };
        _tempEdgePen = new Pen(new LinearGradientBrush { StartPoint = start, EndPoint = end, GradientStops = edge }, 1.3,
            lineJoin: PenLineJoin.Round);
    }

    // The fill and its edge from the per-column readings; with a fire threshold, lifted by FireEdge at this moment. The
    // flames may lick a few pixels above the graph, into the row's padding.
    private (StreamGeometry Area, StreamGeometry Line) TemperatureEdge(Rect r, double seconds, double? fireAt)
    {
        var (lo, hi) = _tempRange;
        int n = _tempCols.Length;
        double step = r.Width / (n - 1);
        for (int x = 0; x < n; x++)
        {
            double v = _tempCols[x];
            double y = r.Bottom - Math.Clamp((v - lo) / (hi - lo), 0, 1) * r.Height;
            if (fireAt is { } f) y -= FireEdge.Lift(x * step, seconds, v, f);
            _tempTops[x] = Math.Max(r.Top - 3, y);
        }
        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(new Point(r.Left, _tempTops[0]), false);
            for (int x = 1; x < n; x++) g.LineTo(new Point(r.Left + x * step, _tempTops[x]));
            g.EndFigure(false);
        }
        var area = new StreamGeometry();
        using (var g = area.Open())
        {
            g.BeginFigure(new Point(r.Left, r.Bottom), true);
            for (int x = 0; x < n; x++) g.LineTo(new Point(r.Left + x * step, _tempTops[x]));
            g.LineTo(new Point(r.Right, r.Bottom));
            g.EndFigure(true);
        }
        return (area, line);
    }

    // Sparks rise from the columns at or past the threshold, drift and fade within the row.
    private void DrawSparks(DrawingContext ctx, Rect r, double fireAt)
    {
        if (Pulse.ReduceMotion) { _sparkCount = 0; return; }
        long now = Environment.TickCount64;
        // Capped above the heat frame interval (HeatFrameMs), so sparks keep their speed at the slower frame rate.
        double dt = _fireLastTick == 0 ? 0 : Math.Min(0.25, (now - _fireLastTick) / 1000.0);
        _fireLastTick = now;
        var (lo, hi) = _tempRange;
        int n = _tempCols.Length;
        double step = r.Width / (n - 1);
        var rng = Random.Shared;
        int tries = (int)Math.Ceiling(n * dt * 0.6);
        for (int k = 0; k < tries && _sparkCount < _sparks.Length; k++)
        {
            int x = rng.Next(n);
            double v = _tempCols[x];
            if (v < fireAt || rng.NextDouble() >= 0.35) continue;
            _sparks[_sparkCount++] = new Spark
            {
                X = r.Left + x * step, Y = _tempTops[x],
                Vx = (rng.NextDouble() - 0.5) * 3, Vy = -(6 + rng.NextDouble() * 9),
                Ttl = 0.4 + rng.NextDouble() * 0.8, R = 0.5 + rng.NextDouble() * 0.9, Seed = rng.NextDouble() * 6,
                Color = HeatAt(Math.Round(Math.Min(hi, v + 6))),   // whole degrees, so the brushes repeat
            };
        }
        double ceiling = r.Top - 3;
        for (int i = _sparkCount - 1; i >= 0; i--)
        {
            ref var sp = ref _sparks[i];
            sp.Life += dt;
            sp.X += (sp.Vx + Math.Sin(sp.Life * 7 + sp.Seed) * 2) * dt;
            sp.Y += sp.Vy * dt;
            if (sp.Life >= sp.Ttl || sp.Y < ceiling)
            {
                _sparks[i] = _sparks[--_sparkCount];
                continue;
            }
            double life = 1 - sp.Life / sp.Ttl, radius = sp.R * (0.4 + 0.6 * life);
            ctx.DrawEllipse(OverlayDraw.Brush(sp.Color, Math.Round(8.5 * life) / 10), null, new Point(sp.X, sp.Y), radius, radius);
        }
    }

    private bool HitTestTempChip(Point p) =>
        ShowFullPanel && TempChipVisible && _tempChipRect.Width > 0 && _tempChipRect.Contains(p);

    // Hover: every visible sensor, hottest first, coloured by level.
    private void ShowTemperatureTooltip()
    {
        if (!TempChipVisible || _tempChipRect.Width <= 0) return;
        var lines = new List<OverlayTooltip.Line>
        {
            new(_visibleTemps.Count == 1 ? "Temperature" : "Temperatures", OverlayTooltip.FgColor, true),
        };
        foreach (var r in _visibleTemps)
        {
            var level = ThermalZones.Level(r);
            string chip = r.Id == _chipTemp?.Id ? "  ◂" : "";
            string extra = level == HeatLevel.Throttling ? " · throttling" : "";
            lines.Add(new($"{ThermalZones.Format(r.Celsius)}  {ThermalZones.Label(r, _sensorLabels)}{extra}{chip}",
                level >= HeatLevel.Warm ? HeatColor(level) : OverlayTooltip.FgColor, false));
        }
        if (_showWeather && HeatWhimsy.Forecast(_visibleTemps, _sensorLabels,
                _sysMetrics.HasData ? _sysMetrics.CpuPercent : null, _sysMetrics.HasData ? _sysMetrics.RamPercent / 100 : null) is { } forecast)
        {
            lines.Add(OverlayTooltip.Line.Divider);
            lines.Add(new("🌤  " + forecast, OverlayTooltip.FgColor, false));
        }
        lines.Add(new("Click for the Resource monitor · right-click to choose", OverlayTooltip.MutedColor, false));
        Tooltip().ShowLines(lines, ToScreen(_tempChipRect.Left, _tempChipRect.Bottom + 4));
    }

    // The strip's right-click menu gains "Temperature row shows ▸" and "Show sensors ▸" when the row is up.
    private void AddTemperatureMenuItems(List<Control> items)
    {
        if (!TempChipVisible && _sensors.Temperatures.Count == 0) return;
        var all = ThermalZones.Visible(_sensors.Temperatures);   // includes hidden ones, so they can come back

        var shows = new MenuItem { Header = "Temperature row shows" };
        var hottest = MenuItem("Hottest sensor", () => TemperatureChipSensorChosen?.Invoke(null));
        hottest.Icon = string.IsNullOrEmpty(_chipSensorId) ? CheckGlyph() : null;
        var showItems = new List<Control> { hottest, new Separator() };
        foreach (var r in _visibleTemps)
        {
            string id = r.Id;
            var item = MenuItem($"{ThermalZones.Label(r, _sensorLabels)} ({ThermalZones.Format(r.Celsius)})",
                () => TemperatureChipSensorChosen?.Invoke(id));
            item.Icon = _chipSensorId == id ? CheckGlyph() : null;
            showItems.Add(item);
        }
        shows.ItemsSource = showItems;

        var hide = new MenuItem { Header = "Show sensors" };
        var hideItems = new List<Control>();
        foreach (var r in all)
        {
            string id = r.Id;
            bool hidden = _hiddenSensors.Contains(id);
            var item = MenuItem($"{ThermalZones.Label(r, _sensorLabels)} ({ThermalZones.Format(r.Celsius)})",
                () => SensorHiddenChanged?.Invoke(id, !hidden));
            item.Icon = hidden ? null : CheckGlyph();
            hideItems.Add(item);
        }
        hide.ItemsSource = hideItems;

        items.Add(shows);
        if (hideItems.Count > 0) items.Add(hide);
    }

    private static TextBlock CheckGlyph() => new() { Text = "✓", FontSize = 12 };
}
