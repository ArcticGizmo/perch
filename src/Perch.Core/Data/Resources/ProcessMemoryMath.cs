using Perch.Platform;

namespace Perch.Data.Resources;

/// <summary>A thread with its CPU over the last interval.</summary>
public readonly record struct ThreadRow(ThreadSample Thread, double CpuPercent, string? StartModule, ulong StartOffset);

/// <summary>How a process's working set splits: pages only it has, pages it could share but nobody else maps, and
/// pages other processes map too. <see cref="Proportional"/> charges each shared page by its share count (an
/// estimate: Windows caps the count at 7).</summary>
public readonly record struct WorkingSetComposition(long Private, long ShareableSole, long Shared, long Proportional)
{
    public long Total => Private + ShareableSole + Shared;
}

/// <summary>The memory map folded by what holds it: one row per module image, one per mapped file, one for all
/// private memory.</summary>
public sealed record RegionGroup(RegionKind Kind, string Name, long Committed, long Reserved, long Resident, int Regions);

/// <summary>
/// The arithmetic behind the process inspector (docs/system-monitor-plan.md SM5), pure so it's tested without a
/// process: thread CPU between two reads, the module a start address falls in, the working-set composition from the
/// raw PSAPI entries, and the memory map grouped with each group's resident pages.
/// </summary>
public static class ProcessMemoryMath
{
    public const string PrivateName = "Private data (heaps, stacks, allocations)";
    /// <summary>A mapped view with no file behind it: a pagefile-backed section, i.e. memory shared between processes
    /// (or with the GPU driver).</summary>
    public const string SharedSectionName = "Shared memory (no file behind it)";

    /// <summary>Each thread's share of the machine since <paramref name="previous"/> (a thread new since then
    /// counts its whole CPU), busiest first.</summary>
    public static IReadOnlyList<ThreadRow> Threads(IReadOnlyList<ThreadSample> current, IReadOnlyList<ThreadSample>? previous,
        double wallSeconds, int cores, IReadOnlyList<ModuleInfo> modules)
    {
        var before = previous?.ToDictionary(t => t.Tid, t => t.Cpu) ?? new Dictionary<int, TimeSpan>();
        var rows = new List<ThreadRow>(current.Count);
        foreach (var t in current)
        {
            double pct = 0;
            if (previous is not null && wallSeconds > 0)
            {
                var was = before.GetValueOrDefault(t.Tid, TimeSpan.Zero);
                if (t.Cpu >= was)
                    pct = Math.Min(100, 100.0 * (t.Cpu - was).TotalSeconds / (wallSeconds * Math.Max(1, cores)));
            }
            var (module, offset) = ModuleAt(t.StartAddress, modules);
            rows.Add(new ThreadRow(t, pct, module, offset));
        }
        rows.Sort((a, b) =>
        {
            int c = b.CpuPercent.CompareTo(a.CpuPercent);
            return c != 0 ? c : b.Thread.Cpu.CompareTo(a.Thread.Cpu);
        });
        return rows;
    }

    /// <summary>The module an address falls in and the offset into it, or (null, 0).</summary>
    public static (string? Module, ulong Offset) ModuleAt(ulong address, IReadOnlyList<ModuleInfo> modules)
    {
        if (address == 0) return (null, 0);
        foreach (var m in modules)
            if (address >= m.Base && address < m.Base + (ulong)Math.Max(0, m.Size))
                return (m.Name, address - m.Base);
        return (null, 0);
    }

    // PSAPI_WORKING_SET_BLOCK: share count bits 5–7, shared bit 8, the page's address in the bits above the page offset.
    private static int ShareCount(ulong e) => (int)((e >> 5) & 0x7);
    private static bool IsShared(ulong e) => ((e >> 8) & 1) != 0;
    private static ulong PageAddress(ulong e) => e & ~0xFFFUL;

    public static WorkingSetComposition Compose(ReadOnlySpan<ulong> workingSet, int pageSize)
    {
        long priv = 0, sole = 0, shared = 0;
        double proportional = 0;
        foreach (var e in workingSet)
        {
            if (!IsShared(e)) { priv += pageSize; proportional += pageSize; continue; }
            int count = Math.Max(1, ShareCount(e));
            if (count <= 1) sole += pageSize; else shared += pageSize;
            proportional += (double)pageSize / count;
        }
        return new WorkingSetComposition(priv, sole, shared, (long)proportional);
    }

    /// <summary>Folds the regions into groups (images by module, mapped views by file, private memory as one) with
    /// each group's committed, reserved and resident bytes, largest resident first.</summary>
    public static IReadOnlyList<RegionGroup> Group(IReadOnlyList<MemoryRegion> regions, ReadOnlySpan<ulong> workingSet, int pageSize)
    {
        var sorted = regions.OrderBy(r => r.Base).ToArray();
        var resident = new long[sorted.Length];
        foreach (var e in workingSet)
        {
            int i = Find(sorted, PageAddress(e));
            if (i >= 0) resident[i] += pageSize;
        }

        var groups = new Dictionary<(RegionKind, string), (long committed, long reserved, long resident, int count)>();
        for (int i = 0; i < sorted.Length; i++)
        {
            var r = sorted[i];
            string name = r.Kind switch
            {
                RegionKind.Private => PrivateName,
                _ when !string.IsNullOrEmpty(r.Name) => r.Name!,
                RegionKind.Mapped => SharedSectionName,
                _ => "(unnamed image)",
            };
            var key = (r.Kind, name);
            var g = groups.GetValueOrDefault(key);
            groups[key] = (g.committed + (r.Committed ? r.Size : 0), g.reserved + (r.Committed ? 0 : r.Size),
                g.resident + resident[i], g.count + 1);
        }
        return groups
            .Select(kv => new RegionGroup(kv.Key.Item1, kv.Key.Item2, kv.Value.committed, kv.Value.reserved, kv.Value.resident, kv.Value.count))
            .OrderByDescending(g => g.Resident).ThenByDescending(g => g.Committed)
            .ToList();
    }

    // The region holding an address (regions are sorted and don't overlap), or -1.
    private static int Find(MemoryRegion[] sorted, ulong address)
    {
        int lo = 0, hi = sorted.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            var r = sorted[mid];
            if (address < r.Base) hi = mid - 1;
            else if (address >= r.Base + (ulong)r.Size) lo = mid + 1;
            else return mid;
        }
        return -1;
    }

    /// <summary>A thread's state as words (KTHREAD_STATE; 5 = waiting, with the reason).</summary>
    public static string StateText(int state, int waitReason) => state switch
    {
        0 => "Initialized",
        1 => "Ready",
        2 => "Running",
        3 => "Standby",
        4 => "Terminated",
        5 => waitReason switch
        {
            5 or 12 => "Suspended",
            6 or 13 => "Waiting (user request)",
            15 => "Waiting (event pair)",
            _ => "Waiting",
        },
        6 => "Transition",
        7 => "Deferred ready",
        _ => "Unknown",
    };
}
