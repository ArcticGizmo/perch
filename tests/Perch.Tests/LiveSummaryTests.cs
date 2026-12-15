using Perch.Data.Resources;
using Perch.Platform;
using Xunit;
using static Perch.Tests.RecordingBuilder;

namespace Perch.Tests;

/// <summary>System monitor SM2 (docs/system-monitor-plan.md): the live Summary's verdict, memory bar and rows, the
/// recorder's file-less keep-everything mode, and the rolling window's trimming.</summary>
public sealed class LiveSummaryTests
{
    // ── Verdict ─────────────────────────────────────────────────────────────────

    [Fact]
    public void A_quiet_machine_says_so_and_names_the_largest()
    {
        var b = new RecordingBuilder(totalRam: 16 * GB);
        int chrome = b.Proc(10, 1, "chrome.exe");
        int code = b.Proc(20, 1, "Code.exe");
        b.Repeat(3, _ => b.Tick(12, 6 * GB, (chrome, 3, 2 * GB), (code, 1, GB)));

        var s = LiveSummary.Build(b.Analyse())!;
        Assert.Equal(VerdictResource.None, s.Verdict.Resource);
        Assert.Equal("Nothing is working hard", s.Verdict.Headline);
        Assert.Contains("Largest: Chrome at 2.0 GB", s.Verdict.Detail);
        Assert.Null(s.Verdict.GroupKey);
    }

    [Fact]
    public void Busy_cpu_names_the_group_and_its_main_process()
    {
        var b = new RecordingBuilder();
        int claude = b.Proc(500, 1, "claude.exe");
        int build = b.Proc(501, 500, "dotnet.exe", "dotnet build perch.slnx");
        int helper = b.Proc(502, 500, "conhost.exe");
        int chrome = b.Proc(10, 1, "chrome.exe");
        b.Session(500, "perch");
        b.Repeat(3, _ => b.Tick(80, 6 * GB, (claude, 2, GB), (build, 55, GB), (helper, 1, MB), (chrome, 10, 2 * GB)));

        var v = LiveSummary.Build(b.Analyse())!.Verdict;
        Assert.Equal(VerdictResource.Cpu, v.Resource);
        Assert.Equal("Claude session “perch” is using most of your CPU", v.Headline);
        Assert.Equal("session:500", v.GroupKey);
        Assert.Contains("58% of the machine across 3 processes", v.Detail);
        Assert.Contains("Mostly dotnet", v.Detail);
    }

    [Fact]
    public void Busy_cpu_without_a_majority_says_busiest()
    {
        var b = new RecordingBuilder();
        int a = b.Proc(10, 1, "chrome.exe");
        int c = b.Proc(20, 1, "Code.exe");
        b.Repeat(3, _ => b.Tick(70, 4 * GB, (a, 25, GB), (c, 20, GB)));

        var v = LiveSummary.Build(b.Analyse())!.Verdict;
        Assert.Equal("Chrome is the busiest", v.Headline);
    }

    [Fact]
    public void Search_keeps_matching_groups_whole_and_narrows_the_rest_to_matching_processes()
    {
        var b = new RecordingBuilder();
        int chrome = b.Proc(10, 1, "chrome.exe");
        int code = b.Proc(20, 1, "Code.exe");
        int claude = b.Proc(500, 1, "claude.exe");
        int vitest = b.Proc(501, 500, "node.exe", "node vitest/suppress-warnings.cjs");
        int other = b.Proc(502, 500, "conhost.exe");
        b.Session(500, "perch");
        b.Repeat(3, _ => b.Tick(10, 4 * GB, (chrome, 1, GB), (code, 1, GB), (claude, 1, MB), (vitest, 5, MB), (other, 0, MB)));
        var all = LiveSummary.Build(b.Analyse())!;
        var groups = all.Groups.Concat(all.MoreGroups).ToList();

        Assert.Same(groups, LiveSummary.Filter(groups, "  "));                     // blank: everything, as is

        var byName = LiveSummary.Filter(groups, "CHROME");                          // a group's name: the whole group
        Assert.Equal("Chrome", Assert.Single(byName).Group.Label);
        Assert.Null(byName[0].FilteredFrom);

        var byCommand = Assert.Single(LiveSummary.Filter(groups, "vitest"));        // a command line: just that process
        Assert.Equal("Session · perch", byCommand.Group.Label);
        Assert.Equal(3, byCommand.FilteredFrom);
        var proc = Assert.Single(byCommand.Procs);
        Assert.Equal(501, proc.Proc.Pid);
        Assert.Equal(0, proc.Depth);                                                // flattened

        Assert.Equal(502, Assert.Single(Assert.Single(LiveSummary.Filter(groups, "502")).Procs).Proc.Pid);   // a pid
        Assert.Empty(LiveSummary.Filter(groups, "nothing-like-this"));
    }

