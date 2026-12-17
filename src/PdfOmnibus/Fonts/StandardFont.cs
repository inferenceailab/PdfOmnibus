using PdfOmnibus.Objects;

namespace PdfOmnibus.Fonts;

/// <summary>
/// The 14 standard Type 1 fonts every PDF viewer has built in (ISO 32000-1, 9.6.2.2), so they need
/// no embedding. The 12 Latin ones cover Western European text (WinAnsiEncoding); Symbol has Greek
/// letters and math signs, ZapfDingbats has dingbats such as ✓ and ✈. Other scripts need an
/// embedded TrueType font (<see cref="PdfFont"/>).
/// </summary>
public enum StandardFont
{
    /// <summary>Helvetica, a sans serif.</summary>
    Helvetica,
    /// <summary>Helvetica Bold.</summary>
    HelveticaBold,
    /// <summary>Helvetica Oblique.</summary>
    HelveticaOblique,
    /// <summary>Helvetica Bold Oblique.</summary>
    HelveticaBoldOblique,
    /// <summary>Times Roman, a serif.</summary>
    TimesRoman,
    /// <summary>Times Bold.</summary>
    TimesBold,
    /// <summary>Times Italic.</summary>
    TimesItalic,
    /// <summary>Times Bold Italic.</summary>
    TimesBoldItalic,
    /// <summary>Courier, a monospaced font.</summary>
    Courier,
    /// <summary>Courier Bold.</summary>
    CourierBold,
    /// <summary>Courier Oblique.</summary>
    CourierOblique,
    /// <summary>Courier Bold Oblique.</summary>
    CourierBoldOblique,

    /// <summary>Greek letters and mathematical symbols, in the font's own encoding (Annex D.5).</summary>
    Symbol,

    /// <summary>ITC Zapf Dingbats: check marks, arrows, stars, hands (Annex D.6).</summary>
    ZapfDingbats,
}

internal static class StandardFonts
{
    /// <summary>The PostScript name the viewer looks up, for example "Helvetica-Bold".</summary>
    public static string PostScriptName(StandardFont font) => font switch
    {
        StandardFont.Helvetica => "Helvetica",
        StandardFont.HelveticaBold => "Helvetica-Bold",
        StandardFont.HelveticaOblique => "Helvetica-Oblique",
        StandardFont.HelveticaBoldOblique => "Helvetica-BoldOblique",
        StandardFont.TimesRoman => "Times-Roman",
        StandardFont.TimesBold => "Times-Bold",
        StandardFont.TimesItalic => "Times-Italic",
        StandardFont.TimesBoldItalic => "Times-BoldItalic",
        StandardFont.Courier => "Courier",
        StandardFont.CourierBold => "Courier-Bold",
        StandardFont.CourierOblique => "Courier-Oblique",
        StandardFont.CourierBoldOblique => "Courier-BoldOblique",
        StandardFont.Symbol => "Symbol",
        StandardFont.ZapfDingbats => "ZapfDingbats",
        _ => throw new ArgumentOutOfRangeException(nameof(font), font, "Unknown standard font."),
    };

    /// <summary>
    /// The font dictionary (ISO 32000-1, 9.6.2):
    /// <c>&lt;&lt; /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding &gt;&gt;</c>.
    /// Symbol and ZapfDingbats get no /Encoding: their built-in encoding applies.
    /// </summary>
    public static PdfDictionary CreateDictionary(StandardFont font)
    {
        var dictionary = new PdfDictionary
        {
            ["Type"] = new PdfName("Font"),
            ["Subtype"] = new PdfName("Type1"),
            ["BaseFont"] = new PdfName(PostScriptName(font)),
        };
        if (!StandardFontEncoding.HasBuiltInEncoding(font))
        {
            dictionary["Encoding"] = new PdfName("WinAnsiEncoding");
        }

        return dictionary;
    }
}
