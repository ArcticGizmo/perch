using Perch.Data.Sensors;
using Perch.Platform;
using Xunit;

namespace Perch.Tests;

/// <summary>The overlay temperature row's graph: the readings it keeps, the line for the row's sensor, and its
/// vertical range (with room for the flames past the fire threshold).</summary>
public sealed class TemperatureHistoryTests
{
    private static readonly DateTime T0 = new(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);

    private static SensorSnapshot Read(int second, double soc, double disk, double? power = 3899) =>
        new(T0.AddSeconds(second),
        [
            new("tz:soc", "SOC", SensorSource.ThermalZone, soc),
            new("disk:0", "NVMe", SensorSource.Disk, disk),
            .. power is { } p ? new[] { new TemperatureReading("tz:psoc", "PSOC", SensorSource.ThermalZone, p) } : [],
        ], [], 0);

    [Fact]
    public void The_row_follows_the_hottest_sensor_or_the_chosen_one()
    {
        var h = new TemperatureHistory();
        h.Add(Read(0, 70, 40));
        h.Add(Read(5, 38, 41));   // the disk is hotter this once
        h.Add(Read(10, 80, 42));

        Assert.Equal([70, 41, 80], h.Series(null, []));             // the implausible PSOC never counts
        Assert.Equal([40, 41, 42], h.Series("disk:0", []));
        Assert.Equal([70, 38, 80], h.Series(null, ["disk:0"]));     // hiding the disk redraws the past without it
        Assert.Equal([70, 41, 80], h.Series("gone", []));           // a sensor that never read: hottest
        Assert.Equal([70, 38, 80], h.Series("disk:0", ["disk:0"])); // a hidden choice: hottest of the rest
    }

    [Fact]
    public void Duplicates_and_empty_reads_are_skipped_and_the_window_is_bounded()
    {
        var h = new TemperatureHistory();
        h.Add(Read(0, 70, 40));
        h.Add(Read(0, 99, 99));                          // the same reading re-delivered
        h.Add(SensorSnapshot.Empty);
        h.Add(new SensorSnapshot(T0.AddSeconds(5), [], [], 0));
        Assert.Equal(1, h.Count);

        for (int i = 1; i <= TemperatureHistory.Capacity + 30; i++) h.Add(Read(i * 5, 60 + i % 7, 40));
        Assert.Equal(TemperatureHistory.Capacity, h.Count);
        Assert.Equal(60 + (TemperatureHistory.Capacity + 30) % 7, h.Series(null, [])[^1]);
    }

    [Fact]
    public void The_range_pads_keeps_ten_degrees_and_makes_room_for_flames()
    {
        Assert.Equal((68, 84), TemperatureHistory.Range([70, 75, 82]));
        Assert.Equal((70, 80), TemperatureHistory.Range([74.6, 75.2]));         // steady: at least 10° tall
        Assert.Equal((80, 102), TemperatureHistory.Range([82, 94], fireAt: 90)); // past the threshold: 6° more on top
        Assert.Equal((80, 96), TemperatureHistory.Range([82, 94], fireAt: 95));  // not reached: no extra room
        Assert.Equal((30, 100), TemperatureHistory.Range([]));
    }
}
