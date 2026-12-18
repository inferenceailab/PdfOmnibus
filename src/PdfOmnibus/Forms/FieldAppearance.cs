using System.Globalization;
using System.Text;
using PdfOmnibus.Fonts;
using PdfOmnibus.Fonts.TrueType;
using PdfOmnibus.IO;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;
using PdfOmnibus.Text;

namespace PdfOmnibus.Forms;

/// <summary>
/// Draws a text or choice widget's normal appearance for its value (ISO 32000-1, 12.7.3.3, 12.5.5): the
/// background and border its /MK and /BS ask for, then the text between <c>/Tx BMC</c> and <c>EMC</c>, clipped to
/// the inside of the border, in the font and color of its /DA.
/// </summary>
/// <remarks>
/// <para><b>Font:</b> the /DA font from the form's /DR, when it is a simple font that isn't a subset and its encoding
/// has every character; else Helvetica (WinAnsiEncoding); else the first of <see cref="PdfForm.FallbackFonts"/> with
/// a glyph for every character, embedded, unless the text runs right to left or needs shaping. Text none can show
/// isn't drawn: the caller sets /NeedAppearances so viewers draw it.</para>
/// <para><b>Size:</b> the /DA size; 0 means automatic. One line then fits the height and the width; several lines
/// start at 12 points and shrink until they fit; a list box uses 12.</para>
/// <para><b>Layout:</b> one line is centered vertically and aligned as /Q says, 2 points in from the border; a comb
/// field puts each character in the middle of its cell; several lines wrap at spaces, from the top; a list box
/// shows its options from /TI down, the chosen ones on Acrobat's blue.</para>
/// <para><b>Rotation:</b> /MK /R turns the appearance by 90, 180 or 270 degrees with its /Matrix (12.5.6.19).</para>
/// </remarks>
internal static class FieldAppearance
{
    private const double Padding = 2;
    private const double AutoSizeStart = 12;
    private const double MinSize = 4;

    /// <summary>What a widget shows: text (on one line, several, or in comb cells), or the options of a list box.</summary>
    public sealed record Text(
        string Value, bool Multiline, int? Comb, IReadOnlyList<string>? List = null, ISet<int>? Selected = null, int TopIndex = 0);

    /// <summary>
    /// Gives the widget a new normal appearance showing the text. False when no font can show it: the widget then
    /// has no normal appearance left, so no viewer shows the old value.
    /// </summary>
    public static bool Draw(PdfField field, PdfDictionary widget, Text text)
    {
        PdfObjectTable objects = field.Form.Objects;
        if (objects.Resolve<PdfArray>(widget["Rect"]) is not { Count: 4 } rect || rect.Select(objects.Resolve<PdfNumber>).ToList() is not [{ } a, { } b, { } c, { } d])
        {
            return true; // nowhere to draw
        }

        double width = Math.Abs(c.ToDouble() - a.ToDouble()), height = Math.Abs(d.ToDouble() - b.ToDouble());
        PdfDictionary? mk = objects.Resolve<PdfDictionary>(widget["MK"]);
        int rotation = (int)((((objects.Resolve<PdfNumber>(mk?["R"])?.ToDouble() ?? 0) % 360) + 360) % 360);
        if (rotation is 90 or 270)
        {
            (width, height) = (height, width);
        }

        var da = DefaultAppearance.Parse(field.DefaultAppearance(widget));
        string[] lines = text.List is { } list ? [.. list] : [text.Value];
        FieldFont? font = FieldFont.For(field.Form, da.Font, lines);
        if (font is null)
        {
            objects.Resolve<PdfDictionary>(widget["AP"])?.Remove("N");
            return false;
        }

        var content = new StringBuilder();
        double inset = DrawBorder(content, objects, widget, mk, width, height);
        if (text.Comb is int cells && inset > 1 && objects.Resolve<PdfName>(objects.Resolve<PdfDictionary>(widget["BS"])?["S"])?.Value is null or "S" or "D")
        {
            // Lines between a comb field's cells, in the border's color and width, as Acrobat draws them.
            for (int i = 1; i < cells; i++)
            {
                content.Append(CultureInfo.InvariantCulture, $"{N(width * i / cells)} 0 m {N(width * i / cells)} {N(height)} l S\n");
            }
        }

        content.Append("/Tx BMC\nq\n");
        content.Append(CultureInfo.InvariantCulture, $"{N(inset)} {N(inset)} {N(width - (2 * inset))} {N(height - (2 * inset))} re W n\n");
        if (text.List is not null)
        {
            DrawList(content, font, da, text, width, height, inset);
        }
        else
        {
            DrawText(content, font, da, text, field.WidgetAlignment(widget), width, height, inset);
        }

        content.Append("Q\nEMC\n");

        var stream = new PdfStream(Encoding.Latin1.GetBytes(content.ToString()), new PdfDictionary
        {
            ["Type"] = new PdfName("XObject"),
            ["Subtype"] = new PdfName("Form"),
            ["BBox"] = PdfArray.FromNumbers(0, 0, width, height),
            ["Resources"] = new PdfDictionary { ["Font"] = new PdfDictionary { [font.Name] = font.Reference } },
        });
        if (rotation != 0)
        {
            // The rotated box is fitted into /Rect (Algorithm 8.1), so the matrix needs no translation.
            stream.Dictionary["Matrix"] = rotation switch
            {
                90 => PdfArray.FromNumbers(0, 1, -1, 0, 0, 0),
                180 => PdfArray.FromNumbers(-1, 0, 0, -1, 0, 0),
                _ => PdfArray.FromNumbers(0, -1, 1, 0, 0, 0),
            };
        }

        if (field.Form.Document.CompressContent)
        {
            stream.CompressFlate();
        }

        widget["AP"] = new PdfDictionary { ["N"] = objects.Add(stream) };
        return true;
    }

