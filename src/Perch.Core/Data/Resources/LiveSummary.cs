using Perch.Data.Sensors;
using Perch.Platform;

namespace Perch.Data.Resources;

/// <summary>Which resource the verdict is about.</summary>
public enum VerdictResource { None, Cpu, Memory }

/// <summary>The Summary page's one-line answer to "what is using my machine?", and the group it names (null when
/// nothing is working hard).</summary>
public sealed record LiveVerdict(string Headline, string Detail, VerdictResource Resource, string? GroupKey);

/// <summary>What a slice of the memory bar is.</summary>
public enum MemorySegmentKind
{
    Group, OtherApps, Kernel,
    /// <summary>System RAM the GPU borrowed: in use, but owned by no process.</summary>
    GpuShared,
    Overhead, Free,
    /// <summary>Beyond what Windows sees: the GPU's carve-out of installed RAM, in use and free.</summary>
    GpuInUse, GpuReserved,
    /// <summary>Installed RAM neither Windows nor the GPU has: firmware and hardware reserved.</summary>
    FirmwareReserved,
}

/// <summary>One slice of the whole-memory bar.</summary>
public sealed record MemorySegment(string Key, string Label, long Bytes, MemorySegmentKind Kind);

/// <summary>One application, session or Perch, live: its CPU and memory now, the last few minutes of each, and its
/// processes (a tree, largest first).</summary>
public sealed record LiveGroupRow(
    ResourceGroup Group,
    double Cpu,
    long Memory,
    IReadOnlyList<double> CpuSeries,
    IReadOnlyList<long> MemorySeries,
    IReadOnlyList<BreakdownProc> Procs)
{
    /// <summary>GPU memory its processes allocated, and its busiest process's GPU use (0 without GPU detail).</summary>
    public long GpuMemory { get; init; }
    public double GpuPercent { get; init; }

    /// <summary>What the WSL VM in this group is made of (SM6), when the group holds it and the VM could be read.</summary>
    public VmBreakdown? Vm { get; init; }

    /// <summary>Set when a search matched only some of the group's processes: <see cref="Procs"/> is then just those,
    /// and this is how many the group has in all.</summary>
    public int? FilteredFrom { get; init; }
}

