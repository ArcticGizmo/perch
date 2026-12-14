using System.Globalization;
using System.Text;
using System.Text.Json;
using Perch.Platform;

namespace Perch.Data.Resources;

/// <summary>The parts of the VM's <c>/proc/meminfo</c> the breakdown uses, in bytes.</summary>
public readonly record struct LinuxMemInfo(long Total, long Free, long Buffers, long Cached, long Anon, long Slab,
    long KernelStack, long PageTables)
{
    /// <summary>Memory Linux has handed out: everything but its free list.</summary>
    public long Used => Math.Max(0, Total - Free);
    /// <summary>The page cache and buffers (shared memory counts in Cached).</summary>
    public long Cache => Buffers + Cached;
}

/// <summary>One running container. <see cref="Memory"/> is its processes' anonymous memory (what the breakdown adds
/// up); <see cref="Cache"/> is the file cache charged to it, which <c>docker stats</c> partly counts too.
/// <see cref="CpuNs"/> is its cumulative CPU time, 0 when its stats didn't come back.</summary>
public sealed record DockerContainer(string Id, string Name, string Image, string? Project, long Memory, long Cache, ulong CpuNs)
{
    /// <summary>Share of the whole machine's CPU since the previous read, or null on the first.</summary>
    public double? Cpu { get; init; }
}

/// <summary>The VM and Docker, parsed from one <see cref="LinuxVmRaw"/>.</summary>
public sealed record LinuxVmSnapshot(
    DateTime AtUtc,
    IReadOnlyList<string> RunningDistros,
    string? Distro,
    LinuxMemInfo? Mem,
    bool DockerRunning,
    bool DockerInWsl,
    IReadOnlyList<DockerContainer> Containers,
    string? AutoMemoryReclaim)
{
    public bool IsEmpty => Mem is null && !DockerRunning;

    public static LinuxVmSnapshot Parse(LinuxVmRaw raw) => new(
        raw.AtUtc, raw.RunningDistros, raw.Distro, LinuxVm.ParseMemInfo(raw.MemInfo),
        raw.DockerInfo is not null || raw.DockerContainers is not null,
        LinuxVm.DockerKernelIsWsl(raw.DockerInfo),
        LinuxVm.ParseContainers(raw.DockerContainers, raw.DockerStats),
        LinuxVm.AutoMemoryReclaim(raw.WslConfig));

    /// <summary>Each container's CPU since <paramref name="previous"/>, as a share of the whole machine (the unit every
    /// other CPU figure on the Summary uses).</summary>
    public LinuxVmSnapshot WithCpuFrom(LinuxVmSnapshot? previous, int logicalCpus)
    {
        if (previous is null || logicalCpus <= 0) return this;
        double seconds = (AtUtc - previous.AtUtc).TotalSeconds;
        if (seconds <= 0) return this;
        var before = previous.Containers.ToDictionary(c => c.Id, c => c.CpuNs);
        return this with
        {
            // 0 = no counter (its stats didn't come back), so no delta either side of one.
            Containers = Containers.Select(c => before.TryGetValue(c.Id, out var ns) && ns > 0 && c.CpuNs >= ns
                ? c with { Cpu = (c.CpuNs - ns) / 1e9 / (seconds * logicalCpus) * 100 }
                : c).ToList(),
        };
    }
}

public enum VmBandKind { Containers, Processes, FileCache, Kernel, Freed }

/// <summary>One slice of the VM process's memory.</summary>
public sealed record VmBand(VmBandKind Kind, string Label, string Short, long Bytes);

