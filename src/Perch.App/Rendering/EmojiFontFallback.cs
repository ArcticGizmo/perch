using Avalonia;
using Avalonia.Media;

namespace Perch.Avalonia.Rendering;

/// <summary>
/// Sends every pictographic emoji in plain text to the OS's colour-emoji font, app-wide.
/// </summary>
/// <remarks>
/// Text Perch doesn't author (PR check names, PR titles, session titles, feed headlines) carries emoji in
/// ordinary <c>TextBlock</c>s and <c>FormattedText</c> set in Inter. Inter has none, so Avalonia falls back
/// to the platform's per-character match. On Windows that picks the monochrome <c>Segoe UI Symbol</c> for
/// the older emoji (🔍 🐳 📚 draw as flat glyphs in the text colour). For anything newer than Unicode 7
/// (🧪 🧱 🧮), which Segoe UI Symbol lacks, it draws a broken glyph. A registered fallback is consulted
/// before the platform match, so the whole range resolves to the colour font, as it already does where Perch
/// names the emoji face itself (<see cref="OverlayDraw"/>'s emoji text, the emoji picker).
/// <para>
/// The range is limited to the supplementary emoji blocks (U+1F000–U+1FAFF). BMP symbols such as ✓ ✗ ⚠ ★
/// keep their text presentation in the text's own colour, so status glyphs drawn in a status hue stay that
/// hue. One family per OS rather than a list, so no lookup ever probes a font that isn't installed.
/// </para>
/// <para>
/// The face is loaded once after setup. Without that, the first emoji the process ever lays out still
/// falls through to the platform match (seen in Avalonia 12.0.5: the first 🔍 drew flat, every later one in
/// colour), presumably because the fallback's face isn't loaded until that first query.
/// </para>
/// </remarks>
internal static class EmojiFontFallback
{
    public static AppBuilder WithEmojiFallback(this AppBuilder builder) =>
        builder
        .AfterSetup(_ => FontManager.Current.TryGetGlyphTypeface(new Typeface(FamilyName), out GlyphTypeface? _))
        .With(new FontManagerOptions
        {
            FontFallbacks =
            [
                new FontFallback
                {
                    FontFamily = new FontFamily(FamilyName),
                    UnicodeRange = new UnicodeRange(0x1F000, 0x1FAFF),
                },
            ],
        });

    private static string FamilyName =>
        OperatingSystem.IsWindows() ? "Segoe UI Emoji"
        : OperatingSystem.IsMacOS() ? "Apple Color Emoji"
        : "Noto Color Emoji";
}
