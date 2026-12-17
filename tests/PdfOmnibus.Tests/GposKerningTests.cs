using System.Text;
using PdfOmnibus.Fonts;
using PdfOmnibus.Fonts.TrueType;
using PdfOmnibus.Shaping.HarfBuzz;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>
/// Kerning from GPOS (OpenType spec, "GPOS", pair adjustment): the test fonts tools/fixtures/make_gpos_fonts.py draws,
/// whose every pair is known, and real fonts, every pair of whose letters, digits and punctuation must kern as
/// HarfBuzz kerns them, and text the default shaper kerns, glyph for glyph where HarfBuzz puts it.
/// </summary>
public sealed class GposKerningTests : IDisposable
{
    private static readonly string Fonts = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts");

    private readonly HarfBuzzShaper _shaper = new();
    private readonly PdfDocument _document = new();

    public void Dispose() => _shaper.Dispose();

    private static TrueTypeFont Load(string file) => TrueTypeFont.Parse(File.ReadAllBytes(Path.Combine(Fonts, file)));

    private static TrueTypeFont Gpos => Load("PdfLibTestGpos-Regular.ttf");

    // ---------------------------------------------------------------- the test fonts

    [Theory]
    [InlineData("AV", -85)]          // format 1 in one lookup (-80), and another lookup adding to it (-5)
    [InlineData("Aa", -20)]          // format 1
    [InlineData("VA", -60)]          // format 1
    [InlineData("Ba", -30)]          // format 2: classes
    [InlineData("C.", -30)]          // format 2
    [InlineData("CV", 0)]            // format 2 covers C, V is in no class: 0, and the glyph pair subtable after it isn't tried
    [InlineData("BB", 0)]            // only the dist feature has it, and the kern table's -7 gives way to GPOS
    [InlineData("Á", 15)]      // a lookup that ignores marks has nothing for a mark; one that doesn't, does
    [InlineData("B́", 25)]      // a mark in the lookup's mark filtering set
    [InlineData("B̀", 0)]       // a mark outside it is skipped
    [InlineData("αα", -50)] // Greek: the lookups of grek, an extension lookup (type 9)
    [InlineData("אב", -40)] // Hebrew: alef then bet, the first glyph's advance as the font gives it
    public void Pairs_kern_as_the_test_font_says(string pair, int kerning)
    {
        TrueTypeFont font = Gpos;
        Assert.True(font.KernsFromGpos);
        Assert.Equal(kerning, font.GetKerning(Glyph(font, pair, 0), Glyph(font, pair, 1)));
    }

    [Fact]
    public void Without_a_kern_feature_the_kern_table_counts()
    {
        TrueTypeFont font = Load("PdfLibTestGpos-NoKern.ttf");

        Assert.False(font.KernsFromGpos);
        Assert.Equal(-999, font.GetKerning(Glyph(font, "A", 0), Glyph(font, "V", 0)));
        Assert.Equal(-7, font.GetKerning(Glyph(font, "B", 0), Glyph(font, "B", 0)));
        Assert.Equal(0, font.GetKerning(Glyph(font, "A", 0), Glyph(font, "a", 0)));
    }

    // HarfBuzz is the reference: what it moves the second glyph by, kerning on against off.
    [Theory]
    [InlineData("AV")]
    [InlineData("Aa")]
    [InlineData("VA")]
    [InlineData("Ba")]
    [InlineData("C.")]
    [InlineData("CV")]
    [InlineData("BB")]
    [InlineData("Á")]
    [InlineData("B́")]
    [InlineData("B̀")]
    [InlineData("αα")]
    [InlineData("אב")]
    public void HarfBuzz_kerns_the_test_font_the_same(string pair)
    {
        PdfFont font = Embed("PdfLibTestGpos-Regular.ttf");

        Assert.Equal(Kerning(font, pair)!.Value, font.GetKerning(Rune.GetRuneAt(pair, 0), Rune.GetRuneAt(pair, 1)), precision: 6);
    }

    [Fact]
    public void A_damaged_gpos_table_kerns_by_what_it_can_read_or_not_at_all()
    {
        TrueTypeFont font = Gpos;
        byte[] gpos = font.GetTable("GPOS").ToArray(), gdef = font.GetTable("GDEF").ToArray();
        for (int length = 0; length < gpos.Length; length++)
        {
            GposKerning? cut = GposKerning.Read(gpos.AsMemory(0, length), gdef);
            for (int first = 0; cut is not null && first < font.GlyphCount; first++)
            {
                for (int second = 0; second < font.GlyphCount; second++)
                {
                    _ = cut.TryGet(first, second, out _); // throws nothing
                }
            }
        }

        for (int length = 0; length < gdef.Length; length++)
        {
            Assert.NotNull(GposKerning.Read(gpos, gdef.AsMemory(0, length)));
        }
    }

    // Pairs are remembered in slots threads share: looked up from many at once, each pair still kerns as it does alone.
    [Fact]
    public void Pairs_looked_up_from_many_threads_kern_as_they_do_alone()
    {
        TrueTypeFont font = Load("noto/NotoSans-Regular.ttf");
        int[] glyphs = [.. Latin.Select(c => font.GetGlyphId(c)).Where(g => g > 0)];
        TrueTypeFont single = Load("noto/NotoSans-Regular.ttf");
        int[] alone = [.. glyphs.SelectMany(left => glyphs.Select(right => single.GetKerning(left, right)))];
        var together = new int[alone.Length];

        Parallel.For(0, alone.Length * 4, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            int pair = i % alone.Length;
            together[pair] = font.GetKerning(glyphs[pair / glyphs.Length], glyphs[pair % glyphs.Length]);
        });

