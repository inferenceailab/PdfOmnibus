namespace PdfOmnibus.Images.Jpx;

/// <summary>A tile (T.800, B.3): its area on the reference grid, how it is coded, its tile-components.</summary>
internal sealed class JpxTile
{
    public required int Index { get; init; }

    public required int X0 { get; init; }

    public required int Y0 { get; init; }

    public required int X1 { get; init; }

    public required int Y1 { get; init; }

    public required JpxDefaults Defaults { get; init; }

    /// <summary>The POC progressions in force for the tile, empty for COD's order alone.</summary>
    public required IReadOnlyList<JpxProgression> Progressions { get; init; }

    public required JpxTileComponent[] Components { get; init; }

    /// <summary>
    /// The tile <paramref name="index"/> of <paramref name="codestream"/>, its parameters resolved as A.6.1 ranks them:
    /// a tile-part's COC over its COD over the main header's COC over its COD, and so for QCC and QCD, and RGN.
    /// </summary>
    public static JpxTile Create(JpxCodestream codestream, int index)
    {
        int p = index % codestream.TilesWide, q = index / codestream.TilesWide;
        int x0 = (int)Math.Max((long)codestream.TileX0 + ((long)p * codestream.TileWidth), codestream.X0);
        int y0 = (int)Math.Max((long)codestream.TileY0 + ((long)q * codestream.TileHeight), codestream.Y0);
        int x1 = (int)Math.Min((long)codestream.TileX0 + ((long)(p + 1) * codestream.TileWidth), codestream.Width);
        int y1 = (int)Math.Min((long)codestream.TileY0 + ((long)(q + 1) * codestream.TileHeight), codestream.Height);
        JpxParameters main = codestream.Main;
        JpxParameters? tile = codestream.TileParameters.GetValueOrDefault(index);
        JpxDefaults defaults = tile?.Defaults ?? main.Defaults!;
        var components = new JpxTileComponent[codestream.Components.Length];
        for (int c = 0; c < components.Length; c++)
        {
            JpxCoding coding = tile?.Codings.GetValueOrDefault(c) ?? tile?.Defaults?.Coding ?? main.Codings.GetValueOrDefault(c) ?? main.Defaults!.Coding;
            JpxQuantization quantization = tile?.Quantizations.GetValueOrDefault(c) ?? tile?.Quantization ?? main.Quantizations.GetValueOrDefault(c) ?? main.Quantization!;
            int shift = tile is not null && tile.Shifts.TryGetValue(c, out int s) ? s : main.Shifts.GetValueOrDefault(c);
            components[c] = new JpxTileComponent(codestream.Components[c], x0, y0, x1, y1, coding, quantization, shift, codestream.Differences);
        }

        return new JpxTile
        {
            Index = index,
            X0 = x0,
            Y0 = y0,
            X1 = x1,
            Y1 = y1,
            Defaults = defaults,
            Progressions = tile is { Progressions.Count: > 0 } ? tile.Progressions : main.Progressions,
            Components = components,
        };
    }
}

/// <summary>A tile-component (B.3) and its resolutions (B.5).</summary>
internal sealed class JpxTileComponent
{
    public JpxTileComponent(JpxComponentInfo info, int tx0, int ty0, int tx1, int ty1, JpxCoding coding, JpxQuantization quantization, int shift, List<string> differences)
    {
        Info = info;
        X0 = Ceil(tx0, info.Dx);
        Y0 = Ceil(ty0, info.Dy);
        X1 = Ceil(tx1, info.Dx);
        Y1 = Ceil(ty1, info.Dy);
        Coding = coding;
        Quantization = quantization;
        Shift = shift;
        int levels = coding.Levels;
        Resolutions = new JpxResolution[levels + 1];
        for (int r = 0; r <= levels; r++)
        {
            Resolutions[r] = new JpxResolution(this, r, differences);
        }
    }

    public JpxComponentInfo Info { get; }

    public int X0 { get; }

    public int Y0 { get; }

    public int X1 { get; }

    public int Y1 { get; }

    public JpxCoding Coding { get; }

    public JpxQuantization Quantization { get; }

    /// <summary>The region of interest's shift (RGN, Annex H), 0 for none.</summary>
    public int Shift { get; }

    public JpxResolution[] Resolutions { get; }

    /// <summary>ceil(<paramref name="a"/> / <paramref name="b"/>) for a non-negative a.</summary>
    public static int Ceil(long a, long b) => (int)((a + b - 1) / b);

    /// <summary>ceil(<paramref name="a"/> / 2^<paramref name="n"/>) for a non-negative a.</summary>
    public static int CeilPow2(long a, int n) => n >= 62 ? (a > 0 ? 1 : 0) : (int)((a + (1L << n) - 1) >> n);
}

