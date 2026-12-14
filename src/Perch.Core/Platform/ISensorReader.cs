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

/// <summary>One GPU as NVML (NVIDIA only) reports it: temperature, power and utilisation.</summary>
public sealed record GpuAdapterReading(
    string Id,
    string Name,
    double? Celsius = null,
    double? PowerWatts = null,
    double? UtilizationPercent = null);

/// <summary>
/// One graphics adapter's memory, any vendor (on Windows: DXGI for the sizes, performance counters for the use).
/// <see cref="DedicatedBytes"/> is the adapter's own memory: VRAM on a discrete card, or on a unified-memory machine
/// a block of installed RAM the firmware reserves for the GPU (which Windows then never sees as RAM).
/// <see cref="SharedUsedBytes"/> is ordinary system RAM the GPU has borrowed, so it sits inside "in use".
/// </summary>
public sealed record GpuMemoryAdapter(
    string Luid,
    string Name,
    long DedicatedBytes,
    long DedicatedUsedBytes,
    long SharedBytes,
    long SharedUsedBytes,
    double? UtilizationPercent = null);

/// <summary>One process's GPU use. <see cref="CommittedBytes"/> is the GPU memory it allocated (the per-process
/// "dedicated usage" counter is not used: it counts every surface a process references, so the compositor alone
/// claimed more than the whole adapter held). <see cref="UtilizationPercent"/> is its busiest engine, as Task
/// Manager shows it.</summary>
public readonly record struct GpuProcessUsage(long CommittedBytes, double UtilizationPercent);

/// <summary>Everything one sensor read produced. Empty lists mean "nothing readable", never an error.</summary>
public sealed record SensorSnapshot(
    DateTime AtUtc,
    IReadOnlyList<TemperatureReading> Temperatures,
    IReadOnlyList<GpuAdapterReading> Gpus,
    long InstalledRamBytes = 0)
{
    public static readonly SensorSnapshot Empty = new(DateTime.MinValue, [], []);

    /// <summary>Every graphics adapter's memory (empty when unreadable).</summary>
    public IReadOnlyList<GpuMemoryAdapter> Adapters { get; init; } = [];

    /// <summary>GPU use by process id; filled only when the read asked for GPU detail.</summary>
    public IReadOnlyDictionary<int, GpuProcessUsage> GpuProcesses { get; init; } = new Dictionary<int, GpuProcessUsage>();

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
    /// device). <paramref name="includeGpuDetail"/> adds GPU utilisation and use per process, which only the
    /// Resource monitor shows (hundreds of counter instances, so not for the overlay chip).</summary>
    SensorSnapshot Read(bool includeDisks, bool includeGpuDetail = false);
}

/// <summary>A reader for a head with no sensor support yet (macOS until its own phase).</summary>
public sealed class NullSensorReader : ISensorReader
{
    public SensorSnapshot Read(bool includeDisks, bool includeGpuDetail = false) => SensorSnapshot.Empty;
    public void Dispose() { }
}
