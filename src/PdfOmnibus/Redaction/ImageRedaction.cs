using PdfOmnibus.Filters;
using PdfOmnibus.Images.Ccitt;
using PdfOmnibus.Images.Jbig2;
using PdfOmnibus.Images.Jpeg;
using PdfOmnibus.Images.Jpx;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Redaction;

/// <summary>
/// Images under redacted areas (ISO 32000-1, 8.9): the samples decoded, every pixel an area reaches set to one value,
/// the image written again with Flate and PNG predictors. Its soft mask and stencil mask lose the same pixels, so
/// neither keeps the shape of what was there. A JPEG image (DCTDecode) is changed block by block instead, and written
/// as JPEG again; a CCITT fax or JBIG2 image is changed pixel by pixel and written as CCITT Group 4; a JPEG 2000 image
/// is decoded and written with Flate.
/// </summary>
/// <remarks>
/// <para>A cleared pixel shows the paper: white in gray and RGB, no ink in CMYK, Separation and DeviceN, an indexed
/// image's lightest color. A stencil's pixels there aren't painted and a soft mask's are transparent, so what was there
/// neither shows nor leaves its outline. The value doesn't matter to what is removed: every pixel in the area holds
/// the same.</para>
/// <para>A JPEG image is cleared in its DCT coefficients (ITU-T T.81), as libjpeg's jpegtran wipes a region: every 8×8
/// block an area reaches becomes, whole, one of the paper's color; every other block keeps its coefficients bit for
/// bit, so the picture around the area loses nothing more to compression. Whole blocks, because a pixel kept in a
/// block partly in the area was decoded from coefficients that depend on all of the block, the redacted samples too
/// (Ho and Chang, 2008; docs/research/jpeg-redaction.md): up to 7 samples past the area's edge show the paper, 15
/// pixels of color at half resolution. Dummy blocks, which complete MCUs, are made anew. The file is written anew
/// (JpegWriter): no EXIF thumbnail, comment or other marker of the original stays.</para>
/// <para>A CCITT fax image (CCITTFaxDecode: a scan, a fax, a stencil of scanned text) is decoded to its 1-bit samples,
/// cleared as raw samples are, and coded again as Group 4 (T.6) from the samples alone, so it stays about as small as
/// it was and nothing of the original coding (rows coded against the row above, data after its end) is kept. Data that
/// viewers show differently (docs/research/ccitt-redaction.md, section 9.2) is refused: clearing it would change some
/// viewer's picture outside the areas.</para>
/// <para>A JBIG2 image (JBIG2Decode) is decoded with its /JBIG2Globals, cleared, and written as CCITT Group 4, which
/// needs neither its segments nor the symbol dictionaries it may share with other images. Those dictionaries hold the
/// shapes of what was redacted, so every other image that shares them is coded anew as Group 4 too, every pixel as it
/// was, and they go when the file is saved (PdfPage.ApplyRedactions). Data that pdfium and jbig2dec show differently
/// (docs/research/jbig2-redaction.md, section 9.3) is refused, the image removed whole.</para>
/// <para>A JPEG 2000 image (JPXDecode) is decoded at full resolution, every layer, as viewers built on OpenJPEG decode
/// it, cleared, and written with Flate: no byte of its codestream stays, since a wavelet coefficient reaches some 200
/// samples past its own, and neither does a box (EXIF, XMP) or what follows its end. Its colour channels come as
/// viewers take them (a palette applied, channel definitions ordering them), in the dictionary's color space or the
/// JPEG 2000 data's (sRGB, greyscale, CMYK), 8 bits deep or 16 for 9 to 16; an opacity channel /SMaskInData 1 uses
/// becomes an /SMask. A lossily coded image keeps faint traces of an area's content in the pixels around it, so a
/// margin around each area is cleared too (8 pixels unless RedactionCleanup says otherwise), or the image removed
/// whole. What viewers draw differently (docs/research/jpx-redaction.md, section 9.3) is refused, the image removed
/// whole.</para>
/// </remarks>
internal static partial class ImageRedaction
{
    // Image formats after another filter, which viewers decode unevenly: JPEG 2000 (7.4.9), JBIG2 (7.4.7), JPEG (7.4.8)
    // and CCITT fax (7.4.6).
    private static readonly Dictionary<string, string> Formats = new()
    {
        ["DCTDecode"] = "JPEG data coded again by another filter",
        ["DCT"] = "JPEG data coded again by another filter",
        ["JPXDecode"] = "JPEG 2000 data coded again by another filter",
        ["JBIG2Decode"] = "JBIG2 data coded again by another filter",
        ["CCITTFaxDecode"] = "CCITT fax data coded again by another filter",
        ["CCF"] = "CCITT fax data coded again by another filter",
    };

