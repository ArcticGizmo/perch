using System.Runtime.InteropServices;
using Perch.Data;
using Xunit;

namespace Perch.Tests;

/// <summary>The "what am I running" line under the version on Settings → About.</summary>
public sealed class BuildIdentityTests
{
    [Fact]
    public void Native_arm64_install_names_its_channel() =>
        Assert.Equal("Windows ARM64 · win-arm64 channel",
            BuildIdentity.Describe("Windows", Architecture.Arm64, Architecture.Arm64, BuildInstall.Installed, "win-arm64"));

    [Fact]
    public void Emulated_x64_on_arm64_says_so() =>
        Assert.Equal("Windows x64 (emulated on ARM64) · win channel",
            BuildIdentity.Describe("Windows", Architecture.X64, Architecture.Arm64, BuildInstall.Installed, "win"));

    [Fact]
    public void Plain_x64_install() =>
        Assert.Equal("Windows x64 · win channel",
            BuildIdentity.Describe("Windows", Architecture.X64, Architecture.X64, BuildInstall.Installed, "win"));

    [Fact]
    public void Portable_copy_keeps_its_channel() =>
        Assert.Equal("Windows ARM64 · portable · win-arm64 channel",
            BuildIdentity.Describe("Windows", Architecture.Arm64, Architecture.Arm64, BuildInstall.Portable, "win-arm64"));

    [Fact]
    public void Dev_build_has_no_channel() =>
        Assert.Equal("macOS ARM64 · not installed (dev build)",
            BuildIdentity.Describe("macOS", Architecture.Arm64, Architecture.Arm64, BuildInstall.NotInstalled, "osx"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void An_unknown_channel_is_left_out(string? channel) =>
        Assert.Equal("Windows x64",
            BuildIdentity.Describe("Windows", Architecture.X64, Architecture.X64, BuildInstall.Installed, channel));
}
