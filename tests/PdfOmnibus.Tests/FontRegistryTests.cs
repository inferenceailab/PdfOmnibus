using PdfOmnibus.Fonts;

namespace PdfOmnibus.Tests;

/// <summary>Font resolvers: fonts from explicit files, resources and bytes, never the OS.</summary>
public class FontRegistryTests
{
    private static readonly string Fonts = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts");
    private static readonly string Regular = Path.Combine(Fonts, "PdfLibTest-Regular.ttf");
    private static readonly string Bold = Path.Combine(Fonts, "PdfLibTest-Bold.ttf");
    private static readonly string Collection = Path.Combine(Fonts, "PdfLibTest.ttc");

    [Fact]
    public void File_font_resolves_to_the_file_bytes()
    {
        var registry = new FontRegistry().AddFile("PdfLib Test", FontStyle.Regular, Regular);

        FontSource font = registry.Resolve("PdfLib Test", FontStyle.Regular)!;
        Assert.Equal(File.ReadAllBytes(Regular), font.Data);
        Assert.Equal(0, font.FaceIndex);
        Assert.Equal(Regular, font.Description);
    }

    [Fact]
    public void Each_style_resolves_to_its_own_file()
    {
        var registry = new FontRegistry()
            .AddFile("PdfLib Test", FontStyle.Regular, Regular)
            .AddFile("PdfLib Test", FontStyle.Bold, Bold);

        Assert.Equal(File.ReadAllBytes(Bold), registry.Resolve("PdfLib Test", FontStyle.Bold)!.Data);
        Assert.Equal(File.ReadAllBytes(Regular), registry.Resolve("PdfLib Test", FontStyle.Regular)!.Data);
    }

    [Fact]
    public void Family_names_match_without_regard_to_case_or_outer_spaces()
    {
        var registry = new FontRegistry().AddFile("PdfLib Test", FontStyle.Regular, Regular);
        Assert.NotNull(registry.Resolve("  pdflib TEST ", FontStyle.Regular));
    }

    [Fact]
    public void Missing_family_or_style_resolves_to_null()
    {
        var registry = new FontRegistry().AddFile("PdfLib Test", FontStyle.Regular, Regular);

        Assert.Null(registry.Resolve("PdfLib Test", FontStyle.Bold));
        Assert.Null(registry.Resolve("PdfLib Test", FontStyle.Italic));
        Assert.Null(registry.Resolve("Other", FontStyle.Regular));
    }

    [Fact]
    public void Embedded_resource_font_resolves_to_its_bytes()
    {
        var registry = new FontRegistry()
            .AddResource("PdfLib Test", FontStyle.Bold, typeof(FontRegistryTests).Assembly, "PdfOmnibus.Tests.Fonts.PdfLibTest-Bold.ttf");

        FontSource font = registry.Resolve("PdfLib Test", FontStyle.Bold)!;
        Assert.Equal(File.ReadAllBytes(Bold), font.Data);
        Assert.Equal("PdfOmnibus.Tests:PdfOmnibus.Tests.Fonts.PdfLibTest-Bold.ttf", font.Description);
    }

    [Fact]
    public void Bytes_font_resolves_to_the_same_array()
    {
        byte[] data = File.ReadAllBytes(Regular);
        var registry = new FontRegistry().AddBytes("PdfLib Test", FontStyle.Italic, data);
        Assert.Same(data, registry.Resolve("PdfLib Test", FontStyle.Italic)!.Data);
    }

    [Fact]
    public void Collection_faces_are_chosen_by_index()
    {
        var registry = new FontRegistry()
            .AddFile("PdfLib Test", FontStyle.Regular, Collection, faceIndex: 0)
            .AddFile("PdfLib Test", FontStyle.Bold, Collection, faceIndex: 1);

        Assert.Equal(1, registry.Resolve("PdfLib Test", FontStyle.Bold)!.FaceIndex);
        Assert.Equal(0, registry.Resolve("PdfLib Test", FontStyle.Regular)!.FaceIndex);
    }

    [Fact]
    public void Files_are_read_once()
    {
        var registry = new FontRegistry().AddFile("PdfLib Test", FontStyle.Regular, Regular);
        Assert.Same(registry.Resolve("PdfLib Test", FontStyle.Regular), registry.Resolve("pdflib test", FontStyle.Regular));
    }

    [Fact]
    public void Adding_again_replaces_the_entry()
    {
        var registry = new FontRegistry()
            .AddFile("PdfLib Test", FontStyle.Regular, Regular)
            .AddFile("PdfLib Test", FontStyle.Regular, Bold);

        Assert.Equal(File.ReadAllBytes(Bold), registry.Resolve("PdfLib Test", FontStyle.Regular)!.Data);
    }

    [Theory]
    [InlineData(400, 400)]
    [InlineData(450, 500)] // between 400 and 500: up to 500 first
    [InlineData(500, 500)]
    [InlineData(600, 700)] // heavier first above 500
    [InlineData(950, 700)] // then the heaviest lighter one
    [InlineData(300, 200)] // lighter first below 400
    [InlineData(100, 200)] // then the lightest heavier one
    public void Faces_by_weight_are_found_as_css_matches_them(int wanted, int found)
    {
        var registry = new FontRegistry();
        foreach (int weight in new[] { 200, 400, 500, 700 })
        {
            registry.AddBytes("Family", weight, italic: false, [(byte)(weight / 100)]);
        }

        registry.AddBytes("Family", 400, italic: true, [99]);
        Assert.Equal(found / 100, registry.Resolve("family", wanted, italic: false)!.Data[0]);
        Assert.Equal(99, registry.Resolve("Family", wanted, italic: true)!.Data[0]); // italic faces for italic text, the only one
        Assert.NotNull(registry.Resolve("Family", FontStyle.Bold));
        Assert.Null(registry.Resolve("Other", 400, italic: false));
    }

    [Fact]
    public void Mistakes_are_reported_when_the_font_is_added()
    {
        var registry = new FontRegistry();
        Assert.Throws<FileNotFoundException>(() => registry.AddFile("X", FontStyle.Regular, Path.Combine(Fonts, "missing.ttf")));
        Assert.Throws<ArgumentException>(() => registry.AddResource("X", FontStyle.Regular, typeof(FontRegistryTests).Assembly, "No.Such.Resource"));
        Assert.Throws<ArgumentException>(() => registry.AddFile(" ", FontStyle.Regular, Regular));
        Assert.Throws<ArgumentOutOfRangeException>(() => registry.AddFile("X", (FontStyle)4, Regular));
        Assert.Throws<ArgumentOutOfRangeException>(() => registry.AddFile("X", FontStyle.Regular, Regular, faceIndex: -1));
    }

    [Fact]
    public void Any_class_can_be_a_resolver()
    {
        IFontResolver resolver = new SingleFontResolver(File.ReadAllBytes(Regular));
        Assert.NotNull(resolver.Resolve("anything", FontStyle.BoldItalic));
    }

    private sealed class SingleFontResolver(byte[] data) : IFontResolver
    {
        public FontSource? Resolve(string family, FontStyle style) => new(data, Description: "the only font");
    }
}
