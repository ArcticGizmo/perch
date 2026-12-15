using Perch.Platform;

namespace Perch.Data.Sensors;

/// <summary>
/// Where installed RAM goes beyond what Windows can see (docs/system-monitor-plan.md SM3). On a unified-memory machine
/// the firmware sets aside a block of installed RAM for the GPU before Windows starts: on the dev machine 128 GB is
/// installed, Windows sees 94.5 GB, and the GPU holds 31.9 GB ("dedicated" GPU memory lives there, not in Windows'
/// in-use figure). Whatever is still missing is firmware and hardware reserved. A discrete card's VRAM is its own
/// memory, never part of installed RAM, so it is reported apart.
/// </summary>
/// <param name="UnifiedGpu">True when the GPU's dedicated memory is carved out of installed RAM.</param>
/// <param name="GpuSharedUsedBytes">System RAM the GPU has borrowed: part of Windows' in-use memory, owned by no
/// process.</param>
/// <param name="DiscreteVramBytes">A discrete card's own memory (0 on a unified-memory machine).</param>
public sealed record MemoryLayout(
    long InstalledBytes,
    long VisibleBytes,
    bool UnifiedGpu,
    long GpuReservedBytes,
    long GpuReservedUsedBytes,
    long FirmwareReservedBytes,
    long GpuSharedUsedBytes,
    long DiscreteVramBytes,
    long DiscreteVramUsedBytes)
{
    /// <summary>The carve-out must account for at least this share of the RAM Windows can't see before it is taken
    /// to be one: a discrete card with 8 GB on a machine that hides 1 GB for firmware is not a carve-out.</summary>
    public const double CarveOutMatch = 0.9;

    public static MemoryLayout Build(long installed, long visible, IReadOnlyList<GpuMemoryAdapter> adapters)
    {
        long dedicated = adapters.Sum(a => Math.Max(0, a.DedicatedBytes));
        long dedicatedUsed = adapters.Sum(a => Math.Max(0, a.DedicatedUsedBytes));
        long sharedUsed = adapters.Sum(a => Math.Max(0, a.SharedUsedBytes));
        long hidden = installed > visible ? installed - visible : 0;

        bool unified = dedicated > 0 && hidden >= CarveOutMatch * dedicated;
        if (unified)
        {
            long reserved = Math.Min(dedicated, hidden);
            return new MemoryLayout(installed, visible, true, reserved, Math.Min(dedicatedUsed, reserved),
                hidden - reserved, sharedUsed, 0, 0);
        }
        return new MemoryLayout(installed, visible, false, 0, 0, hidden, sharedUsed, dedicated, Math.Min(dedicatedUsed, dedicated));
    }
}
