using Perch.Data;
using Xunit;

namespace Perch.Tests;

/// <summary>The CPU/RAM timeline's ring of readings: order, clamping, ages and the fifteen-minute window.</summary>
public sealed class MetricHistoryTests
{
    private static readonly DateTime T0 = new(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Series_IsOldestFirst_AndClampedTo0To100()
    {
        var h = new MetricHistory();
        h.Add(10, T0);
        h.Add(-5, T0.AddSeconds(2));
        h.Add(140, T0.AddSeconds(4));
        h.Add(double.NaN, T0.AddSeconds(6));
        h.Add(50, T0.AddSeconds(4));   // not newer than the last: ignored
        Assert.Equal([10, 0, 100], h.Series());
        Assert.Equal([4, 2, 0], h.Ages());
    }

    [Fact]
    public void Add_PastCapacity_DropsTheOldest()
    {
        var h = new MetricHistory();
        for (int i = 0; i < MetricHistory.Capacity + 5; i++) h.Add(i % 100, T0.AddSeconds(i));
        var s = h.Series();
        Assert.Equal(MetricHistory.Capacity, s.Length);
        Assert.Equal(5, s[0]);
        Assert.Equal((MetricHistory.Capacity + 4) % 100, s[^1]);
    }

    [Fact]
    public void Readings_older_than_the_window_are_dropped()
    {
        var h = new MetricHistory();
        h.Add(10, T0);
        h.Add(20, T0.AddSeconds(60));
        h.Add(30, T0.AddSeconds(60 + TimelineAxis.WindowSeconds));   // monitoring was off for the whole window
        Assert.Equal([20, 30], h.Series());                           // exactly the window old stays
        h.Add(40, T0.AddSeconds(61 + TimelineAxis.WindowSeconds));
        Assert.Equal([30, 40], h.Series());
    }
}
