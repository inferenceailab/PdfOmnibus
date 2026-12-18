using PdfOmnibus.Fonts;

namespace PdfOmnibus.Fo;

/// <summary>
/// Picks the font for a <c>font-family</c> list and a weight and style (XSL 1.1, 7.9.2), and embeds it in the
/// document once: each family in turn, through the resolvers (installed fonts, a registry of files), its nearest face
/// to the weight and style when it lacks the one asked for, then the standard fonts by name, then the generic families
/// (serif, sans-serif, monospace) as standard fonts. For characters the first family's font lacks, the families after
/// it are tried in turn (<see cref="SelectAll"/>).
/// </summary>
/// <remarks>
/// A list that names nothing available falls back to Helvetica in the same style, with a warning: XSL-FO asks for
/// a fallback rather than an error, as viewers and other formatters do.
/// </remarks>
public sealed class FoFontSelector
{
    private readonly PdfDocument _document;
    private readonly IFontResolver[] _resolvers;
    private readonly Dictionary<string, PdfFont> _embedded = new(StringComparer.Ordinal);
    private readonly List<string> _warnings = [];

    /// <summary>Fonts for a document, found through these resolvers in order.</summary>
    public FoFontSelector(PdfDocument document, params IEnumerable<IFontResolver> resolvers)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
        _resolvers = [.. resolvers ?? []];
    }

    /// <summary>The families that weren't found, each once.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>
    /// What each generic family is when a resolver has it (serif, sans-serif, monospace, and others CSS names), before
    /// the standard fonts. Default: Times New Roman, Arial and Courier New, as Antenna House picks them on Windows.
    /// </summary>
    public IReadOnlyDictionary<string, string> GenericFamilies { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["serif"] = "Times New Roman",
        ["sans-serif"] = "Arial",
        ["monospace"] = "Courier New",
    };

    /// <summary>The font for the first family in the list that is available in this style.</summary>
    /// <param name="families">A font-family value: names, quoted or not, separated by commas.</param>
    /// <param name="style">Regular, bold, italic or both.</param>
    public Font Select(string families, FontStyle style) =>
        Select(families, style.HasFlag(FontStyle.Bold) ? 700 : 400, style.HasFlag(FontStyle.Italic));

    /// <summary>
    /// The font for the first family in the list that is available, its face the nearest to this weight and style: a
    /// family without the face asked for gives its nearest one (CSS Fonts 4, 5.2), as WeasyPrint draws it, with a
    /// warning; only a family that isn't there at all gives way to the next.
    /// </summary>
    /// <param name="families">A font-family value: names, quoted or not, separated by commas.</param>
    /// <param name="weight">100 to 900: 400 is normal, 700 bold.</param>
    /// <param name="italic">Whether italic is asked for.</param>
    public Font Select(string families, int weight, bool italic) => SelectAll(families, weight, italic)[0];

    /// <summary>
    /// The fonts of every family in the list that is available, in its order, then the font standing in when none
    /// is: for text the first can't show, the first after it that can (font fallback per character, CSS Fonts 4, 5.2).
    /// </summary>
    public IReadOnlyList<Font> SelectAll(string families, int weight, bool italic)
    {
        ArgumentNullException.ThrowIfNull(families);
        if (_lists.TryGetValue((families, weight, italic), out List<Font>? cached))
        {
            return cached;
        }

        var fonts = new List<Font>();
        string[] names = [.. families.Split(',').Select(name => name.Trim().Trim('"', '\'').Trim()).Where(name => name.Length > 0)];
        foreach (string name in names)
        {
            if (Find(name, weight, italic) is { } font && !fonts.Contains(font))
            {
                fonts.Add(font);
            }
        }

        FontStyle style = Style(weight, italic);
        bool found = fonts.Count > 0;

        // For characters none of them has, the generic families' fonts where a resolver has them, as browsers fall
        // back to the fonts installed: list markers, symbols.
        foreach (string generic in new[] { "sans-serif", "serif" })
        {
            if (GenericFamilies.TryGetValue(generic, out string? mapped) && Resolved(mapped, weight, italic) is { } font && !fonts.Contains(font))
            {
                fonts.Add(font);
            }
        }

        if (!found)
        {
            Warn($"No font for \"{families}\" in {style}; Helvetica stands in.");
        }

        Font standIn = Standard("sans-serif", style)!;
        if (!fonts.Contains(standIn))
        {
            fonts.Add(standIn);
        }

        _lists[(families, weight, italic)] = fonts;
        return fonts;
    }

    private readonly Dictionary<(string Families, int Weight, bool Italic), List<Font>> _lists = [];

    private static FontStyle Style(int weight, bool italic) => (weight >= 600 ? FontStyle.Bold : FontStyle.Regular) | (italic ? FontStyle.Italic : FontStyle.Regular);

    // One family's font: through the resolvers (by weight where they know weights, else the style asked for, then the
    // nearest the family has), then the standard fonts by name; null when nothing has the family.
    private Font? Find(string name, int weight, bool italic)
    {
        FontStyle style = Style(weight, italic);
        string[] candidates = GenericFamilies.TryGetValue(name, out string? mapped) ? [name, mapped] : [name];
        foreach (string candidate in candidates)
        {
            foreach (IFontResolver resolver in _resolvers)
            {
                if (resolver is IWeightedFontResolver weighted && weighted.Resolve(candidate, weight, italic) is { } nearest)
                {
                    if (weight is 400 or 700 && resolver.Resolve(candidate, style) is null)
                    {
                        Warn($"\"{candidate}\" has no {style} face; its nearest one stands in.");
                    }

                    return Embed(nearest);
                }
            }

            foreach (FontStyle face in Nearest(style))
            {
                foreach (IFontResolver resolver in _resolvers)
                {
                    if (resolver.Resolve(candidate, face) is { } source)
                    {
                        if (face != style)
                        {
                            Warn($"\"{candidate}\" has no {style} face; its {face} one stands in.");
                        }

                        return Embed(source);
                    }
                }
            }
        }

        return Standard(name, style);
    }

    // A family's font through the resolvers only, null without it: not the standard fonts.
    private Font? Resolved(string family, int weight, bool italic)
    {
        foreach (IFontResolver resolver in _resolvers)
        {
            if ((resolver is IWeightedFontResolver weighted ? weighted.Resolve(family, weight, italic) : resolver.Resolve(family, Style(weight, italic))) is { } source)
            {
                return Embed(source);
            }
        }

        return null;
    }

    // The faces to try for a style, the nearest first (CSS Fonts 4, 5.2): italic before upright, then the weight.
    private static FontStyle[] Nearest(FontStyle style) => style switch
    {
        FontStyle.BoldItalic => [FontStyle.BoldItalic, FontStyle.Italic, FontStyle.Bold, FontStyle.Regular],
        FontStyle.Italic => [FontStyle.Italic, FontStyle.BoldItalic, FontStyle.Regular, FontStyle.Bold],
        FontStyle.Bold => [FontStyle.Bold, FontStyle.Regular, FontStyle.BoldItalic, FontStyle.Italic],
        _ => [FontStyle.Regular, FontStyle.Bold, FontStyle.Italic, FontStyle.BoldItalic],
    };

    /// <summary>Adds a warning, once.</summary>
    internal void Warn(string message)
    {
        if (!_warnings.Contains(message))
        {
            _warnings.Add(message);
        }
    }

    private PdfFont Embed(FontSource source)
    {
        string key = $"{source.Description}#{source.FaceIndex}";
        if (source.Description.Length == 0 || !_embedded.TryGetValue(key, out PdfFont? font))
        {
            font = _document.EmbedFont(source);
            if (source.Description.Length > 0)
            {
                _embedded[key] = font;
            }
        }

        return font;
    }

    // The standard 14 by family name (Helvetica, Times, Courier and their PostScript names), and the generic
    // families: serif as Times, sans-serif as Helvetica, monospace as Courier.
    private static Font? Standard(string name, FontStyle style)
    {
        string family = name.ToLowerInvariant() switch
        {
            "helvetica" or "sans-serif" => "Helvetica",
            "times" or "times-roman" or "times roman" or "serif" => "Times",
            "courier" or "monospace" => "Courier",
            "symbol" => "Symbol",
            "zapfdingbats" or "zapf dingbats" => "ZapfDingbats",
            _ => "",
        };
        bool bold = style.HasFlag(FontStyle.Bold), italic = style.HasFlag(FontStyle.Italic);
        StandardFont? font = family switch
        {
            "Helvetica" => bold ? (italic ? StandardFont.HelveticaBoldOblique : StandardFont.HelveticaBold) : italic ? StandardFont.HelveticaOblique : StandardFont.Helvetica,
            "Times" => bold ? (italic ? StandardFont.TimesBoldItalic : StandardFont.TimesBold) : italic ? StandardFont.TimesItalic : StandardFont.TimesRoman,
            "Courier" => bold ? (italic ? StandardFont.CourierBoldOblique : StandardFont.CourierBold) : italic ? StandardFont.CourierOblique : StandardFont.Courier,
            "Symbol" => StandardFont.Symbol,
            "ZapfDingbats" => StandardFont.ZapfDingbats,
            _ => null,
        };
        return font is { } value ? (Font)value : null;
    }
}
