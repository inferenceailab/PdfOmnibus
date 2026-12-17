using System.IO.Compression;
using PdfOmnibus.IO;

namespace PdfOmnibus.Objects;

/// <summary>
/// A stream (ISO 32000-1, 7.3.8): a dictionary followed by raw bytes.
/// Page content, images and embedded fonts are all streams.
/// <code>
/// &lt;&lt; /Length 42 &gt;&gt;
/// stream
/// ...42 bytes...
/// endstream
/// </code>
/// Streams are always indirect objects: add them to a <see cref="PdfObjectTable"/> and refer to them by reference.
/// </summary>
public sealed class PdfStream(byte[] data, PdfDictionary? dictionary = null) : PdfObject
{
    /// <summary>The stream's dictionary: /Length, /Filter and the rest.</summary>
    public PdfDictionary Dictionary { get; } = dictionary ?? [];

    /// <summary>The stream's data as the file stores it: encoded, when the dictionary names filters.</summary>
    public byte[] Data { get; private set; } = data ?? throw new ArgumentNullException(nameof(data));

    /// <summary>
    /// Replaces the data with new, unfiltered bytes. Removes /Length, /Filter and /DecodeParms,
    /// because they described the old data. /Length is written again on save.
    /// </summary>
    public void SetData(byte[] data)
    {
        Data = data ?? throw new ArgumentNullException(nameof(data));
        Dictionary.Remove("Length");
        Dictionary.Remove("Filter");
        Dictionary.Remove("DecodeParms");
    }

    /// <summary>Replaces the data, still encoded with the stream's filters: decrypted data, when a file is opened.</summary>
    internal void ReplaceEncodedData(byte[] data) => Data = data;

    /// <summary>
    /// The data with its filters undone (ISO 32000-1, 7.4): Flate and LZW with their predictors, ASCII85,
    /// ASCIIHex and RunLength. Image data in DCT (JPEG), JPX (JPEG 2000), JBIG2 or CCITT fax format stays
    /// in that format, which is what image decoders read.
    /// </summary>
    /// <exception cref="FormatException">The data is damaged beyond reading.</exception>
    /// <exception cref="NotSupportedException">A filter PdfOmnibus can't undo.</exception>
    public byte[] GetDecodedData() => Filters.StreamFilters.Decode(this);

    /// <summary>
    /// Compresses the data with Flate and sets <c>/Filter /FlateDecode</c> (ISO 32000-1, 7.4.4).
    /// Flate in PDF means the zlib format (RFC 1950), which is exactly what <see cref="ZLibStream"/> writes.
    /// </summary>
    public void CompressFlate()
    {
        if (Dictionary.ContainsKey("Filter"))
        {
            throw new InvalidOperationException("This stream already has a filter.");
        }

        using var buffer = new MemoryStream();
        using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(Data);
        }

        Data = buffer.ToArray();
        Dictionary["Filter"] = new PdfName("FlateDecode");
    }

    internal override void WriteTo(PdfOutput output)
    {
        // /Length is the exact number of bytes between "stream\n" and "\nendstream".
        // Readers use it to skip the data without scanning it.
        Dictionary["Length"] = new PdfInteger(Data.Length);
        Dictionary.WriteTo(output);

        // The keyword "stream" must be followed by LF or CRLF, never CR alone.
        output.Write("\nstream\n");
        output.Write(Data);
        output.Write("\nendstream");
    }
}
