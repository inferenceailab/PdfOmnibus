using System.Text;
using PdfOmnibus.Fo;
using PdfOmnibus.Reading;
using static PdfOmnibus.Tests.FoBlockTests;

namespace PdfOmnibus.Tests;

/// <summary>
/// Barcodes in fo:instream-foreign-object, in Barcode4J's XML: sized by module width and height as
/// Barcode4J 2.1's defaults say, turned by orientation, settings PdfOmnibus can't follow refused by name. Pages are 200 by 200
/// points with no margins, so a barcode alone in the first block starts at the page's top-left corner.
/// </summary>
public class FoBarcodeTests
{
    private const double Mm = 72 / 25.4;

    private sealed class Recorder : IContentListener
    {
        public List<PathEvent> Fills { get; } = [];

        public void PaintPath(PathEvent path)
        {
            if (path.Fill)
            {
                Fills.Add(path);
            }
        }
    }

    private static string Barcode(string symbology, string message = "PDF-42", string root = "") =>
        $"<fo:block font-size='0pt'><fo:instream-foreign-object><barcode:barcode xmlns:barcode='http://barcode4j.krysalis.org/ns' message='{message}' {root}>{symbology}</barcode:barcode></fo:instream-foreign-object></fo:block>";

    // The corners of every rectangle of the first page's filled paths.
    private static (List<(double X, double Y)> Points, Formatted Formatted) Bars(string body)
    {
        Formatted formatted = Format(body);
        var recorder = new Recorder();
        formatted.Pages[0].ReadContent(recorder);
        return ([.. recorder.Fills.SelectMany(p => p.Segments).SelectMany(s => s.Points)], formatted);
    }

    [Fact]
    public void Code_128_takes_barcode4js_module_width_height_and_quiet_zone()
    {
        var (points, formatted) = Bars(Barcode("<barcode:code128><barcode:human-readable><barcode:placement>none</barcode:placement></barcode:human-readable></barcode:code128>"));

        // PDF-42 in code set B: start, six symbols, check, stop: 8 · 11 + 13 = 101 modules of 0.21 mm, after 10 of quiet zone.
        double module = 0.21 * Mm;
        Assert.Equal(10 * module, points.Min(p => p.X), Hundredth);
        Assert.Equal((10 + 101) * module, points.Max(p => p.X), Hundredth);
        Assert.Equal(200, points.Max(p => p.Y), Hundredth);
        Assert.Equal(200 - (15 * Mm), points.Min(p => p.Y), Hundredth); // 15 mm of bars, no text
        Assert.Empty(formatted.Pages[0].GetLetters());
        Assert.Empty(formatted.Formatter.Warnings);
    }

    [Fact]
    public void The_text_goes_under_the_bars_in_its_font_and_size()
    {
        var (points, formatted) = Bars(Barcode("<barcode:ean-13><barcode:height>20mm</barcode:height><barcode:human-readable><barcode:font-size>10pt</barcode:font-size></barcode:human-readable></barcode:ean-13>", "400638133393"));

        Assert.Equal("4006381333931", string.Concat(formatted.Pages[0].GetLetters().Select(l => l.Text)));
        Assert.All(formatted.Pages[0].GetLetters(), l => Assert.Equal(10, l.FontSize, 3));
        // Bars 20 mm high above an 11-point text band (1.1 of the font size); the guards reach 55% into it.
        List<double> bottoms = [.. points.Select(p => p.Y).Where(y => y < 199).Distinct().Order()];
        Assert.Equal(200 - (20 * Mm) - (11 * 0.55), bottoms[0], Hundredth);
        Assert.Equal(200 - (20 * Mm), bottoms[^1], Hundredth);
    }

    [Fact]
    public void A_qr_code_is_drawn_in_module_widths_with_its_quiet_zone()
    {
        var (points, _) = Bars(Barcode("<barcode:qr><barcode:module-width>1mm</barcode:module-width><barcode:ec-level>M</barcode:ec-level></barcode:qr>", "https://example.org"));

        // Version 2 at M: 25 modules, after 4 of quiet zone.
        Assert.Equal(4 * Mm, points.Min(p => p.X), Hundredth);
        Assert.Equal(29 * Mm, points.Max(p => p.X), Hundredth);
        Assert.Equal(200 - (4 * Mm), points.Max(p => p.Y), Hundredth);
    }

    [Fact]
    public void A_datamatrix_takes_a_shape_and_a_fixed_size()
    {
        var (points, _) = Bars(Barcode("<barcode:datamatrix><barcode:module-width>1mm</barcode:module-width><barcode:quiet-zone enabled='false'/><barcode:min-symbol-size>48x16</barcode:min-symbol-size><barcode:max-symbol-size>48x16</barcode:max-symbol-size></barcode:datamatrix>", "A"));

        Assert.Equal(0, points.Min(p => p.X), Hundredth);
        Assert.Equal(48 * Mm, points.Max(p => p.X), Hundredth); // 48 columns wide
        Assert.Equal(200 - (16 * Mm), points.Min(p => p.Y), Hundredth); // 16 rows high
    }

