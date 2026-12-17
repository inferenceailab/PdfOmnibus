namespace PdfOmnibus.Fonts;

/// <summary>
/// The faces of one typeface: regular, bold, italic and bold italic. Text asks for a style and gets the face for it.
/// </summary>
/// <example><code>
/// var noto = new FontFamily(document.EmbedFont(fonts, "Noto Sans"), Bold: document.EmbedFont(fonts, "Noto Sans", FontStyle.Bold));
/// </code></example>
/// <param name="Regular">The regular face.</param>
/// <param name="Bold">The bold face, if the family has one.</param>
/// <param name="Italic">The italic (or oblique) face, if the family has one.</param>
/// <param name="BoldItalic">The bold italic face, if the family has one.</param>
public sealed record FontFamily(Font Regular, Font? Bold = null, Font? Italic = null, Font? BoldItalic = null)
{
    /// <summary>Helvetica, a standard font: Helvetica, Helvetica-Bold, -Oblique and -BoldOblique.</summary>
    public static FontFamily Helvetica { get; } = new(StandardFont.Helvetica, StandardFont.HelveticaBold, StandardFont.HelveticaOblique, StandardFont.HelveticaBoldOblique);

    /// <summary>Times, a standard font: Times-Roman, -Bold, -Italic and -BoldItalic.</summary>
    public static FontFamily Times { get; } = new(StandardFont.TimesRoman, StandardFont.TimesBold, StandardFont.TimesItalic, StandardFont.TimesBoldItalic);

    /// <summary>Courier, a standard font: Courier, Courier-Bold, -Oblique and -BoldOblique.</summary>
    public static FontFamily Courier { get; } = new(StandardFont.Courier, StandardFont.CourierBold, StandardFont.CourierOblique, StandardFont.CourierBoldOblique);

    /// <summary>The face for a style.</summary>
    /// <exception cref="InvalidOperationException">The family has no face for the style: one is never put in for another.</exception>
    public Font this[FontStyle style] => style switch
    {
        FontStyle.Regular => Regular,
        FontStyle.Bold => Bold,
        FontStyle.Italic => Italic,
        _ => BoldItalic,
    } ?? throw new InvalidOperationException($"The font family of {Regular.FontName} has no {style} face.");
}
