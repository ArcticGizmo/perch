using Perch.Data.Resources;
using Perch.Data.Sensors;
using Perch.Platform;
using Xunit;
using static Perch.Tests.RecordingBuilder;

namespace Perch.Tests;

/// <summary>System monitor SM3 (docs/system-monitor-plan.md): GPU counter instances, how their values add up, where
/// installed RAM goes on a unified-memory machine, and the GPU figures on the live Summary.</summary>
public sealed class GpuMemoryTests
{
    private const string Luid = "luid_0x00000000_0x00023d20";

    [Fact]
    public void Counter_instances_parse()
    {
        Assert.Equal(new GpuCounters.Instance(null, Luid, null), GpuCounters.Parse("luid_0x00000000_0x00023D20_phys_0"));
        Assert.Equal(new GpuCounters.Instance(2088, Luid, null), GpuCounters.Parse("pid_2088_luid_0x00000000_0x00023d20_phys_0"));
        Assert.Equal(new GpuCounters.Instance(4, Luid, "copy"), GpuCounters.Parse("pid_4_luid_0x00000000_0x00023d20_phys_0_eng_6_engtype_copy"));
        Assert.Equal(new GpuCounters.Instance(7, Luid, "videodecode"), GpuCounters.Parse("pid_7_luid_0x00000000_0x00023d20_phys_0_eng_1_engtype_VideoDecode"));
        Assert.Null(GpuCounters.Parse("_Total"));
        Assert.Null(GpuCounters.Parse("pid_x_luid_0x00000000_0x00023d20_phys_0"));
        Assert.Null(GpuCounters.Parse("luid_0x0"));
        Assert.Equal(Luid, GpuCounters.LuidKey(0, 0x23D20));
    }

    [Fact]
    public void A_shadow_listing_of_the_same_gpu_is_dropped()
    {
        // The dev machine with a DisplayLink dock: DXGI lists the N1X twice, only one LUID has counters.
        const string N1X = "10DE:2E03:01091414:A1:34277851136:81156714496";
        const string Shadow = "luid_0x00000000_0x0005ca88";
        var counters = new HashSet<string> { Luid, "luid_0x00000000_0x00028cd4" };
        Assert.Equal([Luid], GpuCounters.RealAdapters([(Luid, N1X), (Shadow, N1X)], counters));
        Assert.Equal([Luid], GpuCounters.RealAdapters([(Shadow, N1X), (Luid, N1X)], counters));   // order doesn't matter

        // Two identical real cards each have counters: both count.
        const string Second = "luid_0x00000000_0x00031111";
        Assert.Equal(2, GpuCounters.RealAdapters([(Luid, N1X), (Second, N1X)], new HashSet<string> { Luid, Second }).Count);

        // A different GPU without counters stays (nothing says it's a shadow); twins with none known count once.
        Assert.Equal(2, GpuCounters.RealAdapters([(Luid, N1X), (Second, "8086:7D55:0:4:0:1")], new HashSet<string> { Luid }).Count);
        Assert.Equal([Luid], GpuCounters.RealAdapters([(Luid, N1X), (Shadow, N1X)], new HashSet<string> { "luid_0x00000000_0x00099999" }));

        // Counters unavailable: keep every adapter, as before.
        Assert.Equal(2, GpuCounters.RealAdapters([(Luid, N1X), (Shadow, N1X)], new HashSet<string>()).Count);
    }

    [Fact]
    public void Utilization_sums_each_engine_type_then_takes_the_busiest()
    {
        var engines = new Dictionary<string, double>
        {
            [$"pid_10_{Luid}_phys_0_eng_0_engtype_3D"] = 30,
            [$"pid_10_{Luid}_phys_0_eng_1_engtype_3D"] = 15,      // same type, another engine: summed → 45
            [$"pid_10_{Luid}_phys_0_eng_6_engtype_copy"] = 5,
            [$"pid_20_{Luid}_phys_0_eng_0_engtype_3D"] = 40,
            [$"pid_20_{Luid}_phys_0_eng_3_engtype_VideoDecode"] = 60,
            [$"pid_30_{Luid}_phys_0_eng_0_engtype_3D"] = double.NaN,
        };
        var (byAdapter, byProcess) = GpuCounters.Utilization(engines);
        Assert.Equal(85, byAdapter[Luid]);           // 3D: 30 + 15 + 40 = 85 beats decode's 60
        Assert.Equal(45, byProcess[10]);
        Assert.Equal(60, byProcess[20]);
        Assert.False(byProcess.ContainsKey(30));

        var capped = GpuCounters.Utilization(new Dictionary<string, double>
        {
            [$"pid_1_{Luid}_phys_0_eng_0_engtype_3D"] = 70,
            [$"pid_2_{Luid}_phys_0_eng_0_engtype_3D"] = 70,
        });
        Assert.Equal(100, capped.byAdapter[Luid]);
    }

    [Fact]
    public void Process_use_joins_committed_memory_over_adapters_with_utilization()
    {
        var committed = new Dictionary<string, double>
        {
            [$"pid_2088_{Luid}_phys_0"] = 1_000,
            [$"pid_2088_luid_0x00000000_0x00027bf9_phys_0"] = 500,   // a second adapter
            [$"pid_99_{Luid}_phys_0"] = 0,
        };
        var p = GpuCounters.Processes(committed, new Dictionary<int, double> { [2088] = 12, [5] = 3 });
        Assert.Equal(new GpuProcessUsage(1_500, 12), p[2088]);
        Assert.Equal(new GpuProcessUsage(0, 3), p[5]);
        Assert.False(p.ContainsKey(99));
    }

