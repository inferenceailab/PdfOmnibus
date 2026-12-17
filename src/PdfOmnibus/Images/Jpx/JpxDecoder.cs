namespace PdfOmnibus.Images.Jpx;

/// <summary>A component's samples on the image area (B.2): <paramref name="Width"/> by <paramref name="Height"/>, row by
/// row, each between 0 and 2^Precision - 1, or about 0 when signed.</summary>
internal sealed record JpxPlane(int Width, int Height, int Precision, bool Signed, int Dx, int Dy, int[] Samples);

/// <summary>A decoded JPEG 2000 image: the image area's size on the reference grid, each component's samples, and the
/// JP2 header box when the data was a JP2 file.</summary>
internal sealed record JpxImage(int Width, int Height, IReadOnlyList<JpxPlane> Components, JpxHeader? Header);

/// <summary>What the decoder read past or made do with, which viewers may read differently; and whether the coding was
/// lossy: the 9-7 wavelet, quantization, a region of interest, or a code-block whose passes stop above its last
/// bit-plane (T.800, Annexes D, E and H).</summary>
internal readonly record struct JpxDecoding(IReadOnlyList<string> Differences, bool Lossy);

/// <summary>
/// Decodes JPEG 2000 data as the JPXDecode filter does (ISO 32000-1, 7.4.9): a JP2 file or a codestream alone, to each
/// component's samples (ITU-T T.800): the codestream's headers (Annex A), each tile's packets (Annex B), each code-block
/// (Annexes C and D), the inverse wavelet transform (Annex F) and the DC level shift (G.1).
/// </summary>
/// <remarks>
/// Strict where the data is wrong: a header that runs past the data or a value out of its range fails with
/// <see cref="FormatException"/>; Part 2 and HTJ2K codestreams fail with <see cref="NotSupportedException"/>. Data cut
/// short leaves the code-blocks with what came before, as OpenJPEG does, and says so in <see cref="JpxDecoding"/>.
/// </remarks>
internal static class JpxDecoder
{
    /// <summary>The components of <paramref name="data"/>.</summary>
    /// <exception cref="FormatException">The data is damaged.</exception>
    /// <exception cref="NotSupportedException">The data uses what PdfOmnibus doesn't decode, or is too large.</exception>
    public static JpxImage Decode(byte[] data) => Decode(data, out _);

    /// <summary>The same, saying what was read past.</summary>
    public static JpxImage Decode(byte[] data, out JpxDecoding decoding)
    {
        var (start, end, header) = JpxBoxes.Read(data);
        var codestream = JpxCodestream.Read(data, start, end);
        var components = codestream.Components;
        var planes = new JpxPlane[components.Length];
        for (int c = 0; c < components.Length; c++)
        {
            JpxComponentInfo info = components[c];
            int w = JpxTileComponent.Ceil(codestream.Width, info.Dx) - JpxTileComponent.Ceil(codestream.X0, info.Dx);
            int h = JpxTileComponent.Ceil(codestream.Height, info.Dy) - JpxTileComponent.Ceil(codestream.Y0, info.Dy);
            planes[c] = new JpxPlane(w, h, info.Precision, info.Signed, info.Dx, info.Dy, new int[(long)w * h]);
        }

        // The packed headers of each tile: PPM's, one for each tile-part in codestream order, or its PPT's by Zppt.
        var parts = codestream.TileParts;
        if (codestream.PackedTileParts.Count > 0 && codestream.PackedTileParts.Count < parts.Count)
        {
            throw new FormatException($"The PPM marker segments hold the headers of {codestream.PackedTileParts.Count} tile-parts, of {parts.Count}.");
        }

        var differences = codestream.Differences;
        bool lossy = false;
        for (int index = 0; index < codestream.TilesWide * codestream.TilesHigh; index++)
        {
            List<int> mine = [.. Enumerable.Range(0, parts.Count).Where(i => parts[i].Tile == index)];
            if (mine.Count == 0)
            {
                continue;
            }

            byte[] tileData = [.. mine.SelectMany(i => data.AsSpan(parts[i].Start, parts[i].End - parts[i].Start).ToArray())];
            byte[]? headers = null;
            if (codestream.PackedTileParts.Count > 0)
            {
                headers = [.. mine.SelectMany(i => codestream.PackedTileParts[i])];
            }
            else if (mine.Any(i => parts[i].PackedHeaders.Count > 0))
            {
                headers = [.. mine.SelectMany(i => parts[i].PackedHeaders).OrderBy(p => p.Index).SelectMany(p => data.AsSpan(p.Start, p.End - p.Start).ToArray())];
            }

            JpxTile tile = JpxTile.Create(codestream, index);
            JpxPackets.Read(tile, tileData, headers, differences);
            Place(tile, Samples(tile, tileData, ref lossy), planes, codestream);
        }

        decoding = new JpxDecoding([.. differences.Distinct().Order(StringComparer.Ordinal)], lossy);
        return new JpxImage(codestream.Width - codestream.X0, codestream.Height - codestream.Y0, planes, header);
    }

