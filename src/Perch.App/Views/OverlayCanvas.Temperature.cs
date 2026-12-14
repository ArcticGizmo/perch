using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Perch.Avalonia.Rendering;
using Perch.Avalonia.Theming;
using Perch.Data.Sensors;
using Perch.Platform;

namespace Perch.Avalonia.Views;

// The temperature chip on the system metrics strip (docs/system-monitor-plan.md SM1): a thermometer, the reading and
// the sensor's short label, spanning the CPU and RAM rows at the strip's right edge and tinted by heat level. Hover
// lists every sensor; click opens the Resource monitor; right-click picks the chip's sensor or hides one. Every
// derived value (visible list, the chip's reading, its texts) is computed when data or preferences change, never in
// Render.
public partial class OverlayCanvas
{
    private const double TempChipW = 58;
    private const double TempChipGap = 8;

    private bool _showTemperature = true;
    private SensorSnapshot _sensors = SensorSnapshot.Empty;
    private IReadOnlyDictionary<string, string> _sensorLabels = new Dictionary<string, string>();
    private IReadOnlyCollection<string> _hiddenSensors = [];
    private string? _chipSensorId;
    private IReadOnlyList<TemperatureReading> _visibleTemps = [];
    private TemperatureReading? _chipTemp;
    private string _chipValueText = "", _chipLabelText = "";
    private Rect _tempChipRect;
    private bool _hoveredTempChip;

    // SM4 whimsy: the bird's heat badge (computed with the readings, never in Render) and the forecast in the tooltip.
    private bool _showHeatBadge = true, _showWeather = true;
    private HeatLevel? _birdLevel;
    private string? _birdBadge;

    /// <summary>Raised from the chip's right-click menu: the sensor the chip should show (null = hottest).</summary>
    public event Action<string?>? TemperatureChipSensorChosen;
    /// <summary>Raised from the chip's right-click menu: hide (true) or show (false) a sensor.</summary>
    public event Action<string, bool>? SensorHiddenChanged;

    /// <summary>Show/hide the temperature chip. It only appears while the system metrics strip is on.</summary>
    public void SetShowTemperature(bool show)
    {
        if (_showTemperature == show) return;
        _showTemperature = show;
        InvalidateVisual();
    }

    /// <summary>The playful sensor features: the bird's heat badge and the weather line in the chip's tooltip.</summary>
    public void SetHeatWhimsy(bool birdBadge, bool weather)
    {
        if (_showHeatBadge == birdBadge && _showWeather == weather) return;
        _showHeatBadge = birdBadge;
        _showWeather = weather;
        RecomputeTemperatures();
        InvalidateVisual();
    }

