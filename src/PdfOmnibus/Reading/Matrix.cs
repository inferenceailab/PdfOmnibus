namespace PdfOmnibus.Reading;

/// <summary>
/// A transformation matrix [a b c d e f] (ISO 32000-1, 8.3.4): it maps (x, y) to (a·x + c·y + e, b·x + d·y + f).
/// Matrices combine in PDF's order: <c>first * then</c> applies <c>first</c>, then <c>then</c>, the way <c>cm</c>
/// puts a new matrix in front of the current one.
/// </summary>
public readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
{
    /// <summary>The matrix that changes nothing.</summary>
    public static Matrix Identity { get; } = new(1, 0, 0, 1, 0, 0);

    /// <summary>A matrix that moves by (x, y).</summary>
    public static Matrix Translation(double x, double y) => new(1, 0, 0, 1, x, y);

    /// <summary>This transformation, then <paramref name="then"/>.</summary>
    public static Matrix operator *(Matrix first, Matrix then) => new(
        (first.A * then.A) + (first.B * then.C), (first.A * then.B) + (first.B * then.D),
        (first.C * then.A) + (first.D * then.C), (first.C * then.B) + (first.D * then.D),
        (first.E * then.A) + (first.F * then.C) + then.E, (first.E * then.B) + (first.F * then.D) + then.F);

    /// <summary>Where the matrix takes the point (x, y).</summary>
    public (double X, double Y) Transform(double x, double y) => ((A * x) + (C * y) + E, (B * x) + (D * y) + F);

    /// <summary>The matrix that undoes this one; null when it squeezes the plane onto a line or a point, which nothing undoes.</summary>
    internal Matrix? Inverse()
    {
        double determinant = (A * D) - (B * C);
        if (Math.Abs(determinant) < 1e-12)
        {
            return null;
        }

        return new Matrix(D / determinant, -B / determinant, -C / determinant, A / determinant,
            ((C * F) - (D * E)) / determinant, ((B * E) - (A * F)) / determinant);
    }

    /// <summary>How much the matrix stretches a length at most: the larger of its columns' lengths, near enough for line widths.</summary>
    internal double Scale => Math.Sqrt(Math.Max((A * A) + (B * B), (C * C) + (D * D)));
}