    // Each tile-component's samples: its code-blocks decoded into its sub-bands (dequantized, for the 9-7 wavelet),
    // transformed back, the three first through the inverse component transform (G.2, G.3), level shifted (G.1.2).
    private static int[][] Samples(JpxTile tile, byte[] data, ref bool lossy)
    {
        int count = tile.Components.Length;
        var integers = new int[count][];
        var reals = new float[count][];
        for (int c = 0; c < count; c++)
        {
            JpxTileComponent component = tile.Components[c];
            int width = component.X1 - component.X0, height = component.Y1 - component.Y0;
            lossy |= !component.Coding.Reversible || component.Quantization.Style != 0 || component.Shift != 0;
            if (component.Coding.Reversible)
            {
                integers[c] = new int[(long)width * height];
                lossy |= Coefficients(component, data, integers[c], null, width);
                JpxWavelet.Inverse53(integers[c], width, component);
            }
            else
            {
                reals[c] = new float[(long)width * height];
                Coefficients(component, data, null, reals[c], width);
                JpxWavelet.Inverse97(reals[c], width, component);
            }
        }

        if (tile.Defaults.Mct && count >= 3)
        {
            Transform(tile, integers, reals);
        }

        var samples = new int[count][];
        for (int c = 0; c < count; c++)
        {
            samples[c] = Shift(integers[c], reals[c], tile.Components[c].Info);
        }

        return samples;
    }

    // The code-blocks of every band, each where its band lies in the tile-component's coefficients: LL at the top left,
    // a resolution's HL right of the resolution below it, LH below it, HH below right (as JpxWavelet takes them). The
    // 5-3 wavelet's are the integers themselves (E.1.1.1); the 9-7's are dequantized (E.1.1.2) with the band's step,
    // as OpenJPEG computes it: in double precision, then single, without the band's gain (see JpxWavelet). Whether any
    // code-block's passes stop above its last bit-plane.
    private static bool Coefficients(JpxTileComponent component, byte[] data, int[]? integers, float[]? reals, int width)
    {
        bool truncated = false;
        for (int r = 0; r < component.Resolutions.Length; r++)
        {
            JpxResolution resolution = component.Resolutions[r];
            JpxResolution? lower = r == 0 ? null : component.Resolutions[r - 1];
            foreach (JpxPrecinct? precinct in resolution.Precincts)
            {
                if (precinct is null)
                {
                    continue;
                }

                foreach (JpxPrecinctBand part in precinct.Bands)
                {
                    JpxBand band = part.Band;
                    int offsetX = (band.Orientation & 1) != 0 ? lower!.X1 - lower.X0 : 0;
                    int offsetY = (band.Orientation & 2) != 0 ? lower!.Y1 - lower.Y0 : 0;
                    float step = 0.5f * (float)((1.0 + (band.Mantissa / 2048.0)) * Math.Pow(2.0, component.Info.Precision - band.Exponent));
                    foreach (JpxCodeBlock block in part.Blocks)
                    {
                        if (block.Passes == 0)
                        {
                            continue;
                        }

                        int w = block.X1 - block.X0, h = block.Y1 - block.Y0;
                        byte[] blockData = [.. block.Chunks.SelectMany(chunk => data.AsSpan(chunk.Start, chunk.Length).ToArray())];
                        int planes = band.Magnitude - block.ZeroPlanes + component.Shift;
                        truncated |= block.Passes < (3 * planes) - 2;
                        int[] values = JpxBlockDecoder.Decode(blockData, block.Segments, w, h, band.Orientation, component.Coding.BlockStyle, planes);
                        Region(values, component.Shift);
                        int x0 = offsetX + block.X0 - band.X0, y0 = offsetY + block.Y0 - band.Y0;
                        for (int y = 0; y < h; y++)
                        {
                            int at = ((y0 + y) * width) + x0;
                            for (int x = 0; x < w; x++)
                            {
                                int value = values[(y * w) + x];
                                if (integers is not null)
                                {
                                    integers[at + x] = value / 2;
                                }
                                else
                                {
                                    reals![at + x] = value * step;
                                }
                            }
                        }
                    }
                }
            }
        }

        return truncated;
    }

