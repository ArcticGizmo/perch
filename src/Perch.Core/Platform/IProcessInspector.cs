namespace Perch.Platform;

/// <summary>One thread from the system snapshot. <see cref="Cpu"/> is cumulative (kernel + user);
/// <see cref="StartAddress"/> is where the thread began running its own code (0 when it couldn't be read).</summary>
public readonly record struct ThreadSample(int Tid, TimeSpan Cpu, int Priority, int State, int WaitReason, ulong StartAddress = 0);

/// <summary>A module loaded in a process.</summary>
public readonly record struct ModuleInfo(string Name, string Path, ulong Base, long Size);

public enum RegionKind { Image, Mapped, Private }

/// <summary>One virtual-memory region (free space is never listed). <see cref="Name"/> is the module for an image, the
/// file for a mapped view, null for private memory.</summary>
public readonly record struct MemoryRegion(ulong Base, long Size, bool Committed, RegionKind Kind, string? Name);

/// <summary>
/// What a handle to the process reveals: its modules, its memory map and its working set as the raw PSAPI entries
/// (one per resident page: the page address in the high bits, share count in bits 5–7, shared in bit 8).
/// </summary>
public sealed record ProcessDeepRead(
    IReadOnlyList<ModuleInfo> Modules,
    IReadOnlyList<MemoryRegion> Regions,
    ulong[] WorkingSet,
    int PageSize);

/// <summary>
/// Looks inside one process the user picked (docs/system-monitor-plan.md SM5), unelevated. Threads come from the
/// whole-machine snapshot, so they work for any process; everything else needs a handle, which Windows grants for the
/// user's own processes. Never called on a timer for more than the one process being inspected, and never on lsass
/// or security agents (<see cref="ProcessInspection.Refuses"/>).
/// </summary>
public interface IProcessInspector
{
    /// <summary>The process's threads, or null when it has gone. Start addresses are filled in where a thread handle
    /// could be opened (cached per thread, so repeat reads don't reopen them).</summary>
    IReadOnlyList<ThreadSample>? ReadThreads(int pid);

    /// <summary>Modules, memory map and working set, or null with the reason when the process can't be opened.</summary>
    (ProcessDeepRead? Read, string? Error) ReadDeep(int pid);
}

/// <summary>For a head without an inspector yet: nothing readable.</summary>
public sealed class NullProcessInspector : IProcessInspector
{
    public IReadOnlyList<ThreadSample>? ReadThreads(int pid) => null;
    public (ProcessDeepRead? Read, string? Error) ReadDeep(int pid) => (null, "Not available on this platform yet.");
}

/// <summary>Which processes Perch won't open, whatever the access rights would allow.</summary>
public static class ProcessInspection
{
    // Credential stores, session plumbing and security agents: opening them with read access looks like credential
    // theft to endpoint security, and there's nothing in them a user can act on.
    private static readonly HashSet<string> Refused = new(StringComparer.OrdinalIgnoreCase)
    {
        "lsass", "lsaiso", "csrss", "smss", "wininit", "winlogon", "services", "System", "Registry", "Secure System",
        "Memory Compression", "MsMpEng", "MpDefenderCoreService", "NisSrv", "MsSense", "SenseCncProxy", "SenseIR",
        "SenseNdr", "SenseTVM", "CSFalconService", "CSFalconContainer",
    };

    /// <summary>Why Perch won't open this process, or null when it will.</summary>
    public static string? Refuses(int pid, string name)
    {
        if (pid is 0 or 4) return "That's the kernel; there's nothing inside it Perch can show.";
        string stem = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        return Refused.Contains(stem)
            ? "Perch doesn't look inside system security processes (credential stores and security agents): opening them would look like credential theft to your security software."
            : null;
    }
}
