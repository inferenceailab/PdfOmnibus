namespace PdfOmnibus.Images;

/// <summary>
/// Reads what PDF needs from a JPEG file's markers (ITU-T T.81, Annex B): size, number of
/// components, bit depth, and whether Adobe's APP14 marker is present. The compressed image
/// data is never decoded here: PDF viewers decode it themselves (DCTDecode, ISO 32000-1, 7.4.8).
/// </summary>
/// <remarks>
/// A JPEG file is a sequence of segments, each starting with a marker: 0xFF and a code.
/// <code>
/// FF D8                       SOI: start of image
/// FF E0 len "JFIF" ...        APP0: JFIF header (optional)
/// FF EE len "Adobe" ...       APP14: Adobe header (optional)
/// FF DB len ...               DQT: quantization tables
/// FF C0 len P Y Y X X Nf ...  SOF0: frame header with bit depth, height, width, components
/// FF C4 len ...               DHT: Huffman tables
/// FF DA len ... data          SOS: start of scan; compressed data follows
/// FF D9                       EOI: end of image
/// </code>
/// Reading stops at the first SOS: everything PDF needs comes before it.
/// </remarks>
internal static class JpegHeader
{
    public static JpegInfo Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
        {
            throw new FormatException("Not a JPEG file: it must start with the SOI marker FF D8.");
        }

        int position = 2;
        bool adobe = false;
        ImageResolution? resolution = null;
        JpegInfo? frame = null;

        while (true)
        {
            if (position >= data.Length || data[position] != 0xFF)
            {
                throw new FormatException($"Expected a JPEG marker at byte {position}.");
            }

            // Any number of 0xFF fill bytes may come before a marker code (B.1.1.2).
            while (position < data.Length && data[position] == 0xFF)
            {
                position++;
            }

            if (position >= data.Length)
            {
                throw Truncated();
            }

            byte marker = data[position++];

            // TEM, RSTn and SOI have no length and no content.
            if (marker is 0x01 or (>= 0xD0 and <= 0xD8))
            {
                continue;
            }

            if (marker == 0xD9)
            {
                throw new FormatException("The JPEG file ends (EOI) before any image data.");
            }

            if (marker == 0xDA)
            {
                // Start of scan: the header is over.
                return frame is { } info
                    ? info with { AdobeMarker = adobe, Resolution = resolution }
                    : throw new FormatException("The JPEG image data starts before a frame header (SOF).");
            }

            // Every other segment has a two-byte big-endian length that counts itself.
            if (position + 2 > data.Length)
            {
                throw Truncated();
            }

            int length = (data[position] << 8) | data[position + 1];
            if (length < 2 || position + length > data.Length)
            {
                throw Truncated();
            }

            ReadOnlySpan<byte> segment = data.Slice(position + 2, length - 2);
            switch (marker)
            {
                // SOF0 baseline, SOF1 extended sequential, SOF2 progressive: Huffman-coded DCT,
                // which is what PDF's DCTDecode supports.
                case 0xC0 or 0xC1 or 0xC2:
                    frame = ReadFrame(segment, progressive: marker == 0xC2);
                    break;

                // The other SOF types: lossless, hierarchical or arithmetic-coded JPEG.
                case 0xC3 or 0xC5 or 0xC6 or 0xC7 or (>= 0xC9 and <= 0xCB) or (>= 0xCD and <= 0xCF):
                    throw new NotSupportedException(
                        $"This JPEG uses frame type SOF{marker - 0xC0} (lossless, hierarchical or arithmetic coding), " +
                        "which PDF viewers don't support. Save it as a baseline or progressive JPEG.");

                // APP0 "JFIF": version, then the density's unit (1 per inch, 2 per centimeter, 0 an aspect ratio only)
                // and the horizontal and vertical density.
                case 0xE0 when segment.Length >= 12 && segment.StartsWith("JFIF\0"u8):
                    int units = segment[7], x = (segment[8] << 8) | segment[9], y = (segment[10] << 8) | segment[11];
                    double scale = units switch { 1 => 1, 2 => 2.54, _ => 0 };
                    resolution = scale > 0 && x > 0 && y > 0 ? new ImageResolution(x * scale, y * scale) : null;
                    break;

                // APP14 "Adobe": Photoshop and others write CMYK JPEGs with inverted values and mark them this way.
                case 0xEE when segment.StartsWith("Adobe"u8):
                    adobe = true;
                    break;
            }

            position += length;
        }
    }

    // Frame header (B.2.2): P (bit depth), Y (height), X (width), Nf (components), then 3 bytes per component.
    private static JpegInfo ReadFrame(ReadOnlySpan<byte> segment, bool progressive)
    {
        if (segment.Length < 6)
        {
            throw new FormatException("The JPEG frame header (SOF) is too short.");
        }

        int precision = segment[0];
        int height = (segment[1] << 8) | segment[2];
        int width = (segment[3] << 8) | segment[4];
        int components = segment[5];

        if (precision != 8)
        {
            throw new NotSupportedException($"This JPEG uses {precision} bits per sample; PDF viewers only support 8.");
        }

        if (height == 0)
        {
            throw new NotSupportedException("This JPEG gives its height later in the file (DNL marker), which is not supported.");
        }

        if (width == 0)
        {
            throw new FormatException("The JPEG frame header (SOF) says the width is 0.");
        }

        if (components is not (1 or 3 or 4))
        {
            throw new NotSupportedException($"This JPEG has {components} color components; PDF supports 1 (gray), 3 (RGB) or 4 (CMYK).");
        }

        return new JpegInfo(width, height, components, precision, progressive, AdobeMarker: false);
    }

    private static FormatException Truncated() => new("The JPEG file is truncated or damaged before the image data.");
}

/// <summary>What <see cref="JpegHeader"/> found in a JPEG file.</summary>
internal readonly record struct JpegInfo(int Width, int Height, int Components, int BitsPerComponent, bool Progressive, bool AdobeMarker, ImageResolution? Resolution = null);