    // The inverse component transform of the first three components: reversible (RCT, G.2.2) where the first is coded
    // with the 5-3 wavelet, irreversible (ICT, G.3.2) where with the 9-7, as OpenJPEG chooses (mct.c, in its order of
    // operations); OpenJPEG fails on components of different sizes, and so does this.
    private static void Transform(JpxTile tile, int[]?[] integers, float[]?[] reals)
    {
        JpxTileComponent[] c = tile.Components;
        long size = (long)(c[0].X1 - c[0].X0) * (c[0].Y1 - c[0].Y0);
        for (int i = 1; i < 3; i++)
        {
            if ((long)(c[i].X1 - c[i].X0) * (c[i].Y1 - c[i].Y0) != size || c[i].Resolutions.Length != c[0].Resolutions.Length)
            {
                throw new FormatException("The codestream's component transform is over components of different sizes.");
            }
        }

        if (integers[0] is { } y && integers[1] is { } u && integers[2] is { } v)
        {
            for (int i = 0; i < y.Length; i++)
            {
                int yy = y[i], uu = u[i], vv = v[i], g = yy - ((uu + vv) >> 2);
                y[i] = vv + g;
                u[i] = g;
                v[i] = uu + g;
            }
        }
        else if (reals[0] is { } fy && reals[1] is { } fu && reals[2] is { } fv)
        {
            for (int i = 0; i < fy.Length; i++)
            {
                float yy = fy[i], uu = fu[i], vv = fv[i];
                fy[i] = yy + (vv * 1.402f);
                fu[i] = yy - (uu * 0.34413f) - (vv * 0.71414f);
                fv[i] = yy + (uu * 1.772f);
            }
        }
        else
        {
            throw new NotSupportedException("The codestream's component transform is over components coded with different wavelets.");
        }
    }

    // The region of interest (Annex H, max-shift): coefficients at or above 2^s are the region's, shifted back down; as
    // OpenJPEG compares them, at twice their magnitude.
    private static void Region(int[] values, int shift)
    {
        if (shift == 0)
        {
            return;
        }

        int threshold = 1 << shift;
        for (int i = 0; i < values.Length; i++)
        {
            int magnitude = Math.Abs(values[i]);
            if (magnitude >= threshold)
            {
                magnitude >>= shift;
                values[i] = values[i] < 0 ? -magnitude : magnitude;
            }
        }
    }

    // The DC level shift (G.1.2) of unsigned components, and each sample held to the component's range; the 9-7
    // wavelet's rounded to the nearest integer, ties to even, as OpenJPEG rounds them (lrintf).
    private static int[] Shift(int[]? integers, float[]? reals, JpxComponentInfo info)
    {
        long half = 1L << (info.Precision - 1);
        long min = info.Signed ? -half : 0, max = info.Signed ? half - 1 : (2 * half) - 1, offset = info.Signed ? 0 : half;
        int[] samples = integers ?? new int[reals!.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            long value;
            if (integers is not null)
            {
                value = integers[i];
            }
            else
            {
                float real = reals![i];
                value = real > int.MaxValue ? max - offset : real < int.MinValue ? min - offset : (long)MathF.Round(real, MidpointRounding.ToEven);
            }

            samples[i] = (int)Math.Clamp(value + offset, min, max);
        }

        return samples;
    }

    // A tile's samples into each component's plane.
    private static void Place(JpxTile tile, int[][] samples, JpxPlane[] planes, JpxCodestream codestream)
    {
        for (int c = 0; c < planes.Length; c++)
        {
            JpxTileComponent component = tile.Components[c];
            JpxPlane plane = planes[c];
            int x0 = component.X0 - JpxTileComponent.Ceil(codestream.X0, component.Info.Dx);
            int y0 = component.Y0 - JpxTileComponent.Ceil(codestream.Y0, component.Info.Dy);
            int w = component.X1 - component.X0, h = component.Y1 - component.Y0;
            for (int y = 0; y < h; y++)
            {
                Array.Copy(samples[c], y * w, plane.Samples, ((y0 + y) * plane.Width) + x0, w);
            }
        }
    }
}