/// <summary>
/// The Resource monitor's live Summary (docs/system-monitor-plan.md SM2), built from an analysis of the rolling
/// in-memory window the live sampler keeps. Pure: everything comes from the analysis, so it is tested over synthetic
/// recordings like the findings are.
/// </summary>
public sealed record LiveSummary(
    DateTime AtUtc,
    double Cpu,
    long RamUsed,
    long RamTotal,
    long CommitUsed,
    long CommitLimit,
    int ProcessCount,
    IReadOnlyList<double> CpuSeries,
    IReadOnlyList<long> RamSeries,
    LiveVerdict Verdict,
    IReadOnlyList<MemorySegment> Memory,
    IReadOnlyList<LiveGroupRow> Groups)
{
    /// <summary>Installed RAM and the GPU's share of it, when the sensors could read them (null otherwise).</summary>
    public MemoryLayout? Layout { get; init; }

    /// <summary>The applications past <see cref="MaxRows"/> that aren't Claude sessions, in the same order: behind the
    /// list's "+N more".</summary>
    public IReadOnlyList<LiveGroupRow> MoreGroups { get; init; } = [];

    /// <summary>GPU use by process id at the newest sensor read (empty without GPU detail).</summary>
    public IReadOnlyDictionary<int, GpuProcessUsage> GpuByPid { get; init; } = new Dictionary<int, GpuProcessUsage>();

    /// <summary>The verdict averages this many recent ticks, so a one-tick blip doesn't swap the culprit.</summary>
    public const int VerdictTicks = 3;
    public const double BusyCpuPercent = 50;
    public const double BusyMemoryFraction = 0.80;
    /// <summary>Named groups on the memory bar before the rest fold into "Other apps".</summary>
    public const int MemoryBarGroups = 6;
    public const int MaxRows = 12;

    /// <param name="sensors">The newest sensor read, for installed RAM, the GPU's memory and GPU use per process;
    /// null leaves the bar at the RAM Windows sees and the rows without GPU figures.</param>
    /// <param name="vm">The newest look inside the WSL VM and Docker; null leaves the VM process unexplained.</param>
    public static LiveSummary? Build(ResourceAnalysis analysis, SensorSnapshot? sensors = null, LinuxVmSnapshot? vm = null)
    {
        var recording = analysis.Recording;
        var ticks = recording.Ticks;
        if (ticks.Count == 0) return null;
        var last = ticks[^1];
        long total = recording.TotalRam;

        // Per group: a series over every tick in the window.
        var series = new Dictionary<string, (ResourceGroup g, double[] cpu, long[] mem)>();
        for (int i = 0; i < ticks.Count; i++)
        {
            foreach (var s in ticks[i].Procs)
            {
                var g = analysis.GroupOf(s.Id);
                if (!series.TryGetValue(g.Key, out var e))
                    series[g.Key] = e = (g, new double[ticks.Count], new long[ticks.Count]);
                e.cpu[i] += s.Cpu;
                e.mem[i] += s.Memory;
            }
        }

        // The groups alive in the newest tick, with their processes.
        var breakdown = analysis.BreakdownAt(ticks.Count - 1, byMemory: false)
            .Where(b => b.Group.Kind is ResourceGroupKind.Session or ResourceGroupKind.Perch or ResourceGroupKind.App)
            .ToList();
        int k = Math.Min(VerdictTicks, ticks.Count);
        double AvgCpu(string key) => series.TryGetValue(key, out var e) ? e.cpu.TakeLast(k).Average() : 0;

        // The busiest MaxRows by share of CPU or memory, plus every Claude session however idle (an idle session is a
        // few hundred MB at 0% and would otherwise never make the cut: sessions are what Perch is about); the rest
        // wait behind "+N more".
        var ranked = breakdown
            .Select(b => (b, avgCpu: AvgCpu(b.Group.Key)))
            .OrderByDescending(x => Math.Max(x.avgCpu / 100.0, total > 0 ? (double)x.b.Memory / total : 0))
            .ThenBy(x => x.b.Group.Label, StringComparer.OrdinalIgnoreCase)
            .Select((x, rank) => (x.b, rank))
            .ToList();
        bool Shown((BreakdownGroup b, int rank) x) => x.rank < MaxRows || x.b.Group.Kind == ResourceGroupKind.Session;
        LiveGroupRow ToRow(BreakdownGroup b)
        {
            var e = series[b.Group.Key];
            long gpuMem = 0;
            double gpuPct = 0;
            if (sensors is not null)
                foreach (var p in b.Procs)
                    if (sensors.GpuProcesses.TryGetValue(p.Proc.Pid, out var gpu))
                    {
                        gpuMem += gpu.CommittedBytes;
                        gpuPct = Math.Min(100, gpuPct + gpu.UtilizationPercent);
                    }
            return new LiveGroupRow(b.Group, b.Cpu, b.Memory, e.cpu, e.mem, b.Procs)
            {
                GpuMemory = gpuMem, GpuPercent = gpuPct, Vm = VmOf(b, vm),
            };
        }
        var rows = ranked.Where(Shown).Select(x => ToRow(x.b)).ToList();
        var moreRows = ranked.Where(x => !Shown(x)).Select(x => ToRow(x.b)).ToList();

        double cpuNow = ticks.TakeLast(k).Average(t => t.Cpu);
        var verdict = BuildVerdict(breakdown, AvgCpu, cpuNow, last.RamUsed, total);
        // "Docker / WSL is using the most memory" (or is the largest on a quiet machine): say what's inside the VM,
        // since containers are rarely most of it. Busy CPU names the busiest container instead.
        string? subject = verdict.GroupKey
                          ?? (verdict.Resource == VerdictResource.None ? breakdown.MaxBy(b => b.Memory)?.Group.Key : null);
        if (subject is not null && rows.FirstOrDefault(r => r.Group.Key == subject)?.Vm is { } inside)
        {
            string more = verdict.Resource == VerdictResource.Cpu ? inside.BusiestContainer() : inside.Sentence();
            if (more.Length > 0) verdict = verdict with { Detail = verdict.Detail + more };
        }
        int processes = last.Procs.Count + last.Rest.Count;

        var layout = sensors is { InstalledRamBytes: > 0 } || sensors?.Adapters.Count > 0
            ? MemoryLayout.Build(sensors!.InstalledRamBytes, total, sensors.Adapters)
            : null;
        return new LiveSummary(last.AtUtc, last.Cpu, last.RamUsed, total, last.CommitUsed, last.CommitLimit, processes,
            ticks.Select(t => t.Cpu).ToList(), ticks.Select(t => t.RamUsed).ToList(),
            verdict, MemoryBar(breakdown, last, total, layout), rows)
        {
            Layout = layout,
            MoreGroups = moreRows,
            GpuByPid = sensors?.GpuProcesses ?? new Dictionary<int, GpuProcessUsage>(),
        };
    }

    // The breakdown of the group's WSL VM process, sized by the VM's private working set (what its row counts).
    private static VmBreakdown? VmOf(BreakdownGroup group, LinuxVmSnapshot? vm)
    {
        if (vm is null || vm.IsEmpty) return null;
        var proc = LinuxVm.FindWslVm(group.Procs.Select(p => p.Proc), vm);
        if (proc is null) return null;
        var sample = group.Procs.First(p => ReferenceEquals(p.Proc, proc)).Sample;
        return VmBreakdown.Build(vm, proc.Name, sample.Memory);
    }

    // ── Search ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// The groups a search in "What's using it now" keeps, in their order. A group whose name matches keeps all its
    /// processes; one that matches only through some of its processes (name, what it runs, command line, service,
    /// process id) keeps just those, flattened, with <see cref="LiveGroupRow.FilteredFrom"/> set. Case-insensitive
    /// substring. A blank query keeps everything as it is.
    /// </summary>
    public static IReadOnlyList<LiveGroupRow> Filter(IEnumerable<LiveGroupRow> groups, string? query)
    {
        var list = groups as IReadOnlyList<LiveGroupRow> ?? groups.ToList();
        var q = query?.Trim();
        if (string.IsNullOrEmpty(q)) return list;
        bool Has(string? text) => text is not null && text.Contains(q, StringComparison.OrdinalIgnoreCase);
        var result = new List<LiveGroupRow>();
        foreach (var g in list)
        {
            if (Has(g.Group.Label))
            {
                result.Add(g);
                continue;
            }
            var procs = g.Procs.Where(p => Has(p.Proc.Name) || Has(ResourceAnalysis.ToolLabel(p.Proc)) || Has(p.Proc.CommandLine)
                                           || Has(p.Proc.ServiceLabel) || Has(p.Proc.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                .Select(p => p with { Depth = 0 })
                .ToList();
            if (procs.Count > 0) result.Add(g with { Procs = procs, FilteredFrom = g.Procs.Count });
        }
        return result;
    }

    // ── Verdict ─────────────────────────────────────────────────────────────────

    internal static LiveVerdict BuildVerdict(IReadOnlyList<BreakdownGroup> groups, Func<string, double> avgCpu,
        double cpu, long ramUsed, long ramTotal)
    {
        double ramFraction = ramTotal > 0 ? (double)ramUsed / ramTotal : 0;
        bool cpuBusy = cpu >= BusyCpuPercent;
        bool memBusy = ramFraction >= BusyMemoryFraction;
        var biggestMem = groups.OrderByDescending(g => g.Memory).FirstOrDefault();

        if (!cpuBusy && !memBusy)
        {
            string largest = biggestMem is null ? ""
                : $" Largest: {biggestMem.Group.Label} at {ResourceFormat.Bytes(biggestMem.Memory)}.";
            return new LiveVerdict("Nothing is working hard",
                $"CPU {ResourceFormat.Percent(cpu)}, {ResourceFormat.Percent(ramFraction * 100)} of memory in use.{largest}",
                VerdictResource.None, null);
        }

        // Whichever resource is under more pressure; a tie goes to CPU.
        bool aboutCpu = cpuBusy && (!memBusy || cpu / 100.0 >= ramFraction);
        if (aboutCpu)
        {
            var top = groups.Select(g => (g, c: avgCpu(g.Group.Key))).OrderByDescending(x => x.c).FirstOrDefault();
            if (top.g is null || top.c < 1)
                return new LiveVerdict($"CPU at {ResourceFormat.Percent(cpu)}",
                    "No single application stands out: the load is spread thin or in processes too short-lived to catch.",
                    VerdictResource.Cpu, null);
            string name = Name(top.g.Group);
            string headline = top.c >= cpu / 2 ? $"{name} is using most of your CPU" : $"{name} is the busiest";
            string detail = $"{ResourceFormat.Percent(top.c)} of the machine across {Count(top.g.Procs.Count)}, CPU {ResourceFormat.Percent(cpu)} overall."
                            + TopProcess(top.g, byMemory: false);
            return new LiveVerdict(headline, detail, VerdictResource.Cpu, top.g.Group.Key);
        }

        if (biggestMem is null)
            return new LiveVerdict($"{ResourceFormat.Percent(ramFraction * 100)} of memory in use",
                "No single application stands out.", VerdictResource.Memory, null);
        string mname = Name(biggestMem.Group);
        string mheadline = biggestMem.Memory >= ramUsed / 2 ? $"{mname} is using most of your memory" : $"{mname} is using the most memory";
        string mdetail = $"{ResourceFormat.Bytes(biggestMem.Memory)} across {Count(biggestMem.Procs.Count)}, "
                         + $"{ResourceFormat.Percent(ramFraction * 100)} of memory in use." + TopProcess(biggestMem, byMemory: true);
        return new LiveVerdict(mheadline, mdetail, VerdictResource.Memory, biggestMem.Group.Key);
    }

    /// <summary>The group as the subject of a sentence: "Claude session “perch”", "Perch itself", "Chrome".</summary>
    public static string Name(ResourceGroup g) => g.Kind switch
    {
        ResourceGroupKind.Session => $"Claude session “{g.Label.Replace("Session · ", "")}”",
        ResourceGroupKind.Perch => "Perch itself",
        _ => g.Label,
    };

    private static string Count(int processes) => processes == 1 ? "1 process" : $"{processes} processes";

    // " Mostly node (jira/server.js) at 1.2 GB." when one process carries more than half of the group.
    private static string TopProcess(BreakdownGroup g, bool byMemory)
    {
        if (g.Procs.Count < 2) return "";
        var top = byMemory ? g.Procs.MaxBy(p => p.Sample.Memory) : g.Procs.MaxBy(p => p.Sample.Cpu);
        double share = byMemory
            ? (g.Memory > 0 ? (double)top.Sample.Memory / g.Memory : 0)
            : (g.Cpu > 0 ? top.Sample.Cpu / g.Cpu : 0);
        if (share < 0.5) return "";
        string what = ResourceAnalysis.ToolLabel(top.Proc);
        string amount = byMemory ? ResourceFormat.Bytes(top.Sample.Memory) : ResourceFormat.Percent(top.Sample.Cpu);
        return $" Mostly {what} at {amount}.";
    }

    // ── Memory bar ──────────────────────────────────────────────────────────────

    internal static IReadOnlyList<MemorySegment> MemoryBar(IReadOnlyList<BreakdownGroup> groups, ResourceTick tick, long total,
        MemoryLayout? layout = null)
    {
        var segments = new List<MemorySegment>();
        var byMemory = groups.OrderByDescending(g => g.Memory).ToList();
        long accounted = 0;
        foreach (var g in byMemory.Take(MemoryBarGroups))
        {
            if (g.Memory <= 0) continue;
            segments.Add(new MemorySegment(g.Group.Key, g.Group.Label, g.Memory, MemorySegmentKind.Group));
            accounted += g.Memory;
        }
        long others = byMemory.Skip(MemoryBarGroups).Sum(g => g.Memory) + tick.Rest.Memory;
        if (others > 0)
        {
            segments.Add(new MemorySegment("others", "Other apps", others, MemorySegmentKind.OtherApps));
            accounted += others;
        }
        if (tick.Kernel is { } km)
        {
            long kernel = km.PagedPoolResident + km.NonPagedPool + km.DriverResident + km.SystemCacheResident + km.ModifiedList;
            if (kernel > 0)
            {
                segments.Add(new MemorySegment("kernel", "Windows kernel & file cache", kernel, MemorySegmentKind.Kernel));
                accounted += kernel;
            }
        }
        long overhead = Math.Max(0, tick.RamUsed - accounted);
        // The GPU's borrowed system RAM is in use but in no process's working set: name it, out of the overhead.
        long gpuShared = Math.Min(overhead, layout?.GpuSharedUsedBytes ?? 0);
        if (gpuShared > 0)
        {
            segments.Add(new MemorySegment("gpu-shared", "GPU (shared system memory)", gpuShared, MemorySegmentKind.GpuShared));
            overhead -= gpuShared;
        }
        if (overhead > 0)
            segments.Add(new MemorySegment("overhead", "Shared and system overhead (estimated)", overhead, MemorySegmentKind.Overhead));
        if (total > tick.RamUsed)
            segments.Add(new MemorySegment("free", "Available", total - tick.RamUsed, MemorySegmentKind.Free));

        // Beyond what Windows sees: the GPU's carve-out on a unified-memory machine, then firmware.
        if (layout is { UnifiedGpu: true })
        {
            if (layout.GpuReservedUsedBytes > 0)
                segments.Add(new MemorySegment("gpu-used", "GPU memory in use", layout.GpuReservedUsedBytes, MemorySegmentKind.GpuInUse));
            if (layout.GpuReservedBytes > layout.GpuReservedUsedBytes)
                segments.Add(new MemorySegment("gpu-free", "Reserved for the GPU, free", layout.GpuReservedBytes - layout.GpuReservedUsedBytes,
                    MemorySegmentKind.GpuReserved));
        }
        if (layout is { FirmwareReservedBytes: > 0 })
            segments.Add(new MemorySegment("firmware", "Firmware & hardware reserved", layout.FirmwareReservedBytes, MemorySegmentKind.FirmwareReserved));
        return segments;
    }
}
