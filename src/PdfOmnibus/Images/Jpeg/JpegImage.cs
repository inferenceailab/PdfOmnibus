using System.Buffers.Binary;

namespace PdfOmnibus.Images.Jpeg;

/// <summary>One component of a JPEG image: its sampling factors, quantization table, and quantized DCT coefficients.</summary>
internal sealed class JpegComponent
{
    /// <summary>The component's identifier in the frame header (Ci), which scans name it by.</summary>
    public required int Id { get; init; }

    /// <summary>Horizontal sampling factor (Hi), 1 to 4.</summary>
    public required int H { get; init; }

    /// <summary>Vertical sampling factor (Vi), 1 to 4.</summary>
    public required int V { get; init; }

    /// <summary>Which quantization table (Tqi, 0 to 3) the component's coefficients were divided by.</summary>
    public required int QuantizationTable { get; init; }

    /// <summary>Its samples across and down (A.1.1): the image's, scaled by its sampling factors against the largest.</summary>
    public int Width { get; internal set; }

    /// <summary>Its samples down.</summary>
    public int Height { get; internal set; }

    /// <summary>Blocks across, enough for whole MCUs.</summary>
    public int BlocksAcross { get; internal set; }

    /// <summary>Blocks down, enough for whole MCUs.</summary>
    public int BlocksDown { get; internal set; }

    /// <summary>64 quantized coefficients for each block, blocks row by row, each block's coefficients row-major (not zigzag).</summary>
    public short[] Coefficients { get; internal set; } = [];

    /// <summary>One block's coefficients.</summary>
    public Span<short> Block(int row, int column) => Coefficients.AsSpan(((row * BlocksAcross) + column) * 64, 64);
}

/// <summary>
/// A JPEG image read to its quantized DCT coefficients (ITU-T T.81): sequential and progressive Huffman-coded data
/// of 8-bit samples, which is what PDF's DCTDecode filter takes (ISO 32000-1, 7.4.8). The coefficients can be turned
/// into samples (<see cref="ToSamples"/>) or changed and written again (JpegWriter) without decoding the blocks left
/// alone.
/// </summary>
/// <remarks>
/// <para>A file is segments, each a marker (0xFF and a code) and most a length; the entropy-coded data of a scan follows
/// its SOS header up to the next marker but RSTn:</para>
/// <code>
/// SOI                      start of image
/// APP0 "JFIF", APP14 "Adobe" ...   what the samples are; APP14's transform says YCbCr or YCCK (or none)
/// DQT                      quantization tables, 64 steps each in zigzag order (B.2.4.1)
/// SOF0, SOF1 / SOF2        frame: precision, height, width, and per component its sampling factors and table
/// DHT                      Huffman tables (B.2.4.2)
/// DRI                      restart interval: an RSTn marker every so many MCUs (B.2.4.4)
/// SOS + data               a scan: which components, which coefficients (Ss..Se) and bits (Ah, Al) it codes
/// EOI                      end of image
/// </code>
/// <para>Refused by name, with <see cref="NotSupportedException"/>: arithmetic coding, 12-bit samples, lossless and
/// hierarchical processes, and a height given by DNL.</para>
/// </remarks>
internal sealed class JpegImage
{
    // 2^28 samples, a 16,384 × 16,384 image of one component: past that, a size is far more likely damage than a picture.
    private const long MaxSamples = 1L << 28;

    private const int Sof0 = 0xC0, Sof1 = 0xC1, Sof2 = 0xC2, Dht = 0xC4, Soi = 0xD8, Eoi = 0xD9, Sos = 0xDA, Dqt = 0xDB, Dnl = 0xDC, Dri = 0xDD;

    private JpegImage()
    {
    }

    /// <summary>Samples across.</summary>
    public int Width { get; private set; }

    /// <summary>Samples down.</summary>
    public int Height { get; private set; }

    /// <summary>Whether the frame is progressive (SOF2): the coefficients came in several scans.</summary>
    public bool Progressive { get; private set; }

    /// <summary>The components, in frame order.</summary>
    public IReadOnlyList<JpegComponent> Components { get; private set; } = [];

    /// <summary>The quantization tables by their number (0 to 3), steps in row-major order; null where none was given.</summary>
    public ushort[]?[] QuantizationTables { get; } = new ushort[]?[4];