    /// <summary>
    /// A copy of the image without the pixels the areas reach, drawn with <paramref name="ctm"/> (the unit square to
    /// the page's user space). Null, with why, when its samples can't be read: the caller removes it whole.
    /// </summary>
    public static PdfStream? Clear(PdfStream image, PdfObjectTable objects, Matrix ctm, IReadOnlyList<RedactedArea> areas, out string? reason) =>
        Clear(image, objects, ctm, areas, ImagePolicy.Default, out reason, out _);

    /// <summary>The same, as <paramref name="policy"/> says for lossily coded JPEG 2000 images; with what the report
    /// should say of an image cleared (<paramref name="notice"/>), or null.</summary>
    public static PdfStream? Clear(PdfStream image, PdfObjectTable objects, Matrix ctm, IReadOnlyList<RedactedArea> areas, ImagePolicy policy, out string? reason, out string? notice) =>
        Clear(image, objects, ctm, areas, softMask: false, policy, out reason, out notice);

    private static PdfStream? Clear(PdfStream image, PdfObjectTable objects, Matrix ctm, IReadOnlyList<RedactedArea> areas, bool softMask, ImagePolicy policy, out string? reason, out string? notice)
    {
        reason = null;
        notice = null;
        PdfDictionary dictionary = image.Dictionary;
        List<string> filters = [.. Filters(dictionary, objects)];
        PdfStream? redacted;
        if (filters is [.., "DCTDecode" or "DCT"])
        {
            redacted = ClearJpeg(image, objects, ctm, areas, softMask, filters.Count - 1, out reason);
        }
        else if (filters is [.., "CCITTFaxDecode" or "CCF"])
        {
            redacted = ClearFax(image, objects, ctm, areas, softMask, filters.Count - 1, out reason);
        }
        else if (filters is [.., "JBIG2Decode"])
        {
            redacted = ClearJbig2(image, objects, ctm, areas, softMask, filters.Count - 1, out reason);
        }
        else if (filters is [.., "JPXDecode"])
        {
            redacted = ClearJpx(image, objects, ctm, areas, softMask, policy, out reason, out notice);
        }
        else if (filters.FirstOrDefault(Formats.ContainsKey) is { } format)
        {
            reason = $"its samples are {Formats[format]}, which PdfOmnibus doesn't decode.";
            return null;
        }
        else
        {
            redacted = ClearSamples(image, objects, ctm, areas, softMask, out reason);
        }

        if (redacted is null)
        {
            return null;
        }

        foreach (var (key, entry) in dictionary)
        {
            // Not its alternate versions (8.9.5.4) or OPI proxies, which show what it showed; nor its metadata; nor what
            // the redacted copy says of itself (a JPEG 2000 image's depth and color space, now its samples').
            if (key.Value is not ("Length" or "Filter" or "DecodeParms" or "DL" or "Metadata" or "SMask" or "Mask" or "Alternates" or "OPI" or "SMaskInData")
                && !redacted.Dictionary.ContainsKey(key))
            {
                redacted.Dictionary[key] = entry;
            }
        }

        // The masks lose the same pixels, so neither keeps the outline of what was there.
        foreach (string key in new[] { "SMask", "Mask" })
        {
            PdfObject? entry = dictionary[key];
            if (objects.Resolve<PdfStream>(entry) is { } mask)
            {
                PdfStream? cleared = Clear(mask, objects, ctm, areas, softMask: key == "SMask", policy, out reason, out string? masked);
                notice ??= masked;
                if (cleared is null)
                {
                    reason = $"its {(key == "SMask" ? "soft mask" : "mask")}: {reason}";
                    return null;
                }

                redacted.Dictionary[key] = objects.Add(cleared);
            }
            else if (entry is not null)
            {
                redacted.Dictionary[key] = entry; // a color key mask (8.9.6.4) is a range of colors, not a picture
            }
        }

        return redacted;
    }