    [Fact]
    public void Orientation_turns_the_barcode_counter_clockwise()
    {
        var (upright, _) = Bars(Barcode("<barcode:qr><barcode:module-width>1mm</barcode:module-width></barcode:qr>", "PDF"));
        var (turned, _) = Bars(Barcode("<barcode:code128><barcode:module-width>1pt</barcode:module-width><barcode:height>30pt</barcode:height><barcode:human-readable><barcode:placement>none</barcode:placement></barcode:human-readable></barcode:code128>", "1234", "orientation='90'"));

        Assert.Equal(21 * Mm, upright.Max(p => p.X) - upright.Min(p => p.X), Hundredth);

        // Upright: 30 points high, start C, 12, 34, check, stop: 4 · 11 + 13 = 57 modules wide. Turned: 30 wide, 57 high.
        Assert.Equal(30, turned.Max(p => p.X) - turned.Min(p => p.X), Hundredth);
        Assert.Equal(57, turned.Max(p => p.Y) - turned.Min(p => p.Y), Hundredth);
    }

    [Theory]
    [InlineData("<barcode:pdf417/>", "barcode:pdf417 isn't a symbology PdfOmnibus draws")]
    [InlineData("<barcode:code128><barcode:human-readable><barcode:placement>top</barcode:placement></barcode:human-readable></barcode:code128>", "placement \"top\" isn't supported")]
    [InlineData("<barcode:code39><barcode:extended-charset>true</barcode:extended-charset></barcode:code39>", "extended-charset \"true\" isn't supported")]
    [InlineData("<barcode:code128><barcode:bar-height>3mm</barcode:bar-height></barcode:code128>", "barcode:bar-height isn't supported in barcode:code128")]
    [InlineData("<barcode:ean-13/>", "EAN-13 takes 12 digits")]
    [InlineData("<barcode:qr><barcode:ec-level>X</barcode:ec-level></barcode:qr>", "ec-level \"X\" isn't L, M, Q or H")]
    public void What_pdfomnibus_cant_draw_is_refused_by_name(string symbology, string error) =>
        Assert.Contains(error, Assert.Throws<FoException>(() => Format(Barcode(symbology))).Message);

    [Fact]
    public void Wide_factor_and_a_bearer_box_are_warned_about_not_refused()
    {
        var (_, itf) = Bars(Barcode("<barcode:itf-14><barcode:wide-factor>2.5</barcode:wide-factor></barcode:itf-14>", "1001234567890"));

        Assert.Contains(itf.Formatter.Warnings, w => w.Contains("wide-factor 2.5 was not followed", StringComparison.Ordinal));
        Assert.Contains(itf.Formatter.Warnings, w => w.Contains("without the bearer box", StringComparison.Ordinal));
    }

    [Fact]
    public void Java_escapes_in_the_message_are_read()
    {
        var (_, formatted) = Bars(Barcode("<barcode:code128/>", @"AA"));

        Assert.Equal("AA", string.Concat(formatted.Pages[0].GetLetters().Select(l => l.Text)));
        Assert.Contains("incomplete escape", Assert.Throws<FoException>(() => Format(Barcode("<barcode:code128/>", @"A\u00"))).Message);
        Assert.Contains("only FOP fills in", Assert.Throws<FoException>(() => Format(Barcode("<barcode:code128/>", "#page-number#"))).Message);
    }

    /// <summary>Writes the barcodes of the sample's kinds as XSL-FO formats them, for zxing-cpp to decode.</summary>
    [Fact]
    public void Formatted_barcodes_are_written_for_external_decoding()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "FoBarcodeOutput");
        System.IO.Directory.CreateDirectory(folder);
        foreach (var (name, symbology, message, expected) in new[]
        {
            ("fo-code128", "<barcode:code128/>", "PDF-2026-0042", "PDF-2026-0042"),
            ("fo-ean13", "<barcode:ean-13/>", "400638133393", "4006381333931"),
            ("fo-qr", "<barcode:qr><barcode:module-width>1mm</barcode:module-width></barcode:qr>", "https://example.org/fo", "https://example.org/fo"),
            ("fo-datamatrix", "<barcode:datamatrix><barcode:module-width>1mm</barcode:module-width></barcode:datamatrix>", "FO-DATAMATRIX-1", "FO-DATAMATRIX-1"),
            ("fo-code39-turned", "<barcode:code39/>", "TURNED 90", "TURNED 90"),
        })
        {
            string body = Barcode(symbology, message, name.EndsWith("turned", StringComparison.Ordinal) ? "orientation='90'" : "");
            string fo = $"""
                <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" font-family="Helvetica" font-size="10pt">
                  <fo:layout-master-set>
                    <fo:simple-page-master master-name="m" page-width="300pt" page-height="300pt" margin="20pt"><fo:region-body/></fo:simple-page-master>
                  </fo:layout-master-set>
                  <fo:page-sequence master-reference="m"><fo:flow flow-name="xsl-region-body">{body}</fo:flow></fo:page-sequence>
                </fo:root>
                """;
            var document = new PdfDocument();
            new FoFormatter(FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(fo)))).Format(document);
            document.Save(Path.Combine(folder, name + ".pdf"));
            File.WriteAllText(Path.Combine(folder, name + ".txt"), $"Fo\n{expected}\n", new UTF8Encoding(false));
        }

        Assert.Equal(5, System.IO.Directory.GetFiles(folder, "fo-*.pdf").Length);
    }
}
