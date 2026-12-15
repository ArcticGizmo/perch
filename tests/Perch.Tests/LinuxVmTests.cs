using System.Text;
using Perch.Data.Resources;
using Perch.Platform;
using Xunit;
using static Perch.Tests.RecordingBuilder;

namespace Perch.Tests;

/// <summary>System monitor SM6 (docs/system-monitor-plan.md): reading the WSL VM and Docker, and splitting the VM
/// process's memory into containers, other Linux processes, file cache, kernel and memory freed but not returned.</summary>
public sealed class LinuxVmTests
{
    private const long KB = 1024;

    // Captured from the dev machine's docker-desktop distro (trimmed to the fields that matter, plus a few that don't).
    private const string MemInfo = """
        MemTotal:       48448752 kB
        MemFree:        45408648 kB
        MemAvailable:   46582960 kB
        Buffers:          237812 kB
        Cached:          1435764 kB
        SwapCached:            0 kB
        AnonPages:        507620 kB
        Shmem:            125448 kB
        Slab:             169680 kB
        KernelStack:       13680 kB
        PageTables:        35620 kB
        HugePages_Total:       0
        """;

    private const string DockerInfo = """{"ServerVersion":"29.10.1","KernelVersion":"6.6.87.2-microsoft-standard-WSL2","MemTotal":49611522048}""";

    private const string Containers = """
        [
          {"Id":"aaa111","Names":["/safety-db"],"Image":"postgres:18","State":"running",
           "Labels":{"com.docker.compose.project":"safety-api","com.docker.compose.service":"db"}},
          {"Id":"bbb222","Names":["/safety-redis"],"Image":"valkey/valkey:latest","State":"running","Labels":{}},
          {"Id":"ccc333","Names":["/legacy"],"Image":"mysql:5","State":"running","Labels":null},
          {"Id":"ddd444","Names":["/stopped"],"Image":"x","State":"exited"}
        ]
        """;

    // cgroup v2 (anon/file), cgroup v1 (rss/cache), and one container whose stats never came back.
    private static readonly string[] Stats =
    [
        """{"id":"aaa111","memory_stats":{"usage":39571456,"stats":{"anon":209715200,"file":27561984,"inactive_file":9338880}},"cpu_stats":{"cpu_usage":{"total_usage":4000000000}}}""",
        """{"id":"bbb222","memory_stats":{"usage":20000000,"stats":{"rss":104857600,"cache":1000000}},"cpu_stats":{"cpu_usage":{"total_usage":1000000000}}}""",
        "not json",
    ];

    private static LinuxVmRaw Raw(string? wslConfig = null, string? info = DockerInfo, DateTime? at = null) =>
        new(at ?? T0, ["docker-desktop"], "docker-desktop", MemInfo, info, Containers, Stats, wslConfig);

    // ── Parsing ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Meminfo_is_read_in_bytes()
    {
        var m = LinuxVm.ParseMemInfo(MemInfo)!.Value;
        Assert.Equal(48448752 * KB, m.Total);
        Assert.Equal((48448752 - 45408648) * KB, m.Used);
        Assert.Equal((237812 + 1435764) * KB, m.Cache);
        Assert.Equal(507620 * KB, m.Anon);
        Assert.Equal(169680 * KB, m.Slab);
        Assert.Null(LinuxVm.ParseMemInfo("Buffers: 1 kB"));
        Assert.Null(LinuxVm.ParseMemInfo(null));
    }

    [Fact]
    public void Containers_join_their_stats_and_skip_the_stopped()
    {
        var s = LinuxVmSnapshot.Parse(Raw());
        Assert.True(s.DockerRunning);
        Assert.True(s.DockerInWsl);
        Assert.Equal(["safety-db", "safety-redis", "legacy"], s.Containers.Select(c => c.Name));
        var db = s.Containers[0];
        Assert.Equal(200 * MB, db.Memory);   // cgroup v2 anon
        Assert.Equal(27561984, db.Cache);
        Assert.Equal("safety-api", db.Project);
        Assert.Equal("postgres:18", db.Image);
        Assert.Equal(4_000_000_000UL, db.CpuNs);
        Assert.Equal(100 * MB, s.Containers[1].Memory);   // cgroup v1 rss
        Assert.Equal(0, s.Containers[2].Memory);          // no stats: listed, no memory
    }

