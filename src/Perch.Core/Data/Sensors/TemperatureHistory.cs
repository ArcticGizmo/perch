using Perch.Platform;

namespace Perch.Data.Sensors;

/// <summary>
/// The last few minutes of sensor readings, for the overlay's temperature row graph. Keeps whole readings (every
/// plausible sensor, hidden ones included) so hiding a sensor or switching the row's sensor redraws the past from what
/// was read, rather than starting the line again. Pure; the canvas computes a series when data or preferences change,
/// never while painting.
/// </summary>
public sealed class TemperatureHistory
{
    /// <summary>Ten minutes at the sensor sampler's 5 s interval.</summary>
    public const int Capacity = 120;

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
        while (_reads.Count > Capacity) _reads.Dequeue();
    }

    /// <summary>The row's line, oldest first: the chosen sensor's readings, or (null, or a sensor that's gone or hidden)
    /// the hottest visible sensor at each read, the same pick <see cref="ThermalZones.ChipReading"/> makes now. A read
    /// without the chosen sensor is skipped.</summary>
    public IReadOnlyList<double> Series(string? sensorId, IReadOnlyCollection<string> hidden)
    {
        bool chosen = !string.IsNullOrEmpty(sensorId) && !hidden.Contains(sensorId)
                      && _reads.Any(r => r.Temps.Any(t => t.Id == sensorId));
        var series = new List<double>(_reads.Count);
        foreach (var (_, temps) in _reads)
        {
            if (chosen)
            {
                foreach (var t in temps)
                    if (t.Id == sensorId) { series.Add(t.Celsius); break; }
                continue;
            }
            double max = double.NaN;
            foreach (var t in temps)
                if (!hidden.Contains(t.Id) && (double.IsNaN(max) || t.Celsius > max)) max = t.Celsius;
            if (!double.IsNaN(max)) series.Add(max);
        }
        return series;
    }

    /// <summary>The graph's vertical range for a series: a little room either side, at least 10° tall so a steady
    /// reading draws flat rather than as noise, and (when <paramref name="fireAt"/> is reached) extra room on top for
    /// the flames.</summary>
    public static (double Low, double High) Range(IReadOnlyList<double> series, double? fireAt = null)
    {
        if (series.Count == 0) return (30, 100);
        double lo = Math.Floor(series.Min() - 2), hi = Math.Ceiling(series.Max() + 2);
        if (fireAt is { } f && series.Max() >= f) hi += 6;
        if (hi - lo < 10)
        {
            double mid = (hi + lo) / 2;
            lo = mid - 5;
            hi = mid + 5;
        }
        return (lo, hi);
    }
}
