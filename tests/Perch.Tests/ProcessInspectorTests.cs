using Perch.Data.Resources;
using Perch.Platform;
using Xunit;

namespace Perch.Tests;

/// <summary>System monitor SM5 (docs/system-monitor-plan.md): the process inspector's arithmetic and which processes
/// it refuses to open.</summary>
public sealed class ProcessInspectorTests
{
    private const int Page = 4096;
    private static readonly ModuleInfo Exe = new("app.exe", @"C:\app\app.exe", 0x1_4000_0000, 0x10000);
    private static readonly ModuleInfo Ntdll = new("ntdll.dll", @"C:\Windows\System32\ntdll.dll", 0x7FF8_0000_0000, 0x200000);

    private static ThreadSample T(int tid, double cpuSeconds, ulong start = 0) =>
        new(tid, TimeSpan.FromSeconds(cpuSeconds), 8, 5, 6, start);

    [Fact]
    public void Thread_cpu_is_the_delta_over_wall_time_and_cores_busiest_first()
    {
        var before = new[] { T(1, 10), T(2, 5) };
        var after = new[] { T(1, 11), T(2, 7, Exe.Base + 0x1234), T(3, 0.5) };   // thread 3 is new
        var rows = ProcessMemoryMath.Threads(after, before, wallSeconds: 2, cores: 4, [Exe, Ntdll]);
        Assert.Equal([2, 1, 3], rows.Select(r => r.Thread.Tid));
        Assert.Equal(25, rows[0].CpuPercent, 3);      // 2 s of CPU over 2 s × 4 cores
        Assert.Equal(12.5, rows[1].CpuPercent, 3);
        Assert.Equal(6.25, rows[2].CpuPercent, 3);    // a new thread counts all its CPU
        Assert.Equal("app.exe", rows[0].StartModule);
        Assert.Equal(0x1234UL, rows[0].StartOffset);
        Assert.Null(rows[1].StartModule);
    }

    [Fact]
    public void First_read_has_no_cpu_yet()
    {
        var rows = ProcessMemoryMath.Threads([T(1, 10)], null, 0, 4, []);
        Assert.Equal(0, Assert.Single(rows).CpuPercent);
    }

    [Fact]
    public void Module_lookup()
    {
        Assert.Equal(("ntdll.dll", 0x10UL), ProcessMemoryMath.ModuleAt(Ntdll.Base + 0x10, [Exe, Ntdll]));
        Assert.Equal((null, 0UL), ProcessMemoryMath.ModuleAt(0x5000, [Exe, Ntdll]));
        Assert.Equal((null, 0UL), ProcessMemoryMath.ModuleAt(0, [Exe]));
    }

    // PSAPI_WORKING_SET_BLOCK: page address in the high bits, share count bits 5–7, shared bit 8.
    private static ulong Ws(ulong address, bool shared = false, int shareCount = 0) =>
        (address & ~0xFFFUL) | (shared ? 1UL << 8 : 0) | ((ulong)shareCount << 5);

    [Fact]
    public void Working_set_composition_and_proportional_share()
    {
        ulong[] ws =
        [
            Ws(0x1000), Ws(0x2000),                         // private
            Ws(0x3000, shared: true, shareCount: 1),        // shareable, only here
            Ws(0x4000, shared: true, shareCount: 4),        // shared by four
            Ws(0x5000, shared: true, shareCount: 2),
        ];
        var c = ProcessMemoryMath.Compose(ws, Page);
        Assert.Equal(2 * Page, c.Private);
        Assert.Equal(Page, c.ShareableSole);
        Assert.Equal(2 * Page, c.Shared);
        Assert.Equal(5 * Page, c.Total);
        Assert.Equal(2 * Page + Page + Page / 4 + Page / 2, c.Proportional);
    }

    [Fact]
    public void Regions_group_by_owner_with_resident_pages()
    {
        MemoryRegion[] regions =
        [
            new(0x10000, 0x4000, true, RegionKind.Private, null),
            new(0x20000, 0x8000, false, RegionKind.Private, null),          // reserved only
            new(0x1_4000_0000, 0x2000, true, RegionKind.Image, "app.exe"),
            new(0x1_4000_2000, 0x2000, true, RegionKind.Image, "app.exe"),   // a second section of the same image
            new(0x30000, 0x1000, true, RegionKind.Mapped, @"C:\data\cache.db"),
            new(0x40000, 0x1000, true, RegionKind.Mapped, null),            // a pagefile-backed section
        ];
        ulong[] ws = [Ws(0x10000), Ws(0x11000), Ws(0x1_4000_0000, true, 3), Ws(0x1_4000_3000, true, 3), Ws(0x99000)];
        var groups = ProcessMemoryMath.Group(regions, ws, Page);

        var priv = groups.Single(g => g.Kind == RegionKind.Private);
        Assert.Equal(ProcessMemoryMath.PrivateName, priv.Name);
        Assert.Equal(0x4000, priv.Committed);
        Assert.Equal(0x8000, priv.Reserved);
        Assert.Equal(2 * Page, priv.Resident);
        Assert.Equal(2, priv.Regions);

        var image = groups.Single(g => g.Kind == RegionKind.Image);
        Assert.Equal("app.exe", image.Name);
        Assert.Equal(0x4000, image.Committed);
        Assert.Equal(2 * Page, image.Resident);

        var mapped = groups.Single(g => g.Kind == RegionKind.Mapped && g.Name == @"C:\data\cache.db");
        Assert.Equal(0, mapped.Resident);
        Assert.Contains(groups, g => g.Name == ProcessMemoryMath.SharedSectionName);
        // The page at 0x99000 is in no region, so it's counted nowhere.
        Assert.Equal(4 * Page, groups.Sum(g => g.Resident));
    }

    [Theory]
    [InlineData(5, 6, "Waiting (user request)")]
    [InlineData(5, 5, "Suspended")]
    [InlineData(2, 0, "Running")]
    [InlineData(1, 0, "Ready")]
    public void Thread_states(int state, int wait, string text) =>
        Assert.Equal(text, ProcessMemoryMath.StateText(state, wait));

    [Theory]
    [InlineData(0, "System Idle Process", true)]
    [InlineData(4, "System", true)]
    [InlineData(700, "lsass.exe", true)]
    [InlineData(701, "LSASS", true)]
    [InlineData(702, "MsMpEng.exe", true)]
    [InlineData(703, "CSFalconService.exe", true)]
    [InlineData(704, "chrome.exe", false)]
    [InlineData(705, "node", false)]
    public void Refuses_the_kernel_credential_stores_and_security_agents(int pid, string name, bool refused) =>
        Assert.Equal(refused, ProcessInspection.Refuses(pid, name) is not null);
}
