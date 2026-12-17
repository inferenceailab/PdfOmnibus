using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;

// Everything PdfOmnibus can draw so far, one labelled cell per feature, on three A4 pages:
//   1. paths and shapes, fill rules, clipping
//   2. color and line style
//   3. transforms and opacity
// Each label names the methods used, so you can find the code for any picture below.
// Content is left uncompressed so you can read the drawing operators in a text editor.

const double Left = 40;      // left edge of the grid
const double Top = 770;      // top edge of the grid
const double CellWidth = 172;
const double CellHeight = 175;
const double Gap = 8;        // space between cells

Color blue = Color.FromHex("#1F4E79");
Color orange = Color.FromHex("#ED7D31");
Color light = Color.FromHex("#FFF2CC");
Color red = Color.Rgb(0.9, 0.1, 0.1);

var document = new PdfDocument { CompressContent = false };
document.Info.Title = "PdfOmnibus shapes";
document.Info.Author = "PdfOmnibus sample";

// ---------------------------------------------------------------- page 1: paths and shapes

PdfPage page = NewPage("paths, shapes, fill rules, clipping");

Cell(page, 0, 0, "Lines\nMoveTo, LineTo, Stroke", c => c
    .SetLineWidth(2)
    .MoveTo(15, 30).LineTo(48, 110).LineTo(82, 30).LineTo(116, 110).LineTo(150, 30)
    .Stroke());

Cell(page, 0, 1, "Bézier curve: CurveTo (c)\ngray: control points", c => c
    .SetStrokeColor(Color.Gray(0.6)).SetFillColor(Color.Gray(0.6)).SetLineWidth(0.5)
    .Line(15, 30, 45, 130).Line(150, 30, 120, 130).Stroke()
    .Circle(45, 130, 3).Circle(120, 130, 3).Fill()
    .SetStrokeColor(blue).SetLineWidth(2)
    .MoveTo(15, 30).CurveTo(45, 130, 120, 130, 150, 30).Stroke());

Cell(page, 0, 2, "CurveToV (v), left\nCurveToY (y), right", c => c
    .SetStrokeColor(blue).SetLineWidth(2)
    .MoveTo(15, 30).CurveToV(45, 125, 75, 30).Stroke()
    .MoveTo(90, 30).CurveToY(120, 125, 150, 30).Stroke());

Cell(page, 1, 0, "Rectangle (re), and a triangle\nclosed with ClosePath (h)", c => c
    .SetLineWidth(2)
    .Rectangle(15, 30, 55, 85).Stroke()
    .MoveTo(90, 30).LineTo(150, 30).LineTo(120, 115).ClosePath().Stroke());

Cell(page, 1, 1, "Circle (filled) and\nEllipse (stroked)", c => c
    .SetFillColor(blue).Circle(45, 70, 32).Fill()
    .SetLineWidth(2).Ellipse(120, 70, 28, 45).Stroke());

Cell(page, 1, 2, "RoundedRectangle,\nradius 0, 10 and 25", c => c
    .SetFillColor(light)
    .RoundedRectangle(12, 30, 44, 90, 0).FillAndStroke()
    .RoundedRectangle(61, 30, 44, 90, 10).FillAndStroke()
    .RoundedRectangle(110, 30, 44, 90, 25).FillAndStroke());

Cell(page, 2, 0, "Stroke, Fill and\nFillAndStroke", c => c
    .SetFillColor(orange).SetStrokeColor(blue).SetLineWidth(3)
    .Rectangle(12, 45, 40, 40).Stroke()
    .Rectangle(62, 45, 40, 40).Fill()
    .Rectangle(112, 45, 40, 40).FillAndStroke());

Cell(page, 2, 1, "Fill(FillRule.NonZero):\nthe star's center is filled", c =>
    Star(c.SetFillColor(blue), 82, 65, 55).Fill(FillRule.NonZero));

Cell(page, 2, 2, "Fill(FillRule.EvenOdd):\nthe star's center is empty", c =>
    Star(c.SetFillColor(blue), 82, 65, 55).Fill(FillRule.EvenOdd));

Cell(page, 3, 0, "Two circles in one path:\nFill(EvenOdd) makes a ring", c => c
    .SetFillColor(orange)
    .Circle(82, 68, 50).Circle(82, 68, 25).Fill(FillRule.EvenOdd));

