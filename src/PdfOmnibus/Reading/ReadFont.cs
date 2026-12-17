using System.Text;
using System.Text.RegularExpressions;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Reading;

/// <summary>
/// A font of a parsed page, as far as reading its text needs (ISO 32000-1, 9.2 to 9.7): how a string splits into
/// character codes, and how wide each code is.
/// </summary>
/// <remarks>
/// <para>A simple font (Type1, TrueType, Type3) has one-byte codes and a /Widths array. The standard 14 fonts
/// may leave /Widths out: their widths then come from the Adobe metrics PdfOmnibus carries, looked up by glyph name
/// through the font's encoding.</para>
/// <para>A composite font (Type0) has codes of one to four bytes, split by its CMap's codespace ranges; the CMap
/// gives each code a CID, and the descendant CIDFont's /W array the CID's width (9.7.4.3).</para>
/// </remarks>
internal sealed partial class ReadFont
{
    private static readonly Dictionary<string, StandardFont> StandardNames = CreateStandardNames();

    private readonly PdfObjectTable _objects;
    private readonly double[] _widths = [];
    private readonly int _firstChar;
    private readonly double _missingWidth;
    private readonly double _scale = 0.001; // glyph space to text space: Type3 fonts set their own
    private readonly StandardFontMetrics? _standard;
    private readonly string?[] _glyphNames = new string?[256];
    private readonly CMap? _cmap;
    private readonly Dictionary<int, double> _cidWidths = [];
    private readonly double _defaultWidth = 1000;
    private readonly Dictionary<int, (double W1, double Vx, double Vy)> _verticalMetrics = [];
    private readonly (double Vy, double W1) _defaultVertical = (880, -1000);
    private readonly CMap? _toUnicode;
    private readonly bool _unicodeCodes; // a UCS-2 or UTF-16 CMap: the codes are the text
    private readonly bool _identityText; // /ToUnicode /Identity-H or -V, a name: the codes are the text too
    private readonly bool _dingbats; // Zapf Dingbats or a font like it: its glyph names are Zapf Dingbats' own

    public ReadFont(PdfDictionary font, PdfObjectTable objects)
    {
        _objects = objects;
        Dictionary = font;
        Subtype = objects.Resolve<PdfName>(font["Subtype"])?.Value ?? "";
        BaseFont = objects.Resolve<PdfName>(font["BaseFont"])?.Value;
        if (objects.Resolve<PdfStream>(font["ToUnicode"]) is { } toUnicode && CMap.Parse(Decoded(toUnicode)) is { HasText: true } parsed)
        {
            _toUnicode = parsed;
        }
        else if (objects.Resolve<PdfName>(font["ToUnicode"])?.Value is "Identity-H" or "Identity-V")
        {
            // Not a CMap stream but a predefined CMap's name, which some writers give: pdf.js and poppler read it as
            // codes that are their own Unicode values.
            _identityText = true;
        }

        if (Subtype == "Type0")
        {
            string? encodingName = objects.Resolve<PdfName>(font["Encoding"])?.Value;
            _unicodeCodes = encodingName is not null && (encodingName.Contains("UCS2", StringComparison.Ordinal) || encodingName.Contains("UTF16", StringComparison.Ordinal));
            _cmap = ReadCMap(objects.Resolve<PdfObject>(font["Encoding"]));
            PdfDictionary? descendant = objects.Resolve<PdfDictionary>(objects.Resolve<PdfArray>(font["DescendantFonts"]) is { Count: > 0 } kids ? kids[0] : null);
            _defaultWidth = Number(descendant?["DW"]) ?? 1000;
            ReadCidWidths(objects.Resolve<PdfArray>(descendant?["W"]));
            Vertical = IsVertical(objects.Resolve<PdfObject>(font["Encoding"]));
            if (Vertical)
            {
                if (objects.Resolve<PdfArray>(descendant?["DW2"]) is { Count: 2 } dw2 && Number(dw2[0]) is double vy && Number(dw2[1]) is double w1)
                {
                    _defaultVertical = (vy, w1);
                }

                ReadVerticalMetrics(objects.Resolve<PdfArray>(descendant?["W2"]));
            }

            ReadVerticalExtent(objects.Resolve<PdfDictionary>(descendant?["FontDescriptor"]), null, null);
            return;
        }

        _firstChar = (int)(Number(font["FirstChar"]) ?? 0);
        _widths = [.. (objects.Resolve<PdfArray>(font["Widths"]) ?? []).Select(width => Number(width) ?? 0)];
        _missingWidth = Number(objects.Resolve<PdfDictionary>(font["FontDescriptor"])?["MissingWidth"]) ?? 0;
        if (Subtype == "Type3" && objects.Resolve<PdfArray>(font["FontMatrix"]) is { Count: 6 } matrix)
        {
            _scale = Number(matrix[0]) ?? 0.001;
        }

        StandardFont? standard = BaseFont is { } name && StandardNames.TryGetValue(WithoutSubsetTag(name), out StandardFont found) ? found : null;
        _standard = standard is { } metrics ? StandardFontMetrics.For(metrics) : null;
        _dingbats = standard is StandardFont.ZapfDingbats || (BaseFont?.Contains("Dingbats", StringComparison.OrdinalIgnoreCase) ?? false);
        _glyphNames = GlyphNames(font, standard);
        ReadVerticalExtent(objects.Resolve<PdfDictionary>(font["FontDescriptor"]), _standard, objects.Resolve<PdfArray>(font["FontBBox"]));
    }