    [Fact]
    public void Idle_sessions_always_get_a_row_and_the_rest_wait_behind_more()
    {
        var b = new RecordingBuilder(totalRam: 64 * GB);
        // Fourteen busier applications (distinct names, so distinct groups) and one idle Claude session.
        var apps = Enumerable.Range(0, 14).Select(i => b.Proc(100 + i, 1, $"app{i}.exe")).ToArray();
        int claude = b.Proc(500, 1, "claude.exe");
        b.Session(500, "perch");
        b.Repeat(3, _ => b.Tick(20, 30 * GB,
            [.. apps.Select((id, i) => (id, 1.0 + i, (long)(1 + i) * GB)), (claude, 0.0, 250 * MB)]));

        var s = LiveSummary.Build(b.Analyse())!;
        Assert.Equal(LiveSummary.MaxRows + 1, s.Groups.Count);                 // the top 12, then the session
        Assert.Equal("Session · perch", s.Groups[^1].Group.Label);
        Assert.Equal(2, s.MoreGroups.Count);                                    // the two smallest apps
        Assert.DoesNotContain(s.MoreGroups, g => g.Group.Kind == ResourceGroupKind.Session);
        Assert.Equal(["app1", "app0"], s.MoreGroups.Select(g => g.Group.Label.ToLowerInvariant()));
    }

    [Fact]
    public void Memory_pressure_names_the_largest_memory_user()
    {
        var b = new RecordingBuilder(totalRam: 16 * GB);
        int vm = b.Proc(10, 1, "vmmemWSL");
        int chrome = b.Proc(20, 1, "chrome.exe");
        b.Repeat(3, _ => b.Tick(30, 15 * GB, (vm, 2, 9 * GB), (chrome, 20, 2 * GB)));

        var v = LiveSummary.Build(b.Analyse())!.Verdict;
        Assert.Equal(VerdictResource.Memory, v.Resource);
        Assert.Equal("Docker / WSL is using most of your memory", v.Headline);
        Assert.Contains("9.0 GB across 1 process, 94% of memory in use", v.Detail);
    }

    [Fact]
    public void When_both_are_busy_the_tighter_resource_wins_and_a_tie_goes_to_cpu()
    {
        var b = new RecordingBuilder(totalRam: 10 * GB);
        int vm = b.Proc(10, 1, "vmmemWSL");
        int chrome = b.Proc(20, 1, "chrome.exe");
        b.Repeat(3, _ => b.Tick(90, 9 * GB, (vm, 1, 6 * GB), (chrome, 80, GB)));
        Assert.Equal(VerdictResource.Cpu, LiveSummary.Build(b.Analyse())!.Verdict.Resource);

        var m = new RecordingBuilder(totalRam: 10 * GB);
        vm = m.Proc(10, 1, "vmmemWSL");
        chrome = m.Proc(20, 1, "chrome.exe");
        m.Repeat(3, _ => m.Tick(60, 95 * GB / 10, (vm, 1, 6 * GB), (chrome, 50, GB)));
        Assert.Equal(VerdictResource.Memory, LiveSummary.Build(m.Analyse())!.Verdict.Resource);
    }

