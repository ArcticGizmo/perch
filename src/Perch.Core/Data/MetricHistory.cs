namespace Perch.Data;

/// <summary>
/// The last fifteen minutes of one whole-machine percentage (CPU or RAM), for the overlay's timeline mode of the system
/// metrics strip, drawn on <see cref="TimelineAxis"/>. A fixed ring of timed readings, oldest
/// first; values are clamped to 0..100 and readings older than the window (sampling paused while monitoring was off)
/// are dropped. Pure, so the canvas can keep one per bar and rebuild its graph only when a reading lands.
/// </summary>
public sealed class MetricHistory
{
    /// <summary>The time axis's fifteen-minute window at the metrics sampler's 2 s interval.</summary>
    public const int Capacity = (int)(TimelineAxis.WindowSeconds / 2);

    private readonly double[] _values = new double[Capacity];
    private readonly DateTime[] _at = new DateTime[Capacity];
    private int _start, _count;

    public int Count => _count;

    /// <summary>Adds one reading taken at <paramref name="atUtc"/>, dropping the oldest once full and any older than the
    /// window. NaN, infinities and a reading no newer than the last are ignored.</summary>
    public void Add(double percent, DateTime atUtc)
    {
        if (!double.IsFinite(percent)) return;
        if (_count > 0 && atUtc <= _at[(_start + _count - 1) % Capacity]) return;
        if (_count == Capacity) { _start = (_start + 1) % Capacity; _count--; }
        int slot = (_start + _count++) % Capacity;
        _values[slot] = Math.Clamp(percent, 0, 100);
        _at[slot] = atUtc;
        var oldest = atUtc.AddSeconds(-TimelineAxis.WindowSeconds);
        while (_count > 1 && _at[_start] < oldest) { _start = (_start + 1) % Capacity; _count--; }
    }

    /// <summary>Fills the first <see cref="Count"/> slots of <paramref name="ages"/> (seconds before the newest, oldest
    /// first) and <paramref name="values"/>, so a graph rebuilt on every reading can reuse its buffers. Both must hold at
    /// least <see cref="Count"/>.</summary>
    public void CopyTo(double[] ages, double[] values)
    {
        if (_count == 0) return;
        var newest = _at[(_start + _count - 1) % Capacity];
        for (int i = 0; i < _count; i++)
        {
            int slot = (_start + i) % Capacity;
            ages[i] = (newest - _at[slot]).TotalSeconds;
            values[i] = _values[slot];
        }
    }

    /// <summary>The readings, oldest first.</summary>
    public double[] Series()
    {
        var result = new double[_count];
        for (int i = 0; i < _count; i++) result[i] = _values[(_start + i) % Capacity];
        return result;
    }

    /// <summary>Each reading's age: seconds before the newest, oldest first (so falling to 0).</summary>
    public double[] Ages()
    {
        var result = new double[_count];
        if (_count == 0) return result;
        var newest = _at[(_start + _count - 1) % Capacity];
        for (int i = 0; i < _count; i++) result[i] = (newest - _at[(_start + i) % Capacity]).TotalSeconds;
        return result;
    }
}
