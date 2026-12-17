using System.Globalization;
using System.Text;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Forms;

/// <summary>
/// The two normal appearances of a new check box or radio button (ISO 32000-1, 12.7.4.2.3): "on" and /Off. A check
/// box is its background and border, with ZapfDingbats' check mark when on; a radio button is a circle, with a dot
/// when on. Viewers switch between them by /AS.
/// </summary>
internal static class ButtonAppearance
{
    // ZapfDingbats' check mark (a20, "4"): 846 units wide, from 14 below the baseline to 705 above (its AFM).
    private const double CheckWidth = 0.846;
    private const double CheckBottom = -0.014;
    private const double CheckTop = 0.705;

    // A circle of four Bézier curves: the control points are this far along the tangents, for a radius of 1.
    private const double Kappa = 0.5523;

    public static void Draw(PdfForm form, PdfDictionary widget, string onState, PdfFieldStyle style, bool radio)
    {
        PdfObjectTable objects = form.Objects;
        var rect = (PdfArray)widget["Rect"]!;
        double width = Math.Abs(((PdfNumber)rect[2]).ToDouble() - ((PdfNumber)rect[0]).ToDouble());
        double height = Math.Abs(((PdfNumber)rect[3]).ToDouble() - ((PdfNumber)rect[1]).ToDouble());
        PdfReference zapf = form.Document.GetFontReference(StandardFont.ZapfDingbats);
        widget["DA"] = PdfString.FromText($"/ZaDb 0 Tf {PdfFieldStyle.Operator(style.TextColor, stroke: false)}");

        PdfReference Appearance(bool on)
        {
            var content = new StringBuilder();
            if (radio)
            {
                DrawRadio(content, style, width, height, on);
            }
            else
            {
                double inset = FieldAppearance.DrawBorder(content, objects, widget, objects.Resolve<PdfDictionary>(widget["MK"]), width, height);
                if (on)
                {
                    double size = Math.Max(1, Math.Min((width - (2 * inset)) / CheckWidth, (height - (2 * inset)) / (CheckTop - CheckBottom)) * 0.85);
                    double x = (width - (CheckWidth * size)) / 2, y = (height / 2) - ((CheckTop + CheckBottom) / 2 * size);
                    content.Append(CultureInfo.InvariantCulture,
                        $"q BT /ZaDb {N(size)} Tf {PdfFieldStyle.Operator(style.TextColor, stroke: false)} {N(x)} {N(y)} Td (4) Tj ET Q\n");
                }
            }

            var stream = new PdfStream(Encoding.ASCII.GetBytes(content.ToString()), new PdfDictionary
            {
                ["Type"] = new PdfName("XObject"),
                ["Subtype"] = new PdfName("Form"),
                ["BBox"] = PdfArray.FromNumbers(0, 0, width, height),
                ["Resources"] = new PdfDictionary { ["Font"] = new PdfDictionary { ["ZaDb"] = zapf } },
            });
            return objects.Add(stream);
        }

        widget["AP"] = new PdfDictionary
        {
            ["N"] = new PdfDictionary { [onState] = Appearance(on: true), ["Off"] = Appearance(on: false) },
        };
        widget["AS"] = new PdfName("Off");
    }

    // A circle filling the square: background, border, and a dot of half its size in the text color when on.
    private static void DrawRadio(StringBuilder content, PdfFieldStyle style, double width, double height, bool on)
    {
        double cx = width / 2, cy = height / 2;
        double border = style.BorderColor is null ? 0 : style.BorderWidth;
        double radius = Math.Max(0.5, (Math.Min(width, height) / 2) - (border / 2));
        if (style.BackgroundColor is { } background)
        {
            content.Append(PdfFieldStyle.Operator(background, stroke: false)).Append(' ');
            Circle(content, cx, cy, radius);
            content.Append("f\n");
        }

        if (style.BorderColor is { } color && border > 0)
        {
            content.Append(PdfFieldStyle.Operator(color, stroke: true)).Append(CultureInfo.InvariantCulture, $" {N(border)} w ");
            Circle(content, cx, cy, radius);
            content.Append("S\n");
        }

        if (on)
        {
            content.Append(PdfFieldStyle.Operator(style.TextColor, stroke: false)).Append(' ');
            Circle(content, cx, cy, Math.Max(0.5, (radius - border) / 2));
            content.Append("f\n");
        }
    }

    private static void Circle(StringBuilder content, double cx, double cy, double r)
    {
        double k = Kappa * r;
        content.Append(CultureInfo.InvariantCulture, $"{N(cx + r)} {N(cy)} m ");
        content.Append(CultureInfo.InvariantCulture, $"{N(cx + r)} {N(cy + k)} {N(cx + k)} {N(cy + r)} {N(cx)} {N(cy + r)} c ");
        content.Append(CultureInfo.InvariantCulture, $"{N(cx - k)} {N(cy + r)} {N(cx - r)} {N(cy + k)} {N(cx - r)} {N(cy)} c ");
        content.Append(CultureInfo.InvariantCulture, $"{N(cx - r)} {N(cy - k)} {N(cx - k)} {N(cy - r)} {N(cx)} {N(cy - r)} c ");
        content.Append(CultureInfo.InvariantCulture, $"{N(cx + k)} {N(cy - r)} {N(cx + r)} {N(cy - k)} {N(cx + r)} {N(cy)} c ");
    }

    private static string N(double value) => FieldAppearance.N(value);
}
