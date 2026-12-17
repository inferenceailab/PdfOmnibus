using PdfOmnibus.Objects;

namespace PdfOmnibus.IO;

/// <summary>
/// Byte-level writer that counts every byte it writes.
/// The cross-reference table needs the exact byte offset of each object,
/// so the count must be exact. It does not rely on <see cref="Stream.Position"/>,
/// so it also works with streams that can't seek, like network streams.
/// </summary>
internal sealed class PdfOutput(Stream stream)
{
    /// <summary>Number of bytes written so far.</summary>
    public long Position { get; private set; }

    public void Write(byte value)
    {
        stream.WriteByte(value);
        Position++;
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        stream.Write(bytes);
        Position += bytes.Length;
    }

    /// <summary>
    /// Writes PDF syntax: keywords, numbers, operators. PDF syntax is ASCII,
    /// so a non-ASCII character here is a bug (text belongs in a <see cref="PdfString"/>).
    /// </summary>
    public void Write(string ascii)
    {
        Span<byte> buffer = ascii.Length <= 256 ? stackalloc byte[ascii.Length] : new byte[ascii.Length];
        for (int i = 0; i < ascii.Length; i++)
        {
            char c = ascii[i];
            if (c > 0x7F)
            {
                throw new ArgumentException(
                    $"PDF syntax must be ASCII, found '{c}' (U+{(int)c:X4}). Put text in a PdfString instead.",
                    nameof(ascii));
            }

            buffer[i] = (byte)c;
        }

        Write(buffer);
    }

    /// <summary>
    /// Writes an object that appears inline (inside an array, a dictionary or a content stream).
    /// </summary>
    public void WriteDirect(PdfObject value)
    {
        // ISO 32000-1, 7.3.8.1: "All streams shall be indirect objects."
        if (value is PdfStream)
        {
            throw new InvalidOperationException(
                "A stream cannot be written inline. Add it to the PdfObjectTable and use the returned PdfReference.");
        }

        value.WriteTo(this);
    }
}