    [Fact]
    public void A_one_tick_blip_does_not_swap_the_culprit()
    {
        var b = new RecordingBuilder();
        int a = b.Proc(10, 1, "chrome.exe");
        int c = b.Proc(20, 1, "Code.exe");
        b.Repeat(2, _ => b.Tick(80, 4 * GB, (a, 60, GB), (c, 5, GB)));
        b.Tick(80, 4 * GB, (a, 20, GB), (c, 45, GB));   // Code spikes for one tick
        Assert.Equal("app:Chrome", LiveSummary.Build(b.Analyse())!.Verdict.GroupKey);
    }

    // ── Memory bar and rows ─────────────────────────────────────────────────────

    [Fact]
    public void Memory_bar_accounts_for_every_byte_of_installed_ram()
    {
        var b = new RecordingBuilder(totalRam: 32 * GB);
        var ids = Enumerable.Range(0, 9).Select(i => b.Proc(100 + i, 1, $"app{i}.exe")).ToArray();
        b.KernelTick(20, 30 * GB, new KernelMemory(2 * GB, GB, GB / 2, 0, 0), 1,
            ids.Select((id, i) => (id, 1.0, (long)(i + 1) * GB / 2)).ToArray());

        var s = LiveSummary.Build(b.Analyse())!;
        Assert.Equal(32 * GB, s.Memory.Sum(m => m.Bytes));
        Assert.Equal(LiveSummary.MemoryBarGroups, s.Memory.Count(m => m.Kind == MemorySegmentKind.Group));
        // The six largest by memory, largest first.
        Assert.Equal(["app8", "app7", "app6", "app5", "app4", "app3"],
            s.Memory.Where(m => m.Kind == MemorySegmentKind.Group).Select(m => m.Label));
        Assert.Equal(3 * GB, s.Memory.Single(m => m.Kind == MemorySegmentKind.OtherApps).Bytes);   // 0.5 + 1 + 1.5
        Assert.Equal(3.5 * GB, s.Memory.Single(m => m.Kind == MemorySegmentKind.Kernel).Bytes);
        Assert.Equal(2 * GB, s.Memory.Single(m => m.Kind == MemorySegmentKind.Free).Bytes);
        Assert.Equal(4 * GB, s.Memory.Single(m => m.Kind == MemorySegmentKind.Overhead).Bytes);
        Assert.Equal("Shared and system overhead (estimated)", s.Memory.Single(m => m.Kind == MemorySegmentKind.Overhead).Label);
    }

    [Fact]
    public void Rows_carry_series_over_the_window_and_drop_the_os_bands()
    {
        var b = new RecordingBuilder();
        int chrome = b.Proc(10, 1, "chrome.exe");
        b.Tick(10, GB, (chrome, 5, GB));
        b.Tick(10, GB);                     // Chrome absent for a tick
        b.Tick(10, GB, (chrome, 7, 2 * GB));

        var s = LiveSummary.Build(b.Analyse())!;
        var row = Assert.Single(s.Groups);
        Assert.Equal([5.0, 0, 7], row.CpuSeries);
        Assert.Equal([GB, 0, 2 * GB], row.MemorySeries);
        Assert.Equal(3, s.CpuSeries.Count);
    }

    [Fact]
    public void An_empty_recording_has_no_summary() =>
        Assert.Null(LiveSummary.Build(new RecordingBuilder().Analyse()));

    // ── Rolling window ──────────────────────────────────────────────────────────

