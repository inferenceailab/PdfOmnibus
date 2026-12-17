using System.Globalization;
using System.Text;

namespace PdfOmnibus.Fonts;

/// <summary>
/// Builds a ToUnicode CMap (ISO 32000-1, 9.10.3): the table that turns the glyph codes in a content
/// stream back into Unicode text, so text can be copied, searched and read aloud.
/// </summary>
/// <remarks>
/// With Identity-H the codes are glyph IDs, and nothing else in the PDF says which character a
/// glyph stands for. The CMap says it, with two kinds of entries:
/// <code>
/// 2 beginbfchar
/// &lt;0024&gt; &lt;0041&gt;          glyph 0x24 is "A"
/// &lt;0007&gt; &lt;D83DDE00&gt;      glyph 7 is U+1F600, written as a UTF-16 surrogate pair
/// endbfchar
/// 1 beginbfrange
/// &lt;0030&gt; &lt;0039&gt; &lt;0030&gt;   glyphs 0x30–0x39 are "0"–"9"
/// endbfrange
/// </code>
/// A range needs consecutive glyphs mapped to consecutive characters that stay within one high byte
/// on both sides. Blocks hold at most 100 entries (Adobe Technical Note #5014).
/// </remarks>
internal static class ToUnicodeCMap
{
    private const int MaxEntriesPerBlock = 100;

    /// <param name="glyphs">Glyph ID (or character code) → the text it stands for, sorted by code.</param>
    /// <param name="codeBytes">How long the codes are: 2 for Identity-H glyph IDs, 1 for a simple font's codes.</param>
    public static byte[] Build(IEnumerable<KeyValuePair<int, string>> glyphs, int codeBytes = 2)
    {
        string Hex(int code) => code.ToString(codeBytes == 1 ? "X2" : "X4", CultureInfo.InvariantCulture);

        var ranges = new List<(int First, int Last, int Unicode)>();
        var singles = new List<(int Glyph, string Text)>();
        (int First, int Last, int Unicode)? run = null;

        void EndRun()
        {
            if (run is { } r)
            {
                if (r.Last > r.First)
                {
                    ranges.Add(r);
                }
                else
                {
                    singles.Add((r.First, ((char)r.Unicode).ToString()));
                }
            }

            run = null;
        }

        foreach (var (glyph, text) in glyphs)
        {
            bool singleUnit = text.Length == 1 && !char.IsSurrogate(text[0]);
            if (singleUnit && run is { } r && glyph == r.Last + 1 && text[0] == r.Unicode + (glyph - r.First)
                && glyph >> 8 == r.First >> 8 && text[0] >> 8 == r.Unicode >> 8)
            {
                run = r with { Last = glyph };
                continue;
            }

            EndRun();
            if (singleUnit)
            {
                run = (glyph, glyph, text[0]);
            }
            else
            {
                singles.Add((glyph, text));
            }
        }

        EndRun();

        var cmap = new StringBuilder();
        cmap.Append("/CIDInit /ProcSet findresource begin\n")
            .Append("12 dict begin\n")
            .Append("begincmap\n")
            .Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n")
            .Append("/CMapName /Adobe-Identity-UCS def\n")
            .Append("/CMapType 2 def\n")
            .Append(codeBytes == 1 ? "1 begincodespacerange\n<00> <FF>\nendcodespacerange\n" : "1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");

        foreach (var block in ranges.Chunk(MaxEntriesPerBlock))
        {
            cmap.Append(CultureInfo.InvariantCulture, $"{block.Length} beginbfrange\n");
            foreach (var (first, last, unicode) in block)
            {
                cmap.Append(CultureInfo.InvariantCulture, $"<{Hex(first)}> <{Hex(last)}> <{unicode:X4}>\n");
            }

            cmap.Append("endbfrange\n");
        }

        foreach (var block in singles.Chunk(MaxEntriesPerBlock))
        {
            cmap.Append(CultureInfo.InvariantCulture, $"{block.Length} beginbfchar\n");
            foreach (var (glyph, text) in block)
            {
                cmap.Append(CultureInfo.InvariantCulture, $"<{Hex(glyph)}> <{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text))}>\n");
            }

            cmap.Append("endbfchar\n");
        }

        cmap.Append("endcmap\n")
            .Append("CMapName currentdict /CMap defineresource pop\n")
            .Append("end\n")
            .Append("end\n");
        return Encoding.ASCII.GetBytes(cmap.ToString());
    }
}