    /// <summary>The JFIF APP0 segment's content (after its length), or null.</summary>
    public byte[]? Jfif { get; private set; }

    /// <summary>The Adobe APP14 segment's content (after its length), or null.</summary>
    public byte[]? Adobe { get; private set; }

    /// <summary>
    /// The transform Adobe's APP14 marker gives: 0 none (RGB or CMYK), 1 YCbCr, 2 YCCK; null without the marker.
    /// </summary>
    public int? AdobeTransform => Adobe is { Length: >= 12 } adobe ? adobe[11] : null;

    /// <summary>The largest horizontal sampling factor.</summary>
    public int MaxH { get; private set; }

    /// <summary>The largest vertical sampling factor.</summary>
    public int MaxV { get; private set; }

    /// <summary>MCUs across: an MCU is MaxH × MaxV blocks' worth of samples.</summary>
    public int McusAcross { get; private set; }

    /// <summary>MCUs down.</summary>
    public int McusDown { get; private set; }

    /// <summary>Reads a JPEG file to its coefficients.</summary>
    /// <exception cref="FormatException">The data isn't a JPEG file, or is damaged.</exception>
    /// <exception cref="NotSupportedException">A coding process PdfOmnibus doesn't decode.</exception>
    public static JpegImage Read(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        try
        {
            return Parse(data);
        }
        catch (Exception error) when (error is IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            throw new FormatException("The JPEG data is truncated or damaged.", error);
        }
    }

    private static JpegImage Parse(byte[] data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != Soi)
        {
            throw new FormatException("Not a JPEG file: it must start with the SOI marker FF D8.");
        }

        var image = new JpegImage();
        var dc = new JpegHuffmanTable?[4];
        var ac = new JpegHuffmanTable?[4];
        int restartInterval = 0, position = 2;
        bool framed = false, scanned = false;
        while (true)
        {
            // Any number of 0xFF fill bytes may come before a marker code (B.1.1.2).
            if (position >= data.Length || data[position] != 0xFF)
            {
                if (scanned)
                {
                    return image; // no EOI after the last scan: the data ends there
                }

                throw new FormatException($"Expected a JPEG marker at byte {position}.");
            }

            while (position < data.Length && data[position] == 0xFF)
            {
                position++;
            }

            if (position >= data.Length)
            {
                return scanned ? image : throw new FormatException("The JPEG data ends before its image.");
            }

            int marker = data[position++];
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                continue; // TEM, a stray RSTn: no length, no content
            }