    // Ascent and descent (9.8.1): the font descriptor's, else Adobe's metrics for a standard font, else the font's
    // bounding box (a Type3 font's own /FontBBox), else 0.8 and -0.2 of the size. Values with the wrong sign, as
    // some producers write them, are turned around.
    private void ReadVerticalExtent(PdfDictionary? descriptor, StandardFontMetrics? standard, PdfArray? type3Box)
    {
        double? ascent = Number(descriptor?["Ascent"]), descent = Number(descriptor?["Descent"]);
        if (ascent is null or 0 && standard is not null)
        {
            (ascent, descent) = (standard.Ascender, standard.Descender);
        }

        if ((ascent is null or 0) && (_objects.Resolve<PdfArray>(descriptor?["FontBBox"]) ?? type3Box) is { Count: 4 } box
            && Number(box[1]) is double bottom && Number(box[3]) is double top && top > bottom)
        {
            (ascent, descent) = (top, bottom);
        }

        if (ascent is double a && a != 0)
        {
            Ascent = Math.Abs(a) * _scale;
            Descent = -Math.Abs(descent ?? 0) * _scale;
        }
    }

    /// <summary>
    /// The text a code stands for (9.10.2): what the font's ToUnicode CMap says; else, for a composite font with a
    /// UCS-2 or UTF-16 CMap, the code itself; else, for a simple font, the Unicode of the glyph name the encoding
    /// gives it (with /Differences, through the Adobe Glyph List); else the code as a character, as viewers do.
    /// A composite font with neither ToUnicode nor a Unicode CMap gives nothing: its codes say no more than glyphs.
    /// </summary>
    public string Unicode(int code, int length)
    {
        if (_toUnicode?.Text(code, length) is { } mapped)
        {
            return mapped;
        }

        if (_identityText)
        {
            return ((char)code).ToString();
        }

        if (_cmap is not null)
        {
            if (_unicodeCodes)
            {
                return ((char)code).ToString();
            }

            // No ToUnicode: an embedded TrueType program's own cmap, turned around, still says which character
            // each glyph is. The code's CID selects the glyph through /CIDToGIDMap (9.7.4.2).
            return _cmap.Cid(code, length) is int cid && GlyphToCharacter().TryGetValue(GlyphOf(cid), out int character)
                ? char.ConvertFromUtf32(character)
                : "";
        }

        return code < 256 && _glyphNames[code] is { } name && GlyphList.ToUnicode(name, _dingbats) is { } text ? text : ((char)code).ToString();
    }

    public PdfDictionary Dictionary { get; }

    /// <summary>How far glyphs rise above the baseline, in text space for a font size of 1 (9.8.1).</summary>
    public double Ascent { get; private set; } = 0.8;

    /// <summary>How far glyphs reach below the baseline, negative, in text space for a font size of 1.</summary>
    public double Descent { get; private set; } = -0.2;

    public string Subtype { get; }

    public string? BaseFont { get; }

    public bool IsComposite => _cmap is not null;

    /// <summary>The character codes of a string: one byte each for a simple font, as the CMap says for a composite one.</summary>
    public List<(int Code, int Length)> Codes(ReadOnlySpan<byte> bytes)
    {
        if (_cmap is not null)
        {
            return _cmap.Split(bytes);
        }

        var codes = new List<(int Code, int Length)>(bytes.Length);
        foreach (byte b in bytes)
        {
            codes.Add((b, 1));
        }

        return codes;
    }

    /// <summary>
    /// Whether the font writes top to bottom (9.7.4.3): a composite font whose CMap has writing mode 1, such as
    /// Identity-V. Its glyphs then stand on their position vector and move the text position down.
    /// </summary>
    public bool Vertical { get; }

