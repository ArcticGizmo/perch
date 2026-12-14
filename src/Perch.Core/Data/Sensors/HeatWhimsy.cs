using Perch.Platform;

namespace Perch.Data.Sensors;

/// <summary>
/// The playful side of the sensors (docs/system-monitor-plan.md SM4): the Perch weather report, the kitchen
/// thermometer quips and the bird's heat state. Pure and deterministic, so each is tested and a reading doesn't
/// reshuffle its wording every tick: phrase choices are keyed on the reading rounded to 5°, not on a random draw.
/// </summary>
public static class HeatWhimsy
{
    // ── The bird ────────────────────────────────────────────────────────────────

    /// <summary>The level the bird reacts to: the hottest level among the visible sensors (a zone can throttle
    /// without being the hottest), or null with no readings.</summary>
    public static HeatLevel? BirdLevel(IReadOnlyList<TemperatureReading> visible) =>
        visible.Count == 0 ? null : visible.Max(ThermalZones.Level);

    /// <summary>The emoji badge the bird wears at a level: a scarf when cool, a fan when warm, a sweat drop when
    /// hot, the flushed face when the firmware throttles; none at a normal temperature.</summary>
    public static string? BirdBadge(HeatLevel? level) => level switch
    {
        HeatLevel.Cool => "🧣",
        HeatLevel.Warm => "🪭",
        HeatLevel.Hot => "💦",
        HeatLevel.Throttling => "🥵",
        _ => null,
    };

    /// <summary>Whether the badge moves (a bob on the overlay's pulse): only when it's hot or worse.</summary>
    public static bool BirdAnimates(HeatLevel? level) => level is HeatLevel.Hot or HeatLevel.Throttling;

    // ── Weather report ──────────────────────────────────────────────────────────

    private static readonly Dictionary<HeatLevel, string[]> Skies = new()
    {
        [HeatLevel.Cool] = ["Crisp and clear", "A fresh morning", "Cool and bright"],
        [HeatLevel.Normal] = ["Mild and pleasant", "Fair and settled", "A comfortable day"],
        [HeatLevel.Warm] = ["Warm and muggy", "Sultry", "Close and warm"],
        [HeatLevel.Hot] = ["Hot and sticky", "Scorching", "A sweltering afternoon"],
        [HeatLevel.Throttling] = ["Heatwave warning", "Extreme heat alert", "Record temperatures"],
    };

    /// <summary>
    /// One line of weather for the machine: the sky from the hottest sensor, wind from the CPU, humidity from memory,
    /// GPU showers when a GPU runs warm, and a cool front from the coolest sensor when it's well below the hottest.
    /// "Hot and sticky over the SoC at 88°, gusty CPU winds, scattered GPU showers, a cool front from the Disk at 39°."
    /// Null with no readings.
    /// </summary>
    /// <param name="cpuPercent">Whole-machine CPU, for the wind; null leaves it out.</param>
    /// <param name="memoryFraction">RAM in use (0–1), for the humidity; null leaves it out.</param>
    public static string? Forecast(IReadOnlyList<TemperatureReading> visible, IReadOnlyDictionary<string, string>? labels,
        double? cpuPercent, double? memoryFraction, bool fahrenheit = false)
    {
        if (visible.Count == 0) return null;
        var hottest = visible.MaxBy(r => r.Celsius);
        var level = BirdLevel(visible)!.Value;
        var skies = Skies[level];
        string sky = skies[Bucket(hottest.Celsius, level) % skies.Length];

        var parts = new List<string> { $"{sky} over the {ThermalZones.ShortLabel(hottest, labels)} at {ThermalZones.FormatShort(hottest.Celsius, fahrenheit)}" };
        if (cpuPercent is { } cpu)
            parts.Add(cpu switch
            {
                < 20 => "calm winds",
                < 60 => "a light breeze from the CPU",
                < 85 => "gusty CPU winds",
                _ => "gale-force CPU winds",
            });
        if (memoryFraction is >= 0.75 and var mem)
            parts.Add(mem >= 0.9 ? "oppressive humidity in memory" : "humid in memory");
        if (visible.Any(r => (r.Source == SensorSource.Gpu || ThermalZones.ShortLabel(r) == "GPU") && ThermalZones.Level(r) >= HeatLevel.Warm))
            parts.Add("scattered GPU showers");
        var coolest = visible.MinBy(r => r.Celsius);
        if (coolest.Id != hottest.Id && hottest.Celsius - coolest.Celsius >= 15 && ThermalZones.Level(coolest) <= HeatLevel.Normal)
            parts.Add($"a cool front from the {ThermalZones.ShortLabel(coolest, labels)} at {ThermalZones.FormatShort(coolest.Celsius, fahrenheit)}");

        string line = string.Join(", ", parts) + ".";
        if (level == HeatLevel.Throttling) line += " Stay indoors: the firmware is slowing things down to cool off.";
        return line;
    }

    // Which phrase variant: stable while the reading stays in the same 5° band.
    private static int Bucket(double celsius, HeatLevel level) => Math.Abs((int)Math.Floor(celsius / 5) * 31 + (int)level * 7);

    // ── Kitchen thermometer ─────────────────────────────────────────────────────

    private static readonly (double atC, string text)[] Kitchen =
    [
        (90, "frying-pan territory 🍳"),
        (80, "just right for green tea 🍵"),
        (71, "medium-well steak 🥩"),
        (63, "could poach an egg 🥚"),
        (55, "steamed-milk hot ☕"),
    ];

    /// <summary>A kitchen comparison for a hot sensor, or null below the first milestone. Throttling wins over
    /// the temperature.</summary>
    public static string? KitchenQuip(TemperatureReading r)
    {
        if (ThermalZones.Level(r) == HeatLevel.Throttling) return "the bird has left the sauna 🧖";
        foreach (var (atC, text) in Kitchen)
            if (r.Celsius >= atC) return text;
        return null;
    }
}
