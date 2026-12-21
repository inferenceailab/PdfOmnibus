using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fo;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;
using static PdfOmnibus.Tests.FoBlockTests;

namespace PdfOmnibus.Tests;

/// <summary>
/// SVG files in fo:external-graphic: drawn as the same svg in the FO is, in any encoding XML has, and as large as their
/// width and height or, without them, as the area they are in, where Antenna House draws them. Pages are 200 by 200
/// points with no margins.
/// </summary>
public sealed class FoSvgFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("pdfomnibus-fo-svg").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private sealed class Recorder : IContentListener
    {
        public List<PathEvent> Paths { get; } = [];

        public List<ImageEvent> Images { get; } = [];

        public void PaintPath(PathEvent path) => Paths.Add(path);

        public void DrawImage(ImageEvent image) => Images.Add(image);
    }

    private Formatted Layout(string body, FoOptions? options = null) => Format(body, options: (options ?? new FoOptions()) with { BaseDirectory = _folder });

    private Recorder Record(string body, FoOptions? options = null)
    {
        var recorder = new Recorder();
        Layout(body, options).Pages[0].ReadContent(recorder);
        return recorder;
    }

    private void Write(string svg, Encoding? encoding = null) => File.WriteAllText(Path.Combine(_folder, "a.svg"), svg, encoding ?? new UTF8Encoding(false));

    private static string Graphic(string attributes = "") => $"<fo:block font-size='0pt'><fo:external-graphic src='url(a.svg)' {attributes}/></fo:block>";

    // The shapes filled, each as left, top, right and bottom from the page's top left corner.
    private static List<double[]> Boxes(Recorder drawn) =>
        [.. drawn.Paths.Where(p => p.Fill).Select(p => p.Segments.SelectMany(s => s.Points).ToList())
            .Select(points => new[] { points.Min(p => p.X), 200 - points.Max(p => p.Y), points.Max(p => p.X), 200 - points.Min(p => p.Y) })];

    private static void Near(double[] expected, double[] actual) =>
        Assert.All(expected.Zip(actual), pair => Assert.Equal(pair.First, pair.Second, Hundredth));

    [Fact]
    public void A_file_is_drawn_as_the_same_svg_in_the_fo()
    {
        const string Svg = "<svg width='30mm' height='20mm' viewBox='0 0 300 200'><rect x='10' y='20' width='100' height='50' style='fill:rgb-icc(255,0,0,#CMYK,0%,100%,90%,5%)'/>"
            + "<g transform='rotate(10)'><path d='M10 100 L200 100 L100 150 Z' fill='navy' stroke='red' stroke-width='3'/></g></svg>";
        Write(Svg);

        string attributes = "content-width='40mm' scaling='uniform'";
        string file = Layout(Graphic(attributes)).Content[0];

        Assert.Equal(Layout($"<fo:block font-size='0pt'><fo:instream-foreign-object {attributes}>{Svg}</fo:instream-foreign-object></fo:block>").Content[0], file);
        Assert.Contains("0 1 0.9 0.05 k", file, StringComparison.Ordinal);
    }

    public static TheoryData<string, string> Encodings => new()
    {
        { "utf-8", "" },
        { "utf-8", "<?xml version='1.0'?>" },
        { "utf-8", "<!-- made by hand -->\r\n" },
        { "utf-8", "<!DOCTYPE svg PUBLIC '-//W3C//DTD SVG 1.1//EN' 'http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd'>" },
        { "utf-8", "  \n" },
        { "utf-8-bom", "<?xml version='1.0' encoding='utf-8'?>" },
        { "utf-16", "<?xml version='1.0' encoding='utf-16'?>" },
        { "utf-16BE", "" },
        { "iso-8859-1", "<?xml version='1.0' encoding='iso-8859-1'?>" },
    };

    [Theory]
    [MemberData(nameof(Encodings))]
    public void Files_are_read_in_the_encoding_they_are_in(string encoding, string prolog)
    {
        Write($"{prolog}<svg xmlns='http://www.w3.org/2000/svg' width='100' height='40'><text x='5' y='20' font-family='Helvetica' font-size='10'>Zürich</text></svg>",
            encoding == "utf-8" ? new UTF8Encoding(false) : encoding == "utf-8-bom" ? new UTF8Encoding(true) : Encoding.GetEncoding(encoding));

        Assert.Equal("Zürich", Layout(Graphic()).Pages[0].ExtractText().Trim());
    }

    // Antenna House 7.0's, measured: a width and height left out are all of the area, and a percentage is of it.
    private const string ToFit = "height='100%' scaling='uniform' content-width='scale-to-fit' content-height='scale-to-fit'";

    [Theory]
    [InlineData("viewBox='0 0 100 50'", "", new double[] { 0, 50, 200, 150 })]
    [InlineData("width='100%' height='100%' viewBox='0 0 100 50'", "", new double[] { 0, 50, 200, 150 })]
    [InlineData("width='50%' height='50%' viewBox='0 0 100 50'", "", new double[] { 0, 25, 100, 75 })]
    [InlineData("width='60pt' viewBox='0 0 100 50'", "", new double[] { 0, 0, 60, 30 })]
    [InlineData("height='20pt' viewBox='0 0 100 50'", "", new double[] { 0, 0, 40, 20 })]
    [InlineData("", "", new double[] { 0, 0, 75, 37.5 })] // its pixels, from the area's corner
    [InlineData("", ToFit, new double[] { 0, 0, 75, 37.5 })]
    [InlineData("width='50pt' height='100pt'", ToFit, new double[] { 0, 0, 150, 75 })] // a size of its own is scaled, here to twice its own
    public void A_file_without_a_size_takes_it_from_where_it_is(string size, string attributes, double[] expected)
    {
        Write($"<svg {size}><rect width='100' height='50' fill='blue'/></svg>");

        Near(expected, Assert.Single(Boxes(Record(Graphic(attributes)))));
    }

    [Fact]
    public void The_area_is_the_block_container_around_it_and_each_gives_its_own_size()
    {
        Write("<svg viewBox='0 0 100 50'><rect width='100' height='50' fill='blue'/></svg>");
        string In(int left, int top, int width, int height) =>
            $"<fo:block-container position='absolute' left='{left}pt' top='{top}pt' width='{width}pt' height='{height}pt'>{Graphic(ToFit)}</fo:block-container>";

        List<double[]> boxes = Boxes(Record(In(40, 30, 150, 90) + In(10, 130, 30, 60) + In(40, 30, 150, 90)));

        Assert.Equal(3, boxes.Count);
        Near([40, 37.5, 190, 112.5], boxes[0]);
        Near([10, 152.5, 40, 167.5], boxes[1]);
        Near(boxes[0], boxes[2]);
    }

    [Theory]
    [InlineData("0 0 100 50", "", new double[] { 40, 37.5, 190, 112.5 })] // as wide as the box
    [InlineData("0 0 50 100", "", new double[] { 92.5, 30, 182.5, 75 })] // as high as it: 45 wide, and the shape twice that
    [InlineData("0 0 100 50", "reference-orientation='90'", new double[] { 47.5, 30, 122.5, 180 })]
    public void A_graphic_without_any_size_fills_its_box(string viewBox, string attributes, double[] expected)
    {
        Write($"<svg viewBox='{viewBox}'><rect width='100' height='50' fill='blue'/></svg>");

        Near(expected, Assert.Single(Boxes(Record(
            $"<fo:block-container position='absolute' overflow='hidden' left='40pt' top='30pt' width='150pt' height='90pt' {attributes}>{Graphic()}</fo:block-container>"))));
    }

    [Fact]
    public void A_file_without_a_size_is_cut_where_its_area_ends()
    {
        Write("<svg><rect width='600' height='500' fill='blue'/></svg>");

        Recorder drawn = Record($"<fo:block-container position='absolute' left='40pt' top='30pt' width='150pt' height='90pt'>{Graphic(ToFit)}</fo:block-container>");
        List<(double X, double Y)> clip = [.. drawn.Paths.Last(p => p.Clip).Segments.SelectMany(s => s.Points)];

        Near([40, 30, 190, 120], [clip.Min(p => p.X), 200 - clip.Max(p => p.Y), clip.Max(p => p.X), 200 - clip.Min(p => p.Y)]);
    }

    [Fact]
    public void A_turned_block_container_gives_its_area_turned()
    {
        Write("<svg viewBox='0 0 100 50'><rect width='100' height='50' fill='blue'/></svg>");

        // 120 wide and 60 high as it is read, from the bottom up: 60 wide and 120 high on the page.
        Near([40, 30, 100, 150], Assert.Single(Boxes(Record(
            $"<fo:block-container position='absolute' left='40pt' top='30pt' width='120pt' height='60pt' reference-orientation='90'>{Graphic(ToFit)}</fo:block-container>"))));
    }

    [Fact]
    public void A_cmyk_tiff_in_a_file_keeps_its_inks()
    {
        string tiff = Convert.ToBase64String(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "tiff", "cmyk-lzw-differences.tif")));
        Write($"<svg xmlns:xlink='http://www.w3.org/1999/xlink' width='100pt' height='100pt'><image x='10pt' y='20pt' width='26pt' height='14pt' xlink:href='data:image/tiff;base64,{tiff}'/></svg>");

        ImageEvent image = Assert.Single(Record(Graphic()).Images);

        Assert.Equal("DeviceCMYK", Assert.IsType<PdfName>(image.XObject!.Dictionary["ColorSpace"]).Value);
        Assert.Equal(new byte[] { 0, 0, 255, 0, 19, 0, 255, 0 }, image.XObject.GetDecodedData()[..8]);
        Near([26, 14, 10, 200 - 34], [image.Ctm.A, image.Ctm.D, image.Ctm.E, image.Ctm.F]);
    }

    [Theory]
    [InlineData("<svg width='10' height='10'><rect></svg>", "a.svg", "can't be read")] // not well-formed
    [InlineData("<html><body/></html>", "a.svg", "is html, not svg")]
    [InlineData("<svg width='10' height='10'><filter/><rect width='5' height='5' filter='url(#f)'/></svg>", "external-graphic[1]", "filter")]
    [InlineData("<svg width='-10' height='10'/>", "external-graphic[1]", "negative")]
    [InlineData("<svg width='5em' height='10'/>", "external-graphic[1]", "5em")]
    public void What_cant_be_drawn_is_refused_by_name(string svg, string where, string named)
    {
        Write(svg);

        var error = Assert.Throws<FoException>(() => Layout(Graphic()));

        Assert.Contains(where, error.Message, StringComparison.Ordinal);
        Assert.Contains(named, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_outside_the_file_is_read()
    {
        File.WriteAllText(Path.Combine(_folder, "secret.txt"), "secret");
        Write("<!DOCTYPE svg [<!ENTITY s SYSTEM 'secret.txt'>]><svg width='100' height='40'><text y='20' font-family='Helvetica'>&s;</text></svg>");

        Assert.DoesNotContain("secret", Assert.Throws<FoException>(() => Layout(Graphic())).Message.Replace("secret.txt", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void Gray_output_makes_a_files_colors_gray()
    {
        Write("<svg width='100' height='50'><rect width='100' height='50' fill='red'/></svg>");

        PathEvent shape = Assert.Single(Record(Graphic(), new FoOptions { Grayscale = true }).Paths, p => p.Fill);

        Assert.Equal("DeviceGray", shape.FillColor.Space);
    }
}