Cell(page, 3, 1, "Clip(): stripes only\ninside the circle", c =>
{
    c.SaveState().Circle(82, 68, 50).Clip().EndPath().SetFillColor(blue);
    for (int i = 0; i < 16; i++)
    {
        c.Rectangle(28 + (i * 7), 10, 3.5, 120);
    }

    c.Fill().RestoreState()
        .Circle(82, 68, 50).Stroke();
});

Cell(page, 3, 2, "Line() helper:\n16 lines from the center", c =>
{
    c.SetStrokeColor(blue).SetLineWidth(1.5).SetLineCap(LineCap.Round);
    for (int i = 0; i < 16; i++)
    {
        double angle = i * Math.PI / 8;
        c.Line(82, 68, 82 + (55 * Math.Cos(angle)), 68 + (55 * Math.Sin(angle)));
    }

    c.Stroke();
});

// ---------------------------------------------------------------- page 2: color and line style

page = NewPage("color and line style");

Cell(page, 0, 0, "DeviceGray:\n0, 0.25, 0.5, 0.75, 1", c =>
{
    c.SetLineWidth(0.5);
    for (int i = 0; i < 5; i++)
    {
        c.SetFillColor(Color.Gray(i * 0.25)).Rectangle(12 + (i * 29), 50, 24, 40).FillAndStroke();
    }
});

Cell(page, 0, 1, "DeviceRGB, the last two\nwith Color.FromHex", c => Swatches(c,
    Color.Rgb(1, 0, 0), Color.Rgb(0, 0.6, 0), Color.Rgb(0, 0, 1), Color.FromHex("#ED7D31"), Color.FromHex("#7030A0")));

Cell(page, 0, 2, "DeviceCMYK: C, M, Y, K\nand a CMYK red", c => Swatches(c,
    Color.Cmyk(1, 0, 0, 0), Color.Cmyk(0, 1, 0, 0), Color.Cmyk(0, 0, 1, 0), Color.Cmyk(0, 0, 0, 1), Color.Cmyk(0, 0.9, 0.85, 0)));

Cell(page, 1, 0, "SetStrokeColor", c => c
    .SetLineWidth(6)
    .SetStrokeColor(Color.Rgb(0.9, 0, 0)).Line(15, 105, 150, 105).Stroke()
    .SetStrokeColor(Color.Rgb(0, 0.6, 0)).Line(15, 75, 150, 75).Stroke()
    .SetStrokeColor(Color.Rgb(0, 0, 0.9)).Line(15, 45, 150, 45).Stroke());

Cell(page, 1, 1, "SetLineWidth:\n0.5, 1, 2, 4 and 8", c =>
{
    double[] widths = [0.5, 1, 2, 4, 8];
    for (int i = 0; i < widths.Length; i++)
    {
        double y = 115 - (i * 20);
        c.SetLineWidth(widths[i]).Line(15, y, 150, y).Stroke();
    }
});

Cell(page, 1, 2, "SetLineCap: Butt, Round,\nProjectingSquare. Red: end points", c => c
    .SetStrokeColor(blue).SetLineWidth(14)
    .SetLineCap(LineCap.Butt).Line(40, 105, 125, 105).Stroke()
    .SetLineCap(LineCap.Round).Line(40, 72, 125, 72).Stroke()
    .SetLineCap(LineCap.ProjectingSquare).Line(40, 39, 125, 39).Stroke()
    .SetStrokeColor(red).SetLineWidth(0.5).SetLineCap(LineCap.Butt)
    .Line(40, 22, 40, 122).Line(125, 22, 125, 122).Stroke());

Cell(page, 2, 0, "SetLineJoin: Miter,\nRound and Bevel", c =>
{
    c.SetStrokeColor(blue).SetLineWidth(9);
    LineJoin[] joins = [LineJoin.Miter, LineJoin.Round, LineJoin.Bevel];
    for (int i = 0; i < joins.Length; i++)
    {
        double x = i * 50;
        c.SetLineJoin(joins[i]).MoveTo(15 + x, 35).LineTo(35 + x, 110).LineTo(55 + x, 35).Stroke();
    }
});

Cell(page, 2, 1, "SetMiterLimit: 10, left, and\n1.5, right: the point is cut off", c => c
    .SetStrokeColor(blue).SetLineWidth(9)
    .SetMiterLimit(10).MoveTo(20, 35).LineTo(50, 115).LineTo(80, 35).Stroke()
    .SetMiterLimit(1.5).MoveTo(95, 35).LineTo(125, 115).LineTo(155, 35).Stroke());