    /// <summary>The user's sensor preferences: labels, hidden ids and the chip's chosen sensor.</summary>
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
        RecomputeTemperatures();
    }

    private void RecomputeTemperatures()
    {
        _visibleTemps = ThermalZones.Visible(_sensors.Temperatures, _hiddenSensors);
        _chipTemp = ThermalZones.ChipReading(_visibleTemps, _chipSensorId);
        if (_chipTemp is { } t)
        {
            _chipValueText = ThermalZones.FormatShort(t.Celsius);
            _chipLabelText = ThermalZones.ShortLabel(t, _sensorLabels);
        }
        var birdLevel = _showHeatBadge ? HeatWhimsy.BirdLevel(_visibleTemps) : null;
        var badge = HeatWhimsy.BirdBadge(birdLevel);
        bool birdChanged = badge != _birdBadge || birdLevel != _birdLevel;
        _birdLevel = birdLevel;
        _birdBadge = badge;
        if (_showSystemMetrics || birdChanged) InvalidateVisual();
    }

    /// <summary>The bird's heat badge, drawn over the brand mark's lower right. Hot and throttling bob on the
    /// overlay's pulse (still under reduced motion: Pulse.Intensity holds at full).</summary>
    private void DrawHeatBadge(DrawingContext ctx)
    {
        if (_birdBadge is not { } badge || _brandRect.Width <= 0) return;
        double bob = 0;
        if (HeatWhimsy.BirdAnimates(_birdLevel) && !Pulse.ReduceMotion)
        {
            bob = -1.5 * Pulse.Intensity();
            _anySpinnerThisFrame = true;
        }
        var ft = OverlayDraw.Emoji(badge, 10, MutedBrush);
        OverlayDraw.EmojiCentered(ctx, ft, _brandRect.Right - 1, _brandRect.Bottom - 2 + bob, 10);
    }

    private bool TempChipVisible => _showSystemMetrics && _showTemperature && _chipTemp is not null;

    // The right edge the CPU/RAM bars stop at: short of the chip when it shows.
    private double SysBarsRight(double width) =>
        width - HorizPad - (TempChipVisible ? TempChipW + TempChipGap : 0);

    private static Color HeatColor(HeatLevel level) => level switch
    {
        HeatLevel.Cool       => Palette.Idle,
        HeatLevel.Normal     => RunningColor,
        HeatLevel.Warm       => WarnColor,
        _                    => ApiErrorColor,
    };

    private void DrawTemperatureChip(DrawingContext ctx, double width)
    {
        if (!TempChipVisible || _chipTemp is not { } t)
        {
            _tempChipRect = default;
            return;
        }
        double top = SystemInfoTop + 2;
        var rect = new Rect(width - HorizPad - TempChipW, top + 1, TempChipW, BarRowHeight * 2 - 2);
        _tempChipRect = rect;

        var level = ThermalZones.Level(t);
        var color = HeatColor(level);
        double washAlpha = _hoveredTempChip ? 0.24 : 0.13;
        if (level == HeatLevel.Throttling)
        {
            // Throttling breathes (the pulse timer runs while it's on screen), still under reduced motion.
            washAlpha += 0.16 * Pulse.Intensity();
            _anySpinnerThisFrame = true;
        }
        OverlayDraw.Panel(ctx, rect, OverlayDraw.Brush(color, washAlpha),
            OverlayDraw.Pen(OverlayDraw.Brush(color, _hoveredTempChip ? 0.7 : 0.4), 1), 6);

        // Thermometer: glass tube + bulb, mercury height from 30 °C (empty) to 100 °C (full).
        double cx = rect.Left + 10, midY = rect.Top + rect.Height / 2;
        float fill = (float)Math.Clamp((t.Celsius - 30) / 70, 0.08, 1);
        var tube = new Rect(cx - 2, midY - 9, 4, 11);
        var bulb = new Rect(cx - 4, midY + 1, 8, 8);
        // Glass from theme colours (the row thermometer's white-alpha glass vanishes on a light theme).
        var colBrush = OverlayDraw.Brush(color);
        var glass = OverlayDraw.Brush(UsageTrackColor);
        var outline = OverlayDraw.Pen(OverlayDraw.Brush(MutedColor, 0.55), 1);
        ctx.DrawRectangle(glass, null, new RoundedRect(tube, 2));
        double innerH = tube.Height - 2, fillPx = fill * innerH;
        ctx.DrawRectangle(colBrush, null, new Rect(tube.X + 1, tube.Bottom - 1 - fillPx, tube.Width - 2, fillPx));
        ctx.DrawEllipse(colBrush, null, bulb.Center, bulb.Width / 2 - 1, bulb.Height / 2 - 1);
        ctx.DrawRectangle(null, outline, new RoundedRect(tube, 2));
        ctx.DrawEllipse(null, outline, bulb.Center, bulb.Width / 2, bulb.Height / 2);

        // Reading over label, both left-aligned after the glyph and sized from their measured heights.
        double textX = rect.Left + 20, textW = rect.Right - 4 - textX;
        var value = OverlayDraw.Text(_chipValueText, 13, OverlayDraw.Brush(color), FontWeight.Bold);
        var label = OverlayDraw.Text(OverlayDraw.Truncate(_chipLabelText, 9.5, textW), 9.5, MutedBrush);
        double blockH = value.Height + label.Height - 3;
        double y = midY - blockH / 2;
        ctx.DrawText(value, new Point(textX, y));
        ctx.DrawText(label, new Point(textX, y + value.Height - 3));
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

    // The strip's right-click menu gains "Chip shows ▸" and "Hide sensor ▸" when the chip is up.
    private void AddTemperatureMenuItems(List<Control> items)
    {
        if (!TempChipVisible && _sensors.Temperatures.Count == 0) return;
        var all = ThermalZones.Visible(_sensors.Temperatures);   // includes hidden ones, so they can come back

        var shows = new MenuItem { Header = "Temperature chip shows" };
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
