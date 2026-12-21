using System.Text;
using PdfOmnibus.Fo;
using PdfOmnibus.Fonts;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// What stylesheets written for Antenna House declare beside their content: axf:document-info,
/// fo:declarations with color profiles, rgb-icc() colors, XSL 1.0's position, and fonts from a folder, found whatever
/// the case of their family name, .otf ones included; and axf:kerning-mode.
/// </summary>
public class FoExtensionTests
{
    private const string Axf = "http://www.antennahouse.com/names/XSL/Extensions";

    private static (PdfDocument Document, PdfDocument Saved, FoFormatter Formatter) Format(string flow, string beforeMasters = "", IFontResolver? fonts = null)
    {
        string fo = $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" xmlns:axf="{Axf}" font-family="Helvetica" font-size="10pt">
              {beforeMasters}
              <fo:layout-master-set>
                <fo:simple-page-master master-name="m" page-width="200pt" page-height="200pt"><fo:region-body/></fo:simple-page-master>
              </fo:layout-master-set>
              <fo:page-sequence master-reference="m"><fo:flow flow-name="xsl-region-body">{flow}</fo:flow></fo:page-sequence>
            </fo:root>
            """;
        var document = new PdfDocument();
        var formatter = new FoFormatter(FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(fo))), fonts is null ? [] : [fonts]);
        formatter.Format(document);
        using var stream = new MemoryStream();
        document.Save(stream);
        return (document, PdfDocument.Open(stream.ToArray()), formatter);
    }

    private sealed class Recorder : IContentListener
    {
        public List<PathEvent> Paths { get; } = [];

        public void PaintPath(PathEvent path) => Paths.Add(path);
    }

    [Fact]
    public void Document_info_comes_from_axf_document_info()
    {
        var (_, saved, formatter) = Format("<fo:block>Text</fo:block>",
            """
            <axf:document-info name="title" value="A title"/>
            <axf:document-info name="subject" value="A subject"/>
            <axf:document-info name="author" value="An author"/>
            <axf:document-info name="keywords" value="one, two"/>
            <axf:document-info name="producer" value="A producer"/>
            <axf:document-info name="pagemode" value="fullscreen"/>
            """);

        Assert.Equal(("A title", "A subject", "An author", "one, two", "A producer"),
            (saved.Info.Title, saved.Info.Subject, saved.Info.Author, saved.Info.Keywords, saved.Info.Producer));
        Assert.Contains(formatter.Warnings, w => w.Contains("pagemode", StringComparison.Ordinal));
    }

    [Fact]
    public void Declarations_and_color_profiles_are_accepted()
    {
        var (_, saved, formatter) = Format("<fo:block>Text</fo:block>",
            """<fo:declarations><fo:color-profile src="url(file:///C:/profiles/cmyk.icc)" color-profile-name="#CMYK"/></fo:declarations>""");

        Assert.Equal("Text", saved.Pages[0].ExtractText().Trim());
        Assert.Empty(formatter.Warnings);
    }

    [Theory]
    [InlineData("rgb-icc(255, 0, 0, #CMYK, 0, 1, 1, 0)", "DeviceCMYK", new double[] { 0, 1, 1, 0 })]
    [InlineData("rgb-icc(255, 0, 0, some-profile)", "DeviceRGB", new double[] { 1, 0, 0 })]
    [InlineData("rgb-icc(12,34,56,#CMYK,10%,90%,80%,5%)", "DeviceCMYK", new double[] { 0.1, 0.9, 0.8, 0.05 })]
    [InlineData("rgb-icc(12,34,56,#CMYK,12.5%,0%,100%,0)", "DeviceCMYK", new double[] { 0.125, 0, 1, 0 })]
    [InlineData("rgb-icc(12,34,56,#CMYK,-10%,150%,0.5,2)", "DeviceCMYK", new double[] { 0, 1, 0.5, 1 })]
    [InlineData("rgb-icc(#CMYK,0,0,0,0.6)", "DeviceCMYK", new double[] { 0, 0, 0, 0.6 })] // without the fallback
    [InlineData("rgb-icc( #cmyk , 0%, 20%, 100%, 0% )", "DeviceCMYK", new double[] { 0, 0.2, 1, 0 })]
    [InlineData("rgb-icc(&quot;#CMYK&quot;,0,0,0,1)", "DeviceCMYK", new double[] { 0, 0, 0, 1 })]
    [InlineData("rgb-icc(#Grayscale,0.25)", "DeviceGray", new double[] { 0.25 })]
    [InlineData("rgb-icc(255,0,0,#Grayscale,40%)", "DeviceGray", new double[] { 0.4 })]
    [InlineData("rgb-icc(255,0,0,some-profile,0.4)", "DeviceRGB", new double[] { 1, 0, 0 })] // one value of an unknown profile
    [InlineData("rgb-icc(255,0,0,#CMYK,0,1,1,x)", "DeviceRGB", new double[] { 1, 0, 0 })]
    public void Rgb_icc_colors_are_their_cmyk_values_or_their_fallback(string color, string space, double[] components)
    {
        var recorder = new Recorder();
        Format($"<fo:block background-color='{color}'>Text</fo:block>").Saved.Pages[0].ReadContent(recorder);
        PathEvent background = recorder.Paths.First(p => p.Fill);

        Assert.Equal(space, background.FillColor.Space);
        Assert.Equal(components, background.FillColor.Components);
    }

    [Fact]
    public void Position_absolute_places_a_container_as_absolute_position_does()
    {
        var (_, saved, formatter) = Format(
            "<fo:block>First</fo:block><fo:block-container position='absolute' top='100pt' left='50pt' width='80pt' height='20pt'><fo:block>Placed</fo:block></fo:block-container>");
        Letter p = saved.Pages[0].GetLetters().First(l => l.Text == "P");

        Assert.Equal(50, p.X, 1);
        Assert.Equal(200 - 100 - FoBlockTests.FirstBaseline, p.Y, 3);
        Assert.Empty(formatter.Warnings);
    }

    [Fact]
    public void Position_relative_is_left_out_with_a_warning() =>
        Assert.Contains(Format("<fo:block-container position='relative'><fo:block>X</fo:block></fo:block-container>").Formatter.Warnings,
            w => w.Contains("position=\"relative\"", StringComparison.Ordinal));

    [Fact]
    public void Fonts_from_a_folder_are_found_whatever_the_case_of_their_family_name()
    {
        // An .otf font, as barcode fonts often are: the CFF test font stands in for one.
        string folder = Directory.CreateTempSubdirectory("pdfomnibus-fo-fonts").FullName;
        try
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "PdfLibTestCff-Regular.otf"), Path.Combine(folder, "barcode.otf"));
            var (_, saved, formatter) = Format("<fo:block font-family='PDFLIB TEST CFF'>AB</fo:block>", fonts: new SystemFontResolver([folder]));

            Assert.Empty(formatter.Warnings);
            Assert.Equal("AB", saved.Pages[0].ExtractText().Trim());
            Assert.Contains("PdfLibTestCff-Regular", saved.Pages[0].GetLetters()[0].FontName, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // axf:kerning-mode: none sets the text unkerned, pair kerns it, auto (the initial value) leaves it to the options,
    // which kern; inherited. Noto Sans kerns A·V and V·A through GPOS only.
    [Theory]
    [InlineData("", true)]
    [InlineData("axf:kerning-mode=\"auto\"", true)]
    [InlineData("axf:kerning-mode=\"pair\"", true)]
    [InlineData("axf:kerning-mode=\"none\"", false)]
    public void Kerning_mode_kerns_text_or_not(string mode, bool kerned)
    {
        string noto = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf");
        var fonts = new FontRegistry().AddFile("T", FontStyle.Regular, noto);
        var (_, saved, formatter) = Format($"<fo:block font-family=\"T\" font-size=\"12pt\" {mode}><fo:inline>AVAVAV</fo:inline></fo:block>", fonts: fonts);

        PdfFont font = new PdfDocument().EmbedFont(File.ReadAllBytes(noto));
        double unkerned = (3 * font.GetWidth('A')) + (2 * font.GetWidth('V'));
        double kerning = (3 * font.GetKerning('A', 'V')) + (2 * font.GetKerning('V', 'A'));
        Assert.True(kerning < 0);
        Assert.Equal((unkerned + (kerned ? kerning : 0)) * 12 / 1000, saved.Pages[0].GetLetters()[^1].X, 3);
        Assert.Empty(formatter.Warnings);
    }
}