/// <summary>
/// What the VM process's memory is made of (docs/system-monitor-plan.md SM6): Docker's containers, the other Linux
/// processes, Linux's file cache, its kernel, and memory Linux has freed that WSL hasn't handed back to Windows yet.
/// Pure: built from a <see cref="LinuxVmSnapshot"/> and the VM process's private working set.
/// </summary>
public sealed record VmBreakdown(
    string VmProcess,
    long VmBytes,
    LinuxVmSnapshot Snapshot,
    IReadOnlyList<VmBand> Bands,
    string? Advice)
{
    /// <summary>File cache plus freed memory worth a word of advice: at least this much, and this share of the VM.</summary>
    public const long AdviceBytes = 1L << 30;
    public const double AdviceShare = 0.3;

    /// <summary>The containers, busiest memory first.</summary>
    public IReadOnlyList<DockerContainer> Containers => Snapshot.Containers;

    /// <summary>The bar's total: the VM process, or what Linux says it uses when that's more (the two are read a moment
    /// apart, and pages Windows trimmed from the VM's working set still count inside it).</summary>
    public long Total => Math.Max(VmBytes, Bands.Sum(b => b.Bytes));

    public static VmBreakdown Build(LinuxVmSnapshot snapshot, string vmProcess, long vmBytes)
    {
        var bands = new List<VmBand>();
        if (snapshot.Mem is { } m)
        {
            long used = m.Used;
            long anon = Math.Min(m.Anon, used);
            long containers = snapshot.DockerInWsl ? Math.Min(anon, snapshot.Containers.Sum(c => c.Memory)) : 0;
            long cache = Math.Clamp(m.Cache, 0, used - anon);
            long kernel = used - anon - cache;
            long freed = Math.Max(0, vmBytes - used);
            void Add(VmBandKind kind, string label, string shortLabel, long bytes)
            {
                if (bytes > 0) bands.Add(new VmBand(kind, label, shortLabel, bytes));
            }
            Add(VmBandKind.Containers, "Docker containers", "containers", containers);
            Add(VmBandKind.Processes, containers > 0 ? "Other Linux processes" : "Linux processes",
                containers > 0 ? "other Linux processes" : "Linux processes", anon - containers);
            Add(VmBandKind.FileCache, "Linux file cache", "file cache", cache);
            Add(VmBandKind.Kernel, "Linux kernel & drivers", "kernel", kernel);
            Add(VmBandKind.Freed, "Freed by Linux, not yet returned", "freed but not yet returned", freed);
        }
        return new VmBreakdown(vmProcess, vmBytes, snapshot,
            bands, Advise(bands, Math.Max(vmBytes, bands.Sum(b => b.Bytes)), snapshot.AutoMemoryReclaim));
    }

    // The fix for most of "WSL is using 4 GB" is WSL handing back what Linux isn't using, not stopping containers.
    internal static string? Advise(IReadOnlyList<VmBand> bands, long total, string? setting)
    {
        long reclaimable = bands.Where(b => b.Kind is VmBandKind.FileCache or VmBandKind.Freed).Sum(b => b.Bytes);
        if (total <= 0 || reclaimable < AdviceBytes || reclaimable < total * AdviceShare) return null;
        string amount = ResourceFormat.Bytes(reclaimable);
        const string shutdown = " Running wsl --shutdown frees it now, but stops every distro and Docker.";
        if (setting == "disabled")
            return $"{amount} of this is file cache or memory Linux has freed, and autoMemoryReclaim is disabled in your "
                   + ".wslconfig, so WSL keeps it. Set autoMemoryReclaim=gradual under [experimental] to hand it back." + shutdown;
        string mode = setting == "gradual" ? "gradual" : "dropCache, the default";
        return $"{amount} of this is file cache or memory Linux has freed. WSL hands it back to Windows once the VM's CPU "
               + $"goes idle (autoMemoryReclaim: {mode}), so a VM that's never idle keeps it." + shutdown;
    }

    /// <summary>" Inside it: containers 610 MB, file cache 1.7 GB, freed but not yet returned 1.2 GB." for the
    /// verdict, naming the slices of at least 5%; empty without a breakdown.</summary>
    public string Sentence()
    {
        long total = Total;
        var parts = Bands.Where(b => total > 0 && b.Bytes >= total * 0.05)
            .Select(b => $"{b.Short} {ResourceFormat.Bytes(b.Bytes)}").ToList();
        return parts.Count == 0 ? "" : " Inside it: " + string.Join(", ", parts) + ".";
    }

    /// <summary>" Busiest container: safety-db at 12%." when one is using at least 1% of the machine.</summary>
    public string BusiestContainer() =>
        Containers.Where(c => c.Cpu >= 1).MaxBy(c => c.Cpu) is { } c
            ? $" Busiest container: {c.Name} at {ResourceFormat.Percent(c.Cpu!.Value)}."
            : "";
}

