namespace PdfOmnibus.Images;

/// <summary>An image's pixel density: how many pixels go in an inch, across and down.</summary>
/// <param name="X">Pixels per inch across.</param>
/// <param name="Y">Pixels per inch down.</param>
public readonly record struct ImageResolution(double X, double Y);
