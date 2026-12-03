using System.Text.Json.Nodes;

namespace Perch.Data;

/// <summary>
/// Finds the artifacts a session published, one transcript line at a time. Claude Code has recorded a publish in two
/// shapes:
/// <list type="bullet">
/// <item>Up to 2.1.332, the built-in <c>Artifact</c> tool: <c>toolUseResult</c> is an object with <c>url</c>, <c>title</c>,
/// <c>path</c> and <c>updated</c>.</item>
/// <item>From 2.1.334, the <c>claude-artifacts</c> MCP server's publish tools (<c>publish_files</c>, <c>publish_version</c>,
/// <c>edit_version</c>): <c>toolUseResult</c> is the MCP content array, and its first text block is JSON with <c>url</c>,
/// <c>title</c> and <c>seq</c>.</item>
/// </list>
/// The MCP array carries no tool name, and the server's read tools (<c>get_artifact</c>, <c>read_artifact</c>) return
/// an artifact's URL in the same shape, so an array result counts only when it answers a publish tool's
/// <c>tool_use</c> seen earlier in the transcript. That's why this is stateful: feed it every line, in order.
/// </summary>
internal sealed class ArtifactResultScanner
{
    private const string BuiltInTool = "Artifact";
    private static readonly string[] McpPublishTools = ["publish_files", "publish_version", "edit_version"];

    // tool_use id -> whether that publish replaced an existing artifact (publish_version / edit_version).
    private readonly Dictionary<string, bool> _publishCalls = new(StringComparer.Ordinal);

    /// <summary>True for a tool that publishes an artifact: the built-in <c>Artifact</c>, or an MCP server's
    /// <c>publish_files</c> / <c>publish_version</c> / <c>edit_version</c>.</summary>
    internal static bool IsPublishTool(string? name) =>
        name == BuiltInTool
        || (name is not null && name.StartsWith("mcp__", StringComparison.Ordinal)
            && McpPublishTools.Any(t => name.EndsWith("__" + t, StringComparison.Ordinal)));

    /// <summary>The artifact <paramref name="line"/> records as published, or null. Never throws; a partial or malformed
    /// line (transcripts are appended live) is skipped.</summary>
    public PublishedArtifact? Step(string line)
    {
        // Cheap pre-filters: almost every line is neither a publish call nor a publish result.
        bool mayBeCall = line.Contains("\"tool_use\"", StringComparison.Ordinal) && McpPublishTools.Any(t => line.Contains("__" + t, StringComparison.Ordinal));
        bool mayBeResult = line.Contains("/artifact/", StringComparison.Ordinal) && line.Contains("\"toolUseResult\"", StringComparison.Ordinal);
        if (!mayBeCall && !mayBeResult) return null;

        JsonNode? record;
        try { record = JsonNode.Parse(line); }
        catch { return null; }
        if (record is not JsonObject obj) return null;

        if (mayBeCall) NotePublishCalls(obj);
        return mayBeResult ? ReadResult(obj) : null;
    }

    private void NotePublishCalls(JsonObject record)
    {
        if (record["message"]?["content"] is not JsonArray content) return;
        foreach (var block in content)
        {
            if (block is not JsonObject b || TranscriptJson.AsString(b["type"]) != "tool_use") continue;
            var name = TranscriptJson.AsString(b["name"]);
            if (name == BuiltInTool || !IsPublishTool(name)) continue;
            if (TranscriptJson.AsString(b["id"]) is { Length: > 0 } id)
                _publishCalls[id] = !name!.EndsWith("__publish_files", StringComparison.Ordinal);
        }
    }

    private PublishedArtifact? ReadResult(JsonObject record)
    {
        try
        {
            switch (record["toolUseResult"])
            {
                case JsonObject r:
                    // The built-in tool's own result.
                    return Artifact(TranscriptJson.AsString(r["url"]), TranscriptJson.AsString(r["title"]),
                        TranscriptJson.AsString(r["path"]), r["updated"] is JsonValue u && u.TryGetValue(out bool up) && up);
                case JsonArray blocks when AnsweredPublishCall(record) is { } replaced:
                    foreach (var block in blocks)
                    {
                        if (block is not JsonObject b || TranscriptJson.AsString(b["type"]) != "text") continue;
                        if (TranscriptJson.AsString(b["text"]) is not { } text || !text.TrimStart().StartsWith('{')) continue;
                        if (JsonNode.Parse(text) is not JsonObject j) continue;
                        if (Artifact(TranscriptJson.AsString(j["url"]), TranscriptJson.AsString(j["title"]), null,
                                replaced || TranscriptJson.AsLong(j["seq"]) > 1) is { } a)
                            return a;
                    }
                    return null;
                default:
                    return null;
            }
        }
        catch
        {
            return null;
        }
    }

    // The publish call this result answers: whether it replaced an artifact, or null when it answers something else.
    private bool? AnsweredPublishCall(JsonObject record)
    {
        if (record["message"]?["content"] is not JsonArray content) return null;
        foreach (var block in content)
            if (block is JsonObject b && TranscriptJson.AsString(b["type"]) == "tool_result"
                && TranscriptJson.AsString(b["tool_use_id"]) is { } id && _publishCalls.TryGetValue(id, out var replaced))
                return replaced;
        return null;
    }

    private static PublishedArtifact? Artifact(string? url, string? title, string? path, bool updated) =>
        TranscriptReader.IsArtifactUrl(url)
            ? new PublishedArtifact(url, path ?? "", string.IsNullOrWhiteSpace(title) ? null : title.Trim(), updated)
            : null;
}