    // The samples decoded, the areas' pixels set to the paper's, written with Flate.
    private static PdfStream? ClearSamples(PdfStream image, PdfObjectTable objects, Matrix ctm, IReadOnlyList<RedactedArea> areas, bool softMask, out string? reason)
    {
        reason = null;
        PdfDictionary dictionary = image.Dictionary;

        int width = Integer(dictionary, objects, "Width"), height = Integer(dictionary, objects, "Height");
        bool stencil = objects.Resolve<PdfBoolean>(dictionary["ImageMask"])?.Value == true;
        int bits = stencil ? 1 : Integer(dictionary, objects, "BitsPerComponent");
        int? components = stencil ? 1 : Components(objects.Resolve<PdfObject>(dictionary["ColorSpace"]), objects);
        if (width <= 0 || height <= 0 || bits is not (1 or 2 or 4 or 8 or 16) || components is not { } count || ctm.Inverse() is not { } toUnit)
        {
            reason = "its size, bits per component or color space can't be read.";
            return null;
        }

        byte[] samples;
        try
        {
            samples = StreamFilters.Decode(image);
        }
        catch (Exception e) when (e is FormatException or NotSupportedException)
        {
            reason = "its data can't be decoded.";
            return null;
        }

        int stride = ((width * count * bits) + 7) / 8;
        if (samples.Length < stride * height)
        {
            Array.Resize(ref samples, stride * height); // short data: viewers read the rest as 0
        }

        Wipe(samples, width, height, count, bits, Cleared(dictionary, objects, stencil, softMask, count, bits), areas, toUnit);
        return Flate(samples, width, count, bits);
    }

    // The samples of a cleared pixel: a stencil's "not painted" (8.9.6.2), a soft mask's "transparent" (11.6.5.3), 1
    // and 0, the other way round when /Decode turns the samples round; a color image's paper.
    private static uint[] Cleared(PdfDictionary dictionary, PdfObjectTable objects, bool stencil, bool softMask, int count, int bits)
    {
        bool decoded = Decoded(dictionary, objects);
        return stencil ? [decoded ? 0u : 1u]
            : softMask ? [decoded ? (1u << bits) - 1 : 0u]
            : Paper(objects.Resolve<PdfObject>(dictionary["ColorSpace"]), count, bits, objects.Resolve<PdfArray>(dictionary["Decode"]), objects);
    }

    // Every pixel the areas reach set to `values`, in samples of `count` components of `bits` bits, rows whole bytes.
    private static void Wipe(byte[] samples, int width, int height, int count, int bits, uint[] values, IReadOnlyList<RedactedArea> areas, Matrix toUnit)
    {
        int stride = ((width * count * bits) + 7) / 8;
        foreach (RedactedArea area in areas)
        {
            foreach (var (row, from, to) in Runs(Pixels(area, toUnit, width, height, 1, 1), width, height))
            {
                for (int column = from; column <= to; column++)
                {
                    for (int component = 0; component < count; component++)
                    {
                        Set(samples, (row * (long)stride * 8) + (((column * count) + component) * bits), bits, values[component]);
                    }
                }
            }
        }
    }

