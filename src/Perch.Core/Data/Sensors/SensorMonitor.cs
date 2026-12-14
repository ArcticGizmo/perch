using Perch.Platform;

namespace Perch.Data.Sensors;

/// <summary>
/// Samples <see cref="ISensorReader"/> on its own timer, but only while something shows the result: the overlay's
/// temperature chip or the Resource monitor window. Each consumer holds a named demand; with none the timer
/// stops and nothing is read. Disks are read on every <see cref="DiskEveryTicks"/>th tick (and on the first).
/// </summary>
internal sealed class SensorMonitor : IDisposable
{
    public const int IntervalMs = 5000;
    public const int DiskEveryTicks = 6;   // 30 s at the 5 s interval

    private readonly ISensorReader _reader;
    private readonly System.Threading.Timer _timer;
    private readonly HashSet<string> _demands = new(StringComparer.Ordinal);
    // The consumers that also want GPU utilisation and use per process (the Resource monitor, not the chip).
    private readonly HashSet<string> _detailDemands = new(StringComparer.Ordinal);
    private volatile bool _gpuDetail;
    private readonly Lock _gate = new();
    private int _sampling;
    private int _tick;
    private bool _running, _disposed;
    // The last disk readings, carried into the ticks between disk reads so the list doesn't flicker.
    private IReadOnlyList<TemperatureReading> _lastDisks = [];

    /// <summary>Raised on the timer thread after each read.</summary>
    public event Action<SensorSnapshot>? Updated;

    public SensorSnapshot Latest { get; private set; } = SensorSnapshot.Empty;

    public SensorMonitor(ISensorReader reader)
    {
        _reader = reader;
        _timer = new System.Threading.Timer(_ => Sample());
    }

    public bool IsRunning { get { lock (_gate) return _running; } }

    /// <summary>Adds or removes one consumer's demand; sampling runs while any demand is held, and reads GPU detail
    /// while any held demand asks for it.</summary>
    public void SetDemand(string consumer, bool wanted, bool gpuDetail = false)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (wanted) _demands.Add(consumer); else _demands.Remove(consumer);
            if (wanted && gpuDetail) _detailDemands.Add(consumer); else _detailDemands.Remove(consumer);
            _gpuDetail = _detailDemands.Count > 0;
            bool shouldRun = _demands.Count > 0;
            if (shouldRun && !_running)
            {
                _running = true;
                _tick = 0;
                _timer.Change(0, IntervalMs);
            }
            else if (!shouldRun && _running)
            {
                _running = false;
                _timer.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }
    }

    /// <summary>One read, run by the timer. Internal for tests, which drive it directly.</summary>
    internal void Sample()
    {
        if (_disposed) return;
        if (Interlocked.CompareExchange(ref _sampling, 1, 0) != 0) return;
        try
        {
            bool disks = _tick++ % DiskEveryTicks == 0;
            var snap = _reader.Read(disks, _gpuDetail);
            if (disks)
                _lastDisks = snap.Temperatures.Where(t => t.Source == SensorSource.Disk).ToList();
            else if (_lastDisks.Count > 0)
                snap = snap with { Temperatures = [.. snap.Temperatures.Where(t => t.Source != SensorSource.Disk), .. _lastDisks] };
            Latest = snap;
            Updated?.Invoke(snap);
        }
        catch
        {
            // Best-effort: a failed read skips the tick.
        }
        finally
        {
            Interlocked.Exchange(ref _sampling, 0);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
        }
    }
}