/// <summary>Parsing for <see cref="LinuxVmRaw"/>: <c>/proc/meminfo</c>, Docker Engine JSON, the engine's HTTP replies
/// and <c>.wslconfig</c>. Defensive throughout: anything unreadable is left out, never thrown.</summary>
public static class LinuxVm
{
    /// <summary>The process Windows shows for a Hyper-V VM: <c>vmmemWSL</c> for WSL's on current Windows, plain
    /// <c>vmmem</c> for other VMs (and for WSL on older builds).</summary>
    public static bool IsVmProcess(string name) => Stem(name) is var s
        && (s.Equals("vmmem", StringComparison.OrdinalIgnoreCase) || s.Equals("vmmemWSL", StringComparison.OrdinalIgnoreCase));

    public static bool IsWslVmProcess(string name) => Stem(name).Equals("vmmemWSL", StringComparison.OrdinalIgnoreCase);

    private static string Stem(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    /// <summary>The WSL VM among <paramref name="procs"/>: <c>vmmemWSL</c>, else a plain <c>vmmem</c> when WSL lists a
    /// running distro (older Windows names WSL's VM that too). Null when neither.</summary>
    public static ResourceProc? FindWslVm(IEnumerable<ResourceProc> procs, LinuxVmSnapshot? snapshot)
    {
        var vms = procs.Where(p => IsVmProcess(p.Name)).ToList();
        return vms.FirstOrDefault(p => IsWslVmProcess(p.Name))
               ?? (snapshot is { RunningDistros.Count: > 0 } && vms.Count == 1 ? vms[0] : null);
    }

    /// <summary>A WSL distro name safe to put in a <c>\\wsl.localhost\</c> path (no separators or dots-only names).</summary>
    public static bool IsSafeDistroName(string name) =>
        name.Length is > 0 and <= 64 && name.Trim('.').Length > 0
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    internal static LinuxMemInfo? ParseMemInfo(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var kb = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n'))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var rest = line[(colon + 1)..].Trim();
            int space = rest.IndexOf(' ');
            if (long.TryParse(space < 0 ? rest : rest[..space], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
                kb[line[..colon].Trim()] = v;
        }
        if (!kb.TryGetValue("MemTotal", out var total) || !kb.TryGetValue("MemFree", out var free)) return null;
        long B(string key) => kb.TryGetValue(key, out var v) ? v * 1024 : 0;
        return new LinuxMemInfo(total * 1024, free * 1024, B("Buffers"), B("Cached"), B("AnonPages"), B("Slab"),
            B("KernelStack"), B("PageTables"));
    }

    /// <summary>The <c>[experimental] autoMemoryReclaim</c> value, lower-cased, or null when unset.</summary>
    internal static string? AutoMemoryReclaim(string? wslConfig)
    {
        if (string.IsNullOrEmpty(wslConfig)) return null;
        string? section = null, value = null;
        foreach (var raw in wslConfig.Split('\n'))
        {
            var line = raw.Trim();
            int hash = line.IndexOfAny(['#', ';']);
            if (hash >= 0) line = line[..hash].Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('[') && line.EndsWith(']')) { section = line[1..^1].Trim(); continue; }
            int eq = line.IndexOf('=');
            if (eq <= 0 || !string.Equals(section, "experimental", StringComparison.OrdinalIgnoreCase)) continue;
            if (line[..eq].Trim().Equals("autoMemoryReclaim", StringComparison.OrdinalIgnoreCase))
                value = line[(eq + 1)..].Trim().Trim('"').ToLowerInvariant();
        }
        return string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>Docker Desktop's engine runs in the WSL VM when its kernel is WSL's (else it has its own Hyper-V VM).</summary>
    internal static bool DockerKernelIsWsl(string? infoJson)
    {
        try
        {
            if (string.IsNullOrEmpty(infoJson)) return false;
            using var doc = JsonDocument.Parse(infoJson);
            return doc.RootElement.TryGetProperty("KernelVersion", out var k) && k.ValueKind == JsonValueKind.String
                   && k.GetString()!.Contains("microsoft-standard-WSL", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException) { return false; }
    }

    /// <summary>The running containers from <c>/containers/json</c>, joined by id with their stats, heaviest first. A
    /// container whose stats didn't come back is still listed, with no memory.</summary>
    internal static IReadOnlyList<DockerContainer> ParseContainers(string? listJson, IReadOnlyList<string> statsJson)
    {
        if (string.IsNullOrEmpty(listJson)) return [];
        var stats = new Dictionary<string, (long mem, long cache, ulong cpu)>(StringComparer.Ordinal);
        foreach (var s in statsJson)
            if (ParseStats(s) is { } st) stats[st.id] = (st.mem, st.cache, st.cpu);

        var list = new List<DockerContainer>();
        try
        {
            using var doc = JsonDocument.Parse(listJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
            foreach (var c in doc.RootElement.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object || Str(c, "Id") is not { Length: > 0 } id) continue;
                if (Str(c, "State") is { } state && state != "running") continue;
                string name = c.TryGetProperty("Names", out var names) && names.ValueKind == JsonValueKind.Array
                              && names.GetArrayLength() > 0 && names[0].ValueKind == JsonValueKind.String
                    ? names[0].GetString()!.TrimStart('/')
                    : id[..Math.Min(12, id.Length)];
                string? project = c.TryGetProperty("Labels", out var labels) && labels.ValueKind == JsonValueKind.Object
                    ? Str(labels, "com.docker.compose.project") : null;
                stats.TryGetValue(id, out var st);
                list.Add(new DockerContainer(id, name, Str(c, "Image") ?? "", project, st.mem, st.cache, st.cpu));
            }
        }
        catch (JsonException) { }
        return list.OrderByDescending(c => c.Memory).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // cgroup v2 reports anon/file; v1 rss/cache. Without either, docker stats' own figure (usage less inactive file).
    private static (string id, long mem, long cache, ulong cpu)? ParseStats(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (Str(root, "id") is not { Length: > 0 } id) return null;
            long mem = 0, cache = 0;
            ulong cpu = 0;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (root.TryGetProperty("memory_stats", out var ms) && ms.ValueKind == JsonValueKind.Object)
            {
                long usage = Num(ms, "usage") ?? 0;
                if (ms.TryGetProperty("stats", out var st) && st.ValueKind == JsonValueKind.Object)
                {
                    mem = Num(st, "anon") ?? Num(st, "rss") ?? Math.Max(0, usage - (Num(st, "inactive_file") ?? Num(st, "total_inactive_file") ?? 0));
                    cache = Num(st, "file") ?? Num(st, "cache") ?? 0;
                }
                else mem = usage;
            }
            if (root.TryGetProperty("cpu_stats", out var cs) && cs.ValueKind == JsonValueKind.Object
                && cs.TryGetProperty("cpu_usage", out var cu) && cu.ValueKind == JsonValueKind.Object
                && cu.TryGetProperty("total_usage", out var tu) && tu.ValueKind == JsonValueKind.Number && tu.TryGetUInt64(out var t))
                cpu = t;
            return (id, mem, cache, cpu);
        }
        catch (JsonException) { return null; }
    }

    // TryGetProperty throws on anything but an object, so both check first.
    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Num(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
        && v.TryGetInt64(out var n) ? n : null;

    /// <summary>The body of an HTTP/1.x reply, or null unless the status is 200. Decodes a chunked body.</summary>
    public static string? HttpBody(ReadOnlySpan<byte> response)
    {
        int split = response.IndexOf("\r\n\r\n"u8);
        if (split < 0) return null;
        var head = Encoding.ASCII.GetString(response[..split]);
        var lines = head.Split("\r\n");
        var status = lines[0].Split(' ');
        if (status.Length < 2 || !status[0].StartsWith("HTTP/1.", StringComparison.Ordinal) || status[1] != "200") return null;
        bool chunked = lines.Skip(1).Any(l => l.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase)
                                              && l.Contains("chunked", StringComparison.OrdinalIgnoreCase));
        var body = response[(split + 4)..];
        if (!chunked) return Encoding.UTF8.GetString(body);

        var output = new List<byte>(body.Length);
        while (true)
        {
            int eol = body.IndexOf("\r\n"u8);
            if (eol < 0) return null;
            var sizeText = Encoding.ASCII.GetString(body[..eol]);
            int ext = sizeText.IndexOf(';');
            if (ext >= 0) sizeText = sizeText[..ext];
            if (!int.TryParse(sizeText.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var size) || size < 0)
                return null;
            body = body[(eol + 2)..];
            if (size == 0) break;
            if (body.Length < size) return null;
            output.AddRange(body[..size]);
            body = body[size..];
            if (body.StartsWith("\r\n"u8)) body = body[2..];
        }
        return Encoding.UTF8.GetString(output.ToArray());
    }
}
