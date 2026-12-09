using System.Runtime.InteropServices;

namespace Perch.Data;

/// <summary>
/// Whether this copy of Perch is an emulated build on a machine that has a native one, and the Velopack update
/// channel that native build is published on.
///
/// Windows ships two builds: x64 on Velopack's default <c>win</c> channel and native ARM64 on
/// <see cref="WindowsArm64Channel"/> (see <c>docs/distribution-plan.md</c>, "Windows on ARM64"). An install
/// follows the channel it was installed from forever, so an x64 copy put on an ARM64 PC (before ARM64 builds
/// existed, or by choice) keeps updating to x64 under emulation. This is what lets the updater offer the
/// one-time switch.
///
/// <see cref="RuntimeInformation.OSArchitecture"/> is the machine's real architecture even from an emulated
/// process: an x64 .NET 10 process on an ARM64 laptop reports <c>process=X64 os=Arm64</c> (measured). That's
/// unlike Windows PowerShell's .NET Framework, which says X64, which is why <c>install.ps1</c> reads the
/// registry instead.
/// </summary>
public static class NativeBuild
{
    /// <summary>The Velopack channel the native Windows ARM64 build is packed on.</summary>
    public const string WindowsArm64Channel = "win-arm64";

    /// <summary>The channel of this machine's native build when this process runs emulated, else null.</summary>
    public static string? SwitchChannel() =>
        SwitchChannel(OperatingSystem.IsWindows(), RuntimeInformation.ProcessArchitecture, RuntimeInformation.OSArchitecture);

    /// <summary>The pure form of <see cref="SwitchChannel()"/>: only an x64 process on ARM64 Windows has a native
    /// build to move to. (macOS ships Apple Silicon only, so there's no Rosetta case to offer.)</summary>
    public static string? SwitchChannel(bool isWindows, Architecture process, Architecture os) =>
        isWindows && process == Architecture.X64 && os == Architecture.Arm64 ? WindowsArm64Channel : null;
}
