namespace PdfOmnibus.Content;

/// <summary>How glyphs are painted (ISO 32000-1, 9.3.6, Table 106).</summary>
public enum TextRenderingMode
{
    /// <summary>Fill the glyphs with the fill color. The default.</summary>
    Fill = 0,

    /// <summary>Stroke the glyph outlines with the stroke color and line style.</summary>
    Stroke = 1,

    /// <summary>Fill, then stroke.</summary>
    FillAndStroke = 2,

    /// <summary>Paint nothing. The text can still be selected and searched, which is how OCR layers work.</summary>
    Invisible = 3,

    /// <summary>Fill, and add the glyphs to the clipping path at the end of the text object.</summary>
    FillAndClip = 4,

    /// <summary>Stroke, and add the glyphs to the clipping path at the end of the text object.</summary>
    StrokeAndClip = 5,

    /// <summary>Fill and stroke, and add the glyphs to the clipping path at the end of the text object.</summary>
    FillStrokeAndClip = 6,

    /// <summary>Only add the glyphs to the clipping path, so later drawing shows through the letters.</summary>
    Clip = 7,
}
