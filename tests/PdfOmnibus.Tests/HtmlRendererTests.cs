using PdfOmnibus.Html;

namespace PdfOmnibus.Tests;

/// <summary>
/// HTML to PDF in one call: from text, a stream or a file, its relative URLs resolving against its folder,
/// with a default page size, extra stylesheets, fonts and warnings as the options say.
/// </summary>
public class HtmlRendererTests
{
    [Fact]
    public void Html_text_renders_to_a_pdf_with_its_title()
    {
        PdfDocument pdf = PdfDocument.Open(HtmlRenderer.Render("<title>Greeting</title><p>Hello, world</p>", new HtmlRenderOptions { Fonts = [] }));

        Assert.Equal("Greeting", pdf.Info.Title);
        Assert.Contains("Hello, world", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Equal(595.28, pdf.Pages[0].Width, 1); // A4, as WeasyPrint's default
    }

    [Fact]
    public void A_files_relative_urls_resolve_against_its_folder()
    {
        string folder = Directory.CreateTempSubdirectory("pdfomnibus-html-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "style.css"), "p { font-size: 20pt }");
            File.WriteAllText(Path.Combine(folder, "page.html"), "<link rel=stylesheet href=style.css><p>Big</p>");

            PdfDocument pdf = PdfDocument.Open(HtmlRenderer.RenderFile(Path.Combine(folder, "page.html"), new HtmlRenderOptions { Fonts = [] }));

            Assert.Equal(20, pdf.Pages[0].GetLetters()[0].FontSize, 3);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_page_size_option_gives_way_to_the_documents_own_and_stylesheets_come_after_its_rules()
    {
        var options = new HtmlRenderOptions { Fonts = [], PageSize = (300, 200), StyleSheets = ["p { font-size: 6pt }"] };

        PdfDocument plain = PdfDocument.Open(HtmlRenderer.Render("<p style='margin: 0'>x</p>", options));
        Assert.Equal((300, 200), (plain.Pages[0].Width, plain.Pages[0].Height));
        Assert.Equal(6, plain.Pages[0].GetLetters()[0].FontSize, 3);

        PdfDocument sized = PdfDocument.Open(HtmlRenderer.Render("<style>@page { size: 400pt 250pt } p { font-size: 30pt }</style><p>x</p>", options));
        Assert.Equal((400, 250), (sized.Pages[0].Width, sized.Pages[0].Height));
        Assert.Equal(6, sized.Pages[0].GetLetters()[0].FontSize, 3); // the option's stylesheet after the document's
    }

    [Fact]
    public void A_stream_is_read_as_utf8_and_warnings_reach_the_callback()
    {
        var warnings = new List<string>();
        using var html = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<p style='font-family: Missing'>Grüße</p>"));
        using var output = new MemoryStream();

        HtmlRenderer.Render(html, output, new HtmlRenderOptions { Fonts = [], Warning = warnings.Add });

        Assert.Contains("Grüße", PdfDocument.Open(output.ToArray()).Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Contains(warnings, w => w.Contains("Missing", StringComparison.Ordinal));
    }

    [Fact]
    public void A_layout_pdfomnibus_does_not_do_is_refused_by_name()
    {
        var error = Assert.Throws<HtmlException>(() => HtmlRenderer.Render("<div style='display: grid'>x</div>", new HtmlRenderOptions { Fonts = [] }));

        Assert.StartsWith("display: grid", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("transform", "rotate(90deg)")]
    [InlineData("columns", "2")]
    [InlineData("columns", "10em 2")]
    [InlineData("column-count", "2")]
    [InlineData("column-width", "10em")]
    public void Unsupported_layout_is_refused_with_the_property_value_and_element(string property, string value)
    {
        var error = Assert.Throws<HtmlException>(() => HtmlRenderer.Render($"<div style='{property}:{value}'>Sample</div>", new() { Fonts = [] }));
        Assert.Contains(property, error.Message, StringComparison.Ordinal);
        Assert.Contains(value, error.Message, StringComparison.Ordinal);
        Assert.Contains("/div", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_refusals_use_the_cascade_and_resolved_variables()
    {
        var options = new HtmlRenderOptions { Fonts = [] };
        HtmlRenderer.Render("<div style='transform:rotate(90deg);transform:none;column-count:auto'>OK</div>", options);
        HtmlRenderer.Render("<div style='column-count:2;columns:auto'>OK</div>", options);
        HtmlRenderer.Render("<div style='columns:2;column-count:auto'>OK</div>", options);
        Assert.Throws<HtmlException>(() => HtmlRenderer.Render("<div style='columns:10em 2;column-count:auto'>Sample</div>", options));
        Assert.Throws<HtmlException>(() => HtmlRenderer.Render("<div style='--n:2;column-count:var(--n)'>Sample</div>", options));
    }

    [Theory]
    [InlineData("opacity", "0")]
    [InlineData("border-radius", "2px")]
    [InlineData("box-shadow", "1px 2px black")]
    [InlineData("text-shadow", "1px 2px black")]
    [InlineData("background-image", "linear-gradient(red, blue)")]
    public void Unsupported_decorations_warn_the_caller(string property, string value)
    {
        var warnings = new List<string>();
        HtmlRenderer.Render($"<p style='{property}:{value}'>Sample</p>", new() { Fonts = [], Warning = warnings.Add });
        Assert.Contains(warnings, warning => warning.Contains(property, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Parallel_renders_resolve_initial_values_independently()
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renders = Enumerable.Range(1, 16).Select(async number =>
        {
            await start.Task;
            byte[] bytes = HtmlRenderer.Render($"<p style='font-size:{number + 10}pt;color:initial'>Item {number}</p>", new() { Fonts = [] });
            PdfPage page = PdfDocument.Open(bytes).Pages[0];
            Assert.Equal($"Item {number}", page.ExtractText().Trim());
            Assert.Equal(number + 10, page.GetLetters()[0].FontSize, 3);
        }).ToArray();
        start.SetResult();
        await Task.WhenAll(renders);
    }

    [Theory]
    [InlineData("<div style='column-count:1'>x</div>")]
    [InlineData("<div style='columns:1'>x</div>")]
    [InlineData("<div style='columns:10em 1'>x</div>")]
    [InlineData("<div style='transform:translateZ(0)'>x</div>")]
    [InlineData("<div style='transform:scale(1) rotate(0deg) translate(0, 0px)'>x</div>")]
    [InlineData("<div style='transform:matrix(1,0,0,1,0,0)'>x</div>")]
    [InlineData("<div style='transform:wobble(3)'>x</div>")]
    [InlineData("<div style='column-count:none'>x</div>")]
    [InlineData("<p><span style='transform:rotate(9deg);columns:2'>x</span></p>")]
    [InlineData("<div style='display:none;transform:rotate(9deg);columns:2'>hidden</div><p>x</p>")]
    public void Transforms_and_columns_that_change_nothing_are_laid_out(string html)
    {
        byte[] bytes = HtmlRenderer.Render(html, new() { Fonts = [] });
        Assert.Equal("x", PdfDocument.Open(bytes).Pages[0].ExtractText().Trim());
    }

    [Theory]
    [InlineData("<div style='transform:translateZ(0) scale(2)'>x</div>")]
    [InlineData("<div style='transform:translate(calc(1px + 2px))'>x</div>")]
    [InlineData("<p><span style='display:inline-block;transform:rotate(9deg)'>x</span></p>")]
    [InlineData("<div style='columns:2;columns:wrong'>x</div>")] // the invalid one doesn't count
    public void Transforms_and_columns_that_change_the_layout_are_refused(string html) =>
        Assert.Throws<HtmlException>(() => HtmlRenderer.Render(html, new() { Fonts = [] }));

    [Theory]
    [InlineData("opacity:1")]
    [InlineData("opacity:100%")]
    [InlineData("box-shadow:none")]
    [InlineData("text-shadow:initial")]
    [InlineData("border-radius:0 0px")]
    public void Decorations_that_show_nothing_give_no_warning(string style)
    {
        var warnings = new List<string>();
        HtmlRenderer.Render($"<p style='{style}'>Sample</p>", new() { Fonts = [], Warning = warnings.Add });
        Assert.Empty(warnings);
    }
}