    [Fact]
    public void Trimming_drops_old_ticks_and_pruning_keeps_ancestors_of_what_remains()
    {
        var b = new RecordingBuilder();
        int shell = b.Proc(1, 0, "explorer.exe");
        int parent = b.Proc(50, 1, "Code.exe");
        int child = b.Proc(51, 50, "node.exe");
        int gone = b.Proc(60, 1, "short.exe");
        b.Tick(10, GB, (gone, 1, MB), (child, 1, MB));
        b.Tick(10, GB, (child, 1, MB));
        var r = b.Analyse().Recording;

        r.TrimTicksBefore(r.Ticks[1].AtUtc);
        Assert.Single(r.Ticks);
        Assert.Equal(1, r.PruneUnreferencedProcs());
        Assert.False(r.Procs.ContainsKey(gone));
        Assert.True(r.Procs.ContainsKey(child));
        Assert.True(r.Procs.ContainsKey(parent));   // never sampled, but the child's attribution walks through it
        Assert.True(r.Procs.ContainsKey(shell));
        Assert.Null(r.ProcByPid(60, null));
    }

    // ── File-less, keep-everything sampler ──────────────────────────────────────

    private sealed class Table : IProcessTable
    {
        public readonly Dictionary<int, (ProcessEntry entry, ProcessCounters counters)> Procs = new();
        public readonly Dictionary<int, int> CommandLineReads = new();

        public void Set(int pid, string name, double cpuSeconds, long memory) =>
            Procs[pid] = (new ProcessEntry(pid, 1, name, 1),
                new ProcessCounters(T0.AddHours(-1), TimeSpan.FromSeconds(cpuSeconds), memory, memory, memory, 0, 0, 10));

        public IReadOnlyList<ProcessEntry> Enumerate() => Procs.Values.Select(p => p.entry).ToList();
        public ProcessCounters? Read(int pid) => Procs.TryGetValue(pid, out var p) ? p.counters : null;
        public string? ReadCommandLine(int pid)
        {
            CommandLineReads[pid] = CommandLineReads.GetValueOrDefault(pid) + 1;
            return $"cmd-{pid}";
        }
        public (long used, long limit) ReadCommit() => (40, 100);
    }

    private sealed class System1 : ISystemMetrics
    {
        public (ulong idle, ulong kernel, ulong user)? ReadCpuTimes() => (0, 0, 0);
        public (long used, long total) ReadMemory() => (8L << 30, 16L << 30);
        public IReadOnlyDictionary<int, int> ReadParentMap() => new Dictionary<int, int>();
    }

    [Fact]
    public void Live_sampler_writes_no_file_keeps_every_process_and_reads_command_lines_only_for_the_top()
    {
        var table = new Table();
        for (int i = 0; i < ResourceRecorder.TopN * 3; i++) table.Set(1000 + i, $"p{i}.exe", 0, (i + 1) << 20);
        var now = T0;
        var records = new List<ResourceRecord>();
        using var recorder = new ResourceRecorder(table, new System1(), null, 999, utcNow: () => now)
        {
            ManualTicks = true, KeepAllProcesses = true,
        };
        recorder.RecordWritten += records.Add;
        recorder.Start();
        recorder.SampleOnce();
        now = now.AddSeconds(2);
        recorder.SampleOnce();

        Assert.True(recorder.IsLive);
        var tick = Assert.Single(records.OfType<ResourceTick>());
        Assert.Equal(ResourceRecorder.TopN * 3, tick.Procs.Count);
        Assert.Equal(0, tick.Rest.Count);
        // Only the top memory consumers (CPU is idle here) had their command lines read.
        Assert.Equal(ResourceRecorder.TopN, table.CommandLineReads.Count);
        Assert.All(records.OfType<ResourceProc>().Where(p => p.CommandLine is not null), p => Assert.True(p.Pid >= 1000 + ResourceRecorder.TopN * 2));

        // A bare process that grows into the top is written again, now with its command line.
        table.Set(1000, "p0.exe", 0, 1L << 30);
        now = now.AddSeconds(2);
        recorder.SampleOnce();
        var rewritten = records.OfType<ResourceProc>().Where(p => p.Pid == 1000).ToList();
        Assert.Equal(2, rewritten.Count);
        Assert.Null(rewritten[0].CommandLine);
        Assert.Equal("cmd-1000", rewritten[1].CommandLine);
    }
}
