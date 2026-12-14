using Perch.Data.Sensors;
using Perch.Platform;
using Xunit;

namespace Perch.Tests;

/// <summary>System monitor SM4 (docs/system-monitor-plan.md): the bird's heat state, the weather report and the
/// kitchen thermometer.</summary>
public sealed class HeatWhimsyTests
{
    private static TemperatureReading Zone(string name, double c, double? passive = 100) =>
        new("tz:" + name, name, SensorSource.ThermalZone, c, passive);

    private static readonly TemperatureReading Disk =
        new("disk:0", "Micron", SensorSource.Disk, 39, WarnCelsius: 86, CriticalCelsius: 88);

    [Fact]
    public void Bird_reacts_to_the_hottest_level_and_a_throttling_zone_wins()
    {
        Assert.Null(HeatWhimsy.BirdLevel([]));
        Assert.Equal(HeatLevel.Cool, HeatWhimsy.BirdLevel([Zone("TSOC", 40), Disk]));
        Assert.Equal(HeatLevel.Hot, HeatWhimsy.BirdLevel([Zone("TSOC", 90), Disk]));
        // A cooler zone the firmware is throttling beats a hotter one that isn't.
        Assert.Equal(HeatLevel.Throttling, HeatWhimsy.BirdLevel([Zone("TSOC", 90), Zone("TS0P", 70, passive: 60)]));
    }

    [Theory]
    [InlineData(HeatLevel.Cool, "🧣", false)]
    [InlineData(HeatLevel.Normal, null, false)]
    [InlineData(HeatLevel.Warm, "🪭", false)]
    [InlineData(HeatLevel.Hot, "💦", true)]
    [InlineData(HeatLevel.Throttling, "🥵", true)]
    public void Bird_badges(HeatLevel level, string? badge, bool animates)
    {
        Assert.Equal(badge, HeatWhimsy.BirdBadge(level));
        Assert.Equal(animates, HeatWhimsy.BirdAnimates(level));
    }

    [Fact]
    public void Forecast_reads_the_sky_wind_humidity_showers_and_cool_front()
    {
        var gpu = new TemperatureReading("gpu:nvml:0", "NVIDIA", SensorSource.Gpu, 80);
        var line = HeatWhimsy.Forecast([Zone(@"\_TZ.TSOC", 90), gpu, Disk], null, cpuPercent: 70, memoryFraction: 0.8)!;
        Assert.Matches("^(Hot and sticky|Scorching|A sweltering afternoon) over the SoC at 90°", line);
        Assert.Contains("gusty CPU winds", line);
        Assert.Contains("humid in memory", line);
        Assert.Contains("scattered GPU showers", line);
        Assert.EndsWith("a cool front from the Disk at 39°.", line);
    }

    [Fact]
    public void Forecast_is_stable_within_a_five_degree_band_and_names_user_labels()
    {
        var labels = new Dictionary<string, string> { [@"tz:\_TZ.TS1P"] = "Big cores" };
        var a = HeatWhimsy.Forecast([Zone(@"\_TZ.TS1P", 81)], labels, 10, 0.2)!;
        var b = HeatWhimsy.Forecast([Zone(@"\_TZ.TS1P", 84)], labels, 10, 0.2)!;
        // Same 5° band, same sky (only the figure moves).
        Assert.Equal(a.Split(" over ")[0], b.Split(" over ")[0]);
        Assert.Contains("over the Big cores at 81°, calm winds.", a);
        Assert.DoesNotContain("humid", a);
    }

    [Fact]
    public void Forecast_warns_when_throttling_and_is_null_without_readings()
    {
        var line = HeatWhimsy.Forecast([Zone("TSOC", 97, passive: 55)], null, null, null)!;
        Assert.EndsWith("Stay indoors: the firmware is slowing things down to cool off.", line);
        Assert.DoesNotContain("winds", line);
        Assert.Null(HeatWhimsy.Forecast([], null, 10, 0.1));
    }

    [Theory]
    [InlineData(50, null)]
    [InlineData(55, "steamed-milk hot ☕")]
    [InlineData(64, "could poach an egg 🥚")]
    [InlineData(72, "medium-well steak 🥩")]
    [InlineData(82, "just right for green tea 🍵")]
    [InlineData(95, "frying-pan territory 🍳")]
    public void Kitchen_quips_at_milestones(double c, string? quip) =>
        Assert.Equal(quip, HeatWhimsy.KitchenQuip(Zone("TSOC", c)));

    [Fact]
    public void Kitchen_quip_for_throttling_wins() =>
        Assert.Equal("the bird has left the sauna 🧖", HeatWhimsy.KitchenQuip(Zone("TSOC", 60, passive: 50)));
}
