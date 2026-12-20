using System.Buffers.Binary;
using PdfOmnibus.Content;
using PdfOmnibus.Filters;

namespace PdfOmnibus.Images;

/// <summary>A decoded TIFF: 8-bit samples in gray, RGB or CMYK, rows top to bottom, alpha where the file has it, and its resolution.</summary>
internal sealed record TiffPixels(int Width, int Height, DeviceColorSpace Space, byte[] Samples, byte[]? Alpha, ImageResolution? Resolution);

/// <summary>
/// Decodes the first image of a TIFF file (TIFF 6.0, Adobe 1992): gray and palette colors of 1, 4 or 8 bits, RGB and CMYK
/// of 8, in strips, uncompressed or with LZW, Deflate or PackBits, with or without horizontal differencing.
/// </summary>
/// <remarks>
/// The rest of the format is refused by name (<see cref="NotSupportedException"/>): fax and JPEG compression, tiles, samples
/// of 16 bits, colors in planes of their own, inks other than CMYK. Damaged files throw <see cref="FormatException"/>.
/// ICC profiles and the orientation are ignored, as in the other formats.
/// </remarks>
internal static class TiffDecoder
{
    private const int MaxPixels = 1 << 28, MaxBytes = 0x7FFFFFC7; // as many as an array holds

    // Where a value is kept in an entry of its own, and the sizes of its types: BYTE, ASCII, SHORT, LONG, RATIONAL.
    private static readonly int[] TypeSizes = [0, 1, 1, 2, 4, 8];

    /// <summary>The fields read, by their numbers (section 8 and the sections on compression and color).</summary>
    private enum Tag
    {
        Width = 256,
        Height = 257,
        BitsPerSample = 258,
        Compression = 259,
        Photometric = 262,
        FillOrder = 266,
        StripOffsets = 273,
        SamplesPerPixel = 277,
        RowsPerStrip = 278,
        StripByteCounts = 279,
        ResolutionX = 282,
        ResolutionY = 283,
        Planar = 284,
        ResolutionUnit = 296,
        Predictor = 317,
        Palette = 320,
        TileWidth = 322,
        InkSet = 332,
        ExtraSamples = 338,
        SampleFormat = 339,
    }

    public static bool IsTiff(ReadOnlySpan<byte> data) => data is [(byte)'I', (byte)'I', 42, 0, ..] or [(byte)'M', (byte)'M', 0, 42, ..];

    /// <exception cref="FormatException">Not a TIFF file, or a damaged one.</exception>
    /// <exception cref="NotSupportedException">A part of the format that isn't decoded.</exception>
    public static TiffPixels Decode(byte[] data)
    {
        if (!IsTiff(data))
        {
            throw new FormatException("Not a TIFF file: it doesn't start as one.");
        }

        var file = new Fields(data);
        int width = file.One(Tag.Width), height = file.One(Tag.Height);
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels)
        {
            throw new FormatException($"A TIFF of {width} by {height} pixels can't be decoded.");
        }

        int samples = file.One(Tag.SamplesPerPixel, 1), bits = file.One(Tag.BitsPerSample, 1), photometric = file.One(Tag.Photometric);
        (DeviceColorSpace space, int colors) = photometric switch
        {
            0 or 1 => (DeviceColorSpace.DeviceGray, 1),
            2 => (DeviceColorSpace.DeviceRgb, 3),
            3 => (DeviceColorSpace.DeviceRgb, 1), // a palette's indexes
            5 => (DeviceColorSpace.DeviceCmyk, 4),
            _ => throw new NotSupportedException($"A TIFF with colors of kind {photometric} isn't supported: only gray, palette, RGB and CMYK."),
        };
        Refuse(file.Has(Tag.TileWidth), "in tiles");
        Refuse(samples > 1 && file.One(Tag.Planar, 1) != 1, "with a plane for each color");
        Refuse(file.One(Tag.FillOrder, 1) != 1, "with its bits in reverse");
        Refuse(file.One(Tag.SampleFormat, 1) != 1, "with samples other than whole numbers");
        Refuse(photometric == 5 && file.One(Tag.InkSet, 1) != 1, "with inks other than CMYK");
        Refuse(!(bits == 8 || (bits is 1 or 4 && samples == 1)), $"with {samples} samples of {bits} bits");
        if (samples < colors)
        {
            throw new FormatException($"The TIFF has {samples} samples for each pixel; its colors need {colors}.");
        }

