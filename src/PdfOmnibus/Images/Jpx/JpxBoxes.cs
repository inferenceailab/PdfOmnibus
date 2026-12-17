using System.Buffers.Binary;

namespace PdfOmnibus.Images.Jpx;

/// <summary>
/// What the JP2 header box says of the image (ITU-T T.800, I.5.3): its size and components (ihdr, bpcc), its colour
/// (colr), a palette (pclr) and how components map to it (cmap), and what each channel is (cdef).
/// </summary>
/// <param name="Width">The image's width (ihdr).</param>
/// <param name="Height">The image's height.</param>
/// <param name="Components">How many components the codestream holds.</param>
/// <param name="Bits">The components' bit depth less one, with 0x80 for signed; 255 when they differ (then bpcc).</param>
/// <param name="ComponentBits">Each component's bit depth as <paramref name="Bits"/> codes it (bpcc), if given.</param>
/// <param name="Colors">The colour specifications (colr), in their order.</param>
/// <param name="Palette">The palette (pclr), if any.</param>
/// <param name="Mappings">How the palette's columns or the components give the channels (cmap), if given.</param>
/// <param name="Channels">What each channel is (cdef), if given.</param>
internal sealed record JpxHeader(
    int Width,
    int Height,
    int Components,
    int Bits,
    byte[]? ComponentBits,
    IReadOnlyList<JpxColor> Colors,
    JpxPalette? Palette,
    IReadOnlyList<JpxMapping>? Mappings,
    IReadOnlyList<JpxChannel>? Channels);

/// <summary>A colour specification box (I.5.3.3): enumerated (method 1) or an ICC profile (2, restricted; 3, any).</summary>
/// <param name="Method">The specification method.</param>
/// <param name="Precedence">Its precedence, for readers that choose among several.</param>
/// <param name="Approximation">How closely it approximates the colour.</param>
/// <param name="Enumerated">The enumerated colour space: 16 sRGB, 17 greyscale, 18 sYCC; others in T.801.</param>
/// <param name="Profile">The ICC profile, for methods 2 and 3.</param>
internal sealed record JpxColor(int Method, int Precedence, int Approximation, int Enumerated, byte[]? Profile);

/// <summary>A palette (I.5.3.4): <paramref name="Values"/>[column][entry], each column with its bit depth less one and
/// 0x80 for signed.</summary>
internal sealed record JpxPalette(int Entries, byte[] Bits, int[][] Values);

/// <summary>A channel from component <paramref name="Component"/>, directly (type 0) or through palette column
/// <paramref name="Column"/> (type 1) (I.5.3.5).</summary>
internal readonly record struct JpxMapping(int Component, int Type, int Column);

/// <summary>Channel <paramref name="Index"/>'s type (0 colour, 1 opacity, 2 premultiplied opacity) and the colour it is
/// for (0 the whole image, 1 and up a colour of the colour space, 65535 none) (I.5.3.6).</summary>
internal readonly record struct JpxChannel(int Index, int Type, int Association);

/// <summary>
/// Finds the codestream in JPEG 2000 data: a JP2 file (T.800, Annex I: the signature box, then boxes, the codestream in
/// the first contiguous codestream box) or a codestream alone (Annex A), both of which PDF's JPXDecode data may be.
/// </summary>
internal static class JpxBoxes
{
    private static ReadOnlySpan<byte> Signature => [0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A];

    /// <summary>Where the codestream starts and ends, and the JP2 header box's content (null for a codestream alone).</summary>
    /// <exception cref="FormatException">The data is neither, or its boxes are damaged.</exception>
    public static (int Start, int End, JpxHeader? Header) Read(byte[] data)
    {
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0x4F)
        {
            return (0, data.Length, null); // SOC: a codestream alone
        }

        if (!data.AsSpan().StartsWith(Signature))
        {
            throw new FormatException("The data is neither a JP2 file nor a JPEG 2000 codestream.");
        }

        JpxHeader? header = null;
        foreach (var (type, start, end) in Boxes(data, Signature.Length, data.Length))
        {
            if (type == Type("jp2h"))
            {
                header ??= Header(data, start, end);
            }
            else if (type == Type("ftbl") || type == Type("jplh") || type == Type("jpch"))
            {
                // JPX fragment tables and compositing layer or codestream headers (T.801, M.11): what viewers draw from
                // them varies.
                throw new NotSupportedException($"The JPX file has a '{Name(type)}' box, which PdfOmnibus doesn't decode.");
            }
            else if (type == Type("jp2c"))
            {
                return (start, end, header);
            }
        }

