namespace PdfOmnibus.Fonts;

/// <summary>The styles a font family comes in.</summary>
[Flags]
public enum FontStyle
{
    /// <summary>The upright face of normal weight.</summary>
    Regular = 0,
    /// <summary>The bold face.</summary>
    Bold = 1,
    /// <summary>The italic (or oblique) face.</summary>
    Italic = 2,
    /// <summary>The bold italic face.</summary>
    BoldItalic = Bold | Italic,
}

/// <summary>
/// A font file's bytes (TrueType .ttf, or a TrueType collection .ttc), and which face to use when
/// the file holds several.
/// </summary>
/// <param name="Data">The whole file. Not copied, so don't change the array after handing it over.</param>
/// <param name="FaceIndex">For a collection, which font in it; 0 for a single font.</param>
/// <param name="Description">Where the font came from, for error messages: a path or resource name.</param>
public sealed record FontSource(byte[] Data, int FaceIndex = 0, string Description = "");

/// <summary>
/// Finds font files by family name and style. PdfOmnibus asks a resolver instead of looking in the
/// operating system's font folders, so a document comes out the same on Windows, Linux and in
/// containers, which often have no fonts at all.
/// </summary>
/// <remarks>
/// <see cref="FontRegistry"/> is a ready-made resolver you fill yourself. Implement this interface
/// to fetch fonts from somewhere else, such as a database or a download cache.
/// </remarks>
public interface IFontResolver
{
    /// <summary>The font for this family and style, or null when there is none.</summary>
    FontSource? Resolve(string family, FontStyle style);
}

/// <summary>
/// A resolver that also knows a family's faces by weight, from 100 (thin) to 900 (black), and finds the nearest one
/// as CSS does (CSS Fonts 4, 5.2): italic faces for italic text if the family has any, then the weight asked for, or
/// the nearest by CSS's order (for 400, 500 then lighter then heavier; lighter ones below 400; heavier above 500).
/// </summary>
public interface IWeightedFontResolver : IFontResolver
{
    /// <summary>The family's face nearest to this weight and style, or null when the family has none.</summary>
    /// <param name="family">The family's name, without regard to case.</param>
    /// <param name="weight">100 to 900: 400 is normal, 700 bold.</param>
    /// <param name="italic">Whether italic (or oblique) is asked for.</param>
    FontSource? Resolve(string family, int weight, bool italic);
}