    // A CCITT fax image (see the remarks): its 1-bit samples decoded, cleared, and coded again as Group 4 with the
    // image's /BlackIs1; filters before CCITTFaxDecode aren't applied again. Refused wherever viewers show the image
    // differently (docs/research/ccitt-redaction.md, section 9.2), since the result would then change some viewer's
    // picture outside the areas.
    private static PdfStream? ClearFax(PdfStream image, PdfObjectTable objects, Matrix ctm, IReadOnlyList<RedactedArea> areas, bool softMask, int filter, out string? reason)
    {
        reason = null;
        PdfDictionary dictionary = image.Dictionary;
        int width = Integer(dictionary, objects, "Width"), height = Integer(dictionary, objects, "Height");
        bool stencil = objects.Resolve<PdfBoolean>(dictionary["ImageMask"])?.Value == true;
        int bits = stencil ? 1 : Integer(dictionary, objects, "BitsPerComponent");
        int? components = stencil ? 1 : Components(objects.Resolve<PdfObject>(dictionary["ColorSpace"]), objects);
        if (width <= 0 || height <= 0 || ctm.Inverse() is not { } toUnit)
        {
            reason = "its size can't be read.";
            return null;
        }

        if (width > MaxFaxSide || height > MaxFaxSide)
        {
            reason = $"its CCITT fax data is wider or taller than the {MaxFaxSide} pixels viewers decode.";
            return null;
        }

        if (bits != 1 || components != 1)
        {
            reason = "its color space or bits per component don't fit CCITT fax data's one bit a pixel.";
            return null;
        }

        CcittFaxParameters parameters = CcittFaxParameters.From(FilterParameters(dictionary, objects, filter), objects);
        if (parameters.Columns != width)
        {
            reason = $"its CCITT fax data's /Columns ({parameters.Columns}) isn't its /Width ({width}).";
            return null;
        }

        // Damaged rows aren't put up with: no viewer puts a row in their place, as /DamagedRowsBeforeError asks.
        byte[] samples;
        CcittFaxDecoding decoding;
        try
        {
            samples = CcittFaxDecoder.Decode(StreamFilters.Decode(image), parameters with { DamagedRowsBeforeError = 0 }, out decoding, maxRows: height);
        }
        catch (NotSupportedException e)
        {
            reason = $"its CCITT fax data can't be changed: {e.Message}";
            return null;
        }
        catch (FormatException)
        {
            reason = "its CCITT fax data can't be decoded.";
            return null;
        }

        // Rows the data lacks (it ends early, its end-of-block code comes early, /Rows is less than /Height): viewers show
        // them black or white, or read on past the end-of-block code. EOLs missing or aligned as Ghostscript aligns them:
        // some viewers can't read the rows.
        reason = decoding.Rows < height ? $"its CCITT fax data holds {decoding.Rows} of its {height} rows, and viewers show the rest differently."
            : decoding.RowsWithoutEndOfLine > 0 ? "its CCITT fax rows lack the EOLs /EndOfLine says they have, which viewers read differently."
            : decoding.EndsOfLineOffByte > 0 ? "its CCITT fax rows are aligned on bytes in a way viewers read differently."
            : null;
        if (reason is not null)
        {
            return null;
        }

        Wipe(samples, width, height, 1, 1, Cleared(dictionary, objects, stencil, softMask, 1, 1), areas, toUnit);

        var coding = new PdfDictionary { ["K"] = new PdfInteger(-1), ["Columns"] = new PdfInteger(width), ["Rows"] = new PdfInteger(height) };
        if (parameters.BlackIs1)
        {
            coding["BlackIs1"] = PdfBoolean.True;
        }

        return new PdfStream(CcittFaxEncoder.Encode(samples, width, height, parameters.BlackIs1),
            new PdfDictionary { ["Filter"] = new PdfName("CCITTFaxDecode"), ["DecodeParms"] = coding });
    }

    // A JBIG2 image (ISO 32000-1, 7.4.7): its page decoded with /JBIG2Globals, cleared, and coded as CCITT Group 4, so
    // the result needs neither the image's segments nor the dictionaries it shares; filters before JBIG2Decode aren't
    // applied again. Refused where viewers show it differently.
    private static PdfStream? ClearJbig2(PdfStream image, PdfObjectTable objects, Matrix ctm, IReadOnlyList<RedactedArea> areas, bool softMask, int filter, out string? reason)
    {
        reason = null;
        PdfDictionary dictionary = image.Dictionary;
        int width = Integer(dictionary, objects, "Width"), height = Integer(dictionary, objects, "Height");
        bool stencil = objects.Resolve<PdfBoolean>(dictionary["ImageMask"])?.Value == true;
        int bits = stencil ? 1 : Integer(dictionary, objects, "BitsPerComponent");
        int? components = stencil ? 1 : Components(objects.Resolve<PdfObject>(dictionary["ColorSpace"]), objects);
        if (width <= 0 || height <= 0 || ctm.Inverse() is not { } toUnit)
        {
            reason = "its size can't be read.";
            return null;
        }

        if (bits != 1 || components != 1)
        {
            reason = "its color space or bits per component don't fit JBIG2 data's one bit a pixel.";
            return null;
        }

        Jbig2Bitmap page;
        Jbig2Decoding decoding;
        try
        {
            byte[]? globals = objects.Resolve<PdfStream>(FilterParameters(dictionary, objects, filter)?["JBIG2Globals"]) is { } shared ? StreamFilters.Decode(shared) : null;
            page = Jbig2Decoder.Decode(globals, StreamFilters.Decode(image), out decoding);
        }
        catch (NotSupportedException e)
        {
            reason = $"its JBIG2 data can't be changed: {e.Message}";
            return null;
        }
        catch (FormatException)
        {
            reason = "its JBIG2 data can't be decoded.";
            return null;
        }

        reason = decoding.Differences.Count > 0 ? $"its JBIG2 data holds {decoding.Differences[0]}, which viewers show differently."
            : page.Width != width || page.Height != height ? $"its JBIG2 page is {page.Width} by {page.Height} pixels and the image {width} by {height}, which viewers show differently."
            : null;
        if (reason is not null)
        {
            return null;
        }

        byte[] samples = Jbig2Decoder.Samples(page); // 1 white, as the filter gives them
        Wipe(samples, width, height, 1, 1, Cleared(dictionary, objects, stencil, softMask, 1, 1), areas, toUnit);
        var coding = new PdfDictionary { ["K"] = new PdfInteger(-1), ["Columns"] = new PdfInteger(width), ["Rows"] = new PdfInteger(height) };
        return new PdfStream(CcittFaxEncoder.Encode(samples, width, height, blackIs1: false),
            new PdfDictionary { ["Filter"] = new PdfName("CCITTFaxDecode"), ["DecodeParms"] = coding });
    }

