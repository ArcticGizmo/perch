using Perch.Platform;

namespace Perch.Data.Sensors;

/// <summary>
/// The last fifteen minutes of sensor readings, for the overlay's temperature row graph (drawn on
/// <see cref="TimelineAxis"/>). Keeps whole readings (every
/// plausible sensor, hidden ones included) so hiding a sensor or switching the row's sensor redraws the past from what
/// was read, rather than starting the line again. Pure; the canvas computes a series when data or preferences change,
/// never while painting.
/// </summary>
public sealed class TemperatureHistory
{
    /// <summary>The time axis's fifteen-minute window at the sensor sampler's 5 s interval. Readings older than the window
    /// (sampling paused while the row was off) are dropped too.</summary>
    public const int Capacity = (int)(TimelineAxis.WindowSeconds / 5);

    private readonly Queue<(DateTime At, IReadOnlyList<TemperatureReading> Temps)> _reads = new();

    public int Count => _reads.Count;

    /// <summary>Adds one reading. The same reading twice (a re-delivered snapshot) and empty reads are ignored.</summary>
    public void Add(SensorSnapshot snapshot)
    {
        if (snapshot.AtUtc == DateTime.MinValue) return;
        var temps = snapshot.Temperatures.Where(ThermalZones.IsPlausible).ToList();
        if (temps.Count == 0) return;
        if (_reads.Count > 0 && _reads.Last().At >= snapshot.AtUtc) return;
        _reads.Enqueue((snapshot.AtUtc, temps));
        var oldest = snapshot.AtUtc.AddSeconds(-TimelineAxis.WindowSeconds);
        while (_reads.Count > Capacity || _reads.Peek().At < oldest) _reads.Dequeue();
    }

    /// <summary>The row's line, oldest first: the chosen sensor's readings, or (null, or a sensor that's gone or hidden)
    /// the hottest visible sensor at each read, the same pick <see cref="ThermalZones.ChipReading"/> makes now. A read
    /// without the chosen sensor is skipped.</summary>
    public IReadOnlyList<double> Series(string? sensorId, IReadOnlyCollection<string> hidden) => Timed(sensorId, hidden).Values;

    /// <summary><see cref="Series"/> with each reading's age: seconds before the series' newest reading, so falling to
    /// 0, the shape <see cref="TimelineAxis.Columns"/> takes.</summary>
    public (double[] Ages, double[] Values) Timed(string? sensorId, IReadOnlyCollection<string> hidden)
    {
        bool chosen = !string.IsNullOrEmpty(sensorId) && !hidden.Contains(sensorId)
                      && _reads.Any(r => r.Temps.Any(t => t.Id == sensorId));
        var at = new List<DateTime>(_reads.Count);
        var series = new List<double>(_reads.Count);
        foreach (var (when, temps) in _reads)
        {
            if (chosen)
            {
                foreach (var t in temps)
                    if (t.Id == sensorId) { at.Add(when); series.Add(t.Celsius); break; }
                continue;
            }
            double max = double.NaN;
            foreach (var t in temps)
                if (!hidden.Contains(t.Id) && (double.IsNaN(max) || t.Celsius > max)) max = t.Celsius;
            if (!double.IsNaN(max)) { at.Add(when); series.Add(max); }
        }
        var ages = new double[at.Count];
        for (int i = 0; i < ages.Length; i++) ages[i] = (at[^1] - at[i]).TotalSeconds;
        return (ages, series.ToArray());
    }

    /// <summary>The graph's vertical range for a series. The fill is a bed under the line, so there's room below the
    /// coolest reading (6°) as well as above the hottest (3°), at least 16° in all so a steady reading draws flat; while
    /// the graph burns (<paramref name="flameRoom"/>) the top gets 2° more for the flame tips.</summary>
    public static (double Low, double High) Range(IReadOnlyList<double> series, bool flameRoom = false)
    {
        if (series.Count == 0) return (30, 100);
        double lo = Math.Floor(series.Min() - 6), hi = Math.Ceiling(series.Max() + 3);
        if (flameRoom) hi += 2;
        if (hi - lo < 16)
        {
            double mid = (hi + lo) / 2;
            lo = mid - 8;
            hi = mid + 8;
        }
        return (lo, hi);
    }

    /// <summary>Each reading blended with its two neighbours either side (weights 1 4 6 4 1), so the fill flows from
    /// column to column instead of stepping. The ends repeat their edge reading.</summary>
    public static double[] Smooth(IReadOnlyList<double> series) => Smooth(series, new double[series.Count]);

    /// <summary><see cref="Smooth(IReadOnlyList{double})"/> into the first <c>series.Count</c> slots of
    /// <paramref name="result"/> (a reused buffer), which it returns.</summary>
    public static double[] Smooth(IReadOnlyList<double> series, double[] result)
    {
        int n = series.Count;
        ReadOnlySpan<int> w = [1, 4, 6, 4, 1];
        for (int i = 0; i < n; i++)
        {
            double sum = 0;
            for (int k = -2; k <= 2; k++) sum += series[Math.Clamp(i + k, 0, n - 1)] * w[k + 2];
            result[i] = sum / 16;
        }
        return result;
    }
}

/// <summary>
/// How the burning graph's top edge moves (the overlay's temperature row while its reading is past the fire threshold;
/// the look settled in a design artifact, style "Heat map"). Pure: pixel column and time in, pixels of lift above the
/// reading out.
/// </summary>
public static class FireEdge
{
    public const double MinLick = 0.15, MaxLick = 0.6, MaxTongue = 1.5;

    /// <summary>Pixels the edge rises above the reading at pixel column <paramref name="x"/> and time
    /// <paramref name="seconds"/>: a gentle licking everywhere, stronger the hotter the column (0.15 px at 60° and
    /// below, 0.6 px from 95°), plus a tongue drifting along the edge, up to 1.5 px, where the column is at or past
    /// <paramref name="fireAt"/>. Kept small (it was 2 px and 4 px) so the moving edge never hides how one stretch
    /// compares with another. Never negative.</summary>
    public static double Lift(double x, double seconds, double celsius, double fireAt)
    {
        double heat = Math.Clamp((celsius - 60) / 35, 0, 1);
        double lick = 0.5 + 0.25 * Math.Sin(x * 0.21 + seconds * 3.3) + 0.15 * Math.Sin(x * 0.53 - seconds * 5.1)
                      + 0.1 * Math.Sin(x * 0.083 + seconds * 1.7);
        double lift = (MinLick + (MaxLick - MinLick) * heat) * lick;
        if (celsius >= fireAt) lift += MaxTongue * Tongue(x, seconds);
        return Math.Max(0, lift);
    }

    /// <summary>0..1: narrow peaks that drift along the edge and wander, so the hot stretch grows flame tips.</summary>
    public static double Tongue(double x, double seconds) =>
        Math.Pow(Math.Max(0, Math.Sin(x * 0.11 - seconds * 1.6 + 1.5 * Math.Sin(x * 0.027 + seconds * 0.6))), 4);
}
