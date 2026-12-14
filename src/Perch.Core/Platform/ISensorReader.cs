namespace Perch.Platform;

/// <summary>Where a temperature reading comes from. Drives the default label and the heat bands (disks report
/// their own warning/critical points).</summary>
public enum SensorSource { ThermalZone, Gpu, Disk }

/// <summary>
/// One temperature sensor at a point in time. <see cref="Id"/> is stable across runs (it keys the user's labels,
/// hidden list and chip choice); <see cref="RawName"/> is what the OS calls it.
/// </summary>
/// <param name="PassiveLimitPercent">ACPI thermal zones only: the firmware's passive cooling limit. 100 means not
/// throttled; anything lower means the zone is holding the processor back to cool down.</param>
/// <param name="WarnCelsius">Disks only: the drive's own warning temperature.</param>
/// <param name="CriticalCelsius">Disks only: the drive's own critical temperature.</param>
public readonly record struct TemperatureReading(
    string Id,
    string RawName,
    SensorSource Source,
    double Celsius,
    double? PassiveLimitPercent = null,
    double? WarnCelsius = null,
    double? CriticalCelsius = null);

/// <summary>One GPU's figures. Every field but the identity is optional: NVML (NVIDIA only) supplies temperature,
/// power and utilisation; DXGI and PDH supply the memory figures.</summary>
public sealed record GpuAdapterReading(
    string Id,
    string Name,
    double? Celsius = null,
    double? PowerWatts = null,
    double? UtilizationPercent = null,
    long DedicatedBytes = 0,
    long DedicatedUsedBytes = 0,
    long SharedBytes = 0,
    long SharedUsedBytes = 0);

/// <summary>Everything one sensor read produced. Empty lists mean "nothing readable", never an error.</summary>
public sealed record SensorSnapshot(
    DateTime AtUtc,
    IReadOnlyList<TemperatureReading> Temperatures,
    IReadOnlyList<GpuAdapterReading> Gpus,
    long InstalledRamBytes = 0)
{
    public static readonly SensorSnapshot Empty = new(DateTime.MinValue, [], []);

    public bool HasTemperatures => Temperatures.Count > 0;
}

/// <summary>
/// Hardware sensors: temperatures (firmware thermal zones, GPUs, disks) and GPU figures. Best-effort like
/// <see cref="ISystemMetrics"/>: a sensor the machine doesn't have, or that refuses an unelevated read, is simply
/// absent. Implementations never throw out of <see cref="Read"/>.
/// </summary>
public interface ISensorReader : IDisposable
{
    /// <summary>Reads every sensor. <paramref name="includeDisks"/> gates the disk temperature reads, which the
    /// monitor asks for less often than the rest (drives change temperature slowly and each read opens a
    /// device).</summary>
    SensorSnapshot Read(bool includeDisks);
}

/// <summary>A reader for a head with no sensor support yet (macOS until its own phase).</summary>
public sealed class NullSensorReader : ISensorReader
{
    public SensorSnapshot Read(bool includeDisks) => SensorSnapshot.Empty;
    public void Dispose() { }
}