    private static GpuMemoryAdapter Adapter(long dedicated, long dedicatedUsed, long sharedUsed = 0) =>
        new(Luid, "GPU", dedicated, dedicatedUsed, 16 * GB, sharedUsed);

    [Fact]
    public void Unified_machine_splits_hidden_ram_into_gpu_carve_out_and_firmware()
    {
        // The dev machine: 128 GB installed, 94.48 GB visible, 31.94 GB carved out for the GPU, 3.56 GB of it used.
        long installed = 128 * GB, visible = (long)(94.48 * GB), carve = (long)(31.94 * GB), used = (long)(3.56 * GB);
        var l = MemoryLayout.Build(installed, visible, [Adapter(carve, used, (long)(0.58 * GB))]);
        Assert.True(l.UnifiedGpu);
        Assert.Equal(carve, l.GpuReservedBytes);
        Assert.Equal(used, l.GpuReservedUsedBytes);
        Assert.Equal(installed - visible - carve, l.FirmwareReservedBytes);
        Assert.InRange(l.FirmwareReservedBytes / (double)GB, 1.5, 1.7);
        Assert.Equal((long)(0.58 * GB), l.GpuSharedUsedBytes);
        Assert.Equal(0, l.DiscreteVramBytes);
    }

    [Fact]
    public void A_discrete_card_is_not_a_carve_out()
    {
        // 32 GB installed, 31.8 visible (firmware), an 8 GB card: its VRAM is its own.
        var l = MemoryLayout.Build(32 * GB, 32 * GB - 200 * MB, [Adapter(8 * GB, 2 * GB)]);
        Assert.False(l.UnifiedGpu);
        Assert.Equal(200 * MB, l.FirmwareReservedBytes);
        Assert.Equal(8 * GB, l.DiscreteVramBytes);
        Assert.Equal(2 * GB, l.DiscreteVramUsedBytes);
        Assert.Equal(0, l.GpuReservedBytes);
    }

    [Fact]
    public void Unknown_installed_ram_reserves_nothing()
    {
        var l = MemoryLayout.Build(0, 16 * GB, [Adapter(0, 0, GB)]);
        Assert.False(l.UnifiedGpu);
        Assert.Equal(0, l.FirmwareReservedBytes);
        Assert.Equal(GB, l.GpuSharedUsedBytes);
    }

    [Fact]
    public void Summary_bar_covers_installed_ram_and_names_the_gpu_and_its_users()
    {
        var b = new RecordingBuilder(totalRam: 32 * GB);
        int chrome = b.Proc(10, 1, "chrome.exe");
        int gpuProc = b.Proc(11, 10, "chrome.exe");
        b.Tick(10, 20 * GB, (chrome, 2, 4 * GB), (gpuProc, 3, GB));
        var sensors = new SensorSnapshot(DateTime.UtcNow, [], [], 48 * GB)
        {
            Adapters = [Adapter(15 * GB, 4 * GB, 2 * GB)],
            GpuProcesses = new Dictionary<int, GpuProcessUsage> { [11] = new(1_400 * MB, 18) },
        };

        var s = LiveSummary.Build(b.Analyse(), sensors)!;
        Assert.Equal(48 * GB, s.Memory.Sum(m => m.Bytes));
        Assert.Equal(2 * GB, s.Memory.Single(m => m.Kind == MemorySegmentKind.GpuShared).Bytes);
        // 20 used − 5 Chrome − 2 GPU shared = 13 overhead.
        Assert.Equal(13 * GB, s.Memory.Single(m => m.Kind == MemorySegmentKind.Overhead).Bytes);
        Assert.Equal(4 * GB, s.Memory.Single(m => m.Kind == MemorySegmentKind.GpuInUse).Bytes);
        Assert.Equal(11 * GB, s.Memory.Single(m => m.Kind == MemorySegmentKind.GpuReserved).Bytes);
        Assert.Equal(GB, s.Memory.Single(m => m.Kind == MemorySegmentKind.FirmwareReserved).Bytes);

        var row = Assert.Single(s.Groups);
        Assert.Equal(1_400 * MB, row.GpuMemory);
        Assert.Equal(18, row.GpuPercent);
        Assert.Equal(1_400 * MB, s.GpuByPid[11].CommittedBytes);
    }

    [Fact]
    public void Without_sensors_the_bar_is_the_ram_windows_sees()
    {
        var b = new RecordingBuilder(totalRam: 16 * GB);
        int p = b.Proc(10, 1, "chrome.exe");
        b.Tick(10, 8 * GB, (p, 1, GB));
        var s = LiveSummary.Build(b.Analyse())!;
        Assert.Null(s.Layout);
        Assert.Equal(16 * GB, s.Memory.Sum(m => m.Bytes));
        Assert.DoesNotContain(s.Memory, m => m.Kind >= MemorySegmentKind.GpuShared && m.Kind != MemorySegmentKind.Overhead && m.Kind != MemorySegmentKind.Free);
    }
}
