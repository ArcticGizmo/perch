using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Perch.Avalonia.Rendering;
using Perch.Avalonia.Theming;
using Perch.Data;
using Perch.Data.Resources;
using Perch.Data.Sensors;
using Perch.Platform;

namespace Perch.Avalonia.Views;

/// <summary>
/// The Summary page's sensor column (docs/system-monitor-plan.md SM2): every temperature with its label, reading,
/// heat level and last few minutes, then the GPUs NVML reports. Right-click a sensor to rename it, hide it, or put
/// it on the overlay's chip; hidden sensors sit greyed at the bottom so they can come back. Edits go straight into
/// <see cref="AppSettings"/> and <see cref="PrefsChanged"/> tells the App to save and re-gate the overlay.
/// </summary>
internal sealed class SensorsPanel : StackPanel
{
    public const int HistoryLength = 60;   // 5 minutes at the sensor monitor's 5 s

    private readonly AppSettings _settings;
    // The Quiet-mode-masked settings, for the playful extras (weather line, kitchen quips); edits still go to _settings.
    private readonly Func<AppSettings> _effective;
    private double? _cpu, _memoryFraction;
    private readonly Dictionary<string, List<double>> _history = new();
    private SensorSnapshot _latest = SensorSnapshot.Empty;
    private string? _renaming;

    /// <summary>While frozen (the window's Pause) readings are still recorded but the rows don't redraw; unfreezing
    /// shows the newest at once.</summary>
    public bool Frozen
    {
        get => _frozen;
        set
        {
            if (_frozen == value) return;
            _frozen = value;
            if (!value && _renaming is null) Rebuild();
        }
    }
    private bool _frozen;

    /// <summary>Raised after a label, hidden flag or chip choice changed in <see cref="AppSettings"/>.</summary>
    public event Action? PrefsChanged;

    public SensorsPanel(AppSettings settings, Func<AppSettings>? effective = null)
    {
        _settings = settings;
        _effective = effective ?? (() => settings);
        Spacing = 2;
        Margin = new Thickness(12, 0, 12, 12);
        Rebuild();
    }

    /// <summary>The machine's CPU and memory, for the weather report's wind and humidity.</summary>
    public void SetMachine(double cpuPercent, double memoryFraction)
    {
        _cpu = cpuPercent;
        _memoryFraction = memoryFraction;
    }

    public void Update(SensorSnapshot snapshot)
    {
        _latest = snapshot;
        foreach (var t in snapshot.Temperatures)
        {
            if (!_history.TryGetValue(t.Id, out var list)) _history[t.Id] = list = new List<double>(HistoryLength + 1);
            list.Add(t.Celsius);
            if (list.Count > HistoryLength) list.RemoveAt(0);
        }
        if (_renaming is null && !_frozen) Rebuild();
    }

    private void Rebuild()
    {
        Children.Clear();
        Children.Add(Header("Temperatures"));
        var all = ThermalZones.Visible(_latest.Temperatures);
        var shown = all.Where(r => !_settings.HiddenSensors.Contains(r.Id)).ToList();
        if (_effective().WeatherReport && HeatWhimsy.Forecast(shown, _settings.SensorLabels, _cpu, _memoryFraction) is { } forecast)
        {
            var line = ItalicWithUprightEmoji("🌤  " + forecast);
            line.FontSize = 12;
            line.Foreground = Palette.FgBrush;
            line.TextWrapping = TextWrapping.Wrap;
            line.Margin = new Thickness(0, 0, 0, 8);
            Children.Add(line);
        }
        if (all.Count == 0)
        {
            Children.Add(Note(_latest.AtUtc == DateTime.MinValue
                ? "Reading sensors…"
                : "This machine doesn't expose any temperature sensors Perch can read without admin."));
        }
        var hidden = _settings.HiddenSensors;
        foreach (var r in all.Where(r => !hidden.Contains(r.Id))) Children.Add(SensorRow(r, isHidden: false));
        var hiddenRows = all.Where(r => hidden.Contains(r.Id)).ToList();
        if (hiddenRows.Count > 0)
        {
            Children.Add(Note($"Hidden ({hiddenRows.Count}): right-click to show"));
            foreach (var r in hiddenRows) Children.Add(SensorRow(r, isHidden: true));
        }

        // Each graphics adapter's memory (any vendor), with NVML's temperature, power and load beside it when NVML
        // knows the same device by name; NVML devices with no adapter (NVIDIA's NPU) after.
        if (_latest.Adapters.Count > 0 || _latest.Gpus.Count > 0)
        {
            Children.Add(Header("GPU"));
            var matched = new HashSet<string>();
            foreach (var a in _latest.Adapters)
            {
                var nv = _latest.Gpus.FirstOrDefault(g => string.Equals(g.Name, a.Name, StringComparison.OrdinalIgnoreCase));
                if (nv is not null) matched.Add(nv.Id);
                var lines = new List<string>();
                if (a.DedicatedBytes > 0)
                    lines.Add($"{ResourceFormat.Bytes(a.DedicatedUsedBytes)} of {ResourceFormat.Bytes(a.DedicatedBytes)} dedicated  ·  {ResourceFormat.Bytes(a.SharedUsedBytes)} shared");
                else if (a.SharedUsedBytes > 0)
                    lines.Add($"{ResourceFormat.Bytes(a.SharedUsedBytes)} shared system memory");
                lines.Add(GpuStatus(nv?.UtilizationPercent ?? a.UtilizationPercent, nv?.PowerWatts, nv?.Celsius));
                Children.Add(GpuBlock(a.Name, lines));
            }
            foreach (var g in _latest.Gpus.Where(g => !matched.Contains(g.Id)))
                Children.Add(GpuBlock(g.Name, [GpuStatus(g.UtilizationPercent, g.PowerWatts, g.Celsius)]));
        }
    }

