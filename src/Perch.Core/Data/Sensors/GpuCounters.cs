using System.Globalization;
using Perch.Platform;

namespace Perch.Data.Sensors;

/// <summary>
/// The Windows GPU performance counters' instance names, and how their values add up. Pure, so the parsing and the
/// aggregation rules are tested without a GPU:
/// <list type="bullet">
/// <item><c>GPU Adapter Memory</c>: <c>luid_0x00000000_0x00023D20_phys_0</c></item>
/// <item><c>GPU Process Memory</c>: <c>pid_2088_luid_0x00000000_0x00023d20_phys_0</c></item>
/// <item><c>GPU Engine</c>: <c>pid_4_luid_0x00000000_0x00023d20_phys_0_eng_6_engtype_copy</c></item>
/// </list>
/// </summary>
public static class GpuCounters
{
    public readonly record struct Instance(int? Pid, string Luid, string? EngineType);

    /// <summary>The adapter LUID as the counters spell it, from DXGI's two halves (lower case, so it compares equal
    /// to a parsed instance).</summary>
    public static string LuidKey(int high, uint low) =>
        $"luid_0x{(uint)high:x8}_0x{low:x8}";

    /// <summary>Parses an instance name; null when it isn't one of the GPU counter shapes.</summary>
    public static Instance? Parse(string? instance)
    {
        if (string.IsNullOrEmpty(instance)) return null;
        var s = instance.ToLowerInvariant();
        int? pid = null;
        if (s.StartsWith("pid_", StringComparison.Ordinal))
        {
            int end = s.IndexOf('_', 4);
            if (end < 0 || !int.TryParse(s.AsSpan(4, end - 4), NumberStyles.None, CultureInfo.InvariantCulture, out var p)) return null;
            pid = p;
            s = s[(end + 1)..];
        }
        if (!s.StartsWith("luid_0x", StringComparison.Ordinal)) return null;
        // luid_0xHHHHHHHH_0xLLLLLLLL
        const int luidLength = 26;
        if (s.Length < luidLength) return null;
        string luid = s[..luidLength];
        string? engType = null;
        int at = s.IndexOf("_engtype_", StringComparison.Ordinal);
        if (at >= 0) engType = s[(at + "_engtype_".Length)..];
        return new Instance(pid, luid, engType);
    }

    /// <summary>
    /// Folds the engine utilisations into per-adapter and per-process figures the way Task Manager does: each
    /// engine type's instances are summed (one type may run on several engines), then the busiest type is the
    /// figure. Per process the same rule runs on that process's engines alone. Every result is capped at 100%.
    /// </summary>
    public static (Dictionary<string, double> byAdapter, Dictionary<int, double> byProcess) Utilization(
        IEnumerable<KeyValuePair<string, double>> engines)
    {
        var adapterTypes = new Dictionary<(string luid, string type), double>();
        var processTypes = new Dictionary<(int pid, string type), double>();
        foreach (var (name, value) in engines)
        {
            if (Parse(name) is not { EngineType: { } type } i || !double.IsFinite(value) || value <= 0) continue;
            adapterTypes[(i.Luid, type)] = adapterTypes.GetValueOrDefault((i.Luid, type)) + value;
            if (i.Pid is { } pid) processTypes[(pid, type)] = processTypes.GetValueOrDefault((pid, type)) + value;
        }
        var byAdapter = new Dictionary<string, double>();
        foreach (var ((luid, _), v) in adapterTypes) byAdapter[luid] = Math.Min(100, Math.Max(byAdapter.GetValueOrDefault(luid), v));
        var byProcess = new Dictionary<int, double>();
        foreach (var ((pid, _), v) in processTypes) byProcess[pid] = Math.Min(100, Math.Max(byProcess.GetValueOrDefault(pid), v));
        return (byAdapter, byProcess);
    }

    /// <summary>Joins each process's committed GPU memory (summed over adapters) with its utilisation.</summary>
    public static Dictionary<int, GpuProcessUsage> Processes(
        IEnumerable<KeyValuePair<string, double>> committed, IReadOnlyDictionary<int, double> utilization)
    {
        var bytes = new Dictionary<int, long>();
        foreach (var (name, value) in committed)
            if (Parse(name) is { Pid: { } pid } && double.IsFinite(value) && value > 0)
                bytes[pid] = bytes.GetValueOrDefault(pid) + (long)value;
        var result = new Dictionary<int, GpuProcessUsage>();
        foreach (var pid in bytes.Keys.Union(utilization.Keys))
            result[pid] = new GpuProcessUsage(bytes.GetValueOrDefault(pid), utilization.GetValueOrDefault(pid));
        return result;
    }

    /// <summary>
    /// The adapters worth counting: DXGI can list one GPU twice, the second a shadow with its own LUID (seen on the dev
    /// machine with a DisplayLink dock attached: the same vendor, device, subsystem, revision and sizes, and no
    /// <c>GPU Adapter Memory</c> instance). Adding both would double the GPU's memory. So when adapters share an
    /// identity, keep the ones the kernel's counters know; two identical real cards each have their own instances and
    /// both stay. With no counter instances at all (counters unavailable), every adapter is kept.
    /// </summary>
    /// <param name="adapters">LUID and hardware identity (vendor, device, subsystem, revision, sizes) per adapter.</param>
    /// <param name="counterLuids">Every LUID with a <c>GPU Adapter Memory</c> instance, whatever its value.</param>
    public static IReadOnlySet<string> RealAdapters(IReadOnlyList<(string Luid, string Identity)> adapters,
        IReadOnlySet<string> counterLuids)
    {
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var twins in adapters.GroupBy(a => a.Identity))
        {
            var known = twins.Where(a => counterLuids.Contains(a.Luid)).ToList();
            if (twins.Count() == 1 || counterLuids.Count == 0) keep.UnionWith(twins.Select(a => a.Luid));
            else if (known.Count > 0) keep.UnionWith(known.Select(a => a.Luid));
            else keep.Add(twins.First().Luid);   // none known: count the GPU once
        }
        return keep;
    }
}