    /// <summary>
    /// A visible signature's appearance: its border and background, and the lines saying who signed and when, in
    /// Helvetica, as large as fits up to 10 points. An invisible signature (no area) gets none.
    /// </summary>
    public static void DrawSignature(PdfForm form, PdfDictionary widget, IReadOnlyList<string> lines)
    {
        PdfObjectTable objects = form.Objects;
        if (objects.Resolve<PdfArray>(widget["Rect"]) is not { Count: 4 } rect || rect.Select(objects.Resolve<PdfNumber>).ToList() is not [{ } a, { } b, { } c, { } d])
        {
            return;
        }

        double width = Math.Abs(c.ToDouble() - a.ToDouble()), height = Math.Abs(d.ToDouble() - b.ToDouble());
        if (width <= 0 || height <= 0)
        {
            return;
        }

        // Text Helvetica can't show (a signer's name in Greek, say) shows as question marks: the signature
        // dictionary holds the real name.
        List<string> shown = [.. lines.Select(line => string.Concat(line.Select(ch => ch < 0x80 ? ch : '?')))];
        FieldFont font = FieldFont.For(form, "Helv", shown)!;
        var content = new StringBuilder();
        double inset = DrawBorder(content, objects, widget, objects.Resolve<PdfDictionary>(widget["MK"]), width, height) + 1;
        double leading = 1.15;
        double size = Math.Min(10, (height - (2 * inset)) / (Math.Max(1, shown.Count) * leading));
        double widest = shown.Select(font.Width).DefaultIfEmpty(0).Max(); // an empty field: its box alone
        if (widest > 0)
        {
            size = Math.Max(MinSize / 2, Math.Min(size, (width - (2 * inset)) / widest));
        }

        if (shown.Count > 0)
        {
            content.Append(CultureInfo.InvariantCulture, $"q {N(inset)} {N(inset)} {N(width - (2 * inset))} {N(height - (2 * inset))} re W n\nBT\n/{font.Name.Value} {N(size)} Tf\n0 g\n");
            double y = height - inset - (font.Ascent * size);
            foreach (string line in shown)
            {
                content.Append(CultureInfo.InvariantCulture, $"1 0 0 1 {N(inset)} {N(y)} Tm {font.Show(line)} Tj\n");
                y -= leading * size;
            }

            content.Append("ET\nQ\n");
        }
        var stream = new PdfStream(Encoding.Latin1.GetBytes(content.ToString()), new PdfDictionary
        {
            ["Type"] = new PdfName("XObject"),
            ["Subtype"] = new PdfName("Form"),
            ["BBox"] = PdfArray.FromNumbers(0, 0, width, height),
            ["Resources"] = new PdfDictionary { ["Font"] = new PdfDictionary { [font.Name] = font.Reference } },
        });
        widget["AP"] = new PdfDictionary { ["N"] = objects.Add(stream) };
    }