        Assert.Equal(alone, together);
    }

    // ---------------------------------------------------------------- real fonts, against HarfBuzz

    public static TheoryData<string, string> RealFonts() => new()
    {
        { "noto/NotoSans-Regular.ttf", Latin + Greek + Cyrillic },
        { "noto/NotoSans-Bold.ttf", Latin + Greek + Cyrillic },
        { "liberation/LiberationSans-Regular.ttf", Latin + Greek + Cyrillic },
        { "liberation/LiberationSans-Bold.ttf", Latin },
        { "liberation/LiberationSerif-Regular.ttf", Latin },
        { "shaping/NotoSansHebrew-Regular.ttf", Hebrew },
    };

    // Letters, digits and punctuation: every printable ASCII character, and some letters beyond.
    private const string Latin = "!\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~«»ÀÄÅÆÇÉÑÖØÜßàäåæçéñöøüœŒŸ‘’“”–—…";

    private const string Greek = "ΑΒΓΔΛΟΤΥΦΩαβγδλοτυφω";

    private const string Cyrillic = "АБГДЛОТУЧЯабгдлотучя";

    private const string Hebrew = "אבגדהוזחטיכלמנסעפצקרשת";

    [Theory]
    [MemberData(nameof(RealFonts))]
    public void Every_pair_kerns_as_HarfBuzz_kerns_it(string file, string characters)
    {
        PdfFont font = Embed(file);
        var differences = new List<string>();
        int compared = 0, kerned = 0;
        foreach (char left in characters.Where(c => font.CanShow(c.ToString())))
        {
            foreach (char right in characters.Where(c => font.CanShow(c.ToString())))
            {
                string pair = $"{left}{right}";
                if (Kerning(font, pair) is { } expected)
                {
                    compared++;
                    kerned += expected == 0 ? 0 : 1;
                    double kerning = font.GetKerning(left, right);
                    if (Math.Abs(kerning - expected) > 1e-6)
                    {
                        differences.Add($"{pair}: {kerning} for HarfBuzz's {expected}");
                    }
                }
            }
        }

        Assert.True(compared > 400 && kerned > 10, $"{compared} pairs compared, {kerned} kerned");
        Assert.Empty(differences.Take(20));
    }

    // ---------------------------------------------------------------- whole texts, the default shaper against HarfBuzz

    [Theory]
    [InlineData("noto/NotoSans-Regular.ttf", "AVATAR WAVE: Tower, Yes. Typography kerns pairs: LT, P., \"Quote\" 1,000.00 TaTe Vo Wy")]
    [InlineData("noto/NotoSans-Bold.ttf", "Kerning in Noto Sans: AV, To, Ya, ΑΥΤΟ, ГаТо")]
    [InlineData("liberation/LiberationSerif-Regular.ttf", "AVATAR WAVE: Tower, Yes. 1111 Typography")]
    [InlineData("shaping/NotoSansHebrew-Regular.ttf", "שלום עולם אבגדהוזחטיכלמנסעפצקרשת")]
    public void The_default_shaper_kerns_text_where_HarfBuzz_puts_it(string file, string text)
    {
        PdfFont font = Embed(file);
        var options = new ShapingOptions(Kerning: true);
        IReadOnlyList<ShapedGlyph> expected = _shaper.Shape(font, text, 0, text.Length, options);
        IReadOnlyList<ShapedGlyph> actual = DefaultTextShaper.Instance.Shape(font, text, 0, text.Length, options);

        Assert.Equal(expected.Select(g => g.Glyph), actual.Select(g => g.Glyph));
        Assert.NotEqual(Positions(DefaultTextShaper.Instance.Shape(font, text, 0, text.Length, default)), Positions(actual));
        Assert.Equal(Positions(expected), Positions(actual), (a, b) => Math.Abs(a - b) < 1e-6);
    }

    // Where each glyph is drawn, from the start of the text.
    private static double[] Positions(IReadOnlyList<ShapedGlyph> glyphs)
    {
        var positions = new double[glyphs.Count];
        double x = 0;
        for (int i = 0; i < glyphs.Count; i++)
        {
            positions[i] = x + glyphs[i].OffsetX;
            x += glyphs[i].Advance;
        }

        return positions;
    }

    // How far HarfBuzz moves the second glyph of a pair with kerning, in glyph space units; null when the pair shapes
    // to other than two glyphs, a ligature say.
    private double? Kerning(PdfFont font, string pair)
    {
        double? Gap(bool kerning)
        {
            IReadOnlyList<ShapedGlyph> glyphs = _shaper.Shape(font, pair, 0, pair.Length, new ShapingOptions(kerning));
            return glyphs.Count == 2 ? glyphs[0].Advance + glyphs[1].OffsetX : null;
        }

        return Gap(true) - Gap(false);
    }

    private PdfFont Embed(string file) => _document.EmbedFont(File.ReadAllBytes(Path.Combine(Fonts, file)));

    private static int Glyph(TrueTypeFont font, string text, int index) => font.GetGlyphId(char.ConvertToUtf32(text, index));
}