/// <summary>
/// A resolution of a tile-component (B.5): its area, its sub-bands (LL for the lowest; HL, LH and HH for the others),
/// its precinct partition (B.6).
/// </summary>
internal sealed class JpxResolution
{
    private readonly JpxPrecinct?[] _precincts;

    public JpxResolution(JpxTileComponent component, int r, List<string> differences)
    {
        int levels = component.Coding.Levels, down = levels - r;
        Level = r;
        X0 = JpxTileComponent.CeilPow2(component.X0, down);
        Y0 = JpxTileComponent.CeilPow2(component.Y0, down);
        X1 = JpxTileComponent.CeilPow2(component.X1, down);
        Y1 = JpxTileComponent.CeilPow2(component.Y1, down);
        PrecinctWidth = component.Coding.PrecinctWidth(r);
        PrecinctHeight = component.Coding.PrecinctHeight(r);
        PrecinctsWide = X1 > X0 ? (int)(((X1 + (1L << PrecinctWidth) - 1) >> PrecinctWidth) - (X0 >> PrecinctWidth)) : 0;
        PrecinctsHigh = Y1 > Y0 ? (int)(((Y1 + (1L << PrecinctHeight) - 1) >> PrecinctHeight) - (Y0 >> PrecinctHeight)) : 0;
        if ((long)PrecinctsWide * PrecinctsHigh > 1 << 24)
        {
            throw new NotSupportedException($"A resolution has {(long)PrecinctsWide * PrecinctsHigh} precincts.");
        }

        _precincts = new JpxPrecinct?[PrecinctsWide * PrecinctsHigh];

        // The bands (B-15) with the quantization's step for each (E.1, A.6.4): b = 0 for LL, then 3(r - 1) + 1 to 3.
        int[] orientations = r == 0 ? [0] : [1, 2, 3];
        Bands = new JpxBand[orientations.Length];
        for (int i = 0; i < orientations.Length; i++)
        {
            int orientation = orientations[i], n = r == 0 ? levels : levels - r + 1;
            int xo = orientation & 1, yo = orientation >> 1;
            int index = r == 0 ? 0 : (3 * (r - 1)) + orientation;
            JpxQuantization quantization = component.Quantization;
            int exponent, mantissa;
            if (quantization.Style == 1)
            {
                exponent = Math.Max(0, quantization.Steps[0].Exponent - (r == 0 ? 0 : r - 1)); // E-5: e0 - NL + nb
                mantissa = quantization.Steps[0].Mantissa;
            }
            else if (index < quantization.Steps.Length)
            {
                (exponent, mantissa) = quantization.Steps[index];
            }
            else
            {
                differences.Add("fewer quantization step sizes than sub-bands");
                (exponent, mantissa) = (0, 0);
            }

            // Code-blocks no larger than the precinct's part of the band (B-17).
            int blockWidth = Math.Min(component.Coding.BlockWidth, r == 0 ? PrecinctWidth : PrecinctWidth - 1);
            int blockHeight = Math.Min(component.Coding.BlockHeight, r == 0 ? PrecinctHeight : PrecinctHeight - 1);
            // ceil((tc - 2^(nb - 1) xob) / 2^nb), which is 0 where the numerator is negative, as it is then above -2^nb.
            long offsetX = n == 0 ? 0 : (long)xo << (n - 1), offsetY = n == 0 ? 0 : (long)yo << (n - 1);
            Bands[i] = new JpxBand
            {
                Orientation = orientation,
                X0 = JpxTileComponent.CeilPow2(Math.Max(0, component.X0 - offsetX), n),
                Y0 = JpxTileComponent.CeilPow2(Math.Max(0, component.Y0 - offsetY), n),
                X1 = JpxTileComponent.CeilPow2(Math.Max(0, component.X1 - offsetX), n),
                Y1 = JpxTileComponent.CeilPow2(Math.Max(0, component.Y1 - offsetY), n),
                Magnitude = quantization.GuardBits + exponent - 1,
                Exponent = exponent,
                Mantissa = mantissa,
                BlockWidth = blockWidth,
                BlockHeight = blockHeight,
            };
        }
    }

    public int Level { get; }

    public int X0 { get; }

    public int Y0 { get; }

    public int X1 { get; }

    public int Y1 { get; }

    /// <summary>PPx and PPy (B.6).</summary>
    public int PrecinctWidth { get; }

    public int PrecinctHeight { get; }

    public int PrecinctsWide { get; }

    public int PrecinctsHigh { get; }

    public JpxBand[] Bands { get; }

    /// <summary>The precincts made so far, in raster order (null for one no packet has reached).</summary>
    public IReadOnlyList<JpxPrecinct?> Precincts => _precincts;

