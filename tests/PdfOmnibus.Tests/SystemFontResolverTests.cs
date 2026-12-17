using PdfOmnibus.Fonts;
using PdfOmnibus.Fonts.TrueType;

namespace PdfOmnibus.Tests;

/// <summary>
/// Installed fonts found by family and style from their own name and OS/2 tables: what an XSL-FO
/// document's <c>font-family="Arial"</c> needs. .otf fonts too.
/// </summary>
public sealed class SystemFontResolverTests : IDisposable
{
    private static readonly string Fonts = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts");
    private readonly string _folder = Directory.CreateTempSubdirectory("pdfomnibus-fonts").FullName;

    public SystemFontResolverTests()
    {
        // File names that say nothing, in a subfolder: the resolver must read the fonts, not their names.
        Directory.CreateDirectory(Path.Combine(_folder, "sub"));
        File.Copy(Path.Combine(Fonts, "noto", "NotoSans-Regular.ttf"), Path.Combine(_folder, "a.ttf"));
        File.Copy(Path.Combine(Fonts, "noto", "NotoSans-Bold.ttf"), Path.Combine(_folder, "sub", "b.TTF"));
        File.Copy(Path.Combine(Fonts, "PdfLibTest.ttc"), Path.Combine(_folder, "c.ttc"));
        File.WriteAllText(Path.Combine(_folder, "broken.ttf"), "not a font");
        File.Copy(Path.Combine(Fonts, "PdfLibTestCid-Regular.otf"), Path.Combine(_folder, "sub", "d.OTF"));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Fonts_are_found_by_the_family_and_style_their_tables_give()
    {
        var resolver = new SystemFontResolver([_folder]);

        FontSource regular = resolver.Resolve("noto sans", FontStyle.Regular)!;
        FontSource bold = resolver.Resolve("Noto Sans", FontStyle.Bold)!;

        Assert.Equal(("Noto Sans", "Regular"), Names(regular));
        Assert.Equal(("Noto Sans", "Bold"), Names(bold));
        Assert.Null(resolver.Resolve("Noto Sans", FontStyle.Italic)); // no italic installed: no stand-in
        Assert.Null(resolver.Resolve("Arial", FontStyle.Regular));
    }

    [Fact]
    public void A_collections_faces_are_found_with_their_index()
    {
        var resolver = new SystemFontResolver([_folder]);
        byte[] collection = File.ReadAllBytes(Path.Combine(Fonts, "PdfLibTest.ttc"));
        int faces = TrueTypeFont.CountFaces(collection);

        var found = Enumerable.Range(0, faces).Select(i => TrueTypeFont.Parse(collection, i)).Select(f => (f.FamilyName, f.SubfamilyName)).ToList();
        Assert.Contains(found[0].FamilyName, resolver.Families, StringComparer.OrdinalIgnoreCase);
        FontSource bold = resolver.Resolve(found[0].FamilyName, FontStyle.Bold)!;
        Assert.EndsWith("c.ttc", bold.Description, StringComparison.Ordinal);
        Assert.Equal("Bold", TrueTypeFont.Parse(bold).SubfamilyName);
    }

    [Fact]
    public void Missing_folders_and_unreadable_files_are_passed_over()
    {
        var resolver = new SystemFontResolver([Path.Combine(_folder, "missing"), _folder]);

        Assert.NotNull(resolver.Resolve("Noto Sans", FontStyle.Regular));
    }

    [Fact]
    public void Otf_fonts_are_found()
    {
        FontSource source = new SystemFontResolver([_folder]).Resolve("PdfLib Test CID", FontStyle.Regular)!;

        Assert.EndsWith("d.OTF", source.Description, StringComparison.Ordinal);
        Assert.True(TrueTypeFont.Parse(source).HasCffOutlines);
    }

    [Fact]
    public void A_document_set_in_an_installed_otf_font_embeds_shapes_and_extracts_it()
    {
        var document = new PdfDocument();
        PdfFont font = document.EmbedFont(new SystemFontResolver([_folder]), "PdfLib Test CID");
        using var shaper = new PdfOmnibus.Shaping.HarfBuzz.HarfBuzzShaper();
        document.AddPage().Content.DrawText(
            PdfOmnibus.Text.TextBlock.Create("AB aBA", new PdfOmnibus.Text.TextStyle(font, 12) { Shaper = shaper }, 300), 72, 760);
        using var output = new MemoryStream();
        document.Save(output);

        Assert.Equal("AB aBA", PdfDocument.Open(output.ToArray()).Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void A_face_installed_with_both_outlines_resolves_to_the_truetype_one()
    {
        // PdfLibTest-Regular.otf has the family and style of the collection's first face: the same font as .otf.
        File.Copy(Path.Combine(Fonts, "PdfLibTest-Regular.otf"), Path.Combine(_folder, "0.otf"));
        FontSource source = new SystemFontResolver([_folder]).Resolve("PdfLib Test", FontStyle.Regular)!;

        Assert.EndsWith("c.ttc", source.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Cff2_fonts_are_left_out()
    {
        byte[] font = File.ReadAllBytes(Path.Combine(Fonts, "PdfLibTestCff-Regular.otf"));
        font[font.AsSpan().IndexOf("CFF "u8) + 3] = (byte)'2';
        File.WriteAllBytes(Path.Combine(_folder, "variable.otf"), font);

        Assert.Null(new SystemFontResolver([_folder]).Resolve("PdfLib Test CFF", FontStyle.Regular));
    }

    private static (string, string) Names(FontSource source)
    {
        TrueTypeFont font = TrueTypeFont.Parse(source);
        return (font.FamilyName, font.SubfamilyName);
    }
}
