using PdfOmnibus.Barcodes;
using PdfOmnibus.Content;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// Linear barcodes: Code 128 and GS1-128 (ISO/IEC 15417), Code 39 (ISO/IEC 16388), EAN-13, EAN-8 and
/// UPC-A (ISO/IEC 15420), Interleaved 2 of 5 and ITF-14 (ISO/IEC 16390), drawn as filled rectangles. Check digits are
/// GS1 examples; the files written at the end are decoded back by zxing-cpp, which shares no code with PdfOmnibus.
/// </summary>
public class LinearBarcodeTests
{
    // The modules of a barcode, 1 dark, from its widths: bar, space, bar, ...
    private static string Modules(LinearBarcode barcode) =>
        string.Concat(barcode.Widths.Select((w, i) => new string(i % 2 == 0 ? '1' : '0', w)));

    [Theory]
    [InlineData("400638133393", "4006381333931")] // the GS1 example of an EAN-13
    [InlineData("590123412345", "5901234123457")]
    [InlineData("978020137962", "9780201379624")] // an ISBN as EAN-13
    public void Ean_13_adds_the_check_digit(string digits, string text) =>
        Assert.Equal(text, LinearBarcode.Ean13(digits).Text);

    [Fact]
    public void Ean_13_is_95_modules_with_guards_and_the_first_digit_in_the_parity_of_the_left_half()
    {
        string modules = Modules(LinearBarcode.Ean13("4006381333931"));

        Assert.Equal(95, modules.Length);
        Assert.StartsWith("101", modules);
        Assert.Equal("01010", modules[45..50]);
        Assert.EndsWith("101", modules);

        // 4 sets the left half's parity to L G L L G G (ISO/IEC 15420, table 3): 0 in L, 0 in G, 6 in L.
        Assert.Equal("0001101", modules[3..10]);
        Assert.Equal("0100111", modules[10..17]);
        Assert.Equal("0101111", modules[17..24]);

        // The right half is in the R set, the L set inverted: 3 is 1000010.
        Assert.Equal("1000010", modules[50..57]);
    }

    [Fact]
    public void Ean_8_and_upc_a_have_their_check_digits_and_lengths()
    {
        LinearBarcode ean8 = LinearBarcode.Ean8("9638507");
        LinearBarcode upc = LinearBarcode.UpcA("03600029145");

        Assert.Equal("96385074", ean8.Text);
        Assert.Equal(67, Modules(ean8).Length);
        Assert.Equal("036000291452", upc.Text);
        Assert.Equal(95, Modules(upc).Length);

        // UPC-A is EAN-13 with a leading 0: the same bars, but the first and last digits' bars are drawn as long as the guards.
        Assert.Equal(Modules(LinearBarcode.Ean13("0036000291452")), Modules(upc));
        Assert.Equal(6, LinearBarcode.Ean13("0036000291452").Guards.Count);
        Assert.Equal(10, upc.Guards.Count);
    }

    [Fact]
    public void A_wrong_check_digit_or_length_is_refused()
    {
        Assert.Contains("is 1, not 2", Assert.Throws<ArgumentException>(() => LinearBarcode.Ean13("4006381333932")).Message);
        Assert.Contains("12 digits", Assert.Throws<ArgumentException>(() => LinearBarcode.Ean13("40063813")).Message);
        Assert.Throws<ArgumentException>(() => LinearBarcode.Ean8("96385A7"));
        Assert.Contains("is 2, not 3", Assert.Throws<ArgumentException>(() => LinearBarcode.Itf14("10012345678903")).Message);
    }

    [Fact]
    public void Code_128_packs_digits_in_code_set_c()
    {
        LinearBarcode barcode = LinearBarcode.Code128("123456");

        // Start C, 12, 34, 56, the check symbol and stop: five symbols of 11 modules and the 13 of stop.
        Assert.Equal((5 * 11) + 13 + 20, barcode.Width);
        Assert.Equal([2, 1, 1, 2, 3, 2], barcode.Widths.Take(6)); // start C
        Assert.Equal([1, 1, 2, 2, 3, 2], barcode.Widths.Skip(6).Take(6)); // 12

        // The check symbol: (105 + 12·1 + 34·2 + 56·3) mod 103 = 44.
        Assert.Equal([1, 3, 2, 1, 3, 1], barcode.Widths.Skip(24).Take(6));
    }

    [Fact]
    public void Code_128_switches_code_sets_only_where_it_saves_symbols()
    {
        // Text in B; four digits switch to C and back to B (two symbols) only because they save two.
        LinearBarcode short_ = LinearBarcode.Code128("AB12CD");
        LinearBarcode long_ = LinearBarcode.Code128("AB123456CD");

        Assert.Equal(1 + 6 + 1, (short_.Widths.Count - 7) / 6); // start, A B 1 2 C D, check
        Assert.Equal(1 + 2 + 1 + 3 + 1 + 2 + 1, (long_.Widths.Count - 7) / 6); // start, A B, C, 12 34 56, B, C D, check
    }