    /// <summary>The /JBIG2Globals an image uses, and its masks too unless <paramref name="masks"/> is false: shared symbol
    /// dictionaries.</summary>
    public static IEnumerable<PdfStream> Jbig2Globals(PdfStream image, PdfObjectTable objects, bool masks = true)
    {
        PdfStream?[] streams = masks ? [image, objects.Resolve<PdfStream>(image.Dictionary["SMask"]), objects.Resolve<PdfStream>(image.Dictionary["Mask"])] : [image];
        foreach (PdfStream stream in streams.OfType<PdfStream>())
        {
            List<string> filters = [.. Filters(stream.Dictionary, objects)];
            if (filters is [.., "JBIG2Decode"] && objects.Resolve<PdfStream>(FilterParameters(stream.Dictionary, objects, filters.Count - 1)?["JBIG2Globals"]) is { } globals)
            {
                yield return globals;
            }
        }
    }

    /// <summary>
    /// A JBIG2 image that shares /JBIG2Globals with a redacted one, coded in place as CCITT Group 4 with every pixel as
    /// it was, so that the shared dictionaries, which hold the shapes of what was redacted, are no longer used
    /// (docs/research/jbig2-redaction.md, section 9.3). False, with why, where viewers show it differently or PdfOmnibus
    /// can't decode it: then it stays as it is.
    /// </summary>
    public static bool RecodeJbig2(PdfStream image, PdfObjectTable objects, out string? reason)
    {
        reason = null;
        List<string> filters = [.. Filters(image.Dictionary, objects)];
        PdfStream? recoded = filters is [.., "JBIG2Decode"]
            ? ClearJbig2(image, objects, Matrix.Identity, [], softMask: false, filters.Count - 1, out reason)
            : null;
        if (recoded is null)
        {
            reason ??= "its data isn't JBIG2.";
            return false;
        }

        image.SetData(recoded.Data);
        image.Dictionary["Filter"] = recoded.Dictionary["Filter"];
        image.Dictionary["DecodeParms"] = recoded.Dictionary["DecodeParms"];
        return true;
    }

    // The widest and tallest CCITT image pdfium decodes.
    private const int MaxFaxSide = 65535;

    // The /DecodeParms of the filter at `index` of the chain: the dictionary, or the array's entry.
    private static PdfDictionary? FilterParameters(PdfDictionary dictionary, PdfObjectTable objects, int index) =>
        objects.Resolve<PdfObject>(dictionary["DecodeParms"]) switch
        {
            PdfDictionary single => single,
            PdfArray array when index < array.Count => objects.Resolve<PdfDictionary>(array[index]),
            _ => null,
        };