        long rowBytes = (((long)width * samples * bits) + 7) / 8;
        if (rowBytes * height > MaxBytes)
        {
            throw new NotSupportedException($"A TIFF of {width} by {height} pixels with {samples} samples each is too large to decode.");
        }

        int stride = (int)rowBytes;
        byte[] rows = Rows(data, file, height, stride, samples, bits);
        byte[] color = new byte[width * height * DeviceColorSpaces.ComponentCount(space)];
        int[]? palette = photometric == 3 ? file.All(Tag.Palette) : null;
        if (palette is not null && palette.Length != 3 << bits)
        {
            throw new FormatException($"The TIFF's palette has {palette.Length} values, not {3 << bits}.");
        }

        // A fifth CMYK sample, a fourth RGB one or a second gray one is alpha when ExtraSamples says so: 2, or 1 when the
        // colors are already multiplied by it.
        int extra = samples > colors ? file.One(Tag.ExtraSamples, 0) : 0;
        byte[]? alpha = extra is 1 or 2 ? new byte[width * height] : null;
        for (int y = 0, pixel = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row = rows.AsSpan(y * stride, stride);
            for (int x = 0; x < width; x++, pixel++)
            {
                if (colors == 1)
                {
                    int value = bits == 8 ? row[x * samples] : (row[x * bits / 8] >> (8 - bits - (x * bits % 8))) & ((1 << bits) - 1);
                    if (palette is not null)
                    {
                        for (int c = 0; c < 3; c++)
                        {
                            color[(pixel * 3) + c] = (byte)(palette[(c << bits) + value] >> 8); // all reds, all greens, all blues, of 16 bits
                        }
                    }
                    else
                    {
                        value = value * 255 / ((1 << bits) - 1);
                        color[pixel] = (byte)(photometric == 0 ? 255 - value : value); // 0: white is zero
                    }
                }
                else
                {
                    row.Slice(x * samples, colors).CopyTo(color.AsSpan(pixel * colors));
                }

                if (alpha is not null)
                {
                    alpha[pixel] = row[(x * samples) + colors];
                    if (extra == 1 && alpha[pixel] > 0)
                    {
                        int perPixel = color.Length / alpha.Length;
                        foreach (ref byte value in color.AsSpan(pixel * perPixel, perPixel))
                        {
                            value = (byte)Math.Min(255, ((value * 255) + (alpha[pixel] / 2)) / alpha[pixel]);
                        }
                    }
                }
            }
        }

