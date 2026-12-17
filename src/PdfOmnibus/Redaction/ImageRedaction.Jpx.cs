using PdfOmnibus.Filters;
using PdfOmnibus.Images.Jpx;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Redaction;

/// <summary>
/// How far image redaction goes where an image's coding spreads what was in an area: the margin of pixels cleared
/// around each area in a lossily coded JPEG 2000 image, or such images removed whole.
/// </summary>
internal readonly record struct ImagePolicy(int LossyMargin, bool RemoveLossy)
{
    /// <summary>An 8-pixel margin, as docs/research/jpx-redaction.md (9.3) recommends.</summary>
    public static ImagePolicy Default { get; } = new(8, false);
}

internal static partial class ImageRedaction
{
    // What the decoder reports of data cut short, which no viewer draws (docs/research/jpx-redaction.md, 2.4).
    private static readonly HashSet<string> CutShort =
        ["a tile's data ending before its last packet", "a tile-part longer than the data left", "no EOC marker", "tiles without data"];

    // A JPEG 2000 image (ISO 32000-1, 7.4.9; docs/research/jpx-redaction.md): decoded at full resolution, every pixel
    // an area reaches set to the paper (and in a lossily coded image the margin around it), written with Flate and PNG
    // predictors, an opacity channel /SMaskInData uses as an /SMask. Nothing of the codestream or its boxes stays.
    // Refused wherever viewers draw the image differently (section 9.3), since the result would then change some
    // viewer's picture outside the areas.
    private static PdfStream? ClearJpx(PdfStream image, PdfObjectTable objects, Matrix ctm, IReadOnlyList<RedactedArea> areas, bool softMask,
        ImagePolicy policy, out string? reason, out string? notice)
    {
        reason = null;
        notice = null;
        PdfDictionary dictionary = image.Dictionary;
        if (objects.Resolve<PdfBoolean>(dictionary["ImageMask"])?.Value == true)
        {
            reason = "it is a JPEG 2000 image mask, which viewers draw differently.";
            return null;
        }

        if (ctm.Inverse() is not { } toUnit)
        {
            reason = "it is drawn with no area.";
            return null;
        }

        JpxImage jpx;
        JpxDecoding decoding;
        try
        {
            jpx = JpxDecoder.Decode(StreamFilters.Decode(image), out decoding);
        }
        catch (NotSupportedException e)
        {
            reason = $"its JPEG 2000 data can't be changed: {e.Message}";
            return null;
        }
        catch (FormatException)
        {
            reason = "its JPEG 2000 data can't be decoded.";
            return null;
        }

        // Data after EOC no viewer reads, and nothing of it is written again.
        if (decoding.Differences.FirstOrDefault(d => d != "data after the EOC marker") is { } difference)
        {
            reason = CutShort.Contains(difference) ? "its JPEG 2000 data is cut short, which viewers draw as nothing."
                : $"its JPEG 2000 data holds {difference}, which viewers may read differently.";
            return null;
        }

        reason = Unlike(jpx, dictionary, objects, softMask, out var colors, out int[]? opacity, out PdfObject space, out int precision);
        if (reason is not null)
        {
            return null;
        }

        int width = jpx.Width, height = jpx.Height, count = colors.Count;
        bool indexed = space is PdfArray { Count: > 0 } array && objects.Resolve<PdfName>(array[0])?.Value is "Indexed" or "I";
        int bits = precision <= 8 ? 8 : 16, shift = indexed ? 0 : bits - precision;

        // The pixels the areas reach; in a lossily coded image those within the margin too (section 3.2).
        bool[] reached = new bool[width * height];
        foreach (RedactedArea area in areas)
        {
            foreach (var (row, from, to) in Runs(Pixels(area, toUnit, width, height, 1, 1), width, height))
            {
                reached.AsSpan((row * width) + from, to - from + 1).Fill(true);
            }
        }

        if (decoding.Lossy)
        {
            if (policy.RemoveLossy)
            {
                reason = "it is a lossily coded JPEG 2000 image, whose pixels around an area keep traces of what was in it, and RedactionCleanup.RemoveLossyJpeg2000Images removes such images whole.";
                return null;
            }

            Dilate(reached, width, height, policy.LossyMargin);
            notice = $"A lossily coded JPEG 2000 image keeps faint traces of an area's content in the pixels around it, out to its edge; the {policy.LossyMargin} pixels around each area, where they are strongest, were cleared too. RedactionCleanup.RemoveLossyJpeg2000Images removes such images whole.";
        }

        var written = new PdfDictionary { ["ColorSpace"] = space };
        if (dictionary["Decode"] is { } decode)
        {
            written["Decode"] = decode;
        }

        uint[] paper = Cleared(written, objects, stencil: false, softMask, count, bits);
        int size = bits / 8;
        byte[] samples = new byte[(long)width * height * count * size];
        byte[]? alpha = opacity is null ? null : new byte[(long)width * height * size];
        for (int i = 0; i < reached.Length; i++)
        {
            for (int c = 0; c < count; c++)
            {
                uint value = reached[i] ? paper[c] : (uint)colors[c][i] << shift;
                Put(samples, ((i * count) + c) * size, size, value);
            }

            if (alpha is not null)
            {
                Put(alpha, i * size, size, reached[i] ? 0u : (uint)opacity![i] << shift); // transparent where cleared
            }
        }

        PdfStream redacted = Flate(samples, width, count, bits);
        redacted.Dictionary["BitsPerComponent"] = new PdfInteger(bits);
        redacted.Dictionary["ColorSpace"] = space;
        if (alpha is not null)
        {
            PdfStream mask = Flate(alpha, width, 1, bits);
            mask.Dictionary["Type"] = new PdfName("XObject");
            mask.Dictionary["Subtype"] = new PdfName("Image");
            mask.Dictionary["Width"] = new PdfInteger(width);
            mask.Dictionary["Height"] = new PdfInteger(height);
            mask.Dictionary["ColorSpace"] = new PdfName("DeviceGray");
            mask.Dictionary["BitsPerComponent"] = new PdfInteger(bits);
            redacted.Dictionary["SMask"] = objects.Add(mask);
        }

        return redacted;
    }