    [Fact]
    public void Code_128_takes_control_characters_in_code_set_a()
    {
        LinearBarcode barcode = LinearBarcode.Code128("A\tB");

        Assert.Equal([2, 1, 1, 4, 1, 2], barcode.Widths.Take(6)); // start A
        Assert.Equal("A\tB", barcode.Text);
        Assert.Contains("U+00E9", Assert.Throws<ArgumentException>(() => LinearBarcode.Code128("café")).Message);
    }

    [Fact]
    public void Gs1_128_starts_with_fnc1_and_separates_fields_of_variable_length()
    {
        LinearBarcode fixedOnly = LinearBarcode.Gs1128("(01)09501101530003(17)261231");
        LinearBarcode variable = LinearBarcode.Gs1128("(10)AB12(21)XY");

        // Start C, FNC1, then the digits in pairs: 16 of (01), 8 of (17), with no separator between them.
        Assert.Equal([2, 1, 1, 2, 3, 2], fixedOnly.Widths.Take(6));
        Assert.Equal([4, 1, 1, 1, 3, 1], fixedOnly.Widths.Skip(6).Take(6)); // FNC1
        Assert.Equal(1 + 1 + 12 + 1, (fixedOnly.Widths.Count - 7) / 6);

        // (10) is of variable length and not last: FNC1 follows its data.
        int fnc1s = Enumerable.Range(0, (variable.Widths.Count - 7) / 6)
            .Count(s => variable.Widths.Skip(s * 6).Take(6).SequenceEqual([4, 1, 1, 1, 3, 1]));
        Assert.Equal(2, fnc1s);
        Assert.Equal("(10)AB12(21)XY", variable.Text);

        Assert.Throws<ArgumentException>(() => LinearBarcode.Gs1128("0109501101530003"));
        Assert.Throws<ArgumentException>(() => LinearBarcode.Gs1128("(1A)123"));
    }

    [Fact]
    public void Code_39_frames_its_data_with_stars_and_can_add_a_check_character()
    {
        LinearBarcode barcode = LinearBarcode.Code39("CODE 39");
        LinearBarcode checkedOne = LinearBarcode.Code39("CODE 39", checkDigit: true);

        // Nine characters with the stars, each 15 modules (3 of its 9 elements wide), 8 gaps, the quiet zones.
        Assert.Equal((9 * 15) + 8 + 20, barcode.Width);

        // The modulo 43 sum: C 12, O 24, D 13, E 14, space 38, 3, 9 is 113, 113 mod 43 = 27, R.
        Assert.Equal("CODE 39R", checkedOne.Text);
        Assert.Contains("\"a\"", Assert.Throws<ArgumentException>(() => LinearBarcode.Code39("abc")).Message);
    }

    [Fact]
    public void Interleaved_2_of_5_needs_pairs_of_digits()
    {
        LinearBarcode barcode = LinearBarcode.Itf("12345678");
        LinearBarcode itf14 = LinearBarcode.Itf14("1001234567890");

        Assert.Equal(4 + (4 * 18) + 5 + 20, barcode.Width); // start, four pairs of 18 modules, stop
        Assert.Equal("10012345678902", itf14.Text);
        Assert.Equal("123457", LinearBarcode.Itf("12345", checkDigit: true).Text); // 5·3 + 4 + 3·3 + 2 + 1·3 = 33, so 7
        Assert.Contains("pairs", Assert.Throws<ArgumentException>(() => LinearBarcode.Itf("12345")).Message);
        Assert.Contains("with its check digit", Assert.Throws<ArgumentException>(() => LinearBarcode.Itf("1234", checkDigit: true)).Message);
    }

    private sealed class Paths : IContentListener
    {
        public List<PathEvent> Filled { get; } = [];

        public void PaintPath(PathEvent path)
        {
            if (path.Fill)
            {
                Filled.Add(path);
            }
        }
    }

    private static Paths ReadPaths(PdfPage page)
    {
        var paths = new Paths();
        page.ReadContent(paths);
        return paths;
    }

    [Fact]
    public void A_barcode_is_drawn_as_one_filled_path_of_rectangles_with_its_text_under_it()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        LinearBarcode barcode = LinearBarcode.Code128("123456");
        page.Content.DrawBarcode(barcode, 100, 500, barcode.Width, 60);

        var paths = new Paths();
        page.ReadContent(paths);
        PathEvent bars = Assert.Single(paths.Filled);
        int rectangles = bars.Segments.Count(s => s.Kind == PathSegmentKind.MoveTo);
        Assert.Equal((barcode.Widths.Count + 1) / 2, rectangles);

