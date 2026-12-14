using Avalonia.Threading;
using Perch.Data.Sensors;
using Perch.Platform;

namespace Perch.Avalonia.Services;

/// <summary>
/// Owns the Core <see cref="SensorMonitor"/> for the app: each consumer (the overlay's temperature chip, later the
/// Resource monitor) holds a named demand, the monitor samples only while any demand is held, and every reading
/// is marshalled onto the UI thread before it reaches a view. See docs/system-monitor-plan.md.
/// </summary>
internal sealed class SensorMonitorHost : IDisposable
{
    public const string ChipDemand = "overlay-chip";
    public const string BirdDemand = "overlay-bird";

    private readonly SensorMonitor _monitor;

    /// <summary>Raised on the UI thread after each reading.</summary>
    public event Action<SensorSnapshot>? Updated;

    public SensorMonitorHost(ISensorReader reader)
    {
        _monitor = new SensorMonitor(reader);
        _monitor.Updated += OnUpdated;
    }

    public SensorSnapshot Latest => _monitor.Latest;

    /// <summary>Adds or removes one consumer's demand. Call on the UI thread.</summary>
    public void SetDemand(string consumer, bool wanted, bool gpuDetail = false) => _monitor.SetDemand(consumer, wanted, gpuDetail);

    private void OnUpdated(SensorSnapshot snapshot) => Dispatcher.UIThread.Post(() => Updated?.Invoke(snapshot));

    public void Dispose()
    {
        _monitor.Updated -= OnUpdated;
        _monitor.Dispose();
    }
}
