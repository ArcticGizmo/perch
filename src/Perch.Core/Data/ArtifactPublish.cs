namespace Perch.Data;

/// <summary>
/// "Publish as artifact" for a file a Perch-controlled session wrote. The publishing tools (the built-in <c>Artifact</c>
/// tool, or from Claude Code 2.1.334 the <c>claude-artifacts</c> MCP server) are registered in interactive and background
/// sessions, not in the headless <c>claude -p</c> ones Perch drives over stream-json, so the publish is handed to a session
/// that has them: a background one (<see cref="ArtifactPublisher"/>), else an interactive one in a terminal opened with
/// <see cref="Prompt"/>
/// (<see cref="Perch.Platform.ISessionLauncher.RunClaudeCommand"/>).
/// </summary>
public static class ArtifactPublish
{
    private static readonly string[] Extensions = [".html", ".htm", ".md", ".markdown", ".svg"];

    /// <summary>Whether <paramref name="path"/> is a page-like file worth offering to publish.</summary>
    public static bool IsPublishable(string path) =>
        Extensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>The opening prompt for the publishing session (the terminal hand-off). The file is named relative to
    /// <paramref name="cwd"/> (where the terminal opens) when it lives under it, else by its full path. The text
    /// deliberately avoids quotes and other shell syntax so it passes <see cref="ClaudeCli.IsSafePrompt"/> for any
    /// ordinary path.</summary>
    public static string Prompt(string cwd, string absPath)
    {
        var rel = Path.GetRelativePath(cwd, absPath);
        var shown = Path.IsPathRooted(rel) || rel.StartsWith("..", StringComparison.Ordinal) ? absPath : rel;
        return $"Publish the file {shown} as a private claude.ai artifact and reply with its link";
    }

    /// <summary>
    /// The prompt for a background publish (<see cref="ArtifactPublisher"/>). Always the absolute path: a background
    /// session may be moved into a git worktree, where a new, untracked file doesn't exist, and a relative name would
    /// then point at nothing (or at a copy it made there). It names both publishing tools: the <c>claude-artifacts</c>
    /// MCP server's (Claude Code 2.1.334 on) and the built-in <c>Artifact</c> tool it replaced. The MCP server only
    /// serves an <c>index.html</c> entry page, so a page that isn't HTML goes up as HTML content rather than a new file.
    /// </summary>
    public static string BackgroundPrompt(string absPath) =>
        "Use ToolSearch to load the claude-artifacts publish tools (on an older Claude Code, the Artifact tool), " +
        $"then publish the file at the absolute path {absPath} as a private artifact and reply with its link. " +
        "Publish that exact path, served as index.html when it is HTML. Otherwise read it and publish it as a " +
        "minimal HTML page with publish_version. Do not copy, create or edit any files.";
}
