namespace PdfOmnibus.Barcodes;

/// <summary>
/// Reed-Solomon error correction codewords over GF(256), the field QR codes and DataMatrix codes compute in: the
/// remainder of the data, as a polynomial times x^n, divided by the generator polynomial with n roots.
/// </summary>
internal sealed class ReedSolomon
{
    /// <summary>QR codes: x⁸ + x⁴ + x³ + x² + 1 (ISO/IEC 18004, 7.5.2), roots α⁰ to αⁿ⁻¹.</summary>
    public static readonly ReedSolomon Qr = new(0x11D, firstRoot: 0);

    /// <summary>DataMatrix: x⁸ + x⁵ + x³ + x² + 1 (ISO/IEC 16022, 5.7.1), roots α¹ to αⁿ.</summary>
    public static readonly ReedSolomon DataMatrix = new(0x12D, firstRoot: 1);

    private readonly byte[] _exp = new byte[510];
    private readonly int[] _log = new int[256];
    private readonly int _firstRoot;
    private readonly Dictionary<int, byte[]> _generators = [];

    private ReedSolomon(int primitive, int firstRoot)
    {
        _firstRoot = firstRoot;
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            _exp[i] = _exp[i + 255] = (byte)x;
            _log[x] = i;
            x <<= 1;
            if (x >= 256)
            {
                x ^= primitive;
            }
        }
    }

    private byte Multiply(byte a, byte b) => a == 0 || b == 0 ? (byte)0 : _exp[_log[a] + _log[b]];

    // g(x) = (x - α^first)(x - α^(first+1))...: its coefficients from x^n down, the leading 1 included.
    private byte[] Generator(int degree)
    {
        lock (_generators)
        {
            if (_generators.TryGetValue(degree, out byte[]? known))
            {
                return known;
            }

            var g = new byte[degree + 1];
            g[0] = 1;
            for (int i = 0; i < degree; i++)
            {
                byte root = _exp[(_firstRoot + i) % 255];
                for (int j = i + 1; j > 0; j--)
                {
                    g[j] ^= Multiply(g[j - 1], root); // times (x + root); minus is plus in GF(2^8)
                }
            }

            return _generators[degree] = g;
        }
    }

    /// <summary>The <paramref name="count"/> error correction codewords of <paramref name="data"/>.</summary>
    public byte[] Codewords(ReadOnlySpan<byte> data, int count)
    {
        byte[] g = Generator(count);
        var remainder = new byte[count];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ remainder[0]);
            Array.Copy(remainder, 1, remainder, 0, count - 1);
            remainder[count - 1] = 0;
            for (int i = 0; i < count; i++)
            {
                remainder[i] ^= Multiply(g[i + 1], factor);
            }
        }

        return remainder;
    }
}