    // Background (/MK /BG), then border (/MK /BC, as wide as /BS /W or /Border says, solid, dashed or underlined).
    // Returns how far in the text area starts: past the border, twice its width for beveled and inset ones.
    internal static double DrawBorder(StringBuilder content, PdfObjectTable objects, PdfDictionary widget, PdfDictionary? mk, double width, double height)
    {
        PdfDictionary? bs = objects.Resolve<PdfDictionary>(widget["BS"]);
        double border = objects.Resolve<PdfNumber>(bs?["W"])?.ToDouble()
            ?? (objects.Resolve<PdfArray>(widget["Border"]) is { Count: >= 3 } array ? objects.Resolve<PdfNumber>(array[2])?.ToDouble() : null)
            ?? 1;
        string style = objects.Resolve<PdfName>(bs?["S"])?.Value ?? "S";
        string? background = Color(objects, mk?["BG"], stroke: false), borderColor = Color(objects, mk?["BC"], stroke: true);
        if (background is not null)
        {
            content.Append(CultureInfo.InvariantCulture, $"{background} 0 0 {N(width)} {N(height)} re f\n");
        }

        if (borderColor is null || border <= 0)
        {
            return 1;
        }

        content.Append(CultureInfo.InvariantCulture, $"{borderColor} {N(border)} w\n");
        if (style == "U")
        {
            content.Append(CultureInfo.InvariantCulture, $"0 {N(border / 2)} m {N(width)} {N(border / 2)} l S\n");
            return border + 1;
        }

        if (style == "D")
        {
            PdfArray? dash = objects.Resolve<PdfArray>(bs?["D"]);
            content.Append('[').Append(dash is null ? "3" : string.Join(' ', dash.Select(item => N(objects.Resolve<PdfNumber>(item)?.ToDouble() ?? 3)))).Append("] 0 d\n");
        }

        content.Append(CultureInfo.InvariantCulture, $"{N(border / 2)} {N(border / 2)} {N(width - border)} {N(height - border)} re S\n");
        return (style is "B" or "I" ? 2 * border : border) + 1;
    }

    private static void DrawText(StringBuilder content, FieldFont font, DefaultAppearance da, Text text, int alignment, double width, double height, double inset)
    {
        double lineHeight = font.Ascent - font.Descent; // for a size of 1
        double available = width - (2 * (inset + Padding));
        if (text.Comb is int cells)
        {
            double size = da.Size > 0 ? da.Size : Math.Max(MinSize, Math.Min((height - (2 * inset)) / lineHeight, width / cells / Math.Max(0.5, MaxWidth(font, text.Value))));
            double baseline = Baseline(height, size, font);
            double cell = width / cells;
            BeginText(content, font, da, size);
            int index = 0;
            foreach (string character in Characters(text.Value))
            {
                double x = (cell * (index + 0.5)) - (font.Width(character) * size / 2);
                content.Append(CultureInfo.InvariantCulture, $"1 0 0 1 {N(x)} {N(baseline)} Tm {font.Show(character)} Tj\n");
                index++;
            }

            content.Append("ET\n");
            return;
        }

        if (!text.Multiline)
        {
            string line = text.Value.ReplaceLineEndings(" ");
            double textWidth = font.Width(line);
            double size = da.Size > 0 ? da.Size : Math.Max(MinSize, Math.Min((height - (2 * inset)) / lineHeight, textWidth > 0 ? available / textWidth : double.MaxValue));
            BeginText(content, font, da, size);
            content.Append(CultureInfo.InvariantCulture, $"{N(Aligned(alignment, textWidth * size, width, inset))} {N(Baseline(height, size, font))} Td {font.Show(line)} Tj\nET\n");
            return;
        }

        double fontSize = da.Size;
        List<string> lines = Wrap(font, text.Value, available / Math.Max(fontSize, MinSize));
        if (fontSize <= 0)
        {
            for (fontSize = AutoSizeStart; ; fontSize -= 0.5)
            {
                lines = Wrap(font, text.Value, available / fontSize);
                if (fontSize <= MinSize || lines.Count * lineHeight * fontSize <= height - (2 * (inset + Padding)))
                {
                    break;
                }
            }
        }

        BeginText(content, font, da, fontSize);
        double y = height - inset - Padding - (font.Ascent * fontSize);
        foreach (string line in lines)
        {
            content.Append(CultureInfo.InvariantCulture, $"1 0 0 1 {N(Aligned(alignment, font.Width(line) * fontSize, width, inset))} {N(y)} Tm {font.Show(line)} Tj\n");
            y -= lineHeight * fontSize;
        }

        content.Append("ET\n");
    }

