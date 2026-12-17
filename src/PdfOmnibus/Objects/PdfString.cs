using System.Text;
using PdfOmnibus.IO;

namespace PdfOmnibus.Objects;

/// <summary>How a string is written in the file. Both forms hold the same bytes.</summary>
public enum PdfStringFormat
{
    /// <summary><c>(Hello)</c>: readable, special bytes are escaped.</summary>
    Literal,

    /// <summary><c>&lt;48656C6C6F&gt;</c>: two hex digits per byte.</summary>
    Hexadecimal,
}

/// <summary>
/// A string (ISO 32000-1, 7.3.4). A PDF string is a sequence of <b>bytes</b>, not characters.
/// What the bytes mean depends on where the string is used:
/// in a content stream they are character codes for the current font,
/// in metadata they are a "text string" (<see cref="FromText"/>).
/// </summary>
public sealed class PdfString : PdfObject
{
    private readonly byte[] _bytes;

    /// <summary>A string of these bytes, written as a literal string (in parentheses) or in hexadecimal.</summary>
    public PdfString(byte[] bytes, PdfStringFormat format = PdfStringFormat.Literal)
    {
        _bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
        Format = format;
    }

    /// <summary>The string's bytes.</summary>
    public ReadOnlySpan<byte> Bytes => _bytes;

    /// <summary>How the string is written: as a literal string or in hexadecimal.</summary>
    public PdfStringFormat Format { get; }

    /// <summary>
    /// Creates a text string for metadata, bookmarks and form fields (ISO 32000-1, 7.9.2.2).
    /// Printable ASCII is stored as-is. Anything else is stored as UTF-16BE
    /// with a byte order mark (FE FF), which is how readers know it is Unicode.
    /// </summary>
    public static PdfString FromText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.All(c => c is >= ' ' and <= '~'))
        {
            return new PdfString(text.Select(c => (byte)c).ToArray());
        }

        var bytes = new byte[2 + text.Length * 2];
        bytes[0] = 0xFE;
        bytes[1] = 0xFF;
        for (int i = 0; i < text.Length; i++)
        {
            bytes[2 + i * 2] = (byte)(text[i] >> 8);
            bytes[3 + i * 2] = (byte)text[i];
        }

        return new PdfString(bytes, PdfStringFormat.Hexadecimal);
    }

    /// <summary>
    /// Decodes a text string (ISO 32000-1, 7.9.2.2): UTF-16BE when it starts with FE FF,
    /// UTF-8 when it starts with EF BB BF (added in PDF 2.0), otherwise PDFDocEncoding.
    /// </summary>
    /// <remarks>
    /// PDFDocEncoding matches Latin-1 except for a few codes in 0x18–0x1F and 0x80–0x9F.
    /// Those are decoded as Latin-1 for now; the parser (phase 7) adds the full table.
    /// </remarks>
    public string ToText()
    {
        ReadOnlySpan<byte> bytes = _bytes;
        if (bytes is [0xFE, 0xFF, ..])
        {
            return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        }

        if (bytes is [0xEF, 0xBB, 0xBF, ..])
        {
            return Encoding.UTF8.GetString(bytes[3..]);
        }

        return Encoding.Latin1.GetString(bytes);
    }

    internal override void WriteTo(PdfOutput output)
    {
        if (Format == PdfStringFormat.Hexadecimal)
        {
            output.Write((byte)'<');
            output.Write(Convert.ToHexString(_bytes));
            output.Write((byte)'>');
            return;
        }

        output.Write((byte)'(');
        foreach (byte b in _bytes)
        {
            switch (b)
            {
                // Parentheses and backslash have meaning inside (...), so escape them (Table 3).
                case (byte)'(' or (byte)')' or (byte)'\\':
                    output.Write((byte)'\\');
                    output.Write(b);
                    break;
                case (byte)'\n': output.Write("\\n"); break;
                case (byte)'\r': output.Write("\\r"); break;
                case (byte)'\t': output.Write("\\t"); break;
                case (byte)'\b': output.Write("\\b"); break;
                case (byte)'\f': output.Write("\\f"); break;
                // Other bytes would be legal raw, but octal escapes keep the file readable as ASCII.
                case < 0x20 or > 0x7E:
                    output.Write((byte)'\\');
                    output.Write((byte)('0' + ((b >> 6) & 7)));
                    output.Write((byte)('0' + ((b >> 3) & 7)));
                    output.Write((byte)('0' + (b & 7)));
                    break;
                default:
                    output.Write(b);
                    break;
            }
        }

        output.Write((byte)')');
    }
}