    private static string GpuStatus(double? utilization, double? watts, double? celsius)
    {
        var parts = new List<string>();
        if (utilization is { } u) parts.Add($"{ResourceFormat.Percent(u)} busy");
        if (watts is { } w) parts.Add($"{w:0.0} W");
        if (celsius is { } c) parts.Add(ThermalZones.Format(c));
        return string.Join("  ·  ", parts);
    }

    private static Control GpuBlock(string name, IEnumerable<string> lines)
    {
        var block = new StackPanel { Margin = new Thickness(0, 2, 0, 6) };
        block.Children.Add(new TextBlock { Text = name, FontSize = 12.5, Foreground = Palette.FgBrush, TextTrimming = TextTrimming.CharacterEllipsis });
        foreach (var line in lines.Where(l => l.Length > 0))
            block.Children.Add(new TextBlock { Text = line, FontSize = 11.5, Foreground = Palette.MutedBrush, TextWrapping = TextWrapping.Wrap });
        return block;
    }

    private Control SensorRow(TemperatureReading r, bool isHidden)
    {
        var level = ThermalZones.Level(r);
        var color = HeatColor(level);
        bool onChip = _settings.TemperatureChipSensor == r.Id;

        Control label;
        if (_renaming == r.Id)
        {
            var box = new TextBox
            {
                Text = ThermalZones.Label(r, _settings.SensorLabels), FontSize = 12.5, MinHeight = 24, Padding = new Thickness(4, 1),
                PlaceholderText = ThermalZones.Label(r),
            };
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; CommitRename(r, box.Text); }
                else if (e.Key == Key.Escape) { e.Handled = true; _renaming = null; Rebuild(); }
            };
            box.LostFocus += (_, _) => { if (_renaming == r.Id) CommitRename(r, box.Text); };
            box.AttachedToVisualTree += (_, _) => { box.Focus(); box.SelectAll(); };
            label = box;
        }
        else
        {
            label = new TextBlock
            {
                Text = ThermalZones.Label(r, _settings.SensorLabels) + (onChip ? "  ◂ chip" : ""),
                FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center,
                Foreground = isHidden ? Palette.MutedBrush : Palette.FgBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTip.SetTip(label, $"{r.RawName}  ({r.Source})");
            if (!isHidden && _effective().KitchenThermometer && HeatWhimsy.KitchenQuip(r) is { } quip)
                label = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        label,
                        Quip(quip),
                    },
                };
        }

        var spark = new SparkControl(_history.GetValueOrDefault(r.Id) ?? [], isHidden ? Palette.Muted : color) { Width = 70, Height = 18, VerticalAlignment = VerticalAlignment.Center };
        var value = new TextBlock
        {
            Text = ThermalZones.Format(r.Celsius), FontSize = 12.5, FontWeight = FontWeight.SemiBold, MinWidth = 46,
            TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Foreground = isHidden ? Palette.MutedBrush : new SolidColorBrush(level >= HeatLevel.Warm ? color : Palette.Fg),
        };
        var dot = new Border
        {
            Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(isHidden ? Palette.Muted : color),
        };
        ToolTip.SetTip(dot, ThermalZones.Describe(level) + (r.PassiveLimitPercent is { } p and > 0 and < 100 ? $" (held to {p:0}%)" : ""));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), Children = { dot, label, spark, value } };
        Grid.SetColumn(label, 1);
        Grid.SetColumn(spark, 2);
        Grid.SetColumn(value, 3);
        spark.Margin = new Thickness(8, 0);

        var row = new Border { Child = grid, Padding = new Thickness(4, 4), CornerRadius = new CornerRadius(5), Background = Brushes.Transparent };
        row.PointerEntered += (_, _) => row.Background = Palette.OverlayRowHoverBrush;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        row.DoubleTapped += (_, _) => BeginRename(r.Id);
        row.ContextFlyout = new MenuFlyout { ItemsSource = Menu(r, isHidden, onChip) };
        return row;
    }

    private List<Control> Menu(TemperatureReading r, bool isHidden, bool onChip)
    {
        var items = new List<Control>();
        MenuItem Item(string header, Action action)
        {
            var m = new MenuItem { Header = header };
            m.Click += (_, _) => action();
            return m;
        }
        items.Add(Item("Rename…", () => BeginRename(r.Id)));
        if (_settings.SensorLabels.ContainsKey(r.Id))
            items.Add(Item("Reset name", () => { _settings.SensorLabels.Remove(r.Id); Changed(); }));
        items.Add(new Separator());
        if (!isHidden)
            items.Add(Item(onChip ? "Chip shows the hottest instead" : "Show this on the overlay chip", () =>
            {
                _settings.TemperatureChipSensor = onChip ? null : r.Id;
                Changed();
            }));
        items.Add(Item(isHidden ? "Show" : "Hide", () =>
        {
            _settings.HiddenSensors.Remove(r.Id);
            if (!isHidden)
            {
                _settings.HiddenSensors.Add(r.Id);
                if (_settings.TemperatureChipSensor == r.Id) _settings.TemperatureChipSensor = null;
            }
            Changed();
        }));
        return items;
    }

    private void BeginRename(string id)
    {
        _renaming = id;
        Rebuild();
    }

    private void CommitRename(TemperatureReading r, string? text)
    {
        _renaming = null;
        var name = text?.Trim() ?? "";
        if (name.Length == 0 || name == ThermalZones.Label(r)) _settings.SensorLabels.Remove(r.Id);
        else _settings.SensorLabels[r.Id] = name;
        Changed();
    }

    private void Changed()
    {
        Rebuild();
        PrefsChanged?.Invoke();
    }

    internal static Color HeatColor(HeatLevel level) => level switch
    {
        HeatLevel.Cool => Palette.Idle,
        HeatLevel.Normal => Palette.Active.StatusRunning.ToColor(),
        HeatLevel.Warm => Palette.Active.StatusWarn.ToColor(),
        _ => Palette.Active.StatusError.ToColor(),
    };

    private static TextBlock Header(string text) => new()
    {
        Text = text, FontSize = 14, FontWeight = FontWeight.Bold, Foreground = Palette.TitleBrush, Margin = new Thickness(0, 14, 0, 6),
    };

    private static TextBlock Note(string text) => new()
    {
        Text = text, FontSize = 11.5, Foreground = Palette.MutedBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 2),
    };

    // A small fixed sparkline: the sensor's last readings, scaled to its own range so a flat 80 °C still shows movement.
    private sealed class SparkControl(IReadOnlyList<double> values, Color color) : Control
    {
        private readonly double[] _values = [.. values];

        public override void Render(DrawingContext ctx)
        {
            if (_values.Length < 2) return;
            double lo = _values.Min() - 2, hi = _values.Max() + 2;
            var shifted = _values.Select(v => v - lo).ToList();
            LiveSummaryView.Sparkline(ctx, new Rect(Bounds.Size), shifted, hi - lo, color, fill: false);
        }
    }

    private static TextBlock Quip(string quip)
    {
        var t = ItalicWithUprightEmoji(quip);
        t.FontSize = 11;
        t.Foreground = Palette.MutedBrush;
        return t;
    }

    // Italic text whose emoji stay upright: a slanted emoji glyph looks broken. Consecutive emoji code points (with
    // their variation selectors and joiners) go in one upright run, the rest in italic runs.
    internal static TextBlock ItalicWithUprightEmoji(string text)
    {
        var block = new TextBlock { Inlines = new global::Avalonia.Controls.Documents.InlineCollection() };
        var run = new System.Text.StringBuilder();
        bool? runEmoji = null;
        void Flush()
        {
            if (run.Length == 0) return;
            block.Inlines!.Add(new global::Avalonia.Controls.Documents.Run(run.ToString())
            {
                FontStyle = runEmoji == true ? FontStyle.Normal : FontStyle.Italic,
            });
            run.Clear();
        }
        foreach (var rune in text.EnumerateRunes())
        {
            int v = rune.Value;
            bool emoji = v >= 0x1F000 || v is >= 0x2600 and <= 0x27BF or >= 0x2B00 and <= 0x2BFF or 0xFE0F or 0x200D;
            if (runEmoji is { } was && was != emoji) Flush();
            runEmoji = emoji;
            run.Append(rune.ToString());
        }
        Flush();
        return block;
    }
}