    [Fact]
    public void Docker_in_its_own_vm_is_told_apart()
    {
        Assert.False(LinuxVmSnapshot.Parse(Raw(info: """{"KernelVersion":"5.15.49-linuxkit"}""")).DockerInWsl);
        Assert.False(LinuxVmSnapshot.Parse(Raw(info: "{")).DockerInWsl);
    }

    [Fact]
    public void Garbage_never_throws()
    {
        var s = LinuxVmSnapshot.Parse(new LinuxVmRaw(T0, [], null, "\0\0", "[", "{\"Id\":1}", ["{", "[]", "null"], "[[["));
        Assert.Null(s.Mem);
        Assert.Empty(s.Containers);
        Assert.True(LinuxVmSnapshot.Parse(LinuxVmRaw.Empty).IsEmpty);
    }

    [Theory]
    [InlineData("[experimental]\nautoMemoryReclaim=gradual\n", "gradual")]
    [InlineData("[wsl2]\nmemory=8GB\n\n[Experimental]\r\n  AutoMemoryReclaim = \"Disabled\"  # off\r\n", "disabled")]
    [InlineData("[wsl2]\nautoMemoryReclaim=gradual\n", null)]                 // wrong section: not read
    [InlineData("[experimental]\n# autoMemoryReclaim=disabled\n", null)]       // commented out
    [InlineData("", null)]
    public void AutoMemoryReclaim_is_read_from_the_experimental_section(string config, string? expected) =>
        Assert.Equal(expected, LinuxVm.AutoMemoryReclaim(config));

    [Fact]
    public void Http_bodies_are_read_plain_and_chunked()
    {
        static byte[] B(string s) => Encoding.UTF8.GetBytes(s);
        Assert.Equal("[]", LinuxVm.HttpBody(B("HTTP/1.0 200 OK\r\nContent-Type: application/json\r\n\r\n[]")));
        Assert.Equal("{\"a\":\"é\"}", LinuxVm.HttpBody(B("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n5\r\n{\"a\":\r\n5;x=y\r\n\"é\"}\r\n0\r\n\r\n")));
        Assert.Null(LinuxVm.HttpBody(B("HTTP/1.0 404 Not Found\r\n\r\n{\"message\":\"no\"}")));
        Assert.Null(LinuxVm.HttpBody(B("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\nzz\r\n")));
        Assert.Null(LinuxVm.HttpBody(B("garbage")));
    }

    [Theory]
    [InlineData("docker-desktop", true)]
    [InlineData("Ubuntu-24.04", true)]
    [InlineData("", false)]
    [InlineData("..", false)]
    [InlineData(@"a\..\b", false)]
    [InlineData("a/b", false)]
    [InlineData("a b", false)]
    public void Only_plain_distro_names_reach_a_share_path(string name, bool safe) =>
        Assert.Equal(safe, LinuxVm.IsSafeDistroName(name));

    // ── Breakdown ───────────────────────────────────────────────────────────────

    [Fact]
    public void The_vm_splits_into_containers_processes_cache_kernel_and_freed()
    {
        long vmBytes = 4200 * MB;
        var b = VmBreakdown.Build(LinuxVmSnapshot.Parse(Raw()), "vmmemWSL", vmBytes);
        long Band(VmBandKind k) => b.Bands.FirstOrDefault(x => x.Kind == k)?.Bytes ?? 0;

        Assert.Equal(300 * MB, Band(VmBandKind.Containers));
        Assert.Equal(507620 * KB - 300 * MB, Band(VmBandKind.Processes));
        Assert.Equal((237812 + 1435764) * KB, Band(VmBandKind.FileCache));
        Assert.Equal((48448752 - 45408648 - 507620 - 237812 - 1435764) * KB, Band(VmBandKind.Kernel));
        Assert.Equal(vmBytes - (48448752 - 45408648) * KB, Band(VmBandKind.Freed));
        Assert.Equal(vmBytes, b.Bands.Sum(x => x.Bytes));   // the bands are the VM process, exactly
        Assert.Equal("Other Linux processes", b.Bands.Single(x => x.Kind == VmBandKind.Processes).Label);

        Assert.Equal(" Inside it: containers 300 MB, file cache 1.6 GB, kernel 839 MB, freed but not yet returned 1.2 GB.", b.Sentence());
    }

