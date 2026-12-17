namespace PdfOmnibus.Content;

/// <summary>The shape at the open ends of stroked lines (ISO 32000-1, 8.4.3.3, Table 54).</summary>
public enum LineCap
{
    /// <summary>The stroke stops square at the end point. The default.</summary>
    Butt = 0,

    /// <summary>A half circle with the line width as diameter, centered on the end point.</summary>
    Round = 1,

    /// <summary>The stroke continues half a line width past the end point, then stops square.</summary>
    ProjectingSquare = 2,
}

/// <summary>The shape of corners where two segments of a stroked path meet (ISO 32000-1, 8.4.3.4, Table 55).</summary>
public enum LineJoin
{
    /// <summary>The outer edges extend until they meet in a sharp point, up to the miter limit. The default.</summary>
    Miter = 0,

    /// <summary>A circle arc with the line width as diameter rounds the corner.</summary>
    Round = 1,

    /// <summary>The corner is cut off straight.</summary>
    Bevel = 2,
}