    // A list box: its options from the top index down, one per line; the chosen ones on a blue band.
    private static void DrawList(StringBuilder content, FieldFont font, DefaultAppearance da, Text text, double width, double height, double inset)
    {
        double size = da.Size > 0 ? da.Size : AutoSizeStart;
        double line = (font.Ascent - font.Descent) * size;
        double top = height - inset;
        IReadOnlyList<string> options = text.List!;
        for (int i = Math.Clamp(text.TopIndex, 0, Math.Max(0, options.Count - 1)), row = 0; i < options.Count && top - (row * line) > inset; i++, row++)
        {
            if (text.Selected?.Contains(i) == true)
            {
                content.Append(CultureInfo.InvariantCulture, $"0.6 0.75686 0.8549 rg {N(inset)} {N(top - ((row + 1) * line))} {N(width - (2 * inset))} {N(line)} re f\n");
            }
        }

        BeginText(content, font, da, size);
        for (int i = Math.Clamp(text.TopIndex, 0, Math.Max(0, options.Count - 1)), row = 0; i < options.Count && top - (row * line) > inset; i++, row++)
        {
            double baseline = top - (row * line) - (font.Ascent * size);
            content.Append(CultureInfo.InvariantCulture, $"1 0 0 1 {N(inset + Padding)} {N(baseline)} Tm {font.Show(options[i])} Tj\n");
        }

        content.Append("ET\n");
    }

    private static void BeginText(StringBuilder content, FieldFont font, DefaultAppearance da, double size) =>
        content.Append(CultureInfo.InvariantCulture, $"BT\n/{font.Name.Value} {N(size)} Tf\n{da.Color}\n");

    // The baseline that centers the font's ascent and descent in the height.
    private static double Baseline(double height, double size, FieldFont font) => ((height - ((font.Ascent - font.Descent) * size)) / 2) - (font.Descent * size);

    private static double Aligned(int alignment, double textWidth, double width, double inset) => alignment switch
    {
        1 => (width - textWidth) / 2,
        2 => width - inset - Padding - textWidth,
        _ => inset + Padding,
    };

    // Lines that fit the width (for a size of 1), broken at spaces, and at line breaks in the text. A word wider
    // than a line is broken between characters.
    private static List<string> Wrap(FieldFont font, string text, double width)
    {
        var lines = new List<string>();
        foreach (string paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = new StringBuilder();
            foreach (string word in paragraph.Split(' '))
            {
                string candidate = line.Length == 0 ? word : $"{line} {word}";
                if (font.Width(candidate) <= width || (line.Length == 0 && font.Width(word) <= width))
                {
                    line.Clear().Append(candidate);
                    continue;
                }

                if (line.Length > 0)
                {
                    lines.Add(line.ToString());
                    line.Clear();
                }

                foreach (string character in Characters(word))
                {
                    if (line.Length > 0 && font.Width(line + character) > width)
                    {
                        lines.Add(line.ToString());
                        line.Clear();
                    }

                    line.Append(character);
                }
            }

            lines.Add(line.ToString());
        }

        return lines;
    }

    private static double MaxWidth(FieldFont font, string text) => Characters(text).Select(font.Width).DefaultIfEmpty(0.5).Max();

    private static IEnumerable<string> Characters(string text)
    {
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            yield return enumerator.GetTextElement();
        }
    }

    // A color array of /MK as an operator: 1 component gray, 3 RGB, 4 CMYK, none transparent (12.5.6.19).
    private static string? Color(PdfObjectTable objects, PdfObject? value, bool stroke)
    {
        if (objects.Resolve<PdfArray>(value) is not { Count: 1 or 3 or 4 } array)
        {
            return null;
        }

        string components = string.Join(' ', array.Select(item => N(objects.Resolve<PdfNumber>(item)?.ToDouble() ?? 0)));
        return array.Count switch
        {
            1 => $"{components} {(stroke ? "G" : "g")}",
            3 => $"{components} {(stroke ? "RG" : "rg")}",
            _ => $"{components} {(stroke ? "K" : "k")}",
        };
    }

    internal static string N(double value) => PdfFormat.Real(Math.Round(value, 4));
}