    [Fact]
    public void Containers_in_their_own_vm_are_not_counted_inside_wsl()
    {
        var b = VmBreakdown.Build(LinuxVmSnapshot.Parse(Raw(info: """{"KernelVersion":"5.15.49-linuxkit"}""")), "vmmemWSL", 4200 * MB);
        Assert.DoesNotContain(b.Bands, x => x.Kind == VmBandKind.Containers);
        Assert.Equal("Linux processes", b.Bands.Single(x => x.Kind == VmBandKind.Processes).Label);
    }

    [Fact]
    public void A_vm_smaller_than_linux_says_it_uses_has_nothing_freed()
    {
        var b = VmBreakdown.Build(LinuxVmSnapshot.Parse(Raw()), "vmmemWSL", 2 * GB);
        Assert.DoesNotContain(b.Bands, x => x.Kind == VmBandKind.Freed);
        Assert.Equal((48448752 - 45408648) * KB, b.Total);
    }

    [Fact]
    public void Without_meminfo_there_are_containers_but_no_bands()
    {
        var raw = Raw() with { MemInfo = null, Distro = null };
        var b = VmBreakdown.Build(LinuxVmSnapshot.Parse(raw), "vmmemWSL", 4 * GB);
        Assert.Empty(b.Bands);
        Assert.Equal(3, b.Containers.Count);
        Assert.Equal("", b.Sentence());
        Assert.Null(b.Advice);
    }

    [Fact]
    public void Advice_follows_the_wslconfig()
    {
        var byDefault = VmBreakdown.Build(LinuxVmSnapshot.Parse(Raw()), "vmmemWSL", 4200 * MB).Advice!;
        Assert.Contains("2.8 GB of this is file cache or memory Linux has freed", byDefault);
        Assert.Contains("autoMemoryReclaim: dropCache, the default", byDefault);
        Assert.Contains("wsl --shutdown", byDefault);

        var gradual = VmBreakdown.Build(LinuxVmSnapshot.Parse(Raw("[experimental]\nautoMemoryReclaim=gradual")), "vmmemWSL", 4200 * MB).Advice!;
        Assert.Contains("autoMemoryReclaim: gradual", gradual);

        var disabled = VmBreakdown.Build(LinuxVmSnapshot.Parse(Raw("[experimental]\nautoMemoryReclaim=disabled")), "vmmemWSL", 4200 * MB).Advice!;
        Assert.Contains("disabled in your .wslconfig", disabled);
        Assert.Contains("autoMemoryReclaim=gradual under [experimental]", disabled);
    }

    [Fact]
    public void No_advice_when_little_is_reclaimable()
    {
        var bands = new List<VmBand>
        {
            new(VmBandKind.Processes, "Linux processes", "Linux processes", 6 * GB),
            new(VmBandKind.FileCache, "Linux file cache", "file cache", 1200 * MB),
        };
        Assert.Null(VmBreakdown.Advise(bands, 7200 * MB, null));   // over 1 GB, but under 30% of the VM
        Assert.Null(VmBreakdown.Advise([bands[1] with { Bytes = 800 * MB }], 900 * MB, null));   // most of it, but under 1 GB
    }