            if (marker == Eoi)
            {
                return scanned ? image : throw new FormatException("The JPEG data ends (EOI) before any scan.");
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position));
            if (length < 2 || position + length > data.Length)
            {
                throw new FormatException($"A JPEG segment (marker FF {marker:X2}) runs past the end of the data.");
            }

            ReadOnlySpan<byte> segment = data.AsSpan(position + 2, length - 2);
            int next = position + length;
            switch (marker)
            {
                case Sof0 or Sof1 or Sof2:
                    if (framed)
                    {
                        throw new FormatException("A JPEG file has two frame headers.");
                    }

                    image.ReadFrame(segment, progressive: marker == Sof2);
                    framed = true;
                    break;
                case 0xC3 or (>= 0xC5 and <= 0xC7) or (>= 0xC9 and <= 0xCB) or (>= 0xCD and <= 0xCF):
                    throw new NotSupportedException($"{Process(marker)} JPEG isn't supported; PdfOmnibus decodes sequential and progressive Huffman-coded JPEG.");
                case Dht:
                    ReadHuffmanTables(segment, dc, ac);
                    break;
                case Dqt:
                    image.ReadQuantizationTables(segment);
                    break;
                case Dri:
                    restartInterval = BinaryPrimitives.ReadUInt16BigEndian(segment);
                    break;
                case Dnl:
                    throw new NotSupportedException("A JPEG image whose height comes after its first scan (DNL) isn't supported.");
                case 0xE0 when segment.StartsWith("JFIF\0"u8):
                    image.Jfif ??= segment.ToArray();
                    break;
                case 0xEE when segment.StartsWith("Adobe"u8):
                    image.Adobe ??= segment.ToArray();
                    break;
                case Sos:
                    if (!framed)
                    {
                        throw new FormatException("A JPEG scan comes before the frame header (SOF).");
                    }

                    next = image.ReadScan(data, segment, next, dc, ac, restartInterval);
                    scanned = true;
                    break;
            }

            position = next;
        }
    }

    /// <summary>
    /// The image's samples as DCTDecode gives them (ISO 32000-1, 7.4.8): each row's pixels left to right, each pixel's
    /// components in frame order, 8 bits each. YCbCr becomes RGB and YCCK becomes CMYK when the color is transformed
    /// (<see cref="Transformed"/>).
    /// </summary>
    /// <remarks>
    /// Subsampled components are upsampled as libjpeg does by default ("fancy" upsampling, a triangle filter for 2:1
    /// horizontally and 2:1 both ways; repeated samples otherwise), and YCbCr converted with its fixed-point tables, so
    /// the samples come within a level or two of libjpeg's, whose inverse DCT is an integer approximation.
    /// </remarks>
    public byte[] ToSamples(int? colorTransform = null)
    {
        int count = Components.Count;
        var planes = new byte[count][];
        for (int c = 0; c < count; c++)
        {
            JpegComponent component = Components[c];
            ushort[] quantization = QuantizationTables[component.QuantizationTable] ?? throw new FormatException("A JPEG component has no quantization table.");
            int stride = component.BlocksAcross * 8;
            var samples = new byte[stride * component.BlocksDown * 8];
            for (int row = 0; row < component.BlocksDown; row++)
            {
                for (int column = 0; column < component.BlocksAcross; column++)
                {
                    JpegDct.Inverse(component.Block(row, column), quantization, samples, (row * 8 * stride) + (column * 8), stride);
                }
            }

            planes[c] = Upsample(samples, stride, component.Width, component.Height, MaxH / component.H, MaxV / component.V);
        }

        bool transform = Transformed(colorTransform);
        var output = new byte[Width * Height * count];
        for (int i = 0, at = 0; i < Width * Height; i++, at += count)
        {
            for (int c = 0; c < count; c++)
            {
                output[at + c] = planes[c][i];
            }

            if (transform && count >= 3)
            {
                YccToRgb(output.AsSpan(at, 3), invert: count == 4);
            }
        }

        return output;
    }

    /// <summary>
    /// The image in one component, gray. Of YCbCr that is Y, its coefficients as they are; otherwise
    /// <paramref name="gray"/> makes a gray sample of each pixel's (<see cref="ToSamples"/>), and they are coded with the
    /// first component's quantization table.
    /// </summary>
    public JpegImage ToGray(Func<byte[], byte[]> gray)
    {
        if (Components.Count == 1)
        {
            return this;
        }

        JpegComponent first = Components[0];
        ushort[] quantization = QuantizationTables[first.QuantizationTable] ?? throw new FormatException("A JPEG component has no quantization table.");
        var component = new JpegComponent { Id = 1, H = 1, V = 1, QuantizationTable = 0, Width = Width, Height = Height, BlocksAcross = (Width + 7) / 8, BlocksDown = (Height + 7) / 8 };
        component.Coefficients = new short[component.BlocksAcross * component.BlocksDown * 64];
        bool brightness = Components.Count == 3 && Transformed() && first.H == MaxH && first.V == MaxV;

        // Samples in whole blocks, the image's last column and row repeated to fill them.
        int stride = component.BlocksAcross * 8;
        byte[] samples = [];
        if (!brightness)
        {
            byte[] image = gray(ToSamples());
            samples = new byte[stride * component.BlocksDown * 8];
            for (int y = 0; y < component.BlocksDown * 8; y++)
            {
                Span<byte> row = samples.AsSpan(y * stride, stride);
                image.AsSpan(Math.Min(y, Height - 1) * Width, Width).CopyTo(row);
                row[Width..].Fill(row[Width - 1]);
            }
        }

        for (int row = 0; row < component.BlocksDown; row++)
        {
            for (int column = 0; column < component.BlocksAcross; column++)
            {
                if (brightness)
                {
                    first.Block(row, column).CopyTo(component.Block(row, column));
                }
                else
                {
                    JpegDct.Forward(samples, (row * 8 * stride) + (column * 8), stride, quantization, component.Block(row, column));
                }
            }
        }

        var result = new JpegImage { Width = Width, Height = Height, Jfif = Jfif, MaxH = 1, MaxV = 1, McusAcross = component.BlocksAcross, McusDown = component.BlocksDown, Components = [component] };
        result.QuantizationTables[0] = quantization;
        return result;
    }

    /// <summary>
    /// Whether the samples are YCbCr (or YCCK) to turn into RGB (or CMYK): as Adobe's APP14 marker says; without it,
    /// as <paramref name="colorTransform"/> (DCTDecode's /ColorTransform) says, by default for three components. Then,
    /// as libjpeg guesses (jdapimin.c), a JFIF marker means YCbCr, and three components named R, G and B mean RGB.
    /// </summary>
    public bool Transformed(int? colorTransform = null)
    {
        if (AdobeTransform is { } adobe)
        {
            return adobe != 0;
        }

        if (Components.Count == 3)
        {
            bool rgb = Jfif is null && Components[0].Id == 'R' && Components[1].Id == 'G' && Components[2].Id == 'B';
            return colorTransform != 0 && !rgb;
        }

        return Components.Count == 4 && colorTransform == 1;
    }

    // A component's samples at the image's size: as they are, or upsampled (libjpeg's jdsample.c, h2v1 and h2v2 "fancy").
    private byte[] Upsample(byte[] samples, int stride, int width, int height, int across, int down)
    {
        var output = new byte[Width * Height];
        if (across == 2 && down <= 2 && width >= 2)
        {
            var row = new byte[width * 2];
            for (int y = 0; y < Height; y++)
            {
                int source = down == 2 ? y / 2 : y;
                if (down == 1)
                {
                    WideRow(samples.AsSpan(source * stride, width), row);
                }
                else
                {
                    // The nearer input row counts three times, the other once; at the edges the edge row is the other.
                    int other = Math.Clamp(y % 2 == 0 ? source - 1 : source + 1, 0, height - 1);
                    WideRows(samples.AsSpan(source * stride, width), samples.AsSpan(other * stride, width), row);
                }

                row.AsSpan(0, Width).CopyTo(output.AsSpan(y * Width));
            }

            return output;
        }

        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                output[(y * Width) + x] = samples[((y / down) * stride) + (x / across)];
            }
        }

        return output;
    }

    // h2v1: each output sample ¾ of its input sample and ¼ of the next one out (rounding alternately down and up).
    private static void WideRow(ReadOnlySpan<byte> input, Span<byte> output)
    {
        int last = input.Length - 1;
        output[0] = input[0];
        output[1] = (byte)(((input[0] * 3) + input[1] + 2) >> 2);
        for (int x = 1; x < last; x++)
        {
            int value = input[x] * 3;
            output[2 * x] = (byte)((value + input[x - 1] + 1) >> 2);
            output[(2 * x) + 1] = (byte)((value + input[x + 1] + 2) >> 2);
        }

        output[2 * last] = (byte)(((input[last] * 3) + input[last - 1] + 1) >> 2);
        output[(2 * last) + 1] = input[last];
    }

    // h2v2: as h2v1 on sums of ¾ the nearer row and ¼ the other, in sixteenths.
    private static void WideRows(ReadOnlySpan<byte> near, ReadOnlySpan<byte> far, Span<byte> output)
    {
        int last = near.Length - 1;
        Span<int> sum = near.Length <= 1024 ? stackalloc int[near.Length] : new int[near.Length];
        for (int x = 0; x <= last; x++)
        {
            sum[x] = (near[x] * 3) + far[x];
        }

        output[0] = (byte)(((sum[0] * 4) + 8) >> 4);
        output[1] = (byte)(((sum[0] * 3) + sum[1] + 7) >> 4);
        for (int x = 1; x < last; x++)
        {
            output[2 * x] = (byte)(((sum[x] * 3) + sum[x - 1] + 8) >> 4);
            output[(2 * x) + 1] = (byte)(((sum[x] * 3) + sum[x + 1] + 7) >> 4);
        }

        output[2 * last] = (byte)(((sum[last] * 3) + sum[last - 1] + 8) >> 4);
        output[(2 * last) + 1] = (byte)(((sum[last] * 4) + 7) >> 4);
    }

    // YCbCr to RGB as libjpeg's jdcolor.c computes it (JFIF, CCIR 601), in 16-bit fixed point; YCCK's CMY are 255 minus.
    private static void YccToRgb(Span<byte> pixel, bool invert)
    {
        const int Half = 1 << 15;
        int y = pixel[0], cb = pixel[1] - 128, cr = pixel[2] - 128;
        int r = y + ((91881 * cr) + Half >> 16);
        int g = y + (((-22554 * cb) + Half + (-46802 * cr)) >> 16);
        int b = y + ((116130 * cb) + Half >> 16);
        pixel[0] = (byte)(invert ? 255 - Math.Clamp(r, 0, 255) : Math.Clamp(r, 0, 255));
        pixel[1] = (byte)(invert ? 255 - Math.Clamp(g, 0, 255) : Math.Clamp(g, 0, 255));
        pixel[2] = (byte)(invert ? 255 - Math.Clamp(b, 0, 255) : Math.Clamp(b, 0, 255));
    }

    // SOF (B.2.2): precision, height, width, and per component its id, sampling factors and quantization table.
    private void ReadFrame(ReadOnlySpan<byte> segment, bool progressive)
    {
        if (segment[0] != 8)
        {
            throw new NotSupportedException($"{segment[0]}-bit JPEG samples aren't supported; PdfOmnibus decodes 8-bit JPEG.");
        }

        Progressive = progressive;
        Height = BinaryPrimitives.ReadUInt16BigEndian(segment[1..]);
        Width = BinaryPrimitives.ReadUInt16BigEndian(segment[3..]);
        int count = segment[5];
        if (Height == 0)
        {
            throw new NotSupportedException("A JPEG image whose height comes after its first scan (DNL) isn't supported.");
        }

        if (Width == 0 || count is 0 or > 4 || segment.Length < 6 + (3 * count))
        {
            throw new FormatException("A JPEG frame header gives no width or a wrong number of components.");
        }

        var components = new JpegComponent[count];
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> spec = segment.Slice(6 + (3 * i), 3);
            components[i] = new JpegComponent { Id = spec[0], H = spec[1] >> 4, V = spec[1] & 15, QuantizationTable = spec[2] };
            if (components[i].H is < 1 or > 4 || components[i].V is < 1 or > 4 || spec[2] > 3)
            {
                throw new FormatException("A JPEG component has a sampling factor outside 1 to 4, or no quantization table.");
            }
        }

        MaxH = components.Max(c => c.H);
        MaxV = components.Max(c => c.V);
        McusAcross = (Width + (8 * MaxH) - 1) / (8 * MaxH);
        McusDown = (Height + (8 * MaxV) - 1) / (8 * MaxV);
        if ((long)McusAcross * McusDown * components.Sum(c => c.H * c.V) * 64 > MaxSamples)
        {
            throw new NotSupportedException($"A {Width} × {Height} JPEG image is larger than PdfOmnibus decodes ({MaxSamples:N0} samples).");
        }
        foreach (JpegComponent component in components)
        {
            // A.1.1: x = ⌈X × H / Hmax⌉; blocks enough for whole MCUs, so interleaved scans fill them.
            component.Width = ((Width * component.H) + MaxH - 1) / MaxH;
            component.Height = ((Height * component.V) + MaxV - 1) / MaxV;
            component.BlocksAcross = McusAcross * component.H;
            component.BlocksDown = McusDown * component.V;
            component.Coefficients = new short[component.BlocksAcross * component.BlocksDown * 64];
        }

        Components = components;
    }

    // DQT (B.2.4.1): tables of 8-bit or 16-bit steps, in zigzag order.
    private void ReadQuantizationTables(ReadOnlySpan<byte> segment)
    {
        int at = 0;
        while (at < segment.Length)
        {
            int precision = segment[at] >> 4, id = segment[at] & 15;
            if (id > 3)
            {
                throw new FormatException("A JPEG quantization table has a number above 3.");
            }

            var table = new ushort[64];
            for (int k = 0; k < 64; k++)
            {
                table[JpegDct.ZigZag[k]] = precision == 0 ? segment[at + 1 + k] : BinaryPrimitives.ReadUInt16BigEndian(segment[(at + 1 + (2 * k))..]);
            }

            QuantizationTables[id] = table;
            at += 1 + (precision == 0 ? 64 : 128);
        }
    }

    // DHT (B.2.4.2): for each table its class (DC or AC), number, the count of codes of each length and the symbols.
    private static void ReadHuffmanTables(ReadOnlySpan<byte> segment, JpegHuffmanTable?[] dc, JpegHuffmanTable?[] ac)
    {
        int at = 0;
        while (at < segment.Length)
        {
            int kind = segment[at] >> 4, id = segment[at] & 15;
            if (kind > 1 || id > 3)
            {
                throw new FormatException("A JPEG Huffman table has a class above 1 or a number above 3.");
            }

            ReadOnlySpan<byte> counts = segment.Slice(at + 1, 16);
            int total = 0;
            foreach (byte count in counts)
            {
                total += count;
            }

            JpegHuffmanTable table = JpegHuffmanTable.Create(counts, segment.Slice(at + 17, total));
            (kind == 0 ? dc : ac)[id] = table;
            at += 17 + total;
        }
    }

    // SOS (B.2.3) and its entropy-coded data (F.2, G.1.2): returns where the next marker is.
    private int ReadScan(byte[] data, ReadOnlySpan<byte> header, int start, JpegHuffmanTable?[] dc, JpegHuffmanTable?[] ac, int restartInterval)
    {
        int count = header[0];
        if (count is 0 or > 4 || header.Length < 4 + (2 * count))
        {
            throw new FormatException("A JPEG scan header names no components, or more than four.");
        }

        var components = new JpegComponent[count];
        var dcTables = new JpegHuffmanTable?[count];
        var acTables = new JpegHuffmanTable?[count];
        for (int i = 0; i < count; i++)
        {
            int id = header[1 + (2 * i)];
            components[i] = Components.FirstOrDefault(c => c.Id == id)
                ?? throw new FormatException($"A JPEG scan names component {id}, which the frame doesn't have.");
            dcTables[i] = dc[header[2 + (2 * i)] >> 4];
            acTables[i] = ac[header[2 + (2 * i)] & 15];
        }

        int ss = header[1 + (2 * count)], se = header[2 + (2 * count)], ah = header[3 + (2 * count)] >> 4, al = header[3 + (2 * count)] & 15;
        if (!Progressive)
        {
            (ss, se, ah, al) = (0, 63, 0, 0);
        }
        else if (se > 63 || ss > se || (ss == 0 && se != 0) || (ss > 0 && count != 1) || al > 13)
        {
            throw new FormatException("A progressive JPEG scan codes coefficients a scan can't (G.1.1.1.1).");
        }

        foreach (JpegComponent component in components)
        {
            if (component.Coefficients.Length == 0 || QuantizationTables[component.QuantizationTable] is null)
            {
                throw new FormatException("A JPEG component has no quantization table before its scan.");
            }
        }

        var reader = new JpegBitReader(data, start);
        var predictors = new int[count];
        int eobRun = 0;

        void Block(int index, JpegComponent component, int row, int column)
        {
            Span<short> block = component.Block(row, column);
            if (ss == 0)
            {
                if (ah == 0)
                {
                    // DC, first or only time (F.2.2.1): a difference from the component's last DC.
                    JpegHuffmanTable table = dcTables[index] ?? throw new FormatException("A JPEG scan uses a DC Huffman table it wasn't given.");
                    int size = table.Decode(reader);
                    if (size > 11)
                    {
                        throw new FormatException("A JPEG DC difference is longer than 11 bits.");
                    }

                    predictors[index] += reader.Receive(size);
                    block[0] = (short)(predictors[index] << al);
                }
                else if (reader.ReadBit() == 1)
                {
                    block[0] |= (short)(1 << al); // DC refinement (G.1.2.1): one more bit
                }

                if (se == 0)
                {
                    return;
                }
            }

            JpegHuffmanTable acTable = acTables[index] ?? throw new FormatException("A JPEG scan uses an AC Huffman table it wasn't given.");
            if (!Progressive)
            {
                // AC, sequential (F.2.2.2): run of zeros and size, ZRL (15, 0), EOB (0, 0).
                for (int k = 1; k < 64;)
                {
                    int symbol = acTable.Decode(reader), run = symbol >> 4, size = symbol & 15;
                    if (size == 0)
                    {
                        if (run != 15)
                        {
                            break;
                        }

                        k += 16;
                        continue;
                    }

                    k += run;
                    if (k > 63)
                    {
                        throw new FormatException("A JPEG block has more than 64 coefficients.");
                    }

                    block[JpegDct.ZigZag[k++]] = (short)reader.Receive(size);
                }
            }
            else if (ah == 0)
            {
                FirstAc(block, acTable, reader, ss, se, al, ref eobRun);
            }
            else
            {
                RefineAc(block, acTable, reader, ss, se, al, ref eobRun);
            }
        }

        int mcus = count == 1
            ? ((components[0].Width + 7) / 8) * ((components[0].Height + 7) / 8)
            : McusAcross * McusDown;
        for (int mcu = 0; mcu < mcus; mcu++)
        {
            if (restartInterval > 0 && mcu > 0 && mcu % restartInterval == 0)
            {
                reader.Restart();
                Array.Clear(predictors);
                eobRun = 0;
            }

            if (count == 1)
            {
                // A scan of one component: its blocks in order, only those its samples reach (A.2.2).
                int across = (components[0].Width + 7) / 8;
                Block(0, components[0], mcu / across, mcu % across);
                continue;
            }

            // Interleaved (A.2.3): each component's H × V blocks of the MCU in turn.
            int mcuRow = mcu / McusAcross, mcuColumn = mcu % McusAcross;
            for (int i = 0; i < count; i++)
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

        return reader.End();
    }

    // The first scan of a band of AC coefficients (G.1.2.2): as sequential, but with runs of blocks at EOB (EOBn).
    private static void FirstAc(Span<short> block, JpegHuffmanTable table, JpegBitReader reader, int ss, int se, int al, ref int eobRun)
    {
        if (eobRun > 0)
        {
            eobRun--;
            return;
        }

        for (int k = ss; k <= se;)
        {
            int symbol = table.Decode(reader), run = symbol >> 4, size = symbol & 15;
            if (size == 0)
            {
                if (run < 15)
                {
                    eobRun = (1 << run) - 1 + reader.Read(run);
                    return;
                }

                k += 16;
                continue;
            }

            k += run;
            if (k > se)
            {
                throw new FormatException("A JPEG block has coefficients past its scan's band.");
            }

            block[JpegDct.ZigZag[k++]] = (short)(reader.Receive(size) * (1 << al));
        }
    }

    // A later scan of a band (G.1.2.3): a bit more of each nonzero coefficient, and new coefficients of ±1 << Al
    // placed among the zeros, skipping the nonzero ones, which take their bits on the way.
    private static void RefineAc(Span<short> block, JpegHuffmanTable table, JpegBitReader reader, int ss, int se, int al, ref int eobRun)
    {
        int plus = 1 << al, minus = -1 << al, k = ss;
        if (eobRun == 0)
        {
            for (; k <= se; k++)
            {
                int symbol = table.Decode(reader), run = symbol >> 4, size = symbol & 15, value = 0;
                if (size != 0)
                {
                    value = reader.ReadBit() == 1 ? plus : minus;
                }
                else if (run != 15)
                {
                    eobRun = (1 << run) + reader.Read(run);
                    break;
                }

                // Past nonzero coefficients, which take a bit each, and `run` zero ones; the new one goes on the next zero.
                for (; k <= se; k++)
                {
                    ref short coefficient = ref block[JpegDct.ZigZag[k]];
                    if (coefficient != 0)
                    {
                        Correct(ref coefficient, reader, plus, minus);
                    }
                    else if (--run < 0)
                    {
                        break;
                    }
                }

                if (value != 0)
                {
                    if (k > se)
                    {
                        throw new FormatException("A JPEG refinement places a coefficient past its scan's band.");
                    }

                    block[JpegDct.ZigZag[k]] = (short)value;
                }
            }
        }

        if (eobRun > 0)
        {
            // In an EOB run: only the nonzero coefficients' bits.
            for (; k <= se; k++)
            {
                ref short coefficient = ref block[JpegDct.ZigZag[k]];
                if (coefficient != 0)
                {
                    Correct(ref coefficient, reader, plus, minus);
                }
            }

            eobRun--;
        }
    }

    private static void Correct(ref short coefficient, JpegBitReader reader, int plus, int minus)
    {
        if (reader.ReadBit() == 1 && (coefficient & plus) == 0)
        {
            coefficient = (short)(coefficient + (coefficient >= 0 ? plus : minus));
        }
    }

    private static string Process(int marker) => marker switch
    {
        0xC3 or 0xC7 or 0xCB or 0xCF => "Lossless",
        0xC5 or 0xC6 or 0xCD or 0xCE => "Hierarchical",
        _ => "Arithmetic-coded",
    };
}
