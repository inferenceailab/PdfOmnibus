using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;

namespace PdfOmnibus.Tests;

/// <summary>Path construction, painting and clipping (ISO 32000-1, 8.5).</summary>
public class PathTests
{
    private static ContentBuilder NewContent() => new PdfDocument().AddPage().Content;

    private static string Text(ContentBuilder content) => Encoding.ASCII.GetString(content.ToArray());

    // ---------------------------------------------------------------- one test per operator

    [Fact]
    public void Construction_operators_write_their_operands() =>
        Assert.Equal(
            "10 20 m\n30 40 l\n1 2 3 4 5 6 c\n3 4 5 6 v\n1 2 5 6 y\nh\n0 0 100 50.5 re\nS\n",
            Text(NewContent()
                .MoveTo(10, 20).LineTo(30, 40)
                .CurveTo(1, 2, 3, 4, 5, 6).CurveToV(3, 4, 5, 6).CurveToY(1, 2, 5, 6)
                .ClosePath().Rectangle(0, 0, 100, 50.5)
                .Stroke()));

    [Theory]
    [InlineData("stroke", "S")]
    [InlineData("closeAndStroke", "s")]
    [InlineData("fill", "f")]
    [InlineData("fillEvenOdd", "f*")]
    [InlineData("fillAndStroke", "B")]
    [InlineData("fillAndStrokeEvenOdd", "B*")]
    [InlineData("closeFillAndStroke", "b")]
    [InlineData("closeFillAndStrokeEvenOdd", "b*")]
    [InlineData("endPath", "n")]
    public void Painting_operators(string method, string op)
    {
        ContentBuilder content = NewContent().Rectangle(0, 0, 10, 10);
        _ = method switch
        {
            "stroke" => content.Stroke(),
            "closeAndStroke" => content.CloseAndStroke(),
            "fill" => content.Fill(),
            "fillEvenOdd" => content.Fill(FillRule.EvenOdd),
            "fillAndStroke" => content.FillAndStroke(),
            "fillAndStrokeEvenOdd" => content.FillAndStroke(FillRule.EvenOdd),
            "closeFillAndStroke" => content.CloseFillAndStroke(),
            "closeFillAndStrokeEvenOdd" => content.CloseFillAndStroke(FillRule.EvenOdd),
            _ => content.EndPath(),
        };
        Assert.Equal($"0 0 10 10 re\n{op}\n", Text(content));
    }

    [Theory]
    [InlineData(FillRule.NonZero, "W")]
    [InlineData(FillRule.EvenOdd, "W*")]
    public void Clip_comes_right_before_the_painting_operator(FillRule rule, string op) =>
        Assert.Equal($"q\n0 0 10 10 re\n{op}\nn\nQ\n",
            Text(NewContent().SaveState().Rectangle(0, 0, 10, 10).Clip(rule).EndPath().RestoreState()));

    [Fact]
    public void Page_level_operators_work_again_after_painting() =>
        Assert.Equal("0 0 1 1 re\nf\nq\nQ\n", Text(NewContent().Rectangle(0, 0, 1, 1).Fill().SaveState().RestoreState()));

    // ---------------------------------------------------------------- misuse

    [Fact]
    public void Segments_need_an_open_path()
    {
        Assert.Throws<InvalidOperationException>(() => NewContent().LineTo(1, 1));
        Assert.Throws<InvalidOperationException>(() => NewContent().CurveTo(1, 1, 2, 2, 3, 3));
        Assert.Throws<InvalidOperationException>(() => NewContent().CurveToV(1, 1, 2, 2));
        Assert.Throws<InvalidOperationException>(() => NewContent().CurveToY(1, 1, 2, 2));
        Assert.Throws<InvalidOperationException>(() => NewContent().ClosePath());
    }

    [Fact]
    public void Painting_needs_an_open_path()
    {
        var error = Assert.Throws<InvalidOperationException>(() => NewContent().Stroke());
        Assert.Contains("needs an open path", error.Message);
        Assert.Throws<InvalidOperationException>(() => NewContent().EndPath());
        Assert.Throws<InvalidOperationException>(() => NewContent().Clip());
    }

    [Fact]
    public void Only_path_operators_are_allowed_inside_a_path()
    {
        ContentBuilder Open() => NewContent().MoveTo(0, 0);

        var error = Assert.Throws<InvalidOperationException>(() => Open().BeginText());
        Assert.Contains("while a path is open", error.Message);
        Assert.Throws<InvalidOperationException>(() => Open().SetFont(StandardFont.Helvetica, 12));
        Assert.Throws<InvalidOperationException>(() => Open().SaveState());
        Assert.Throws<InvalidOperationException>(() => Open().Translate(1, 1));
    }

    [Fact]
    public void Paths_are_not_allowed_inside_a_text_object()
    {
        Assert.Throws<InvalidOperationException>(() => NewContent().BeginText().MoveTo(0, 0));
        Assert.Throws<InvalidOperationException>(() => NewContent().BeginText().Rectangle(0, 0, 1, 1));
    }

    [Fact]
    public void Nothing_but_painting_may_follow_clip()
    {
        Assert.Throws<InvalidOperationException>(() => NewContent().Rectangle(0, 0, 1, 1).Clip().LineTo(2, 2));
        Assert.Throws<InvalidOperationException>(() => NewContent().Rectangle(0, 0, 1, 1).Clip().Clip());
    }

    [Fact]
    public void Save_with_an_unpainted_path_throws()
    {
        var document = new PdfDocument();
        document.AddPage().Content.MoveTo(0, 0).LineTo(10, 10);

        var error = Assert.Throws<InvalidOperationException>(() => PdfAssert.SaveAndCheck(document));
        Assert.Contains("never painted", error.Message);
    }

    // ---------------------------------------------------------------- whole files

    [Fact]
    public void Shapes_and_clipped_text_save_as_a_valid_file()
    {
        var document = new PdfDocument { CompressContent = false };
        document.AddPage().Content
            .MoveTo(100, 100).LineTo(200, 100).LineTo(150, 180).ClosePath().FillAndStroke()
            .SaveState().Rectangle(50, 50, 100, 20).Clip().EndPath()
            .BeginText().SetFont(StandardFont.Helvetica, 24).MoveTextPosition(50, 52).ShowText("Clipped").EndText()
            .RestoreState();

        string pdf = PdfAssert.SaveAndCheck(document);
        Assert.Contains("100 100 m\n200 100 l\n150 180 l\nh\nB\n", pdf);
        Assert.Contains("50 50 100 20 re\nW\nn\n", pdf);
    }
}
