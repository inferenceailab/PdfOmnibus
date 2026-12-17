using System.IO.Compression;
using System.Security.Cryptography;
using PdfOmnibus.Fonts.TrueType;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Fonts;

/// <summary>
/// A standard font made an embedded one, as PDF/A requires every font to be (ISO 19005-2, 6.2.11.4.1): its
/// dictionary becomes a simple TrueType font with WinAnsiEncoding, embedding a replacement font program, so the
/// content that shows text in it stays as it is (ISO 32000-1, 9.6.3).
/// </summary>
/// <remarks>
/// <para><b>Which font:</b> the caller's, by family ("Helvetica", "Times", "Courier") and style; one with the same
/// widths keeps text where the standard font's metrics placed it: Liberation Sans, Serif and Mono (SIL Open Font
/// License) are made to match.</para>
/// <para><b>What is embedded:</b> the glyphs of every character WinAnsiEncoding has, as content, form fields and
/// signatures can all show text in the font. /Widths come from the embedded program itself, so the two agree
/// (6.2.11.5). The program keeps its Microsoft Unicode cmap, through which viewers find each code's glyph (6.2.11.6).</para>
/// <para>Symbol and ZapfDingbats have their own encodings and no free replacement with the same glyphs: a document
/// that uses them can't be made PDF/A this way.</para>
/// </remarks>
internal static class StandardFontReplacement
{
    private const int FirstChar = 32, LastChar = 255;

    /// <summary>The family and style to ask a font resolver for, to stand in for the standard font.</summary>
    public static (string Family, FontStyle Style) Request(StandardFont font) => font switch
    {
        StandardFont.Helvetica => ("Helvetica", FontStyle.Regular),
        StandardFont.HelveticaBold => ("Helvetica", FontStyle.Bold),
        StandardFont.HelveticaOblique => ("Helvetica", FontStyle.Italic),
        StandardFont.HelveticaBoldOblique => ("Helvetica", FontStyle.BoldItalic),
        StandardFont.TimesRoman => ("Times", FontStyle.Regular),
        StandardFont.TimesBold => ("Times", FontStyle.Bold),
        StandardFont.TimesItalic => ("Times", FontStyle.Italic),
        StandardFont.TimesBoldItalic => ("Times", FontStyle.BoldItalic),
        StandardFont.Courier => ("Courier", FontStyle.Regular),
        StandardFont.CourierBold => ("Courier", FontStyle.Bold),
        StandardFont.CourierOblique => ("Courier", FontStyle.Italic),
        StandardFont.CourierBoldOblique => ("Courier", FontStyle.BoldItalic),
        _ => throw new NotSupportedException(
            $"{StandardFonts.PostScriptName(font)} has its own encoding and no free replacement: a PDF/A document can't use it. Embed a font with the glyphs instead."),
    };

