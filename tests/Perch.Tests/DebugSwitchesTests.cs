using Perch.Data;
using Xunit;

namespace Perch.Tests;

/// <summary>The opt-in debug logs (review fixes CP16): a value only switches a log on, never names where it goes,
/// and whatever is on is named for the tray's warning.</summary>
public sealed class DebugSwitchesTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("FALSE", false)]
    [InlineData("1", true)]
    [InlineData(@"C:\somewhere\else.log", true)]   // an old-style path just means "on"; it is not used as a path
    public void Any_value_but_zero_or_false_switches_a_log_on(string? value, bool on) =>
        Assert.Equal(on, DebugSwitches.IsOnValue(value));

    [Fact]
    public void The_warning_names_what_is_on()
    {
        Assert.Null(DebugSwitches.Warning(false, false));
        Assert.Contains("PERCH_SESSION_LOG", DebugSwitches.Warning(true, false));
        Assert.DoesNotContain("PERCH_VDM_DEBUG", DebugSwitches.Warning(true, false));
        Assert.Contains("PERCH_VDM_DEBUG", DebugSwitches.Warning(false, true));
        Assert.Contains(DiagnosticLog.Dir, DebugSwitches.Warning(true, true));
    }

    [Theory]
    [InlineData(@"..\escape.log")]
    [InlineData(@"C:\elsewhere\x.log")]
    [InlineData("sub/x.log")]
    public void A_log_name_with_a_directory_part_is_refused(string name)
    {
        var outside = Path.GetFullPath(Path.Combine(DiagnosticLog.Dir, name));
        bool existed = File.Exists(outside);
        DiagnosticLog.AppendRaw(name, "x", 1024);
        Assert.Equal(existed, File.Exists(outside));   // nothing was written there
    }

    // PERCH_UPDATE_SOURCE: a test update feed is only ever an absolute path to an existing local folder.
    [Fact]
    public void An_existing_absolute_local_folder_is_the_update_source()
    {
        string dir = Path.GetTempPath();
        Assert.Equal(Path.GetFullPath(dir), DebugSwitches.UpdateSourceDirFrom(dir));
        Assert.Equal(Path.GetFullPath(dir), DebugSwitches.UpdateSourceDirFrom($"  \"{dir}\"  "));   // quotes and padding
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("releases")]                                   // relative: would depend on the tray's cwd
    [InlineData(@"\\server\share\releases")]                  // UNC: another machine
    [InlineData("//server/share/releases")]
    [InlineData("https://example.com/releases")]               // a URL is never a feed here
    public void Anything_else_is_ignored(string? value) => Assert.Null(DebugSwitches.UpdateSourceDirFrom(value));

    [Fact]
    public void A_missing_folder_is_ignored() =>
        Assert.Null(DebugSwitches.UpdateSourceDirFrom(Path.Combine(Path.GetTempPath(), "perch-no-such-" + Guid.NewGuid().ToString("N"))));
}