    // Why viewers would draw the image differently (docs/research/jpx-redaction.md, 2.3 and 9.3), or null; else its
    // color channels as viewers take them (a palette applied, channel definitions ordering them), the opacity channel
    // /SMaskInData 1 uses, the color space the samples are in, and their bit depth.
    private static string? Unlike(JpxImage jpx, PdfDictionary dictionary, PdfObjectTable objects, bool softMask,
        out List<int[]> colors, out int[]? opacity, out PdfObject space, out int precision)
    {
        colors = [];
        opacity = null;
        space = PdfNull.Instance;
        precision = 0;
        int width = Integer(dictionary, objects, "Width"), height = Integer(dictionary, objects, "Height");
        if (width != jpx.Width || height != jpx.Height)
        {
            return $"its /Width and /Height ({width} by {height}) aren't its JPEG 2000 data's ({jpx.Width} by {jpx.Height}), which viewers draw differently.";
        }

        if (jpx.Components.Any(c => c.Dx != 1 || c.Dy != 1))
        {
            return "its JPEG 2000 components are sub-sampled, which viewers draw differently.";
        }

        if (jpx.Components.Any(c => c.Signed))
        {
            return "its JPEG 2000 samples are signed, which viewers draw differently.";
        }

        // The channels: through the palette as the component mapping says, or the components themselves (I.5.3.4, 5).
        JpxHeader? header = jpx.Header;
        PdfObject? given = objects.Resolve<PdfObject>(dictionary["ColorSpace"]);
        bool indexed = given is PdfArray { Count: > 0 } array && objects.Resolve<PdfName>(array[0])?.Value is "Indexed" or "I";
        List<(int[] Samples, int Bits)> channels = [];
        if (header?.Palette is { } palette)
        {
            if (indexed)
            {
                return "its JPEG 2000 palette is under an Indexed color space, which pdfium draws black.";
            }

            if (header.Mappings is not { Count: > 0 } mappings)
            {
                return "its JPEG 2000 palette has no component mapping.";
            }

            foreach (JpxMapping mapping in mappings)
            {
                if (mapping.Component >= jpx.Components.Count || mapping.Type > 1 || (mapping.Type == 1 && mapping.Column >= palette.Values.Length))
                {
                    return "its JPEG 2000 component mapping doesn't fit its data.";
                }

                JpxPlane plane = jpx.Components[mapping.Component];
                if (mapping.Type == 0)
                {
                    channels.Add((plane.Samples, plane.Precision));
                    continue;
                }

                if ((palette.Bits[mapping.Column] & 0x80) != 0)
                {
                    return "its JPEG 2000 palette holds signed values, which viewers draw differently.";
                }

                int[] column = palette.Values[mapping.Column];
                channels.Add(([.. plane.Samples.Select(index => column[Math.Clamp(index, 0, column.Length - 1)])], (palette.Bits[mapping.Column] & 0x7F) + 1));
            }
        }
        else
        {
            channels.AddRange(jpx.Components.Select(c => (c.Samples, c.Precision)));
        }

        // What each channel is (I.5.3.6): colors in the order of their association, one opacity for the whole image.
        List<int[]> ordered;
        if (header?.Channels is { Count: > 0 } definitions)
        {
            var slots = new int[]?[channels.Count];
            foreach (JpxChannel definition in definitions)
            {
                if (definition.Index >= channels.Count)
                {
                    return "its JPEG 2000 channel definitions don't fit its data.";
                }

                switch (definition.Type)
                {
                    case 0 when definition.Association >= 1 && definition.Association <= channels.Count && slots[definition.Association - 1] is null:
                        slots[definition.Association - 1] = channels[definition.Index].Samples;
                        break;
                    case 1 when definition.Association == 0 && opacity is null:
                        opacity = channels[definition.Index].Samples;
                        break;
                    case 1:
                        return "its JPEG 2000 data has more than one opacity channel, or one for some colors only, which viewers draw differently.";
                    case 2:
                        return "its JPEG 2000 data has a premultiplied opacity channel, which viewers draw differently.";
                    default:
                        return "its JPEG 2000 channel definitions leave a channel's meaning out, or give two channels one.";
                }
            }

            ordered = [.. slots.TakeWhile(slot => slot is not null).Select(slot => slot!)];
            if (ordered.Count + (opacity is null ? 0 : 1) != channels.Count || slots.Skip(ordered.Count).Any(slot => slot is not null))
            {
                return "its JPEG 2000 channel definitions leave a channel's meaning out, or give two channels one.";
            }
        }
        else
        {
            ordered = [.. channels.Select(c => c.Samples)];
        }

        // Opacity as /SMaskInData 1 uses it, and only so (ISO 32000-1, 7.4.9).
        int inData = Integer(dictionary, objects, "SMaskInData");
        if (inData == 2)
        {
            return "its /SMaskInData is 2, premultiplied opacity, which viewers draw differently.";
        }

        if (inData != 0 && dictionary["SMask"] is not null)
        {
            return "it has both /SMaskInData and /SMask, which viewers choose between differently.";
        }

        if (opacity is not null && (inData != 1 || softMask))
        {
            return "its JPEG 2000 data has an opacity channel /SMaskInData leaves out, which MuPDF shows and other viewers don't.";
        }

        // The color space: the dictionary's; else the color specification of highest precedence, then best
        // approximation (7.4.9): sRGB, greyscale or CMYK; else one from the number of channels.
        if (given is not null)
        {
            space = dictionary["ColorSpace"]!;
        }
        else
        {
            JpxColor? color = header?.Colors.OrderByDescending(c => c.Precedence).ThenBy(c => c.Approximation == 0 ? int.MaxValue : c.Approximation).FirstOrDefault();
            string? device = color is null
                ? ordered.Count switch { 1 => "DeviceGray", 3 => "DeviceRGB", 4 => "DeviceCMYK", _ => null }
                : color.Method == 1 ? color.Enumerated switch { 16 => "DeviceRGB", 17 => "DeviceGray", 12 => "DeviceCMYK", _ => null } : null;
            if (device is null)
            {
                return color is null ? $"its JPEG 2000 data has {ordered.Count} channels and no color space."
                    : color.Method == 1 ? $"its JPEG 2000 color space (enumerated {color.Enumerated}) is one viewers convert differently."
                    : "its JPEG 2000 color is an ICC profile or a vendor's, which some viewers apply and others drop.";
            }

            space = new PdfName(device);
        }

        if (Components(given ?? space, objects) is not { } components || components != ordered.Count)
        {
            return $"its color space doesn't have its JPEG 2000 data's {ordered.Count} color channel(s), which viewers draw differently.";
        }

        // One bit depth, which viewers agree on: 8 to 16 bits, or an Indexed space's indices up to 8.
        var depths = channels.Select(c => c.Bits).Distinct().ToList();
        if (depths.Count != 1)
        {
            return "its JPEG 2000 channels are of different bit depths, which viewers draw differently.";
        }

        precision = depths[0];
        if (indexed ? precision > 8 : precision is < 8 or > 16)
        {
            return $"its JPEG 2000 samples are {precision} bit(s) deep, which viewers scale differently.";
        }

        // A /Decode other than the default: applied by some viewers only without a color space of the dictionary's or
        // on a codestream alone; and an Indexed one would need its range written anew for 8-bit indices.
        if (objects.Resolve<PdfArray>(dictionary["Decode"]) is { } decode && !Default(decode, objects, indexed, precision)
            && (given is null || header is null || (indexed && precision != 8)))
        {
            return "its /Decode is one viewers apply to its JPEG 2000 data differently.";
        }

        colors = ordered;
        return null;
    }

