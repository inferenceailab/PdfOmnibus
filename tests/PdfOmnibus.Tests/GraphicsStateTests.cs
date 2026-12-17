using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;

namespace PdfOmnibus.Tests;

/// <summary>q, Q and cm (ISO 32000-1, 8.3.3, 8.4.2, 8.4.4).</summary>
public class GraphicsStateTests
{
    private static ContentBuilder NewContent() => new PdfDocument().AddPage().Content;

    private static string Text(ContentBuilder content) => Encoding.ASCII.GetString(content.ToArray());

    [Fact]
    public void Save_and_restore_write_q_and_Q() =>
        Assert.Equal("q\nq\nQ\nQ\n", Text(NewContent().SaveState().SaveState().RestoreState().RestoreState()));

    [Fact]
    public void Restore_without_save_throws() =>
        Assert.Throws<InvalidOperationException>(() => NewContent().RestoreState());

    [Fact]
    public void Save_with_an_open_save_state_throws()
    {
        var document = new PdfDocument();
        document.AddPage().Content.SaveState().SaveState().RestoreState();

        var error = Assert.Throws<InvalidOperationException>(() => PdfAssert.SaveAndCheck(document));
        Assert.Contains("1 SaveState()", error.Message);
    }

    [Fact]
    public void Nesting_deeper_than_28_levels_throws()
    {
        ContentBuilder content = NewContent();
        for (int i = 0; i < 28; i++)
        {
            content.SaveState();
        }

        Assert.Throws<InvalidOperationException>(() => content.SaveState());
    }

    [Fact]
    public void State_operators_are_not_allowed_inside_a_text_object()
    {
        Assert.Throws<InvalidOperationException>(() => NewContent().BeginText().SaveState());
        Assert.Throws<InvalidOperationException>(() => NewContent().SaveState().BeginText().RestoreState());
        Assert.Throws<InvalidOperationException>(() => NewContent().BeginText().Translate(1, 2));
    }

    [Fact]
    public void Transform_writes_the_six_matrix_values() =>
        Assert.Equal("1 2 3 4 5.5 -6 cm\n", Text(NewContent().Transform(1, 2, 3, 4, 5.5, -6)));

    [Theory]
    [InlineData("translate", "1 0 0 1 10 20 cm\n")]
    [InlineData("scale", "2 0 0 0.5 0 0 cm\n")]
    [InlineData("rotate90", "0 1 -1 0 0 0 cm\n")]
    [InlineData("rotate30", "0.86603 0.5 -0.5 0.86603 0 0 cm\n")]
    public void Helpers_write_the_spec_matrices(string helper, string expected)
    {
        ContentBuilder content = NewContent();
        _ = helper switch
        {
            "translate" => content.Translate(10, 20),
            "scale" => content.Scale(2, 0.5),
            "rotate90" => content.Rotate(90),
            _ => content.Rotate(30),
        };
        Assert.Equal(expected, Text(content));
    }

    [Fact]
    public void Font_selected_inside_saved_state_is_gone_after_restore()
    {
        ContentBuilder content = NewContent()
            .SaveState().SetFont(StandardFont.Helvetica, 12).RestoreState()
            .BeginText();

        Assert.Throws<InvalidOperationException>(() => content.ShowText("x"));
    }

    [Fact]
    public void Font_selected_before_saved_state_survives_restore()
    {
        ContentBuilder content = NewContent()
            .SetFont(StandardFont.Helvetica, 12)
            .SaveState().SetFont(StandardFont.Courier, 10).RestoreState()
            .BeginText().ShowText("x").EndText();

        Assert.EndsWith("BT\n(x) Tj\nET\n", Text(content));
    }

    [Fact]
    public void Rotated_text_saves_as_a_valid_file()
    {
        var document = new PdfDocument { CompressContent = false };
        document.AddPage().Content
            .SaveState().Translate(300, 400).Rotate(45)
            .BeginText().SetFont(StandardFont.Helvetica, 12).ShowText("Rotated").EndText()
            .RestoreState();

        string pdf = PdfAssert.SaveAndCheck(document);
        Assert.Contains("q\n1 0 0 1 300 400 cm\n0.70711 0.70711 -0.70711 0.70711 0 0 cm\nBT\n", pdf);
    }
}
