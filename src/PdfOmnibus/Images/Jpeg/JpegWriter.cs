using System.Buffers.Binary;

namespace PdfOmnibus.Images.Jpeg;

/// <summary>
/// Writes a JPEG file from an image's quantized DCT coefficients (ITU-T T.81), so blocks nobody changed come out as they
/// went in: one sequential scan of all the components (baseline, SOF0, or extended sequential, SOF1, when a quantization
/// step needs 16 bits), the image's own quantization tables and sampling, Huffman tables made for its data (Annex K.2),
/// no restart markers.
/// </summary>
/// <remarks>
/// Of the markers before the frame only JFIF's APP0 and Adobe's APP14 are written, where the image had them: they say
/// how the samples are coded. Both are written anew: JFIF's version, units and densities with no thumbnail (a JFIF 1.02
/// segment may hold one), Adobe's twelve bytes and nothing after them. Every other application segment (EXIF with its
/// thumbnail, XMP, ICC profiles, Photoshop's resources) and every comment is left out: they can hold a copy or a
/// description of the picture.
/// </remarks>
internal static class JpegWriter
{
    /// <summary>The image as a JPEG file.</summary>
    public static byte[] Write(JpegImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        IReadOnlyList<JpegComponent> components = image.Components;
        var output = new List<byte>(1024) { 0xFF, 0xD8 };
        if (image.Jfif is { } jfif)
        {
            // "JFIF\0", version, units, X and Y density (JFIF 1.02, figure 7), and a 0 × 0 thumbnail.
            byte[] header = jfif.Length >= 12 ? jfif[5..12] : [1, 1, 0, 0, 1, 0, 1];
            Segment(output, 0xE0, [.. "JFIF\0"u8, .. header, 0, 0]);
        }

        if (image.Adobe is { Length: >= 12 } adobe)
        {
            Segment(output, 0xEE, adobe[..12]); // "Adobe", version, flags0, flags1, transform (TN 5116, 18)
        }

        // Quantization tables, those the components use, in zigzag order (B.2.4.1).
        bool wide = false;
        foreach (int id in components.Select(c => c.QuantizationTable).Distinct().Order())
        {
            ushort[] table = image.QuantizationTables[id] ?? throw new InvalidOperationException($"Quantization table {id} is missing.");
            bool sixteen = table.Any(step => step > 255);
            wide |= sixteen;
            var content = new List<byte> { (byte)((sixteen ? 0x10 : 0) | id) };
            foreach (byte natural in JpegDct.ZigZag)
            {
                if (sixteen)
                {
                    content.Add((byte)(table[natural] >> 8));
                }

                content.Add((byte)table[natural]);
            }

            Segment(output, 0xDB, [.. content]);
        }

        // The frame (B.2.2): baseline unless a 16-bit step needs extended sequential.
        var frame = new List<byte> { 8, (byte)(image.Height >> 8), (byte)image.Height, (byte)(image.Width >> 8), (byte)image.Width, (byte)components.Count };
        foreach (JpegComponent component in components)
        {
            frame.AddRange([(byte)component.Id, (byte)((component.H << 4) | component.V), (byte)component.QuantizationTable]);
        }

        Segment(output, wide ? 0xC1 : 0xC0, [.. frame]);

        // Huffman tables (Annex K.2): the first component's, the others' together, counted from the data itself.
        int tables = Math.Min(components.Count, 2);
        var dcCounts = new long[tables][];
        var acCounts = new long[tables][];
        for (int t = 0; t < tables; t++)
        {
            dcCounts[t] = new long[257];
            acCounts[t] = new long[257];
        }

        Encode(image, null, null, null, dcCounts, acCounts);
        var dc = new (byte[] Counts, byte[] Symbols)[tables];
        var ac = new (byte[] Counts, byte[] Symbols)[tables];
        var dht = new List<byte>();
        for (int t = 0; t < tables; t++)
        {
            dc[t] = Optimal(dcCounts[t]);
            ac[t] = Optimal(acCounts[t]);
            dht.Add((byte)t);
            dht.AddRange(dc[t].Counts);
            dht.AddRange(dc[t].Symbols);
            dht.Add((byte)(0x10 | t));
            dht.AddRange(ac[t].Counts);
            dht.AddRange(ac[t].Symbols);
        }

        Segment(output, 0xC4, [.. dht]);

        // One scan of every component, coefficients 0 to 63 at full precision (B.2.3).
        var scan = new List<byte> { (byte)components.Count };
        for (int i = 0; i < components.Count; i++)
        {
            int t = Math.Min(i, 1);
            scan.AddRange([(byte)components[i].Id, (byte)((t << 4) | t)]);
        }

        scan.AddRange([0, 63, 0]);
        Segment(output, 0xDA, [.. scan]);
        var writer = new BitWriter(output);
        Encode(image, writer, [.. dc.Select(Codes)], [.. ac.Select(Codes)], null, null);
        writer.Flush();
        output.AddRange([0xFF, 0xD9]);
        return [.. output];
    }