/// <summary>A default appearance string (/DA, 12.7.3.3): the font's resource name, its size (0 for automatic) and the text color.</summary>
internal sealed record DefaultAppearance(string? Font, double Size, string Color)
{
    public static DefaultAppearance Parse(string da)
    {
        string[] tokens = da.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        string? font = null;
        double size = 0;
        string color = "0 g";
        for (int i = 0; i < tokens.Length; i++)
        {
            switch (tokens[i])
            {
                case "Tf" when i >= 2 && tokens[i - 2].StartsWith('/'):
                    font = tokens[i - 2][1..];
                    size = Number(tokens[i - 1]) ?? 0;
                    break;
                case "g" when i >= 1:
                    color = string.Join(' ', tokens[(i - 1)..(i + 1)]);
                    break;
                case "rg" when i >= 3:
                case "k" when i >= 4:
                    int count = tokens[i] == "rg" ? 3 : 4;
                    if (tokens[(i - count)..i].All(token => Number(token) is not null))
                    {
                        color = string.Join(' ', tokens[(i - count)..(i + 1)]);
                    }

                    break;
            }
        }

        return new DefaultAppearance(font, Math.Max(0, size), color);
    }

    private static double? Number(string token) =>
        double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : null;
}

/// <summary>
/// A font appearances can be drawn in: the /DA font from the form's /DR when it can show the text, else Helvetica,
/// else the first of the form's fallback fonts that can. It encodes text for a content stream and measures it.
/// </summary>
internal abstract class FieldFont
{
    private protected FieldFont(PdfName name) => Name = name;

    /// <summary>The font's name in the appearance's resources.</summary>
    public PdfName Name { get; }

    /// <summary>The font dictionary the appearance's resources point to.</summary>
    public abstract PdfObject Reference { get; }

    /// <summary>The ascent above the baseline for a size of 1.</summary>
    public abstract double Ascent { get; }

    /// <summary>The descent below the baseline for a size of 1 (negative).</summary>
    public abstract double Descent { get; }

    /// <summary>The text's width for a size of 1.</summary>
    public abstract double Width(string text);

    /// <summary>The text as a hexadecimal string operand.</summary>
    public abstract string Show(string text);

    /// <summary>The font for the texts: the /DA font if it shows them all, else Helvetica, else a fallback font, else null.</summary>
    public static FieldFont? For(PdfForm form, string? name, IReadOnlyList<string> texts)
    {
        PdfObjectTable objects = form.Objects;
        PdfDictionary? fonts = objects.Resolve<PdfDictionary>(form.Resources?["Font"]);
        if (name is not null && fonts?[name] is { } entry && objects.Resolve<PdfDictionary>(entry) is { } dictionary && SimpleFieldFont.Usable(dictionary, objects))
        {
            var own = new SimpleFieldFont(new PdfName(name), entry, new ReadFont(dictionary, objects));
            if (texts.All(own.CanShow))
            {
                return own;
            }
        }

        // The appearance has resources of its own, so Helvetica, or a fallback font, can go by the /DA font's name there.
        var resourceName = new PdfName(string.IsNullOrEmpty(name) ? "Helv" : name);
        PdfReference helveticaReference = form.Document.GetFontReference(StandardFont.Helvetica);
        var helvetica = new SimpleFieldFont(resourceName, helveticaReference, new ReadFont((PdfDictionary)objects.Resolve(helveticaReference), objects));
        if (!string.IsNullOrEmpty(name) && fonts is not null && !fonts.ContainsKey(name))
        {
            fonts[name] = helveticaReference; // the /DA font was missing: viewers that draw the field need it too
        }

        return texts.All(helvetica.CanShow) ? helvetica : Fallback(form, resourceName, texts);
    }

    // The first fallback font with a glyph for every character, embedded now that a value needs it. Fields draw one
    // glyph per character, left to right, which shows text that runs right to left or needs shaping wrongly: that
    // is left to viewers.
    private static EmbeddedFieldFont? Fallback(PdfForm form, PdfName name, IReadOnlyList<string> texts)
    {
        if (form.FallbackFontList.Count == 0 || texts.Any(NeedsShaping))
        {
            return null;
        }

        foreach ((FontSource source, TrueTypeFont font) in form.FallbackFontList.Fonts)
        {
            if (texts.All(text => text.EnumerateRunes().All(rune => font.GetGlyphId(rune.Value) != 0 || EmbeddedFieldFont.DrawsNothing(rune))))
            {
                return new EmbeddedFieldFont(name, form.Document.EmbedFont(source, font));
            }
        }

        return null;
    }