    // Whether a /Decode array is the default for the samples (8.9.5.2): [0 1] for each component, [0 2^bits - 1] for
    // an Indexed space's index.
    private static bool Default(PdfArray decode, PdfObjectTable objects, bool indexed, int bits)
    {
        for (int i = 0; i + 1 < decode.Count; i += 2)
        {
            double low = objects.Resolve<PdfNumber>(decode[i])?.ToDouble() ?? -1, high = objects.Resolve<PdfNumber>(decode[i + 1])?.ToDouble() ?? -1;
            if (low != 0 || high != (indexed ? (1 << bits) - 1 : 1))
            {
                return false;
            }
        }

        return true;
    }

    // Every pixel within `margin` of a reached one (by the larger of the two distances) reached too.
    private static void Dilate(bool[] reached, int width, int height, int margin)
    {
        if (margin <= 0)
        {
            return;
        }

        bool[] across = new bool[reached.Length];
        for (int y = 0; y < height; y++)
        {
            int last = int.MinValue / 2, next = int.MaxValue / 2;
            for (int x = 0; x < width; x++)
            {
                last = reached[(y * width) + x] ? x : last;
                across[(y * width) + x] = x - last <= margin;
            }

            for (int x = width - 1; x >= 0; x--)
            {
                next = reached[(y * width) + x] ? x : next;
                across[(y * width) + x] |= next - x <= margin;
            }
        }

        for (int x = 0; x < width; x++)
        {
            int last = int.MinValue / 2, next = int.MaxValue / 2;
            for (int y = 0; y < height; y++)
            {
                last = across[(y * width) + x] ? y : last;
                reached[(y * width) + x] = y - last <= margin;
            }

            for (int y = height - 1; y >= 0; y--)
            {
                next = across[(y * width) + x] ? y : next;
                reached[(y * width) + x] |= next - y <= margin;
            }
        }
    }

    // A sample of 1 or 2 bytes, most significant first.
    private static void Put(byte[] samples, long at, int size, uint value)
    {
        if (size == 2)
        {
            samples[at] = (byte)(value >> 8);
            samples[at + 1] = (byte)value;
        }
        else
        {
            samples[at] = (byte)value;
        }
    }

    /// <summary>Samples written with Flate and PNG predictors (ISO 32000-1, 7.4.4.4), each row's filter as
    /// libpng's heuristic chooses: as viewers all read them, and smaller than Flate alone.</summary>
    internal static PdfStream Flate(byte[] samples, int width, int colors, int bits)
    {
        var stream = new PdfStream(Predictors.Png(samples, colors, bits, width), new PdfDictionary());
        stream.CompressFlate();
        stream.Dictionary["DecodeParms"] = new PdfDictionary
        {
            ["Predictor"] = new PdfInteger(15),
            ["Colors"] = new PdfInteger(colors),
            ["BitsPerComponent"] = new PdfInteger(bits),
            ["Columns"] = new PdfInteger(width),
        };
        return stream;
    }
}