        return new TiffPixels(width, height, space, color, alpha, Resolution(file));
    }

    private static void Refuse(bool refused, string what)
    {
        if (refused)
        {
            throw new NotSupportedException($"A TIFF {what} isn't supported.");
        }
    }

    // The rows of all strips, each strip decompressed and its differences added up.
    private static byte[] Rows(byte[] data, Fields file, int height, int stride, int samples, int bits)
    {
        int compression = file.One(Tag.Compression, 1), predictor = file.One(Tag.Predictor, 1);
        Refuse(compression is not (1 or 5 or 8 or 32773 or 32946), $"with {(compression is 2 or 3 or 4 ? "fax" : compression is 6 or 7 ? "JPEG" : $"a kind {compression}")} compression");
        Refuse(predictor is not (1 or 2) || (predictor == 2 && bits != 8), $"with differences of kind {predictor} between samples of {bits} bits");
        int[] offsets = file.All(Tag.StripOffsets), counts = file.All(Tag.StripByteCounts);
        long perStrip = Math.Min(file.Has(Tag.RowsPerStrip) ? (uint)file.One(Tag.RowsPerStrip) : uint.MaxValue, height);
        if (perStrip <= 0 || offsets.Length != counts.Length || offsets.Length < (height + perStrip - 1) / perStrip)
        {
            throw new FormatException("The TIFF doesn't say where all of its rows are.");
        }

        var rows = new byte[stride * height];
        for (int strip = 0, top = 0; top < height; strip++, top += (int)perStrip)
        {
            if (offsets[strip] < 0 || counts[strip] < 0 || (long)offsets[strip] + counts[strip] > data.Length)
            {
                throw new FormatException("The TIFF's pixels lie outside the file.");
            }

            int length = stride * (int)Math.Min(perStrip, height - top);
            byte[] packed = data[offsets[strip]..(offsets[strip] + counts[strip])];
            byte[] strips = compression switch
            {
                5 => CompressionFilters.DecodeLzw(packed, earlyChange: 1),
                8 or 32946 => CompressionFilters.DecodeFlate(packed),
                32773 => Unpack(packed, length),
                _ => packed,
            };
            if (strips.Length < length)
            {
                throw new FormatException("The TIFF's pixels are cut short.");
            }

            strips.AsSpan(0, length).CopyTo(rows.AsSpan(top * stride));
        }

        for (int at = 0; predictor == 2 && at < rows.Length; at++)
        {
            rows[at] += at % stride >= samples ? rows[at - samples] : (byte)0;
        }

        return rows;
    }

    // PackBits (section 9): n from 0 to 127 copies n + 1 bytes, from 129 to 255 repeats one 257 - n times. 128 does
    // nothing, where PDF's RunLengthDecode ends.
    private static byte[] Unpack(byte[] packed, int length)
    {
        var rows = new byte[length];
        int at = 0;
        for (int i = 0; i < packed.Length && at < length;)
        {
            int n = packed[i++];
            if (n < 128)
            {
                int count = Math.Min(n + 1, Math.Min(packed.Length - i, length - at));
                packed.AsSpan(i, count).CopyTo(rows.AsSpan(at));
                (i, at) = (i + count, at + count);
            }
            else if (n > 128 && i < packed.Length)
            {
                int count = Math.Min(257 - n, length - at);
                rows.AsSpan(at, count).Fill(packed[i++]);
                at += count;
            }
        }

        return rows[..at];
    }

    // Pixels per inch or centimeter; a unit of 1 gives the pixels' shape only.
    private static ImageResolution? Resolution(Fields file)
    {
        double perInch = file.One(Tag.ResolutionUnit, 2) switch { 2 => 1, 3 => 2.54, _ => 0 };
        double x = file.Ratio(Tag.ResolutionX) * perInch, y = file.Ratio(Tag.ResolutionY) * perInch;
        return x > 0 && y > 0 ? new ImageResolution(x, y) : null;
    }

    /// <summary>The fields of the file's first image: 12 bytes each, with a number, a type, a count and a value, or where the values are.</summary>
    private sealed class Fields
    {
        private readonly byte[] _data;
        private readonly bool _little;
        private readonly Dictionary<Tag, (int Type, int Count, int At)> _fields = [];

        public Fields(byte[] data)
        {
            _data = data;
            _little = data[0] == 'I';
            int directory = Long(4), count = Short(directory);
            for (int i = 0, entry = directory + 2; i < count; i++, entry += 12)
            {
                int type = Short(entry + 2), values = Long(entry + 4);
                if (type > 0 && type < TypeSizes.Length && values > 0) // other types are of fields not read here
                {
                    _fields[(Tag)Short(entry)] = (type, values, (long)values * TypeSizes[type] <= 4 ? entry + 8 : Long(entry + 8));
                }
            }
        }

        public bool Has(Tag tag) => _fields.ContainsKey(tag);

        /// <summary>A field's first value, or what it is without the field; without that either, the file is damaged.</summary>
        public int One(Tag tag, int? otherwise = null) => _fields.TryGetValue(tag, out var field) ? Value(field, 0)
            : otherwise ?? throw new FormatException($"The TIFF doesn't give its {tag}.");

        public int[] All(Tag tag)
        {
            if (!_fields.TryGetValue(tag, out var field))
            {
                throw new FormatException($"The TIFF doesn't give its {tag}.");
            }

            Check(field.At, (long)field.Count * TypeSizes[field.Type]);
            return [.. Enumerable.Range(0, field.Count).Select(i => Value(field, i))];
        }

        public double Ratio(Tag tag) => _fields.TryGetValue(tag, out var field) && field.Type == 5 && (uint)Long(field.At + 4) is > 0 and var under ? (uint)Long(field.At) / (double)under : 0;

        private int Value((int Type, int Count, int At) field, int index) => field.Type switch
        {
            3 => Short(field.At + (index * 2)),
            4 => Long(field.At + (index * 4)),
            _ => throw new FormatException("The TIFF gives a whole number as something else."),
        };

        private int Short(int at)
        {
            Check(at, 2);
            return _little ? BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(at));
        }

        private int Long(int at)
        {
            Check(at, 4);
            return _little ? BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(at)) : BinaryPrimitives.ReadInt32BigEndian(_data.AsSpan(at));
        }

        private void Check(int at, long length)
        {
            if (at < 0 || at + length > _data.Length)
            {
                throw new FormatException("The TIFF is cut short.");
            }
        }
    }
}
