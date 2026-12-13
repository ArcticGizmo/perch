using Perch.Data.Remembar;
using Xunit;

namespace Perch.Tests;

/// <summary>
/// Guards Perch's reading of Remembar's control pipe: the <c>watch</c> snapshot line (Remembar's public
/// <c>TaskSnapshot</c>, schema 1), the reply line, and the pipe/mutex names that pair a dev Perch with a dev Remembar.
/// </summary>
public class RemembarTests
{
    // A real `watch` line as Remembar's IpcJsonContext writes it (camelCase, nulls left out).
    private const string Snapshot =
        """{"type":"snapshot","schema":1,"counts":{"overdue":2,"upcoming":1,"later":3,"doing":1,"flagged":1,"revisitsDue":0},"tasks":[""" +
        """{"id":"a1","title":"Send Sam the invoice","stage":"doing","group":"doing","bucket":"overdue","due":"2026-12-12","dueText":"Yesterday","created":"2026-12-01T00:00:00Z"},""" +
        """{"id":"b2","title":"Renew rego","stage":"todo","group":"overdue","bucket":"overdue","due":"2026-12-10","dueText":"Wed","created":"2026-12-01T00:00:00Z"},""" +
        """{"id":"c3","title":"Book dentist","stage":"todo","group":"upcoming","bucket":"upcoming","created":"2026-12-01T00:00:00Z"},""" +
        """{"id":"d4","title":"Old thing","stage":"done","group":"done","created":"2026-12-01T00:00:00Z","completed":"2026-12-02T00:00:00Z"}]}""";

    [Fact]
    public void ParsesASnapshot()
    {
        var s = RemembarStatus.Parse(Snapshot);

        Assert.NotNull(s);
        Assert.Equal((2, 1, 3, 1), (s.Overdue, s.Upcoming, s.Later, s.Doing));
        // Done tasks carry no bucket and are left out; the rest keep the list's order.
        Assert.Equal(["Send Sam the invoice", "Renew rego", "Book dentist"], s.Tasks.Select(t => t.Title));
        Assert.True(s.Tasks[0].Doing);
        Assert.Equal("Yesterday", s.Tasks[0].DueText);
        Assert.Null(s.Tasks[2].DueText);
    }

    [Theory]
    [InlineData("""{"type":"tray","running":false}""")]   // the CLI's "tray gone" line
    [InlineData("""{"type":"something-new","schema":2}""")] // a type this build doesn't know
    [InlineData("""{"type":"snapshot","counts":""")]       // a partial line
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("")]
    [InlineData(null)]
    public void AnythingButASnapshotReadsAsNull(string? line) => Assert.Null(RemembarStatus.Parse(line));

    [Fact]
    public void ToleratesMissingAndOddFields()
    {
        // A later schema may add or drop fields; what's missing reads as zero, a negative is clamped.
        var s = RemembarStatus.Parse("""{"type":"snapshot","schema":2,"counts":{"overdue":-1,"later":"x","extra":5},"more":true}""");

        Assert.NotNull(s);
        Assert.Equal((0, 0, 0, 0), (s.Overdue, s.Upcoming, s.Later, s.Doing));
        Assert.Empty(s.Tasks);
    }

    [Fact]
    public void EqualSnapshotsCompareEqual()
    {
        // The host skips a UI post when nothing changed, so two parses of one line must be equal.
        Assert.Equal(RemembarStatus.Parse(Snapshot), RemembarStatus.Parse(Snapshot));
        Assert.NotEqual(RemembarStatus.Parse(Snapshot), RemembarStatus.Empty);
    }

    [Fact]
    public void DevPerchTalksToDevRemembar()
    {
        // Remembar's ControlProtocol: a Debug build suffixes ".Dev"; the pipe carries the logon session.
        Assert.Equal("Remembar.Control.3", RemembarPipe.PipeNameFor(dev: false, 3));
        Assert.Equal("Remembar.Control.Dev.3", RemembarPipe.PipeNameFor(dev: true, 3));
        Assert.Equal(@"Local\Remembar.SingleInstance", RemembarPipe.MutexNameFor(dev: false));
        Assert.Equal(@"Local\Remembar.SingleInstance.Dev", RemembarPipe.MutexNameFor(dev: true));
    }

    [Fact]
    public void RequestLineIsOneCamelCaseCommand()
    {
        Assert.Equal("""{"command":"watch"}""", RemembarPipe.RequestLine(RemembarPipe.Watch));
        Assert.Equal("""{"command":"quick-add"}""", RemembarPipe.RequestLine(RemembarPipe.QuickAdd));
    }

    [Theory]
    [InlineData("""{"ok":true,"code":0}""", true, null)]
    [InlineData("""{"ok":false,"code":3,"error":"Unknown command 'note'."}""", false, "Unknown command 'note'.")]
    [InlineData("""{"ok":false,"code":4}""", false, "Remembar couldn't do that.")]
    [InlineData("", false, "Remembar didn't answer.")]
    [InlineData("garbage", false, "Remembar's answer wasn't readable.")]
    public void ReadsReplies(string line, bool ok, string? error)
    {
        Assert.Equal((ok, error), RemembarPipe.ParseReply(line));
    }
}
