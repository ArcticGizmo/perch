using System.Text.Json;
using Perch.Data;
using Xunit;

namespace Perch.Tests;

/// <summary>
/// Both shapes Claude Code records an artifact publish in: the built-in <c>Artifact</c> tool's object result (up to
/// 2.1.332) and the <c>claude-artifacts</c> MCP server's content-array result (2.1.334 on), which only counts when it
/// answers a publish call.
/// </summary>
public class ArtifactResultScannerTests
{
    // Shaped like a real 2.1.334 transcript: the assistant's tool_use, then the user record whose toolUseResult is the
    // MCP content array, its first text block the server's JSON and its second a plain-text note.
    private static string McpCall(string id, string tool = "mcp__claude-artifacts__publish_files") =>
        "{\"type\":\"assistant\",\"message\":{\"role\":\"assistant\",\"content\":[{\"type\":\"tool_use\",\"id\":\"" + id +
        "\",\"name\":\"" + tool + "\",\"input\":{\"files\":[{\"as\":\"index.html\",\"path\":\"C:\\\\work\\\\map.html\"}],\"title\":\"Link map\"}}]}}";

    private static string McpResult(string id, string url, string title = "Link map", int seq = 1)
    {
        var json = JsonSerializer.Serialize(new { contract = "0.0.0", read = "owner", seq, slug = "62c187c1-656c-4c17-aef8-8ae9f09c5f45", title, url, version = "1796263228-6976" });
        var blocks = JsonSerializer.Serialize(new object[]
        {
            new { type = "text", text = json },
            new { type = "text", text = "Once this session's watch on this artifact connects, comments arrive here." },
        });
        return "{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":[{\"tool_use_id\":\"" + id +
               "\",\"type\":\"tool_result\",\"content\":" + blocks + "}]},\"toolUseResult\":" + blocks + "}";
    }

    private static string BuiltInResult(string url, string title) =>
        "{\"type\":\"user\",\"toolUseResult\":{\"url\":\"" + url + "\",\"title\":\"" + title + "\",\"path\":\"C:\\\\work\\\\r.html\",\"updated\":false}," +
        "\"message\":{\"role\":\"user\",\"content\":[{\"type\":\"tool_result\",\"tool_use_id\":\"tu9\",\"content\":\"published\"}]}}";

    private static PublishedArtifact? Scan(params string[] lines)
    {
        var scanner = new ArtifactResultScanner();
        PublishedArtifact? last = null;
        foreach (var l in lines) last = scanner.Step(l) ?? last;
        return last;
    }

    [Fact]
    public void McpPublish_IsRead()
    {
        var a = Scan(McpCall("toolu_1"), McpResult("toolu_1", "https://claude.ai/artifact/DCJLbwPXyaqVmjAKM9erjN"));
        Assert.NotNull(a);
        Assert.Equal("https://claude.ai/artifact/DCJLbwPXyaqVmjAKM9erjN", a!.Url);
        Assert.Equal("Link map", a.Title);
        Assert.Equal("", a.Path);
        Assert.False(a.Updated);
    }

    [Theory]
    [InlineData("mcp__claude-artifacts__publish_version", 1, true)]
    [InlineData("mcp__claude-artifacts__edit_version", 1, true)]
    [InlineData("mcp__claude-artifacts__publish_files", 2, true)]
    [InlineData("mcp__claude-artifacts__publish_files", 1, false)]
    public void McpRepublish_IsAnUpdate(string tool, int seq, bool updated) =>
        Assert.Equal(updated, Scan(McpCall("toolu_2", tool), McpResult("toolu_2", "https://claude.ai/artifact/X", seq: seq))!.Updated);

    [Fact]
    public void McpReadTool_IsNotAPublish()
    {
        // get_artifact returns an artifact's URL in the same shape; the session only looked at it.
        Assert.Null(Scan(McpCall("toolu_3", "mcp__claude-artifacts__get_artifact"), McpResult("toolu_3", "https://claude.ai/artifact/Y")));
    }

    [Fact]
    public void McpResult_WithoutItsCall_IsIgnored() =>
        Assert.Null(Scan(McpResult("toolu_4", "https://claude.ai/artifact/Z")));

    [Fact]
    public void McpResult_ForAnotherHost_IsIgnored() =>
        Assert.Null(Scan(McpCall("toolu_5"), McpResult("toolu_5", "https://evil.example/artifact/Z")));

    [Fact]
    public void BuiltInResult_StillReads()
    {
        var a = Scan(BuiltInResult("https://claude.ai/artifact/Old", "Old report"));
        Assert.Equal("https://claude.ai/artifact/Old", a?.Url);
        Assert.Equal(@"C:\work\r.html", a?.Path);
    }

    [Fact]
    public void PartialLines_AreSkipped()
    {
        var full = McpResult("toolu_6", "https://claude.ai/artifact/P");
        Assert.Null(Scan(McpCall("toolu_6"), full[..(full.Length / 2)]));
    }

    [Theory]
    [InlineData("Artifact", true)]
    [InlineData("mcp__claude-artifacts__publish_files", true)]
    [InlineData("mcp__other-server__publish_version", true)]
    [InlineData("mcp__claude-artifacts__get_artifact", false)]
    [InlineData("publish_files", false)]
    [InlineData(null, false)]
    public void PublishTools(string? name, bool expected) =>
        Assert.Equal(expected, ArtifactResultScanner.IsPublishTool(name));

    [Fact]
    public void TranscriptReader_ListsBothShapes_InOrder_DedupedByUrl()
    {
        var dir = Directory.CreateTempSubdirectory("perch-artifacts-").FullName;
        try
        {
            var path = Path.Combine(dir, "t.jsonl");
            File.WriteAllLines(path,
            [
                BuiltInResult("https://claude.ai/artifact/Old", "Old report"),
                McpCall("toolu_a"),
                McpResult("toolu_a", "https://claude.ai/artifact/New", "First title"),
                McpCall("toolu_b", "mcp__claude-artifacts__get_artifact"),
                McpResult("toolu_b", "https://claude.ai/artifact/SomeoneElses"),
                McpCall("toolu_c", "mcp__claude-artifacts__publish_version"),
                McpResult("toolu_c", "https://claude.ai/artifact/New", "Second title", seq: 2),
            ]);

            var artifacts = new TranscriptReader().ArtifactsAt(path);

            Assert.Equal(["https://claude.ai/artifact/Old", "https://claude.ai/artifact/New"], artifacts.Select(a => a.Url));
            Assert.Equal("Second title", artifacts[1].Title);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void BackgroundPublish_FindsAnMcpResult()
    {
        var dir = Directory.CreateTempSubdirectory("perch-artifact-").FullName;
        try
        {
            var transcript = Path.Combine(dir, "t.jsonl");
            File.WriteAllLines(transcript, [McpCall("toolu_d"), McpResult("toolu_d", "https://claude.ai/artifact/Bg")]);
            Assert.Equal("https://claude.ai/artifact/Bg", ArtifactPublisher.FindPublished(transcript, Path.Combine(dir, "page.html"))?.Url);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void BackgroundPublish_PreApprovesBothToolSets()
    {
        Assert.Contains("Artifact", ArtifactPublisher.AllowedTools);
        Assert.Contains("mcp__claude-artifacts__publish_files", ArtifactPublisher.AllowedTools);
        Assert.Contains("mcp__claude-artifacts__guide", ArtifactPublisher.AllowedTools);
    }
}