Cell(page, 2, 2, "SetLineDash: [6 3], [2 2],\n[10 4 2 4], [6 3] with phase 4", c => c
    .SetLineWidth(2)
    .SetLineDash([6, 3]).Line(15, 110, 150, 110).Stroke()
    .SetLineDash([2, 2]).Line(15, 85, 150, 85).Stroke()
    .SetLineDash([10, 4, 2, 4]).Line(15, 60, 150, 60).Stroke()
    .SetLineDash([6, 3], phase: 4).Line(15, 35, 150, 35).Stroke());

Cell(page, 3, 0, "Dots: SetLineDash([0, 8])\nwith round caps", c => c
    .SetStrokeColor(orange).SetLineWidth(5).SetLineCap(LineCap.Round).SetLineDash([0, 8])
    .Line(15, 118, 150, 118).Stroke()
    .Circle(82, 58, 40).Stroke());

Cell(page, 3, 1, "Colors are graphics state:\nRestoreState() undoes them", c => c
    .SetFillColor(red).Rectangle(15, 45, 40, 40).Fill()
    .SaveState().SetFillColor(blue).Rectangle(62, 45, 40, 40).Fill().RestoreState()
    .Rectangle(109, 45, 40, 40).Fill());

Cell(page, 3, 2, "Different fill and stroke colors,\ndashed, with FillAndStroke", c => c
    .SetFillColor(light).SetStrokeColor(blue).SetLineWidth(5).SetLineDash([10, 5])
    .Circle(82, 66, 48).FillAndStroke());

// ---------------------------------------------------------------- page 3: transforms and opacity

page = NewPage("transforms and opacity");

Cell(page, 0, 0, "Translate: the same square\nat three origins", c =>
{
    Color[] colors = [blue, orange, Color.Gray(0.5)];
    for (int i = 0; i < colors.Length; i++)
    {
        c.SaveState().Translate(15 + (i * 48), 25 + (i * 30))
            .SetFillColor(colors[i]).Rectangle(0, 0, 35, 35).Fill()
            .RestoreState();
    }
});

Cell(page, 0, 1, "Rotate: 12 bars,\n30 degrees apart", c =>
{
    c.Translate(82, 66);
    for (int i = 0; i < 12; i++)
    {
        c.SaveState().Rotate(i * 30)
            .SetFillColor(Color.Rgb(i / 11.0, 0.35, 1 - (i / 11.0))).Rectangle(12, -4, 45, 8).Fill()
            .RestoreState();
    }
});

Cell(page, 0, 2, "Scale: one circle path at\n1, 0.75, 0.5 and 0.25", c =>
{
    c.Translate(82, 66);
    foreach (double scale in new[] { 1, 0.75, 0.5, 0.25 })
    {
        c.SaveState().Scale(scale, scale)
            .SetFillColor(Color.Gray(1 - (scale * 0.7))).Circle(0, 0, 55).Fill()
            .RestoreState();
    }
});

Cell(page, 1, 0, "Scale(-1, 1) mirrors:\nthe same text twice", c => c
    .BeginText().SetFont(StandardFont.HelveticaBold, 20).SetTextMatrix(1, 0, 0, 1, 15, 90).ShowText("Mirror").EndText()
    .SaveState().Translate(150, 40).Scale(-1, 1)
    .BeginText().SetFont(StandardFont.HelveticaBold, 20).ShowText("Mirror").EndText()
    .RestoreState());

Cell(page, 1, 1, "Skew: Transform(1, 0,\n0.5, 1, 0, 0)", c => c
    .Translate(20, 30).Transform(1, 0, 0.5, 1, 0, 0)
    .SetFillColor(light).Rectangle(0, 0, 70, 80).FillAndStroke());

Cell(page, 1, 2, "Combined: Translate, Rotate(45),\nScale(1.5). Gray: the original", c => c
    .SetStrokeColor(Color.Gray(0.7)).Rectangle(62, 46, 40, 40).Stroke()
    .Translate(82, 66).Rotate(45).Scale(1.5, 1.5)
    .SetStrokeColor(blue).Rectangle(-20, -20, 40, 40).Stroke());

Cell(page, 2, 0, "SetFillOpacity(0.5):\nthe overlaps blend", c => c
    .SetFillOpacity(0.5)
    .SetFillColor(Color.Rgb(1, 0, 0)).Circle(62, 82, 32).Fill()
    .SetFillColor(Color.Rgb(0, 0.7, 0)).Circle(102, 82, 32).Fill()
    .SetFillColor(Color.Rgb(0, 0, 1)).Circle(82, 48, 32).Fill());