    // A JPEG image cleared in its DCT coefficients (see the remarks) and written as JPEG again, with the DCTDecode
    // filter's parameters; filters before DCTDecode aren't applied again.
    private static PdfStream? ClearJpeg(PdfStream image, PdfObjectTable objects, Matrix ctm, IReadOnlyList<RedactedArea> areas, bool softMask, int filter, out string? reason)
    {
        reason = null;
        PdfDictionary dictionary = image.Dictionary;
        JpegImage jpeg;
        try
        {
            jpeg = JpegImage.Read(StreamFilters.Decode(image));
        }
        catch (NotSupportedException e)
        {
            reason = $"its JPEG data can't be changed: {e.Message}";
            return null;
        }
        catch (FormatException)
        {
            reason = "its JPEG data can't be decoded.";
            return null;
        }

        int count = jpeg.Components.Count;
        PdfObject? space = objects.Resolve<PdfObject>(dictionary["ColorSpace"]);
        if (ctm.Inverse() is not { } toUnit || (!softMask && Components(space, objects) != count) || objects.Resolve<PdfBoolean>(dictionary["ImageMask"])?.Value == true)
        {
            reason = $"its color space doesn't have its JPEG data's {count} component(s).";
            return null;
        }

        PdfDictionary? parameters = FilterParameters(dictionary, objects, filter);
        int? colorTransform = objects.Resolve<PdfNumber>(parameters?["ColorTransform"]) is { } transform ? (int)transform.ToDouble() : null;
        uint[] paper = softMask ? [Decoded(dictionary, objects) ? 255u : 0u] : Paper(space, count, 8, objects.Resolve<PdfArray>(dictionary["Decode"]), objects);
        byte[] target = JpegPaper(jpeg, paper, colorTransform);

        for (int c = 0; c < count; c++)
        {
            JpegComponent component = jpeg.Components[c];
            int width = component.Width, height = component.Height, across = (width + 7) / 8, down = (height + 7) / 8;

            // The component's blocks holding a sample an area touches, at the component's own resolution.
            var reached = new bool[across * down];
            foreach (RedactedArea area in areas)
            {
                List<(double X, double Y)> polygon = Pixels(area, toUnit, jpeg.Width, jpeg.Height, (double)component.H / jpeg.MaxH, (double)component.V / jpeg.MaxV);
                foreach (var (row, from, to) in Runs(polygon, width, height))
                {
                    reached.AsSpan(((row / 8) * across) + (from / 8), (to / 8) - (from / 8) + 1).Fill(true);
                }
            }

            // Each of them whole, padding samples with it: the paper's color, a DC coefficient alone (A.3.3: a flat
            // block's DC is 8 × its level less 128), away from 128 at the ends, so the clamp gives white or black exactly.
            ushort step = jpeg.QuantizationTables[component.QuantizationTable]![0];
            double dc = 8.0 * (target[c] - 128) / step;
            short flat = (short)(target[c] == 255 ? Math.Ceiling(dc) : target[c] == 0 ? Math.Floor(dc) : Math.Round(dc, MidpointRounding.AwayFromZero));
            for (int block = 0; block < reached.Length; block++)
            {
                if (reached[block])
                {
                    Span<short> coefficients = component.Block(block / across, block % across);
                    coefficients.Clear();
                    coefficients[0] = flat;
                }
            }

            // Dummy blocks (A.2.4), which only complete MCUs: made anew from the blocks beside them, as libjpeg makes
            // them, AC 0 and the DC of the block to the left, or above. The source's would keep the DC of a cleared block.
            for (int row = 0; row < component.BlocksDown; row++)
            {
                for (int column = row < down ? across : 0; column < component.BlocksAcross; column++)
                {
                    Span<short> dummy = component.Block(row, column);
                    short beside = row < down ? component.Block(row, column - 1)[0] : component.Block(row - 1, column)[0];
                    dummy.Clear();
                    dummy[0] = beside;
                }
            }
        }

        var redacted = new PdfStream(JpegWriter.Write(jpeg), new PdfDictionary { ["Filter"] = new PdfName("DCTDecode") });
        if (parameters is not null)
        {
            redacted.Dictionary["DecodeParms"] = parameters;
        }

        return redacted;
    }

    // The paper's color in the JPEG's components: as they are, or as the YCbCr (YCCK) that decodes to its RGB (CMYK,
    // whose C, M and Y are 255 minus R, G and B), by JFIF's equations.
    private static byte[] JpegPaper(JpegImage jpeg, uint[] paper, int? colorTransform)
    {
        byte[] values = [.. paper.Select(value => (byte)Math.Min(value, 255u))];
        if (values.Length >= 3 && jpeg.Transformed(colorTransform))
        {
            bool ycck = values.Length == 4;
            double r = ycck ? 255 - values[0] : values[0], g = ycck ? 255 - values[1] : values[1], b = ycck ? 255 - values[2] : values[2];
            values[0] = Level((0.299 * r) + (0.587 * g) + (0.114 * b));
            values[1] = Level((-0.168736 * r) - (0.331264 * g) + (0.5 * b) + 128);
            values[2] = Level((0.5 * r) - (0.418688 * g) - (0.081312 * b) + 128);
        }

        return values;
    }

