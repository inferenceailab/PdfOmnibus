using System.Globalization;
using PdfOmnibus.Content;
using PdfOmnibus.IO;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Forms;

/// <summary>
/// How a new field looks: its text size and color, and its border and background (ISO 32000-1, 12.5.6.19, 12.7.3.3).
/// Text is set in Helvetica, which viewers have, so they can draw what readers type.
/// </summary>
/// <example><code>
/// var style = new PdfFieldStyle { FontSize = 10, BackgroundColor = Color.Rgb(0.9, 0.95, 1) };
/// form.AddTextField("name", page, 72, 700, 200, 20, style);
/// </code></example>
public sealed record PdfFieldStyle
{
    /// <summary>The default: 12-point black text, a 1-point black border, no background.</summary>
    public static PdfFieldStyle Default { get; } = new();

    /// <summary>The text size in points; 0 lets the field fit the text to its size.</summary>
    public double FontSize { get; init; } = 12;

    /// <summary>The color of the text, and of a check box's check mark and a radio button's dot.</summary>
    public Color TextColor { get; init; } = Color.Black;

    /// <summary>The border's color, or null for no border.</summary>
    public Color? BorderColor { get; init; } = Color.Black;

    /// <summary>The background, or null to let the page show through.</summary>
    public Color? BackgroundColor { get; init; }

    /// <summary>The border's width in points.</summary>
    public double BorderWidth { get; init; } = 1;

    // The default appearance string: Helvetica, or ZapfDingbats for buttons, at the size, in the text color.
    internal PdfString DefaultAppearance(string font) =>
        PdfString.FromText($"/{font} {PdfFormat.Real(FontSize)} Tf {Operator(TextColor, stroke: false)}");

    // The appearance characteristics (/MK) and border style (/BS) of a widget.
    internal void ApplyTo(PdfDictionary widget)
    {
        var mk = new PdfDictionary();
        if (BorderColor is { } border)
        {
            mk["BC"] = PdfArray.FromNumbers(border.Components);
        }

        if (BackgroundColor is { } background)
        {
            mk["BG"] = PdfArray.FromNumbers(background.Components);
        }

        widget["MK"] = mk;
        widget["BS"] = new PdfDictionary { ["W"] = new PdfReal(BorderWidth), ["S"] = new PdfName("S") };
    }

    internal static string Operator(Color color, bool stroke)
    {
        string components = string.Join(' ', color.Components.Select(c => PdfFormat.Real(c)));
        string op = color.Space switch
        {
            DeviceColorSpace.DeviceGray => "g",
            DeviceColorSpace.DeviceRgb => "rg",
            _ => "k",
        };
        return string.Create(CultureInfo.InvariantCulture, $"{components} {(stroke ? op.ToUpperInvariant() : op)}");
    }

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(FontSize, nameof(FontSize));
        ArgumentOutOfRangeException.ThrowIfNegative(BorderWidth, nameof(BorderWidth));
    }
}