Cell(page, 2, 1, "SetStrokeOpacity(0.5)", c => c
    .SetStrokeOpacity(0.5).SetLineWidth(16).SetLineCap(LineCap.Round)
    .SetStrokeColor(red).Line(25, 30, 140, 115).Stroke()
    .SetStrokeColor(blue).Line(25, 115, 140, 30).Stroke());

Cell(page, 2, 2, "Fill opacity 0.4 over text", c => c
    .BeginText().SetFont(StandardFont.HelveticaBold, 34).SetTextMatrix(1, 0, 0, 1, 12, 55).ShowText("PdfOmnibus").EndText()
    .SetFillOpacity(0.4).SetFillColor(blue).Rectangle(8, 40, 150, 55).Fill());

Cell(page, 3, 0, "SetOpacity(0.3) inside SaveState,\nopaque again after RestoreState", c => c
    .SetFillColor(orange)
    .SaveState().SetOpacity(0.3).Rectangle(15, 40, 60, 60).Fill().RestoreState()
    .Rectangle(90, 40, 60, 60).Fill());

Cell(page, 3, 1, "Rotated text:\nTranslate, then Rotate(35)", c => c
    .Translate(20, 30).Rotate(35)
    .BeginText().SetFont(StandardFont.TimesBold, 16).ShowText("Rotated 35°").EndText());

Cell(page, 3, 2, "Clipped by an ellipse:\nrotated stripes", c =>
{
    c.SaveState().Ellipse(82, 68, 65, 42).Clip().EndPath()
        .Translate(82, 68).Rotate(30).SetFillColor(orange);
    for (int i = 0; i < 14; i++)
    {
        c.Rectangle(-90 + (i * 13), -90, 6, 180);
    }

    c.Fill().RestoreState()
        .Ellipse(82, 68, 65, 42).Stroke();
});

string path = Path.GetFullPath("shapes.pdf");
document.Save(path);
Console.WriteLine($"Wrote {path}");

// ---------------------------------------------------------------- helpers

// A new A4 page with a title line.
PdfPage NewPage(string title)
{
    PdfPage newPage = document.AddPage(PageSize.A4);
    newPage.Content
        .BeginText()
        .SetFont(StandardFont.HelveticaBold, 16)
        .SetTextMatrix(1, 0, 0, 1, Left, newPage.Height - 50)
        .ShowText($"PdfOmnibus shapes, page {document.Pages.Count} of 3: {title}")
        .EndText();
    return newPage;
}

// Draws one grid cell. Translate moves the origin to the cell's bottom-left corner, so every
// drawing works in the same 164 x 167 box. SaveState/RestoreState keeps each cell's colors,
// line style, transforms and opacity from leaking into the next one.
void Cell(PdfPage target, int row, int column, string label, Action<ContentBuilder> draw)
{
    ContentBuilder c = target.Content;
    c.SaveState().Translate(Left + (column * CellWidth), Top - ((row + 1) * CellHeight));

    c.SetStrokeColor(Color.Gray(0.85)).SetLineWidth(0.5)
        .Rectangle(0, 0, CellWidth - Gap, CellHeight - Gap).Stroke()
        .SetStrokeColor(Color.Black).SetLineWidth(1);

    string[] lines = label.Split('\n');
    c.BeginText().SetFont(StandardFont.Helvetica, 8).SetLeading(10)
        .SetTextMatrix(1, 0, 0, 1, 6, CellHeight - Gap - 12)
        .ShowText(lines[0]);
    foreach (string line in lines.Skip(1))
    {
        c.NextLineAndShowText(line);
    }

    c.EndText();

    draw(c);
    c.RestoreState();
}

// Five color swatches in a row, outlined in black.
void Swatches(ContentBuilder c, params Color[] colors)
{
    c.SetLineWidth(0.5);
    for (int i = 0; i < colors.Length; i++)
    {
        c.SetFillColor(colors[i]).Rectangle(12 + (i * 29), 50, 24, 40).FillAndStroke();
    }
}

// A five-pointed star drawn as one self-intersecting path, so the fill rules give different results.
ContentBuilder Star(ContentBuilder c, double cx, double cy, double radius)
{
    for (int i = 0; i < 5; i++)
    {
        double angle = (90 + (i * 144)) * Math.PI / 180;
        double x = cx + (radius * Math.Cos(angle));
        double y = cy + (radius * Math.Sin(angle));
        if (i == 0)
        {
            c.MoveTo(x, y);
        }
        else
        {
            c.LineTo(x, y);
        }
    }

    return c.ClosePath();
}