    /// <summary>Precinct <paramref name="k"/>, made when first asked for: its code-blocks in each band (B.7).</summary>
    public JpxPrecinct Precinct(int k)
    {
        if (_precincts[k] is { } made)
        {
            return made;
        }

        int px = k % PrecinctsWide, py = k / PrecinctsWide;
        long rx0 = ((X0 >> PrecinctWidth) + (long)px) << PrecinctWidth, ry0 = ((Y0 >> PrecinctHeight) + (long)py) << PrecinctHeight;
        var bands = new JpxPrecinctBand[Bands.Length];
        for (int i = 0; i < Bands.Length; i++)
        {
            JpxBand band = Bands[i];
            int shift = Level == 0 ? 0 : 1;
            long bx0 = Math.Max(band.X0, rx0 >> shift), by0 = Math.Max(band.Y0, ry0 >> shift);
            long bx1 = Math.Min(band.X1, (rx0 + (1L << PrecinctWidth)) >> shift), by1 = Math.Min(band.Y1, (ry0 + (1L << PrecinctHeight)) >> shift);
            bands[i] = new JpxPrecinctBand(band, (int)bx0, (int)by0, (int)bx1, (int)by1);
        }

        return _precincts[k] = new JpxPrecinct(bands);
    }
}

/// <summary>A sub-band of a resolution (B.5): orientation 0 LL, 1 HL, 2 LH, 3 HH; its area in its own coordinates;
/// its magnitude bit-planes Mb (E-2) and step; its code-blocks' size exponents (B-17).</summary>
internal sealed class JpxBand
{
    public required int Orientation { get; init; }

    public required int X0 { get; init; }

    public required int Y0 { get; init; }

    public required int X1 { get; init; }

    public required int Y1 { get; init; }

    public required int Magnitude { get; init; }

    public required int Exponent { get; init; }

    public required int Mantissa { get; init; }

    public required int BlockWidth { get; init; }

    public required int BlockHeight { get; init; }

    public bool IsEmpty => X0 >= X1 || Y0 >= Y1;
}

/// <summary>A precinct (B.6): its code-blocks in each band of its resolution, and the next layer its packets bring.</summary>
internal sealed class JpxPrecinct(JpxPrecinctBand[] bands)
{
    public JpxPrecinctBand[] Bands { get; } = bands;

    public int NextLayer { get; set; }
}

/// <summary>A precinct's part of a band: its code-blocks in raster order (B.7) and their tag trees (B.10.2).</summary>
internal sealed class JpxPrecinctBand
{
    public JpxPrecinctBand(JpxBand band, int x0, int y0, int x1, int y1)
    {
        Band = band;
        int w = band.BlockWidth, h = band.BlockHeight;
        int first = x0 >> w, top = y0 >> h;
        BlocksWide = x1 > x0 && y1 > y0 ? ((x1 + (1 << w) - 1) >> w) - first : 0;
        BlocksHigh = x1 > x0 && y1 > y0 ? ((y1 + (1 << h) - 1) >> h) - top : 0;
        Blocks = new JpxCodeBlock[BlocksWide * BlocksHigh];
        for (int j = 0; j < BlocksHigh; j++)
        {
            for (int i = 0; i < BlocksWide; i++)
            {
                Blocks[(j * BlocksWide) + i] = new JpxCodeBlock
                {
                    X0 = Math.Max(x0, (first + i) << w),
                    Y0 = Math.Max(y0, (top + j) << h),
                    X1 = Math.Min(x1, (first + i + 1) << w),
                    Y1 = Math.Min(y1, (top + j + 1) << h),
                };
            }
        }

        Inclusion = new JpxTagTree(BlocksWide, BlocksHigh);
        ZeroPlanes = new JpxTagTree(BlocksWide, BlocksHigh);
    }

    public JpxBand Band { get; }

    public int BlocksWide { get; }

    public int BlocksHigh { get; }

    public JpxCodeBlock[] Blocks { get; }

    public JpxTagTree Inclusion { get; }

    public JpxTagTree ZeroPlanes { get; }
}

/// <summary>A code-block (B.7): its area in its band's coordinates, and what the packets so far brought of it
/// (B.10): whether included yet, Lblock, its zero bit-planes, its coding passes in codeword segments, its data.</summary>
internal sealed class JpxCodeBlock
{
    public required int X0 { get; init; }

    public required int Y0 { get; init; }

    public required int X1 { get; init; }

    public required int Y1 { get; init; }

    public bool Included { get; set; }

    public int LengthBits { get; set; } = 3;

    public int ZeroPlanes { get; set; }

    public int Passes { get; set; }

    /// <summary>The codeword segments (passes each may hold and holds, bytes), in order.</summary>
    public List<JpxSegment> Segments { get; } = [];

    /// <summary>Where its data is in the tile's data, in order.</summary>
    public List<(int Start, int Length)> Chunks { get; } = [];
}

/// <summary>A codeword segment (B.10.7.1): terminated, so decoded from its own start.</summary>
internal sealed class JpxSegment(int maxPasses)
{
    public int MaxPasses { get; } = maxPasses;

    public int Passes { get; set; }

    public int Length { get; set; }
}