        // Module 1 point: the first bar starts after the 10-module quiet zone and is 2 wide.
        var first = bars.Segments[0].Points[0];
        Assert.Equal(110, first.X, 6);
        Assert.Equal("123456", page.ExtractText().Trim());
    }

    [Fact]
    public void Ean_13_puts_its_first_digit_outside_the_guards_and_draws_the_guards_longer()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        page.Content.DrawBarcode(LinearBarcode.Ean13("4006381333931"), 100, 500, 117, 60); // a module of 1 point

        var paths = new Paths();
        page.ReadContent(paths);
        var bottoms = Assert.Single(paths.Filled).Segments.Where(s => s.Kind == PathSegmentKind.MoveTo).Select(s => Math.Round(s.Points[0].Y, 3)).ToList();
        Assert.Equal(2, bottoms.Distinct().Count());
        Assert.Equal(6, bottoms.Count(b => b == bottoms.Min())); // the guards' six bars

        List<Letter> letters = [.. page.GetLetters()];
        Assert.Equal("4006381333931", string.Concat(letters.Select(l => l.Text)));
        Assert.True(letters[0].X + letters[0].Width <= 110); // the 4 in the quiet zone, left of the start guard at 111
    }

    [Fact]
    public void The_text_can_be_left_out_and_the_bars_narrowed_for_print()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        LinearBarcode barcode = LinearBarcode.Itf("1234");
        page.Content.DrawBarcode(barcode, 0, 0, barcode.Width * 2, 40, new BarcodeStyle { TextFont = null, BarWidthReduction = 0.2 });

        var paths = new Paths();
        page.ReadContent(paths);
        var segments = Assert.Single(paths.Filled).Segments;
        Assert.Equal(20 + 0.1, segments[0].Points[0].X, 6); // quiet zone of 10 modules of 2 points, then half the reduction
        Assert.Equal(1.8, segments[1].Points[0].X - segments[0].Points[0].X, 6); // a narrow bar, 2 points less 0.2
        Assert.Equal(0, segments[0].Points[0].Y, 6); // no text band
        Assert.Empty(page.GetLetters());

        Assert.Throws<ArgumentOutOfRangeException>(() => page.Content.DrawBarcode(barcode, 0, 0, barcode.Width, 40, new BarcodeStyle { BarWidthReduction = 1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => page.Content.DrawBarcode(barcode, 0, 0, barcode.Width, 5));

        // A refused barcode writes nothing: the content is still balanced and can go on.
        page.Content.Rectangle(0, 0, 1, 1).Fill();
        Assert.Equal(2, ReadPaths(page).Filled.Count);
    }

    [Fact]
    public void In_pdf_a_the_text_takes_the_font_the_resolver_gives_helvetica()
    {
        var document = new PdfDocument
        {
            PdfA = PdfAConformance.PdfA2b,
            FontResolver = new Fonts.FontRegistry().AddFile("Helvetica", Fonts.FontStyle.Regular,
                Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "liberation", "LiberationSans-Regular.ttf")),
        };
        document.AddPage().Content.DrawBarcode(LinearBarcode.Ean13("400638133393"), 100, 500, 117, 60);
        using var stream = new MemoryStream();
        document.Save(stream); // PDF/A refuses a font that isn't embedded

        PdfPage page = PdfDocument.Open(stream.ToArray()).Pages[0];
        Assert.All(page.GetLetters(), letter => Assert.Contains("LiberationSans", letter.FontName, StringComparison.Ordinal));
    }

    /// <summary>
    /// Writes one page of every symbology next to the test binaries, with the data each holds, for zxing-cpp
    /// (tools/validate/barcodes.py) to decode.
    /// </summary>
    [Fact]
    public void Barcodes_are_written_for_external_decoding()
    {
        (string Name, LinearBarcode Barcode)[] barcodes =
        [
            ("code128-text", LinearBarcode.Code128("PdfOmnibus Code 128!")),
            ("code128-mixed", LinearBarcode.Code128("INV-2026-000123456/A")),
            ("gs1-128", LinearBarcode.Gs1128("(01)09501101530003(17)261231(10)AB-123(21)XY9")),
            ("code39", LinearBarcode.Code39("PDFLIB-39 $/+%")),
            ("code39-check", LinearBarcode.Code39("CODE 39", checkDigit: true)),
            ("ean13", LinearBarcode.Ean13("400638133393")),
            ("ean8", LinearBarcode.Ean8("9638507")),
            ("upca", LinearBarcode.UpcA("03600029145")),
            ("itf", LinearBarcode.Itf("0123456789")),
            ("itf14", LinearBarcode.Itf14("1001234567890")),
        ];
        string folder = Path.Combine(AppContext.BaseDirectory, "BarcodeOutput");
        System.IO.Directory.CreateDirectory(folder);
        foreach (var (name, barcode) in barcodes)
        {
            var document = new PdfDocument();
            document.AddPage(new PageSize(barcode.Width * 1.5 + 40, 140)).Content.DrawBarcode(barcode, 20, 20, barcode.Width * 1.5, 100);
            document.Save(Path.Combine(folder, $"{name}.pdf"));
            File.WriteAllText(Path.Combine(folder, $"{name}.txt"), $"{barcode.Symbology}\n{barcode.Text}\n");
        }

        Assert.Equal(barcodes.Length, System.IO.Directory.GetFiles(folder, "*.pdf").Length);
    }
}