    [Fact]
    public void Container_cpu_is_a_share_of_the_whole_machine_since_the_last_read()
    {
        var first = LinuxVmSnapshot.Parse(Raw(at: T0));
        Assert.All(first.Containers, c => Assert.Null(c.Cpu));

        // 30 s later the db has used 6 more CPU-seconds: 6 / (30 × 4 cores) = 5% of the machine.
        var stats = Stats.ToArray();
        stats[0] = stats[0].Replace("4000000000", "10000000000");
        var second = LinuxVmSnapshot.Parse(Raw(at: T0.AddSeconds(30)) with { DockerStats = stats }).WithCpuFrom(first, 4);
        Assert.Equal(5, second.Containers.Single(c => c.Name == "safety-db").Cpu!.Value, 3);
        Assert.Equal(0, second.Containers.Single(c => c.Name == "safety-redis").Cpu!.Value, 3);
        Assert.Null(second.Containers.Single(c => c.Name == "legacy").Cpu);   // no stats either time: no delta

        var b = VmBreakdown.Build(second, "vmmemWSL", 4200 * MB);
        Assert.Equal(" Busiest container: safety-db at 5%.", b.BusiestContainer());
    }

    // ── On the Summary ──────────────────────────────────────────────────────────

    [Fact]
    public void The_docker_group_carries_the_breakdown_and_the_verdict_says_whats_inside()
    {
        var rb = new RecordingBuilder(totalRam: 16 * GB);
        int vm = rb.Proc(10, 1, "vmmemWSL");
        int backend = rb.Proc(11, 1, "com.docker.backend.exe");
        int chrome = rb.Proc(20, 1, "chrome.exe");
        rb.Repeat(3, _ => rb.Tick(20, 15 * GB, (vm, 2, 4200 * MB), (backend, 1, 200 * MB), (chrome, 5, 2 * GB)));

        var s = LiveSummary.Build(rb.Analyse(), vm: LinuxVmSnapshot.Parse(Raw()))!;
        var docker = s.Groups.Single(g => g.Group.Label == ProcessFamilies.DockerWsl);
        Assert.NotNull(docker.Vm);
        Assert.Equal(4200 * MB, docker.Vm!.VmBytes);
        Assert.Null(s.Groups.Single(g => g.Group.Label == "Chrome").Vm);
        Assert.Contains("Inside it: containers 300 MB", s.Verdict.Detail);

        // A quiet machine whose largest user is the VM says what's inside it too.
        var quiet = new RecordingBuilder(totalRam: 16 * GB);
        int qvm = quiet.Proc(10, 1, "vmmemWSL");
        int qchrome = quiet.Proc(20, 1, "chrome.exe");
        quiet.Repeat(3, _ => quiet.Tick(10, 8 * GB, (qvm, 1, 4200 * MB), (qchrome, 2, 2 * GB)));
        var qv = LiveSummary.Build(quiet.Analyse(), vm: LinuxVmSnapshot.Parse(Raw()))!.Verdict;
        Assert.Equal(VerdictResource.None, qv.Resource);
        Assert.Contains("Largest: Docker / WSL at 4.1 GB. Inside it: containers 300 MB", qv.Detail);

        // Without a reading the row and the verdict are as before.
        var plain = LiveSummary.Build(rb.Analyse())!;
        Assert.Null(plain.Groups.Single(g => g.Group.Label == ProcessFamilies.DockerWsl).Vm);
        Assert.DoesNotContain("Inside it", plain.Verdict.Detail);
    }

    [Fact]
    public void A_plain_vmmem_is_wsls_only_when_wsl_has_a_running_distro()
    {
        var procs = new[] { new ResourceProc(1, 10, 4, "vmmem", null, null) };
        var running = LinuxVmSnapshot.Parse(Raw());
        Assert.Same(procs[0], LinuxVm.FindWslVm(procs, running));
        Assert.Null(LinuxVm.FindWslVm(procs, running with { RunningDistros = [] }));

        // vmmemWSL wins over another VM's vmmem.
        var both = new[] { procs[0], new ResourceProc(2, 11, 4, "vmmemWSL", null, null) };
        Assert.Equal("vmmemWSL", LinuxVm.FindWslVm(both, running)!.Name);
        Assert.Null(LinuxVm.FindWslVm([procs[0], procs[0] with { Id = 3, Pid = 12 }], running));   // two VMs: ambiguous
    }
}
