# Emoji fallback: manual test notes

**Change:** plain text with emoji (PR check names, PR titles, session titles, feed headlines) now renders the
emoji from the OS colour-emoji font. Before, Inter had no emoji, so Windows' per-character fallback picked the
monochrome Segoe UI Symbol for older emoji, and newer ones that Segoe UI Symbol lacks (🧪 🧱 🧮) drew as a
striped block. See `src/Perch.App/Rendering/EmojiFontFallback.cs`.

## How to run each build

- **Before:** the installed v0.6.23 (or `git checkout v0.6.23` and
  `dotnet run --project src/Perch.App -f net10.0-windows10.0.19041.0`).
- **After:** v0.6.24, or this branch with the same `dotnet run` line.

## Checks

| # | What to do | Before | After |
|---|------------|--------|-------|
| 1 | Open a Claude Code session in a repo whose open PR has checks named with emoji (e.g. `🧪 CDK tests`, `🔍 Detect changes`). Click the PR glyph on the session row. | 🔍 🌐 🐳 flat, in the check's green; 🧪 a striped green block | Every emoji in full colour; ✓ / ✗ stay green / red |
| 2 | Hover the same PR glyph (tooltip lists the checks). | Same as row 1 | Same as row 1 (colour) |
| 3 | In a live session, prompt: `Rename this session to "🧪 emoji test 🧱"` or run `/rename 🧪 emoji test 🧱`. Look at the overlay row and the session window title. | 🧪 🧱 as blocks | Colour test tube and bricks |
| 4 | Restart the tray and open the PR flyout first thing, before any other emoji shows. | (not applicable) | The first emoji is in colour too (guards the startup warm-up) |
| 5 | Any tooltip containing ⚠ or ★ (e.g. the account-drift ⚠ on a config-dir chip). | Text colour | Unchanged: still text colour (only U+1F000-U+1FAFF go to the emoji font) |

Headless check without a live PR: `dotnet run --project src/Perch.App -f net10.0-windows10.0.19041.0 -- render <dir>`
and look at any sample surface carrying emoji.
