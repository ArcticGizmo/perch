using Perch.Data;
using Xunit;

namespace Perch.Tests;

/// <summary>The overlay graphs' time axis: linear over the last fifteen minutes, and the per-column values drawn on it.</summary>
public sealed class TimelineAxisTests
{
    private const double Window = TimelineAxis.WindowSeconds;

    [Fact]
    public void The_axis_is_linear_over_the_history_it_has()
    {
        Assert.Equal(1, TimelineAxis.Fraction(0, 120));
        Assert.Equal(0.5, TimelineAxis.Fraction(60, 120), 9);
        Assert.Equal(0, TimelineAxis.Fraction(120, 120));
    }

    [Fact]
    public void A_history_past_the_window_shows_the_window()
    {
        Assert.Equal(15 * 60, Window);
        Assert.Equal(0.5, TimelineAxis.Fraction(Window / 2, Window * 2), 9);
        Assert.Equal(0, TimelineAxis.Fraction(Window * 2, Window * 2), 9);   // older than the window: clamped to the edge
    }

    [Theory]
    [InlineData(200)]
    [InlineData(900)]
    [InlineData(1800)]
    public void AgeAt_inverts_Fraction(double span)
    {
        foreach (double age in new[] { 0.0, 30, 150, 299, 450, 899 })
        {
            if (age > Math.Min(span, Window)) continue;
            Assert.Equal(age, TimelineAxis.AgeAt(TimelineAxis.Fraction(age, span), span), 6);
        }
    }

    [Fact]
    public void Columns_ease_between_sparse_readings()
    {
        var c = TimelineAxis.Columns([60, 0], [60, 80], 5);
        Assert.Equal(60, c[0]);
        Assert.Equal(70, c[2], 6);              // halfway
        Assert.Equal(80, c[4]);
        Assert.True(c[1] - 60 < 70 - c[1]);     // eased: slow out of the first reading
        Assert.Empty(TimelineAxis.Columns([0], [60], 5));
    }

    [Fact]
    public void Columns_average_dense_readings_so_a_short_spike_survives()
    {
        // Fifteen minutes at 2 s on 176 columns (~5 s each): 0% except one 30 s stretch at 100% ten minutes ago.
        int n = (int)(Window / 2) + 1;
        var ages = new double[n];
        var values = new double[n];
        for (int i = 0; i < n; i++)
        {
            ages[i] = Window - i * 2;
            values[i] = ages[i] is > 600 and <= 630 ? 100 : 0;
        }
        var c = TimelineAxis.Columns(ages, values, 176);
        Assert.Equal(0, c[0]);
        Assert.Equal(0, c[^1]);
        // ~6 columns of the spike, its middle ones fully up.
        Assert.InRange(c.Count(v => v > 50), 4, 8);
        Assert.Contains(c, v => v == 100);
    }

    [Fact]
    public void Readings_older_than_the_window_are_left_out()
    {
        var c = TimelineAxis.Columns([Window * 2, Window, 0], [100, 0, 0], 10);
        Assert.All(c, v => Assert.Equal(0, v, 6));
    }
}