    /// <summary>Fills the standard font's dictionary with the embedded replacement.</summary>
    /// <exception cref="InvalidOperationException">The font program doesn't allow embedding, or lacks a character.</exception>
    public static void Embed(PdfDictionary dictionary, StandardFont standard, FontSource source, PdfObjectTable objects)
    {
        TrueTypeFont font = TrueTypeFont.Parse(source);
        if (font.HasCffOutlines)
        {
            throw new NotSupportedException($"{source.Description} has CFF outlines: a standard font's replacement is embedded as a TrueType font, so it can't stand in for {StandardFonts.PostScriptName(standard)}.");
        }

        if ((font.FsType & 0x000F) == 0x0002)
        {
            throw new InvalidOperationException($"{source.Description}: the font's license (OS/2 fsType) doesn't allow embedding it.");
        }

        var glyphs = new int[LastChar + 1];
        for (int code = FirstChar; code <= LastChar; code++)
        {
            if (WinAnsiEncoding.Character((byte)code) is char character)
            {
                glyphs[code] = font.GetGlyphId(character);
                if (glyphs[code] == 0 && code != 0xA0 && code != 0xAD)
                {
                    throw new InvalidOperationException(
                        $"{source.Description} has no glyph for U+{(int)character:X4}, which {StandardFonts.PostScriptName(standard)} shows: it can't stand in for it.");
                }
            }
        }

        double scale = 1000.0 / font.UnitsPerEm;
        byte[] program = TrueTypeSubsetter.Subset(font, glyphs.Where(g => g != 0));
        var file = new PdfStream(Deflate(program), new PdfDictionary
        {
            ["Length1"] = new PdfInteger(program.Length),
            ["Filter"] = new PdfName("FlateDecode"),
        });

        // The subset's tag: six capitals from the program's hash, the same for the same font (9.6.4).
        byte[] hash = SHA256.HashData(program);
        string name = $"{new string([.. hash[..6].Select(b => (char)('A' + (b % 26)))])}+{font.PostScriptName}";
        int flags = 32 | (font.IsFixedPitch ? 1 : 0) | (font.ItalicAngle != 0 ? 64 : 0) | (standard is >= StandardFont.TimesRoman and <= StandardFont.TimesBoldItalic ? 2 : 0);
        var descriptor = new PdfDictionary
        {
            ["Type"] = new PdfName("FontDescriptor"),
            ["FontName"] = new PdfName(name),
            ["Flags"] = new PdfInteger(flags),
            ["FontBBox"] = PdfArray.FromNumbers(Math.Round(font.BoundingBox.XMin * scale), Math.Round(font.BoundingBox.YMin * scale),
                Math.Round(font.BoundingBox.XMax * scale), Math.Round(font.BoundingBox.YMax * scale)),
            ["ItalicAngle"] = new PdfReal(font.ItalicAngle),
            ["Ascent"] = new PdfInteger((long)Math.Round(font.Ascender * scale)),
            ["Descent"] = new PdfInteger((long)Math.Round(font.Descender * scale)),
            ["CapHeight"] = new PdfInteger((long)Math.Round((font.CapHeight != 0 ? font.CapHeight : font.Ascender) * scale)),
            ["StemV"] = new PdfInteger(font.WeightClass >= 600 ? 140 : 80),
            ["FontFile2"] = objects.Add(file),
        };

        var widths = new PdfArray();
        for (int code = FirstChar; code <= LastChar; code++)
        {
            widths.Add(new PdfInteger(glyphs[code] == 0 ? 0 : (long)Math.Round(font.GetAdvanceWidth(glyphs[code]) * scale)));
        }

        foreach (PdfName key in dictionary.Select(e => e.Key).ToList())
        {
            dictionary.Remove(key);
        }

        dictionary["Type"] = new PdfName("Font");
        dictionary["Subtype"] = new PdfName("TrueType");
        dictionary["BaseFont"] = new PdfName(name);
        dictionary["FirstChar"] = new PdfInteger(FirstChar);
        dictionary["LastChar"] = new PdfInteger(LastChar);
        dictionary["Widths"] = widths;
        dictionary["Encoding"] = new PdfName("WinAnsiEncoding");
        dictionary["FontDescriptor"] = objects.Add(descriptor);

        // Each code's character, for PDF/A-2u and copying text: WinAnsiEncoding says it too, but a ToUnicode map
        // leaves no reader guessing (9.10.2).
        byte[] map = ToUnicodeCMap.Build(
            Enumerable.Range(FirstChar, LastChar - FirstChar + 1)
                .Where(code => glyphs[code] != 0 && WinAnsiEncoding.Character((byte)code) is not null)
                .Select(code => KeyValuePair.Create(code, WinAnsiEncoding.Character((byte)code)!.Value.ToString())),
            codeBytes: 1);
        var toUnicode = new PdfStream(map);
        toUnicode.CompressFlate();
        dictionary["ToUnicode"] = objects.Add(toUnicode);
    }

    private static byte[] Deflate(byte[] data)
    {
        using var buffer = new MemoryStream();
        using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return buffer.ToArray();
    }
}
