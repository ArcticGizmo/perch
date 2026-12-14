namespace Perch.Platform;

/// <summary>
/// What Perch could read about the Linux VM behind <c>vmmemWSL</c> and Docker, raw (docs/system-monitor-plan.md SM6).
/// Every field is optional: a stopped VM, a closed Docker or a refused pipe just leaves its part null or empty. The
/// parsing lives in <see cref="Perch.Data.Resources.LinuxVm"/> so it can be tested over captured text.
/// </summary>
/// <param name="RunningDistros">The WSL distros running now, in the order WSL lists them.</param>
/// <param name="Distro">The running distro <paramref name="MemInfo"/> was read through.</param>
/// <param name="MemInfo">The VM's <c>/proc/meminfo</c> (VM-wide: every WSL distro shares one kernel).</param>
/// <param name="DockerInfo">Docker Engine <c>GET /info</c>, when its pipe answered.</param>
/// <param name="DockerContainers">Docker Engine <c>GET /containers/json</c> (running containers only).</param>
/// <param name="DockerStats">One <c>GET /containers/{id}/stats</c> body per running container.</param>
/// <param name="WslConfig">The user's <c>.wslconfig</c>, when there is one.</param>
public sealed record LinuxVmRaw(
    DateTime AtUtc,
    IReadOnlyList<string> RunningDistros,
    string? Distro,
    string? MemInfo,
    string? DockerInfo,
    string? DockerContainers,
    IReadOnlyList<string> DockerStats,
    string? WslConfig)
{
    public static readonly LinuxVmRaw Empty = new(DateTime.MinValue, [], null, null, null, null, [], null);
}

/// <summary>
/// Looks inside the WSL VM and Docker without starting either: only a distro WSL lists as running is read, and Docker
/// only when its engine pipe already exists. Best-effort; never throws. Called on a worker at most every 30 s, and only
/// while the Resource monitor's Summary shows a VM process.
/// </summary>
public interface ILinuxVmReader
{
    /// <param name="wslVm">A WSL VM process is running, so asking WSL for its running distros is worth a spawn.</param>
    LinuxVmRaw Read(bool wslVm);
}

/// <summary>For a head without a reader yet (Docker on macOS talks over a Unix socket: a later phase).</summary>
public sealed class NullLinuxVmReader : ILinuxVmReader
{
    public LinuxVmRaw Read(bool wslVm) => LinuxVmRaw.Empty;
}
