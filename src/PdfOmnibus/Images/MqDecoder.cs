namespace PdfOmnibus.Images;

/// <summary>
/// The MQ arithmetic decoder of JBIG2 (ITU-T T.88, Annex E) and JPEG 2000 (ITU-T T.800, Annex C, the same coder):
/// INITDEC, DECODE with its MPS and LPS exchanges, RENORMD and BYTEIN with 0xFF stuffing, in the software conventions
/// of E.3 (the LPS sub-interval at the bottom, as the encoder of E.2 codes it). Each context is a byte: its state index
/// (Table E.1, T.800's Table C.2) shifted left once, and its MPS. Past its data's end it reads 0xFF bytes, as OpenJPEG
/// pads a code-block's.
/// </summary>
internal sealed class MqDecoder
{
    // T.88, Table E.1: Qe, NMPS, NLPS and SWITCH of each of the 47 states.
    private static readonly (ushort Qe, byte Nmps, byte Nlps, bool Switch)[] States =
    [
        (0x5601, 1, 1, true), (0x3401, 2, 6, false), (0x1801, 3, 9, false), (0x0AC1, 4, 12, false), (0x0521, 5, 29, false),
        (0x0221, 38, 33, false), (0x5601, 7, 6, true), (0x5401, 8, 14, false), (0x4801, 9, 14, false), (0x3801, 10, 14, false),
        (0x3001, 11, 17, false), (0x2401, 12, 18, false), (0x1C01, 13, 20, false), (0x1601, 29, 21, false), (0x5601, 15, 14, true),
        (0x5401, 16, 14, false), (0x5101, 17, 15, false), (0x4801, 18, 16, false), (0x3801, 19, 17, false), (0x3401, 20, 18, false),
        (0x3001, 21, 19, false), (0x2801, 22, 19, false), (0x2401, 23, 20, false), (0x2201, 24, 21, false), (0x1C01, 25, 22, false),
        (0x1801, 26, 23, false), (0x1601, 27, 24, false), (0x1401, 28, 25, false), (0x1201, 29, 26, false), (0x1101, 30, 27, false),
        (0x0AC1, 31, 28, false), (0x09C1, 32, 29, false), (0x08A1, 33, 30, false), (0x0521, 34, 31, false), (0x0441, 35, 32, false),
        (0x02A1, 36, 33, false), (0x0221, 37, 34, false), (0x0141, 38, 35, false), (0x0111, 39, 36, false), (0x0085, 40, 37, false),
        (0x0049, 41, 38, false), (0x0025, 42, 39, false), (0x0015, 43, 40, false), (0x0009, 44, 41, false), (0x0005, 45, 42, false),
        (0x0001, 45, 43, false), (0x5601, 46, 46, false),
    ];

    private readonly byte[] _data;
    private readonly int _end;
    private int _position;

    // C split in its high and low halves, A, and the bits left in the byte read last (CT).
    private uint _high, _low;
    private int _a, _count;

    /// <summary>INITDEC (E.3.5) on the data from <paramref name="start"/> to <paramref name="end"/>.</summary>
    public MqDecoder(byte[] data, int start, int end)
    {
        _data = data;
        _end = end;
        _position = start;
        _high = start < end ? data[start] : 0xFFu;
        _low = 0;
        ByteIn();
        _high = ((_high << 7) & 0xFFFF) | ((_low >> 9) & 0x7F);
        _low = (_low << 7) & 0xFFFF;
        _count -= 7;
        _a = 0x8000;
    }

    /// <summary>Where the decoder has read to.</summary>
    public int Position => _position;

    /// <summary>Fails once the decoder has read well past its data, which it then reads as 1 bits: data that ends
    /// before what it codes does, rather than a loop that never ends.</summary>
    /// <exception cref="FormatException">It has.</exception>
    public void CheckEnd()
    {
        if (_position > _end + 64)
        {
            throw new FormatException("The data ends before what it codes does.");
        }
    }

    /// <summary>DECODE (E.3.2): the next bit in context <paramref name="index"/> of <paramref name="contexts"/>.</summary>
    public int Decode(byte[] contexts, int index)
    {
        int state = contexts[index] >> 1, mps = contexts[index] & 1;
        var (qe, nmps, nlps, change) = States[state];
        int a = _a - qe, bit;
        if (_high < qe)
        {
            // The LPS sub-interval, or the MPS one when it's the smaller (LPS_EXCHANGE).
            if (a < qe)
            {
                bit = mps;
                state = nmps;
            }
            else
            {
                bit = 1 - mps;
                mps = change ? bit : mps;
                state = nlps;
            }

            a = qe;
        }
        else
        {
            _high -= (uint)qe;
            if ((a & 0x8000) != 0)
            {
                _a = a;
                return mps;
            }

            // MPS_EXCHANGE.
            if (a < qe)
            {
                bit = 1 - mps;
                mps = change ? bit : mps;
                state = nlps;
            }
            else
            {
                bit = mps;
                state = nmps;
            }
        }

        // RENORMD (E.3.3).
        do
        {
            if (_count == 0)
            {
                ByteIn();
            }

            a <<= 1;
            _high = ((_high << 1) & 0xFFFF) | ((_low >> 15) & 1);
            _low = (_low << 1) & 0xFFFF;
            _count--;
        }
        while ((a & 0x8000) == 0);

        _a = a;
        contexts[index] = (byte)((state << 1) | mps);
        return bit;
    }

    // BYTEIN (E.3.4): the next byte into C; after 0xFF, a byte over 0x8F is a marker, which reads as 1 bits from then on.
    private void ByteIn()
    {
        if (_position < _end && _data[_position] == 0xFF)
        {
            int next = _position + 1 < _end ? _data[_position + 1] : 0xFF;
            if (next > 0x8F)
            {
                _low += 0xFF00;
                _count = 8;
            }
            else
            {
                _position++;
                _low += (uint)next << 9;
                _count = 7;
            }
        }
        else
        {
            _position++;
            _low += _position < _end ? (uint)_data[_position] << 8 : 0xFF00u;
            _count = 8;
        }

        if (_low > 0xFFFF)
        {
            _high += _low >> 16;
            _low &= 0xFFFF;
        }
    }
}