    /// <summary>
    /// A code's vertical metrics in text space for a font size of 1 (9.7.4.3): how far it moves the text position
    /// down (W1, negative), and its position vector, from the glyph's origin to where it stands on the vertical line.
    /// /W2 gives them per CID; otherwise /DW2's (880 and -1000 by default), the vector's x half the glyph's width.
    /// </summary>
    public (double W1, double Vx, double Vy) VerticalMetrics(int code, int length)
    {
        int? cid = _cmap?.Cid(code, length);
        if (cid is int c && _verticalMetrics.TryGetValue(c, out var metrics))
        {
            return (metrics.W1 * _scale, metrics.Vx * _scale, metrics.Vy * _scale);
        }

        return (_defaultVertical.W1 * _scale, Width(code, length) / 2, _defaultVertical.Vy * _scale);
    }

    // Writing mode 1: a predefined CMap's name ending in -V, or an embedded CMap that says /WMode 1 (9.7.5.4).
    private bool IsVertical(PdfObject? encoding) => encoding switch
    {
        PdfName name => name.Value.EndsWith("-V", StringComparison.Ordinal),
        PdfStream stream => Number(stream.Dictionary["WMode"]) == 1
            || System.Text.RegularExpressions.Regex.IsMatch(System.Text.Encoding.Latin1.GetString(Decoded(stream)), @"/WMode\s+1\s+def")
            || IsVertical(_objects.Resolve<PdfObject>(stream.Dictionary["UseCMap"])),
        _ => false,
    };

    // /W2 (9.7.4.3): "c [w1 vx vy w1 vx vy ...]" for consecutive CIDs from c; "first last w1 vx vy" for a range.
    private void ReadVerticalMetrics(PdfArray? metrics)
    {
        for (int i = 0; metrics is not null && i < metrics.Count;)
        {
            if (Number(metrics[i]) is not double first)
            {
                break;
            }

            if (i + 1 < metrics.Count && _objects.Resolve<PdfArray>(metrics[i + 1]) is { } each)
            {
                for (int k = 0; k + 2 < each.Count; k += 3)
                {
                    _verticalMetrics[(int)first + (k / 3)] = (Number(each[k]) ?? _defaultVertical.W1, Number(each[k + 1]) ?? 0, Number(each[k + 2]) ?? _defaultVertical.Vy);
                }

                i += 2;
            }
            else if (i + 4 < metrics.Count && Number(metrics[i + 1]) is double last && Number(metrics[i + 2]) is double w1
                && Number(metrics[i + 3]) is double vx && Number(metrics[i + 4]) is double vy)
            {
                for (int cid = (int)first; cid <= (int)last && cid - (int)first < 65536; cid++)
                {
                    _verticalMetrics[cid] = (w1, vx, vy);
                }

                i += 5;
            }
            else
            {
                break;
            }
        }
    }

    /// <summary>A code's width in text space for a font size of 1.</summary>
    public double Width(int code, int length)
    {
        if (_cmap is not null)
        {
            int? cid = _cmap.Cid(code, length);
            return (cid is int c && _cidWidths.TryGetValue(c, out double width) ? width : _defaultWidth) * _scale;
        }

        int index = code - _firstChar;
        if (index >= 0 && index < _widths.Length)
        {
            return _widths[index] * _scale;
        }

        if (_standard is not null && _glyphNames[code] is { } glyph && _standard.Afm.Widths.TryGetValue(glyph, out double standardWidth))
        {
            return standardWidth * _scale;
        }

        return _missingWidth * _scale;
    }

    private Dictionary<int, int>? _glyphToCharacter;

    // The descendant CIDFontType2's embedded TrueType program, its Unicode cmap turned around, read once and only
    // when needed. A program PdfOmnibus can't read gives no characters.
    private Dictionary<int, int> GlyphToCharacter()
    {
        if (_glyphToCharacter is not null)
        {
            return _glyphToCharacter;
        }

        _glyphToCharacter = [];
        PdfDictionary? descendant = Descendant();
        if (_objects.Resolve<PdfStream>(_objects.Resolve<PdfDictionary>(descendant?["FontDescriptor"])?["FontFile2"]) is { } program)
        {
            try
            {
                foreach (var (character, glyph) in Fonts.TrueType.TrueTypeFont.Parse(program.GetDecodedData()).CharacterToGlyph.OrderBy(m => m.Key))
                {
                    _glyphToCharacter.TryAdd(glyph, character); // the lowest code point of a glyph mapped from several
                }
            }
            catch (Exception e) when (e is FormatException or NotSupportedException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or InvalidDataException)
            {
                // a program PdfOmnibus can't read
            }
        }

        return _glyphToCharacter;
    }