        throw new FormatException("The JP2 file holds no codestream.");
    }

    // The boxes from start to end (I.4): length, type, an extended length when the length is 1, to the end when it is 0.
    private static IEnumerable<(uint Type, int Start, int End)> Boxes(byte[] data, int start, int end)
    {
        int at = start;
        while (at < end)
        {
            if (end - at < 8)
            {
                throw new FormatException("A JP2 box is cut short.");
            }

            long length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
            uint type = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at + 4));
            int content = at + 8;
            if (length == 1)
            {
                if (end - at < 16)
                {
                    throw new FormatException("A JP2 box is cut short.");
                }

                length = (long)BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(at + 8));
                content = at + 16;
            }
            else if (length == 0)
            {
                length = end - at;
            }

            if (length < content - at || length > end - at)
            {
                throw new FormatException($"A JP2 box ('{Name(type)}') has a length of {length} where {end - at} bytes are left.");
            }

            yield return (type, content, at + (int)length);
            at += (int)length;
        }
    }

    // The JP2 header box's content (I.5.3): the image header box first, then the others in any order.
    private static JpxHeader Header(byte[] data, int start, int end)
    {
        int width = 0, height = 0, components = 0, bits = 0;
        bool image = false;
        byte[]? componentBits = null;
        List<JpxColor> colors = [];
        JpxPalette? palette = null;
        List<JpxMapping>? mappings = null;
        List<JpxChannel>? channels = null;
        foreach (var (type, at, stop) in Boxes(data, start, end))
        {
            var box = data.AsSpan(at, stop - at);
            if (type == Type("ihdr") && box.Length >= 14)
            {
                height = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(box), int.MaxValue);
                width = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(box[4..]), int.MaxValue);
                components = BinaryPrimitives.ReadUInt16BigEndian(box[8..]);
                bits = box[10];
                image = true;
            }
            else if (type == Type("bpcc"))
            {
                componentBits = box.ToArray();
            }
            else if (type == Type("colr") && box.Length >= 3)
            {
                int method = box[0];
                colors.Add(new JpxColor(
                    method,
                    (sbyte)box[1],
                    box[2],
                    method == 1 && box.Length >= 7 ? (int)BinaryPrimitives.ReadUInt32BigEndian(box[3..]) : 0,
                    method is 2 or 3 ? box[3..].ToArray() : null));
            }
            else if (type == Type("pclr"))
            {
                palette = Palette(box);
            }
            else if (type == Type("cmap"))
            {
                mappings = [];
                for (int i = 0; i + 4 <= box.Length; i += 4)
                {
                    mappings.Add(new JpxMapping(BinaryPrimitives.ReadUInt16BigEndian(box[i..]), box[i + 2], box[i + 3]));
                }
            }
            else if (type == Type("cdef") && box.Length >= 2)
            {
                int count = BinaryPrimitives.ReadUInt16BigEndian(box);
                if (box.Length < 2 + (6 * count))
                {
                    throw new FormatException("The channel definition box is cut short.");
                }

                channels = [];
                for (int i = 0; i < count; i++)
                {
                    var entry = box[(2 + (6 * i))..];
                    channels.Add(new JpxChannel(
                        BinaryPrimitives.ReadUInt16BigEndian(entry),
                        BinaryPrimitives.ReadUInt16BigEndian(entry[2..]),
                        BinaryPrimitives.ReadUInt16BigEndian(entry[4..])));
                }
            }
        }

        if (!image)
        {
            throw new FormatException("The JP2 header box has no image header box.");
        }

        return new JpxHeader(width, height, components, bits, componentBits, colors, palette, mappings, channels);
    }

    // The palette box (I.5.3.4): entries and columns, each column's bit depth, then each entry's values, each in as many
    // bytes as its column's depth takes.
    private static JpxPalette Palette(ReadOnlySpan<byte> box)
    {
        if (box.Length < 3)
        {
            throw new FormatException("The palette box is cut short.");
        }

        int entries = BinaryPrimitives.ReadUInt16BigEndian(box), columns = box[2];
        if (entries is 0 or > 1024 || columns == 0 || box.Length < 3 + columns)
        {
            throw new FormatException($"The palette box has {entries} entries of {columns} columns.");
        }

        byte[] bits = box.Slice(3, columns).ToArray();
        int[][] values = new int[columns][];
        int at = 3 + columns;
        for (int column = 0; column < columns; column++)
        {
            values[column] = new int[entries];
            if ((bits[column] & 0x7F) >= 32)
            {
                throw new FormatException($"A palette column is {(bits[column] & 0x7F) + 1} bits deep.");
            }
        }

        for (int entry = 0; entry < entries; entry++)
        {
            for (int column = 0; column < columns; column++)
            {
                int depth = (bits[column] & 0x7F) + 1, size = (depth + 7) / 8;
                if (at + size > box.Length)
                {
                    throw new FormatException("The palette box is cut short.");
                }

                long value = 0;
                for (int i = 0; i < size; i++)
                {
                    value = (value << 8) | box[at + i];
                }

                at += size;
                value &= (1L << depth) - 1;
                if ((bits[column] & 0x80) != 0 && (value & (1L << (depth - 1))) != 0)
                {
                    value -= 1L << depth; // signed
                }

                values[column][entry] = (int)value;
            }
        }

        return new JpxPalette(entries, bits, values);
    }

    private static uint Type(string name) => BinaryPrimitives.ReadUInt32BigEndian(System.Text.Encoding.ASCII.GetBytes(name));

    private static string Name(uint type) =>
        new([.. new[] { type >> 24, type >> 16, type >> 8, type }.Select(b => (char)(b & 0xFF) is var c && c is >= ' ' and <= '~' ? c : '?')]);
}
