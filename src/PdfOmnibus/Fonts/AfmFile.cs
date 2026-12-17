using System.Globalization;

namespace PdfOmnibus.Fonts;

/// <summary>
/// An Adobe Font Metrics file (Adobe Technical Note #5004): the widths, bounding boxes and kerning
/// of a Type 1 font, in glyph space units, 1000 per em (ISO 32000-1, 9.2.4).
/// </summary>
/// <remarks>
/// Only the parts PdfOmnibus uses are read:
/// <code>
/// FontName Helvetica
/// Ascender 718                      (also Descender, CapHeight, XHeight, FontBBox)
/// StartCharMetrics 315
/// C 65 ; WX 667 ; N A ; B 14 0 654 718 ;      code, width, glyph name, bounding box
/// C -1 ; WX 556 ; N eacute ; ...              -1: not in the font's built-in encoding
/// EndCharMetrics
/// StartKernPairs 2705
/// KPX A V -70                                 move V 70 units closer when it follows A
/// EndKernPairs
/// </code>
/// Glyphs are looked up by name, because PDF draws standard fonts with WinAnsiEncoding,
/// not with the AFM's own codes.
/// </remarks>
internal sealed class AfmFile
{
    private readonly Dictionary<string, double> _widths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte> _codes = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Left, string Right), double> _kerning = [];

    private AfmFile()
    {
    }

    public string FontName { get; private set; } = "";

    public double Ascender { get; private set; }

    public double Descender { get; private set; }

    public double CapHeight { get; private set; }

    public double XHeight { get; private set; }

    /// <summary>The box that encloses every glyph: left, bottom, right, top.</summary>
    public (double Left, double Bottom, double Right, double Top) FontBBox { get; private set; }

    public IReadOnlyDictionary<string, double> Widths => _widths;

    /// <summary>Glyph name → code in the font's built-in encoding, for glyphs that have one (C ≥ 0).</summary>
    public IReadOnlyDictionary<string, byte> Codes => _codes;

    public IReadOnlyDictionary<(string Left, string Right), double> Kerning => _kerning;

    public static AfmFile Parse(TextReader reader)
    {
        var afm = new AfmFile();
        double? ascender = null, descender = null, capHeight = null, xHeight = null;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                continue;
            }

            switch (parts[0])
            {
                case "FontName": afm.FontName = parts[1]; break;
                case "Ascender": ascender = Number(parts[1]); break;
                case "Descender": descender = Number(parts[1]); break;
                case "CapHeight": capHeight = Number(parts[1]); break;
                case "XHeight": xHeight = Number(parts[1]); break;
                case "FontBBox": afm.FontBBox = (Number(parts[1]), Number(parts[2]), Number(parts[3]), Number(parts[4])); break;
                case "C": afm.ReadCharMetric(line); break;
                case "KPX": afm._kerning[(parts[1], parts[2])] = Number(parts[3]); break;
            }
        }

        // Symbol and ZapfDingbats give no ascender, descender or heights: fall back to the bounding box.
        afm.Ascender = ascender ?? afm.FontBBox.Top;
        afm.Descender = descender ?? afm.FontBBox.Bottom;
        afm.CapHeight = capHeight ?? afm.Ascender;
        afm.XHeight = xHeight ?? afm.CapHeight / 2;
        return afm;
    }

    // "C 65 ; WX 667 ; N A ; B 14 0 654 718 ;" -> width 667 for glyph "A"
    private void ReadCharMetric(string line)
    {
        double? width = null;
        string? name = null;
        int code = -1;
        foreach (string field in line.Split(';'))
        {
            string[] parts = field.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                continue;
            }

            switch (parts[0])
            {
                case "C": code = (int)Number(parts[1]); break;
                case "WX": width = Number(parts[1]); break;
                case "N": name = parts[1]; break;
            }
        }

        if (name is not null && width is { } w)
        {
            _widths[name] = w;
            if (code is >= 0 and <= 255)
            {
                _codes[name] = (byte)code;
            }
        }
    }

    private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
}