    // Right-to-left letters (Hebrew, Arabic and others), the joiners, and the scripts whose letters change shape or
    // order or carry marks that need placing: South and Southeast Asian ones, Tibetan, Mongolian, conjoining Hangul.
    private static bool NeedsShaping(string text) => text.EnumerateRunes().Any(rune =>
        rune.Value is 0x200C or 0x200D
            or (>= 0x0900 and <= 0x0FFF) or (>= 0x1000 and <= 0x11FF) or (>= 0x1700 and <= 0x1C4F) or (>= 0x1CD0 and <= 0x1CFF)
            or (>= 0xA800 and <= 0xAAFF) or (>= 0xABC0 and <= 0xABFF) or (>= 0xD7B0 and <= 0xD7FF) or (>= 0x11000 and <= 0x11FFF)
        || BidiData.GetClass(rune.Value) is BidiClass.R or BidiClass.AL);
}

/// <summary>A simple font, of the form's /DR or Helvetica: one-byte codes through its encoding.</summary>
internal sealed class SimpleFieldFont : FieldFont
{
    private readonly ReadFont _metrics;
    private readonly Dictionary<string, byte> _codes = [];

    public SimpleFieldFont(PdfName name, PdfObject reference, ReadFont metrics)
        : base(name)
    {
        Reference = reference;
        _metrics = metrics;
        for (int code = 255; code >= 0; code--) // the lowest code wins for a character encoded twice
        {
            string text = metrics.Unicode(code, 1);
            if (text.Length > 0 && text != "\0")
            {
                _codes[text] = (byte)code;
            }
        }

        _codes.TryAdd(" ", (byte)32);
    }

    public override PdfObject Reference { get; }

    public override double Ascent => _metrics.Ascent;

    public override double Descent => _metrics.Descent;

    // A simple font whose encoding PdfOmnibus reads, not a subset: a subset may lack the glyphs the text needs.
    public static bool Usable(PdfDictionary font, PdfObjectTable objects) =>
        objects.Resolve<PdfName>(font["Subtype"])?.Value is "Type1" or "TrueType" or "MMType1"
        && !(objects.Resolve<PdfName>(font["BaseFont"])?.Value is { } baseFont && IsSubset(baseFont));

    private static bool IsSubset(string name) => name.Length > 7 && name[6] == '+' && name[..6].All(char.IsAsciiLetterUpper);

    public bool CanShow(string text) => Characters(text).All(c => c is "\n" or "\r" or "\r\n" || _codes.ContainsKey(c));

    public override double Width(string text) => Encode(text).Sum(code => _metrics.Width(code, 1));

    public override string Show(string text) => $"<{Convert.ToHexString(Encode(text))}>";

    private byte[] Encode(string text) => [.. Characters(text).Where(_codes.ContainsKey).Select(c => _codes[c])];

    private static IEnumerable<string> Characters(string text)
    {
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            yield return enumerator.GetTextElement();
        }
    }
}

/// <summary>An embedded fallback font: two-byte glyph IDs, each glyph recorded for the subset written on saving.</summary>
internal sealed class EmbeddedFieldFont(PdfName name, PdfFont font) : FieldFont(name)
{
    public override PdfObject Reference => font.Reference;

    public override double Ascent => font.Ascender / 1000;

    public override double Descent => font.Descender / 1000;

    // Line breaks and invisible controls (direction marks, a soft hyphen) show nothing, so the font needn't have them.
    public static bool DrawsNothing(Rune rune) => rune.Value is '\n' or '\r' || DefaultTextShaper.IsInvisibleControl(rune.Value);

    public override double Width(string text) =>
        text.EnumerateRunes().Sum(rune => font.TryGetGlyph(rune, out int glyph) ? font.GlyphWidth(glyph) / 1000 : 0);

    public override string Show(string text) =>
        $"<{Convert.ToHexString(font.Encode(string.Concat(text.EnumerateRunes().Where(rune => font.TryGetGlyph(rune, out _)))))}>";
}
