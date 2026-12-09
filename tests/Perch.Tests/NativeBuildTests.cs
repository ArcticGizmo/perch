using System.Runtime.InteropServices;
using Perch.Data;
using Xunit;

namespace Perch.Tests;

/// <summary>When the updater offers "Switch to the ARM64 build": only an emulated x64 process on ARM64 Windows.</summary>
public sealed class NativeBuildTests
{
    [Fact]
    public void An_x64_process_on_ARM64_Windows_can_switch_to_the_arm64_channel() =>
        Assert.Equal("win-arm64", NativeBuild.SwitchChannel(isWindows: true, Architecture.X64, Architecture.Arm64));

    [Theory]
    [InlineData(true, Architecture.Arm64, Architecture.Arm64)]   // already native on ARM64
    [InlineData(true, Architecture.X64, Architecture.X64)]       // x64 on x64
    [InlineData(true, Architecture.X86, Architecture.Arm64)]     // not a build Perch ships
    [InlineData(false, Architecture.X64, Architecture.Arm64)]    // macOS under Rosetta: the mac build is arm64-only
    public void Nothing_else_is_offered(bool isWindows, Architecture process, Architecture os) =>
        Assert.Null(NativeBuild.SwitchChannel(isWindows, process, os));
}
