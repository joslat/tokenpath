using Avalonia.Platform;
using SkiaSharp;

namespace InferenceLabs.Observatory.Engine;

/// <summary>
/// The typefaces the painters draw with: Inter, the app's UI font, read from the Avalonia.Fonts.Inter package
/// so the canvas matches the controls around it, and a monospace system font for code and logs.
/// </summary>
/// <remarks>
/// <see cref="StandardAssetLoader"/> reads avares:// resources straight from the package assembly, so this works
/// before (or without) an Avalonia application, as in headless render tests. If Inter cannot be read, the
/// system's default typeface is used instead.
/// </remarks>
internal static class ObservatoryFonts
{
    /// <summary>Inter Regular.</summary>
    public static SKTypeface Regular { get; } = Inter("Inter-Regular.ttf", SKFontStyle.Normal);

    /// <summary>Inter SemiBold.</summary>
    public static SKTypeface SemiBold { get; } = Inter("Inter-SemiBold.ttf", new SKFontStyle(SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright));

    /// <summary>The first monospace family installed of Cascadia Mono, Consolas, DejaVu Sans Mono and Menlo.</summary>
    public static SKTypeface Mono { get; } = Monospace();

    /// <summary>A font of <paramref name="size"/> DIPs, with the antialiasing and subpixel placement the painters expect.</summary>
    public static SKFont Font(SKTypeface typeface, float size) => new(typeface, size)
    {
        Edging = SKFontEdging.Antialias,
        Subpixel = true,
        Hinting = SKFontHinting.Slight,
    };

    static SKTypeface Inter(string file, SKFontStyle fallbackStyle)
    {
        try
        {
            using var stream = new StandardAssetLoader().Open(new Uri("avares://Avalonia.Fonts.Inter/Assets/" + file));
            using var data = SKData.Create(stream);   // a native copy that the typeface keeps a reference to
            if (data is not null && SKTypeface.FromData(data) is { } face) return face;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Avalonia.Fonts.Inter is not in the output: use the system face below.
        }
        return SKTypeface.FromFamilyName(SKTypeface.Default.FamilyName, fallbackStyle) ?? SKTypeface.Default;
    }

    static SKTypeface Monospace()
    {
        foreach (var family in new[] { "Cascadia Mono", "Consolas", "DejaVu Sans Mono", "Menlo" })
            if (SKFontManager.Default.MatchFamily(family) is { } face && face.FamilyName == family) return face;
        return SKTypeface.FromFamilyName("monospace") ?? SKTypeface.Default;
    }
}
