using PdfOmnibus.IO;

namespace PdfOmnibus.Objects;

/// <summary>A boolean (ISO 32000-1, 7.3.2). Written as <c>true</c> or <c>false</c>.</summary>
public sealed class PdfBoolean : PdfObject
{
    /// <summary>The PDF object <c>true</c>.</summary>
    public static readonly PdfBoolean True = new(true);
    /// <summary>The PDF object <c>false</c>.</summary>
    public static readonly PdfBoolean False = new(false);

    private PdfBoolean(bool value) => Value = value;

    /// <summary>The value, true or false.</summary>
    public bool Value { get; }

    /// <summary><see cref="True"/> or <see cref="False"/>, as the value is.</summary>
    public static PdfBoolean From(bool value) => value ? True : False;

    internal override void WriteTo(PdfOutput output) => output.Write(Value ? "true" : "false");
}