    // A CID's glyph: the same number with /CIDToGIDMap /Identity (the default), else the two bytes at 2 × CID in its stream.
    private int GlyphOf(int cid)
    {
        if (_objects.Resolve<PdfStream>(Descendant()?["CIDToGIDMap"]) is not { } map)
        {
            return cid;
        }

        _cidToGid ??= Decoded(map);
        return 2 * cid + 1 < _cidToGid.Length ? (_cidToGid[2 * cid] << 8) | _cidToGid[(2 * cid) + 1] : 0;
    }

    private byte[]? _cidToGid;

    private PdfDictionary? Descendant() =>
        _objects.Resolve<PdfDictionary>(_objects.Resolve<PdfArray>(Dictionary["DescendantFonts"]) is { Count: > 0 } kids ? kids[0] : null);

    // The CMap of /Encoding: Identity-H and -V, or an embedded CMap stream. Other predefined CMaps (the CJK ones)
    // aren't included in PdfOmnibus: their codes are read as two bytes, which most of them use.
    private CMap ReadCMap(PdfObject? encoding) => encoding switch
    {
        PdfStream stream => CMap.Parse(Decoded(stream), name => name.StartsWith("Identity", StringComparison.Ordinal) ? CMap.Identity : null) is { HasCodespaces: true } parsed
            ? parsed
            : CMap.Identity,
        _ => CMap.Identity,
    };

    // /W (9.7.4.3): "c [w1 w2 ...]" gives consecutive CIDs from c their widths; "first last w" gives a range one.
    private void ReadCidWidths(PdfArray? widths)
    {
        if (widths is null)
        {
            return;
        }

        for (int i = 0; i < widths.Count;)
        {
            if (Number(widths[i]) is not double first)
            {
                break;
            }

            if (i + 1 < widths.Count && _objects.Resolve<PdfArray>(widths[i + 1]) is { } each)
            {
                for (int k = 0; k < each.Count; k++)
                {
                    _cidWidths[(int)first + k] = Number(each[k]) ?? _defaultWidth;
                }

                i += 2;
            }
            else if (i + 2 < widths.Count && Number(widths[i + 1]) is double last && Number(widths[i + 2]) is double width)
            {
                for (int cid = (int)first; cid <= (int)last && cid - (int)first < 65536; cid++)
                {
                    _cidWidths[cid] = width;
                }

                i += 3;
            }
            else
            {
                break;
            }
        }
    }

    // A simple font's glyph names (9.6.6): its built-in encoding, or the named base encoding, and /Differences on
    // top. Symbol and ZapfDingbats have their own; an embedded Type 1 program says its own in its cleartext part
    // (TeX's fonts put ligatures and math symbols where StandardEncoding has none). Other fonts' built-in encoding
    // is taken to be StandardEncoding, as the spec says for nonsymbolic fonts.
    private string?[] GlyphNames(PdfDictionary font, StandardFont? standard)
    {
        bool symbolic = standard is StandardFont.Symbol or StandardFont.ZapfDingbats;
        string?[] builtIn = symbolic ? SimpleEncodings.BuiltIn(standard!.Value) : Type1Encoding(font) ?? SimpleEncodings.Standard;
        PdfObject? encoding = _objects.Resolve<PdfObject>(font["Encoding"]);
        string? baseName = encoding switch
        {
            PdfName name => name.Value,
            PdfDictionary dictionary => _objects.Resolve<PdfName>(dictionary["BaseEncoding"])?.Value,
            _ => null,
        };
        string?[] names = [.. (symbolic ? null : SimpleEncodings.Named(baseName)) ?? builtIn];
        if (encoding is PdfDictionary withDifferences && _objects.Resolve<PdfArray>(withDifferences["Differences"]) is { } differences)
        {
            ApplyDifferences(names, differences, _objects);
        }

        return names;
    }

