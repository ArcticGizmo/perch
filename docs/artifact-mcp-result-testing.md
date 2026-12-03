# Artifacts published through the claude-artifacts MCP server: testing

Claude Code 2.1.334 replaced the built-in `Artifact` tool with the `claude-artifacts` MCP server (`publish_files`, `publish_version`, `edit_version`, plus `guide` and read tools). Its result is recorded differently: `toolUseResult` is the MCP content array, and the URL and title sit in JSON inside its first text block, where the built-in tool's result was an object with `url` and `title`. Perch read only the object, so a session publishing with 2.1.334 lost its artifact glyph. "Publish as artifact" also pre-approved only `Artifact`, so its background session had no tool it was allowed to use.

The fix is `ArtifactResultScanner` (`src/Perch.Core/Data/ArtifactResultScanner.cs`), used by both the overlay glyph (`TranscriptReader`) and the background publisher (`ArtifactPublisher.FindPublished`). It reads both shapes. An array result counts only when it answers a publish tool's call earlier in the transcript, because `get_artifact` and `read_artifact` return an artifact's URL in the same shape. The background publish now pre-approves `mcp__claude-artifacts__guide`, `publish_files` and `publish_version` as well as `Artifact`, and its prompt names both tool sets.

Unit coverage: `ArtifactResultScannerTests` (both shapes, republish as an update, a read tool and an unanswered result ignored, another host ignored, partial lines, the glyph list and the background lookup). Checked against the real transcript that showed the bug (an Ochre session on 2026-12-03): the reader now lists `Ochre link map`.

| Try | Before | After |
|---|---|---|
| In a terminal session on Claude Code 2.1.334, ask for a small HTML page published as an artifact | The session row has no artifact glyph | The artifact glyph shows; its menu opens the page |
| Ask the same session to change the page and publish it again | | Still one artifact in the glyph's list, with the new title if it changed |
| Ask it to look up one of your other artifacts (it calls `get_artifact`) | | That artifact is not added to the session's glyph |
| An older session that published with the built-in tool (any transcript before 2026-12-02) | Glyph shows | Glyph still shows |
| In a Perch session window, right-click an `.html` file reference, **Publish as artifact** | Times out or ends "without publishing" (the background session can't use the new tools) | Publishes; the link opens and is copied, and the artifact appears under the session |
| Same with an `.md` file | | Publishes as an HTML page (the MCP server needs `index.html`). This is the least certain row: it relies on the model turning the Markdown into HTML with `publish_version` |

Not checked yet: every row in the table. Unit tests and the real-transcript read are the only checks so far.