    // Goes through the blocks in scan order (A.2): counting the symbols each table codes, or writing them.
    private static void Encode(JpegImage image, BitWriter? writer, (int[] Codes, int[] Sizes)[]? dc, (int[] Codes, int[] Sizes)[]? ac,
        long[][]? dcCounts, long[][]? acCounts)
    {
        IReadOnlyList<JpegComponent> components = image.Components;
        var predictors = new int[components.Count];

        void Block(int index, JpegComponent component, int row, int column)
        {
            int t = Math.Min(index, 1);
            Span<short> block = component.Block(row, column);

            // DC (F.1.2.1): the difference from the component's last DC, as a size category and that many bits. 8-bit
            // samples make DCs of -1024 to 1016 with a step of 1, differences of at most 11 bits (table F.1); ACs fit in
            // 10 bits (table F.2). Only damaged data goes past.
            int value = Math.Clamp((int)block[0], -1024, 1023);
            int difference = value - predictors[index];
            predictors[index] = value;
            Emit(Category(difference), difference, dc?[t], dcCounts?[t]);

            // AC (F.1.2.2): runs of zeros, ZRL (0xF0) for sixteen of them, EOB (0x00) for the rest of the block.
            int run = 0;
            for (int k = 1; k < 64; k++)
            {
                int coefficient = Math.Clamp((int)block[JpegDct.ZigZag[k]], -1023, 1023);
                if (coefficient == 0)
                {
                    run++;
                    continue;
                }

                for (; run > 15; run -= 16)
                {
                    Emit(0xF0, 0, ac?[t], acCounts?[t], bits: 0);
                }

                int size = Category(coefficient);
                Emit((run << 4) | size, coefficient, ac?[t], acCounts?[t], bits: size);
                run = 0;
            }

            if (run > 0)
            {
                Emit(0x00, 0, ac?[t], acCounts?[t], bits: 0);
            }
        }

        void Emit(int symbol, int value, (int[] Codes, int[] Sizes)? table, long[]? counts, int bits = -1)
        {
            int size = bits < 0 ? symbol : bits;
            if (counts is not null)
            {
                counts[symbol]++;
                return;
            }

            (int[] codes, int[] sizes) = table!.Value;
            writer!.Write(codes[symbol], sizes[symbol]);
            if (size > 0)
            {
                writer.Write((value < 0 ? value - 1 : value) & ((1 << size) - 1), size); // F.1.2.1: negatives as their one's complement
            }
        }

        if (components.Count == 1)
        {
            JpegComponent only = components[0];
            for (int row = 0; row < (only.Height + 7) / 8; row++)
            {
                for (int column = 0; column < (only.Width + 7) / 8; column++)
                {
                    Block(0, only, row, column);
                }
            }

            return;
        }

        for (int mcuRow = 0; mcuRow < image.McusDown; mcuRow++)
        {
            for (int mcuColumn = 0; mcuColumn < image.McusAcross; mcuColumn++)
            {
                for (int i = 0; i < components.Count; i++)
                {
                    JpegComponent component = components[i];
                    for (int v = 0; v < component.V; v++)
                    {
                        for (int h = 0; h < component.H; h++)
                        {
                            Block(i, component, (mcuRow * component.V) + v, (mcuColumn * component.H) + h);
                        }
                    }
                }
            }
        }
    }

