using Perch.Data.Sensors;
using Perch.Platform;
using Xunit;

namespace Perch.Tests;

/// <summary>The overlay temperature row's graph: the readings it keeps, the line for the row's sensor, and its
/// vertical range.</summary>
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
    public void The_range_leaves_a_bed_below_and_room_for_flames_above()
    {
        Assert.Equal((64, 85), TemperatureHistory.Range([70, 75, 82]));                    // 6° under, 3° over
        Assert.Equal((65.5, 81.5), TemperatureHistory.Range([74.6, 75.2]));                // steady: 16° round the middle
        Assert.Equal((76, 99), TemperatureHistory.Range([82, 94], flameRoom: true));        // burning: 2° more on top
        Assert.Equal((30, 100), TemperatureHistory.Range([]));
    }

    [Fact]
    public void Smoothing_blends_each_reading_with_its_neighbours()
    {
        var s = TemperatureHistory.Smooth([70, 70, 86, 70, 70]);
        Assert.Equal(76, s[2]);                 // (70 + 4·70 + 6·86 + 4·70 + 70) / 16
        Assert.Equal(74, s[1]);                 // the spike leaks 4/16 into its neighbours
        Assert.Equal(71, s[0]);                 // and 1/16 two away (the end repeats itself)
        Assert.Equal([60.0], TemperatureHistory.Smooth([60]));
        Assert.Empty(TemperatureHistory.Smooth([]));
    }

    [Fact]
    public void Timed_series_carries_each_readings_age_before_the_newest()
    {
        var h = new TemperatureHistory();
        h.Add(Read(0, 70, 40));
        h.Add(Read(5, 72, 41));
        h.Add(Read(15, 74, 42));
        var (ages, values) = h.Timed(null, []);
        Assert.Equal([15, 10, 0], ages);
        Assert.Equal([70, 72, 74], values);
    }

    [Fact]
    public void Readings_older_than_the_window_are_dropped()
    {
        var h = new TemperatureHistory();
        h.Add(Read(0, 70, 40));
        h.Add(Read(10, 71, 40));
        h.Add(Read(11 + (int)Perch.Data.TimelineAxis.WindowSeconds, 72, 40));   // the row was off for the whole window
        Assert.Equal([72], h.Series(null, []));
    }

    [Fact]
    public void The_burning_edge_licks_harder_when_hotter_and_grows_tips_past_the_threshold()
    {
        double maxCool = 0, maxHot = 0, maxFire = 0;
        for (double x = 0; x < 200; x++)
        {
            double t = x * 0.37;
            maxCool = Math.Max(maxCool, FireEdge.Lift(x, t, 50, 90));
            maxHot = Math.Max(maxHot, FireEdge.Lift(x, t, 89, 90));
            maxFire = Math.Max(maxFire, FireEdge.Lift(x, t, 95, 90));
            Assert.True(FireEdge.Lift(x, t, 50, 90) >= 0);
            Assert.InRange(FireEdge.Tongue(x, t), 0, 1);
        }
        Assert.True(maxCool <= FireEdge.MinLick + 1e-9);   // cool: a fraction of a pixel
        Assert.True(maxHot > maxCool && maxHot <= FireEdge.MaxLick);
        Assert.True(maxFire > maxHot + 0.5);               // past the threshold: small flame tips on top
        Assert.True(maxFire <= FireEdge.MaxLick + FireEdge.MaxTongue);
    }
}