    // An embedded Type 1 program's /Encoding (Adobe Type 1 Font Format, 10.3): an array set up with "dup code /name
    // put" in the cleartext part, before "eexec"; null when it is StandardEncoding, or there is no such program.
    private string?[]? Type1Encoding(PdfDictionary font)
    {
        if (_objects.Resolve<PdfStream>(_objects.Resolve<PdfDictionary>(font["FontDescriptor"])?["FontFile"]) is not { } program)
        {
            return null;
        }

        string text = Encoding.Latin1.GetString(Decoded(program));
        int eexec = text.IndexOf("eexec", StringComparison.Ordinal);
        int start = text.IndexOf("/Encoding", StringComparison.Ordinal);
        if (start < 0 || (eexec >= 0 && start > eexec))
        {
            return null;
        }

        string part = text[start..(eexec >= 0 ? eexec : text.Length)];
        if (part.AsSpan("/Encoding".Length).TrimStart().StartsWith("StandardEncoding", StringComparison.Ordinal))
        {
            return null;
        }

        var names = new string?[256];
        bool any = false;
        foreach (Match entry in EncodingEntry().Matches(part))
        {
            if (int.TryParse(entry.Groups[1].ValueSpan, out int code) && code is >= 0 and < 256)
            {
                names[code] = entry.Groups[2].Value;
                any = true;
            }
        }

        return any ? names : null;
    }

#if NET
    [GeneratedRegex(EncodingEntryPattern)]
    private static partial Regex EncodingEntry();
#else
    private static readonly Regex EncodingEntryRegex = new(EncodingEntryPattern, RegexOptions.Compiled);

    private static Regex EncodingEntry() => EncodingEntryRegex;
#endif

    private const string EncodingEntryPattern = @"dup\s+(\d+)\s*/([^\s/\[\]{}()<>%]+)\s+put";

    /// <summary>/Differences (9.6.6.1): a code, then the names of the glyphs from that code on, then another code ...</summary>
    public static void ApplyDifferences(string?[] names, PdfArray differences, PdfObjectTable objects)
    {
        int code = 0;
        foreach (PdfObject item in differences)
        {
            switch (objects.Resolve<PdfObject>(item))
            {
                case PdfNumber number:
                    code = (int)number.ToDouble();
                    break;
                case PdfName name when code is >= 0 and < 256:
                    names[code++] = name.Value;
                    break;
            }
        }
    }

    private static byte[] Decoded(PdfStream stream)
    {
        try
        {
            return stream.GetDecodedData();
        }
        catch (Exception e) when (e is FormatException or NotSupportedException)
        {
            return [];
        }
    }

    private double? Number(PdfObject? value) => _objects.Resolve<PdfNumber>(value)?.ToDouble();

    // A subset's name starts with six capital letters and a plus sign (9.6.4): ABCDEF+Helvetica.
    internal static string WithoutSubsetTag(string name) =>
        name.Length > 7 && name[6] == '+' && name[..6].All(char.IsAsciiLetterUpper) ? name[7..] : name;

    // The standard 14 names, and the names files often give them: Arial for Helvetica, Times New Roman, Courier New.
    private static Dictionary<string, StandardFont> CreateStandardNames()
    {
        var names = Enum.GetValues<StandardFont>().ToDictionary(StandardFonts.PostScriptName, font => font, StringComparer.Ordinal);
        (string Family, StandardFont Regular, StandardFont Bold, StandardFont Italic, StandardFont BoldItalic)[] families =
        [
            ("Arial", StandardFont.Helvetica, StandardFont.HelveticaBold, StandardFont.HelveticaOblique, StandardFont.HelveticaBoldOblique),
            ("Helvetica", StandardFont.Helvetica, StandardFont.HelveticaBold, StandardFont.HelveticaOblique, StandardFont.HelveticaBoldOblique),
            ("TimesNewRoman", StandardFont.TimesRoman, StandardFont.TimesBold, StandardFont.TimesItalic, StandardFont.TimesBoldItalic),
            ("CourierNew", StandardFont.Courier, StandardFont.CourierBold, StandardFont.CourierOblique, StandardFont.CourierBoldOblique),
        ];
        foreach (var (family, regular, bold, italic, boldItalic) in families)
        {
            names.TryAdd(family, regular);
            names.TryAdd($"{family},Bold", bold);
            names.TryAdd($"{family},Italic", italic);
            names.TryAdd($"{family},BoldItalic", boldItalic);
        }

        names.TryAdd("ArialMT", StandardFont.Helvetica);
        names.TryAdd("Arial-BoldMT", StandardFont.HelveticaBold);
        names.TryAdd("Arial-ItalicMT", StandardFont.HelveticaOblique);
        names.TryAdd("Arial-BoldItalicMT", StandardFont.HelveticaBoldOblique);
        names.TryAdd("TimesNewRomanPSMT", StandardFont.TimesRoman);
        names.TryAdd("TimesNewRomanPS-BoldMT", StandardFont.TimesBold);
        names.TryAdd("TimesNewRomanPS-ItalicMT", StandardFont.TimesItalic);
        names.TryAdd("TimesNewRomanPS-BoldItalicMT", StandardFont.TimesBoldItalic);
        names.TryAdd("CourierNewPSMT", StandardFont.Courier);
        names.TryAdd("CourierNewPS-BoldMT", StandardFont.CourierBold);
        return names;
    }
}