    private static byte Level(double value) => (byte)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);

    // An area in a grid of samples: the unit square's (0, 1) is the first sample's top-left corner (8.9.4), the image
    // `width` × `height` pixels, a component's samples `across` and `down` of a pixel each way.
    private static List<(double X, double Y)> Pixels(RedactedArea area, Matrix toUnit, int width, int height, double across, double down) =>
        [.. area.Points.Select(p => toUnit.Transform(p.X, p.Y)).Select(u => (u.X * width * across, (1 - u.Y) * height * down))];

    // The samples of a `width` × `height` grid an area reaches with some of its surface, row by row: the area is
    // convex, so its part in a row spans one run of them. An edge within 10^-7 of a sample's (where an area meant to
    // end at a pixel's edge lands, its corners transformed) doesn't reach past it.
    private static IEnumerable<(int Row, int From, int To)> Runs(List<(double X, double Y)> polygon, int width, int height)
    {
        const double Slack = 1e-7;
        int first = Math.Max(0, (int)Math.Floor(polygon.Min(p => p.Y) + Slack)), last = Math.Min(height - 1, (int)Math.Ceiling(polygon.Max(p => p.Y) - Slack) - 1);
        for (int row = first; row <= last; row++)
        {
            List<(double X, double Y)> band = RedactedArea.Clip(RedactedArea.Clip(polygon, (0, row), (1, row)), (1, row + 1), (0, row + 1));
            if (band.Count < 3 || RedactedArea.Size(band) < 1e-12)
            {
                continue;
            }

            int from = Math.Max(0, (int)Math.Floor(band.Min(p => p.X) + Slack)), to = Math.Min(width - 1, (int)Math.Ceiling(band.Max(p => p.X) - Slack) - 1);
            if (from <= to)
            {
                yield return (row, from, to);
            }
        }
    }

    /// <summary>An inline image (8.9.7) as an image XObject: its abbreviated keys and names written in full.</summary>
    public static PdfStream? FromInline(ImageEvent image, PdfDictionary? resources, PdfObjectTable objects)
    {
        if (image.InlineDictionary is not { } inline || image.InlineData is not { } data)
        {
            return null;
        }

        var dictionary = new PdfDictionary { ["Type"] = new PdfName("XObject"), ["Subtype"] = new PdfName("Image") };
        foreach (var (key, value) in inline)
        {
            string full = key.Value switch
            {
                "W" => "Width",
                "H" => "Height",
                "BPC" => "BitsPerComponent",
                "CS" => "ColorSpace",
                "D" => "Decode",
                "DP" => "DecodeParms",
                "F" => "Filter",
                "IM" => "ImageMask",
                "I" => "Interpolate",
                var other => other,
            };
            if (full == "L" || full == "Length")
            {
                continue;
            }

            dictionary[full] = full == "ColorSpace" ? ColorSpace(value, resources, objects) : value;
        }

        return new PdfStream(data, dictionary);
    }

    // An inline image's color space: an abbreviation, a device space, or a name in the resources' /ColorSpace.
    private static PdfObject ColorSpace(PdfObject value, PdfDictionary? resources, PdfObjectTable objects) => value switch
    {
        PdfName { Value: "G" } => new PdfName("DeviceGray"),
        PdfName { Value: "RGB" } => new PdfName("DeviceRGB"),
        PdfName { Value: "CMYK" } => new PdfName("DeviceCMYK"),
        PdfName { Value: "DeviceGray" or "DeviceRGB" or "DeviceCMYK" } => value,
        PdfName named => objects.Resolve<PdfDictionary>(resources?["ColorSpace"])?[named] ?? value,
        PdfArray { Count: 4 } indexed when indexed[0] is PdfName { Value: "I" or "Indexed" } =>
            new PdfArray(new PdfName("Indexed"), ColorSpace(indexed[1], resources, objects), indexed[2], indexed[3]),
        _ => value,
    };

    // How many components a color space's samples have (8.6); null for one an image can't use.
    private static int? Components(PdfObject? space, PdfObjectTable objects) => space switch
    {
        PdfName { Value: "DeviceGray" or "CalGray" or "G" } => 1,
        PdfName { Value: "DeviceRGB" or "CalRGB" or "RGB" } => 3,
        PdfName { Value: "DeviceCMYK" or "CMYK" } => 4,
        PdfArray { Count: > 0 } array => objects.Resolve<PdfName>(array[0])?.Value switch
        {
            "CalGray" or "Indexed" or "I" or "Separation" => 1,
            "CalRGB" or "Lab" => 3,
            "ICCBased" when array.Count > 1 => objects.Resolve<PdfInteger>(objects.Resolve<PdfStream>(array[1])?.Dictionary["N"]) is { } n ? (int)n.Value : null,
            "DeviceN" when array.Count > 1 => objects.Resolve<PdfArray>(array[1])?.Count,
            "DeviceGray" => 1,
            "DeviceRGB" => 3,
            "DeviceCMYK" => 4,
            _ => null,
        },
        _ => null,
    };

    // The samples of a pixel that shows the paper (8.6): white in gray and RGB (and an ICC space of one or three
    // components), no ink in CMYK, Separation and DeviceN, the lightest entry of an indexed palette; a component that
    // /Decode turns round takes the other end of its range.
    private static uint[] Paper(PdfObject? space, int count, int bits, PdfArray? decode, PdfObjectTable objects)
    {
        uint max = (1u << bits) - 1;
        string? family = space switch
        {
            PdfName name => name.Value,
            PdfArray { Count: > 0 } array => objects.Resolve<PdfName>(array[0])?.Value,
            _ => null,
        };
        uint[] values = family switch
        {
            "DeviceGray" or "CalGray" or "G" or "DeviceRGB" or "CalRGB" or "RGB" => [.. Enumerable.Repeat(max, count)],
            "ICCBased" when count is 1 or 3 => [.. Enumerable.Repeat(max, count)],
            "Lab" => [max, (max + 1) / 2, (max + 1) / 2], // L* 100, a* and b* 0 with the default /Range
            "Indexed" or "I" => [Lightest((PdfArray)space!, objects, max)],
            _ => new uint[count],
        };
        if (family is not ("Indexed" or "I") && decode is not null)
        {
            for (int c = 0; c < count && (2 * c) + 1 < decode.Count; c++)
            {
                if (objects.Resolve<PdfNumber>(decode[2 * c])?.ToDouble() > objects.Resolve<PdfNumber>(decode[(2 * c) + 1])?.ToDouble())
                {
                    values[c] = max - values[c];
                }
            }
        }

        return values;
    }

    // The index of an indexed palette's lightest color (8.6.6.3): its base space's components, highest for gray and
    // RGB, lowest for CMYK; 0 when the palette can't be read.
    private static uint Lightest(PdfArray indexed, PdfObjectTable objects, uint max)
    {
        if (indexed.Count < 4)
        {
            return 0;
        }

        PdfObject? baseSpace = objects.Resolve<PdfObject>(indexed[1]);
        int n = Components(baseSpace, objects) ?? 0;
        byte[] lookup = objects.Resolve<PdfObject>(indexed[3]) switch
        {
            PdfString text => text.Bytes.ToArray(),
            PdfStream stream => StreamFilters.Decode(stream),
            _ => [],
        };
        bool ink = n == 4;
        int hival = (int)Math.Min(objects.Resolve<PdfNumber>(indexed[2])?.ToDouble() ?? 0, max);
        uint best = 0;
        int bestLight = int.MinValue;
        for (int i = 0; n > 0 && i <= hival && ((i + 1) * n) <= lookup.Length; i++)
        {
            int sum = 0;
            for (int c = 0; c < n; c++)
            {
                sum += lookup[(i * n) + c];
            }

            int light = ink ? -sum : sum;
            if (light > bestLight)
            {
                (best, bestLight) = ((uint)i, light);
            }
        }

        return best;
    }

    // Whether /Decode turns the samples round ([1 0]): then a stencil paints where it holds 1.
    private static bool Decoded(PdfDictionary dictionary, PdfObjectTable objects) =>
        objects.Resolve<PdfArray>(dictionary["Decode"]) is { Count: >= 2 } decode && objects.Resolve<PdfNumber>(decode[0])?.ToDouble() > 0.5;

    private static IEnumerable<string> Filters(PdfDictionary dictionary, PdfObjectTable objects) => objects.Resolve<PdfObject>(dictionary["Filter"]) switch
    {
        PdfName name => [name.Value],
        PdfArray array => array.Select(item => objects.Resolve<PdfName>(item)?.Value ?? ""),
        _ => [],
    };

    private static int Integer(PdfDictionary dictionary, PdfObjectTable objects, string key) =>
        objects.Resolve<PdfNumber>(dictionary[key]) is { } number ? (int)number.ToDouble() : 0;

    // Sets the sample of `bits` bits at bit `position` of the data, most significant bit first (8.9.3).
    private static void Set(byte[] samples, long position, int bits, uint value)
    {
        if (bits == 16)
        {
            samples[position / 8] = (byte)(value >> 8);
            samples[(position / 8) + 1] = (byte)value;
            return;
        }

        if (bits == 8)
        {
            samples[position / 8] = (byte)value;
            return;
        }

        int shift = 8 - bits - (int)(position % 8);
        int mask = ((1 << bits) - 1) << shift;
        samples[position / 8] = (byte)((samples[position / 8] & ~mask) | (((int)value << shift) & mask));
    }
}