    // The number of bits a value needs (SSSS, tables F.1 and F.2).
    private static int Category(int value) => value == 0 ? 0 : 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)Math.Abs(value));

    // A Huffman table made for symbol counts (K.2, figures K.1 to K.4, as libjpeg's jpeg_gen_optimal_table): code
    // lengths from joining the two rarest entries, a reserved symbol 256 so no code is all ones, lengths over 16 bits
    // moved shorter, the reserved code taken back.
    private static (byte[] Counts, byte[] Symbols) Optimal(long[] counts)
    {
        var frequency = (long[])counts.Clone();
        frequency[256] = 1;
        var codeSize = new int[257];
        var others = new int[257];
        Array.Fill(others, -1);
        while (true)
        {
            int c1 = -1, c2 = -1;
            long v1 = long.MaxValue, v2 = long.MaxValue;
            for (int i = 0; i <= 256; i++)
            {
                if (frequency[i] != 0 && frequency[i] <= v1)
                {
                    (v1, c1) = (frequency[i], i);
                }
            }

            for (int i = 0; i <= 256; i++)
            {
                if (frequency[i] != 0 && frequency[i] <= v2 && i != c1)
                {
                    (v2, c2) = (frequency[i], i);
                }
            }

            if (c2 < 0)
            {
                break;
            }

            frequency[c1] += frequency[c2];
            frequency[c2] = 0;
            codeSize[c1]++;
            while (others[c1] >= 0)
            {
                c1 = others[c1];
                codeSize[c1]++;
            }

            others[c1] = c2;
            codeSize[c2]++;
            while (others[c2] >= 0)
            {
                c2 = others[c2];
                codeSize[c2]++;
            }
        }

        var bits = new int[33];
        for (int i = 0; i <= 256; i++)
        {
            if (codeSize[i] > 0)
            {
                bits[codeSize[i]]++;
            }
        }

        for (int i = 32; i > 16; i--)
        {
            while (bits[i] > 0)
            {
                int j = i - 2;
                while (bits[j] == 0)
                {
                    j--;
                }

                bits[i] -= 2;
                bits[i - 1]++;
                bits[j + 1] += 2;
                bits[j]--;
            }
        }

        int longest = 16;
        while (bits[longest] == 0)
        {
            longest--;
        }

        bits[longest]--; // the reserved code

        var symbols = new List<byte>();
        for (int length = 1; length <= 32; length++)
        {
            for (int symbol = 0; symbol <= 255; symbol++)
            {
                if (codeSize[symbol] == length)
                {
                    symbols.Add((byte)symbol);
                }
            }
        }

        return ([.. bits.Skip(1).Take(16).Select(b => (byte)b)], [.. symbols]);
    }

    // Each symbol's code and its length, generated from the counts as the decoder does (C.2).
    private static (int[] Codes, int[] Sizes) Codes((byte[] Counts, byte[] Symbols) table)
    {
        var codes = new int[256];
        var sizes = new int[256];
        int code = 0, index = 0;
        for (int length = 1; length <= 16; length++)
        {
            for (int i = 0; i < table.Counts[length - 1]; i++, index++, code++)
            {
                codes[table.Symbols[index]] = code;
                sizes[table.Symbols[index]] = length;
            }

            code <<= 1;
        }

        return (codes, sizes);
    }

    private static void Segment(List<byte> output, int marker, byte[] content)
    {
        output.AddRange([0xFF, (byte)marker, (byte)((content.Length + 2) >> 8), (byte)(content.Length + 2)]);
        output.AddRange(content);
    }

    // Entropy-coded bytes (F.1.2.3): a 0x00 after each 0xFF, the last byte filled with ones.
    private sealed class BitWriter(List<byte> output)
    {
        private uint _bits;
        private int _count;

        public void Write(int value, int size)
        {
            for (int i = size - 1; i >= 0; i--)
            {
                _bits = (_bits << 1) | (uint)((value >> i) & 1);
                if (++_count == 8)
                {
                    Byte();
                }
            }
        }

        public void Flush()
        {
            if (_count > 0)
            {
                Write((1 << (8 - _count)) - 1, 8 - _count);
            }
        }

        private void Byte()
        {
            output.Add((byte)_bits);
            if ((byte)_bits == 0xFF)
            {
                output.Add(0);
            }

            _bits = 0;
            _count = 0;
        }
    }
}
