using System.Runtime.InteropServices;

namespace Perch.Data;

/// <summary>How this copy of Perch is installed, as far as <see cref="BuildIdentity"/> cares.</summary>
public enum BuildInstall
{
    /// <summary>A normal installed copy (Velopack Setup), which updates itself.</summary>
    Installed,
    /// <summary>The portable zip, extracted by hand.</summary>
    Portable,
    /// <summary>Not installed at all: a <c>dotnet run</c> or a bare build output.</summary>
    NotInstalled,
}

/// <summary>
/// The one-line "what am I running" shown under the version on Settings → About, e.g.
/// <c>Windows ARM64 · win-arm64 channel</c>, or <c>Windows x64 (emulated on ARM64) · win channel</c>. It covers
/// the OS, the build's architecture (flagging emulation, which is invisible otherwise), how it's installed, and
/// the Velopack update channel it follows. Bug reports need these, and an ARM64 user needs them to tell whether
/// the switch to the native build took (see <see cref="NativeBuild"/>).
/// </summary>
public static class BuildIdentity
{
    /// <summary>The line for this process.</summary>
    public static string Describe(BuildInstall install, string? channel) =>
        Describe(OsName(), RuntimeInformation.ProcessArchitecture, RuntimeInformation.OSArchitecture, install, channel);

    /// <summary>The pure form: <paramref name="os"/> is a display name ("Windows", "macOS", "Linux").</summary>
    public static string Describe(string os, Architecture process, Architecture machine, BuildInstall install, string? channel)
    {
        string platform = process == machine
            ? $"{os} {ArchName(process)}"
            : $"{os} {ArchName(process)} (emulated on {ArchName(machine)})";

        var parts = new List<string>(3) { platform };
        switch (install)
        {
            case BuildInstall.NotInstalled:
                // A dev run has no package, so no channel to name.
                parts.Add("not installed (dev build)");
                return string.Join(" · ", parts);
            case BuildInstall.Portable:
                parts.Add("portable");
                break;
        }
        if (!string.IsNullOrWhiteSpace(channel)) parts.Add($"{channel.Trim()} channel");
        return string.Join(" · ", parts);
    }

    /// <summary>Display names for the architectures .NET reports: "x64", "ARM64", "x86", "ARM"; anything newer
    /// falls back to its enum name.</summary>
    public static string ArchName(Architecture arch) => arch switch
    {
        Architecture.X64 => "x64",
        Architecture.Arm64 => "ARM64",
        Architecture.X86 => "x86",
        Architecture.Arm => "ARM",
        _ => arch.ToString(),
    };

    private static string OsName() =>
        OperatingSystem.IsWindows() ? "Windows"
        : OperatingSystem.IsMacOS() ? "macOS"
        : OperatingSystem.IsLinux() ? "Linux"
        : RuntimeInformation.OSDescription;
}
