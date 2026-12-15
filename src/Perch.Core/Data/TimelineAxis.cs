namespace Perch.Data;

/// <summary>
/// The time axis shared by the overlay's CPU, RAM and temperature graphs: linear over the last
/// <see cref="WindowSeconds"/>. At the default 280 DIP panel the graph is ~176 px wide, so a pixel is ~5 s, one
/// temperature reading (5 s sampler) and two or three CPU/RAM readings (2 s sampler). A young graph spans the data it has
/// (fills the row) until the history reaches the window.
///
/// <para>(For a day it was a compressed axis, the last five minutes wide and half an hour squeezed behind them; a linear
/// fifteen minutes read better.)</para>
///
/// Pure: ages (seconds before the newest reading) in, fractions of the row (0 = left edge, 1 = now) out.
/// </summary>
public static class TimelineAxis
{
    public const double WindowSeconds = 15 * 60;

    /// <summary>Where a reading <paramref name="ageSeconds"/> old sits across the row, for a history spanning
    /// <paramref name="spanSeconds"/>: 1 at the right edge (now), 0 at the left (the oldest shown).</summary>
    public static double Fraction(double ageSeconds, double spanSeconds)
    {
        double span = Math.Min(spanSeconds, WindowSeconds);
        return span <= 0 ? 1 : 1 - Math.Clamp(ageSeconds, 0, span) / span;
    }

    /// <summary>The inverse of <see cref="Fraction"/>: the age shown at a fraction of the row.</summary>
    public static double AgeAt(double fraction, double spanSeconds) =>
        (1 - Math.Clamp(fraction, 0, 1)) * Math.Max(0, Math.Min(spanSeconds, WindowSeconds));

    /// <summary>
    /// The value to draw at each of <paramref name="columns"/> pixel columns. <paramref name="ages"/> are the readings'
    /// ages in seconds, oldest first (so falling, ending at 0), and <paramref name="values"/> the readings. A column
    /// that covers several readings takes their mean, so nothing is skipped; a column between readings eases (cosine)
    /// between its two neighbours. Empty for fewer than two readings or columns. <paramref name="into"/>, when it has
    /// exactly <paramref name="columns"/> slots, is reused for the result instead of a new array.
    /// </summary>
    public static double[] Columns(IReadOnlyList<double> ages, IReadOnlyList<double> values, int columns, double[]? into = null)
    {
        int n = Math.Min(ages.Count, values.Count);
        if (n < 2 || columns < 2) return [];
        double span = Math.Min(ages[0], WindowSeconds);
        if (span <= 0) return [];
        var result = into?.Length == columns ? into : new double[columns];
        // Readings older than the window are left out; i walks forward through the readings as the columns move right
        // (younger), so the whole pass is one sweep.
        int i = 0;
        while (i < n - 1 && ages[i] > span) i++;
        for (int x = 0; x < columns; x++)
        {
            // This column covers ages from half a column left of it to half a column right (clamped to the row).
            double f = (double)x / (columns - 1), half = 0.5 / (columns - 1);
            double older = AgeAt(f - half, span), younger = AgeAt(f + half, span);
            while (i < n - 1 && ages[i] > older) i++;
            double sum = 0;
            int count = 0;
            for (int k = i; k < n && ages[k] >= younger; k++) { sum += values[k]; count++; }
            if (count > 0 && (x == 0 || x == columns - 1 || count > 1))
            {
                result[x] = sum / count;
                continue;
            }
            // Fewer than two readings in the column: ease between the readings either side of its centre.
            double age = AgeAt(f, span);
            int j = Math.Max(0, i - 1);
            while (j < n - 2 && ages[j + 1] >= age) j++;
            double a0 = ages[j], a1 = ages[j + 1];
            double t = a0 > a1 ? Math.Clamp((a0 - age) / (a0 - a1), 0, 1) : 1;
            double e = (1 - Math.Cos(t * Math.PI)) / 2;
            result[x] = values[j] * (1 - e) + values[j + 1] * e;
        }
        return result;
    }
}
