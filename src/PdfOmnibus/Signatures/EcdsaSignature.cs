using System.Formats.Asn1;
using System.Security.Cryptography;

namespace PdfOmnibus.Signatures;

/// <summary>ECDSA signatures between IEEE P1363 (r and s, each as long as the curve's order) and DER (RFC 3279, 2.2.3).</summary>
internal static class EcdsaSignature
{
    public static byte[] ToDer(byte[] p1363)
    {
        int half = p1363.Length / 2;
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteIntegerUnsigned(Trimmed(p1363.AsSpan(0, half)));
            writer.WriteIntegerUnsigned(Trimmed(p1363.AsSpan(half)));
        }

        return writer.Encode();
    }

    /// <exception cref="CryptographicException">The signature isn't a DER sequence of two integers that fit the key.</exception>
    public static byte[] ToP1363(byte[] der, int keySize)
    {
        int field = (keySize + 7) / 8;
        byte[] result = new byte[2 * field];
        try
        {
            AsnReader sequence = new AsnReader(der, AsnEncodingRules.DER).ReadSequence();
            Place(sequence.ReadIntegerBytes().Span, result.AsSpan(0, field));
            Place(sequence.ReadIntegerBytes().Span, result.AsSpan(field));
            sequence.ThrowIfNotEmpty();
        }
        catch (AsnContentException e)
        {
            throw new CryptographicException("The ECDSA signature isn't a DER sequence of two integers.", e);
        }

        return result;
    }

    private static void Place(ReadOnlySpan<byte> integer, Span<byte> field)
    {
        integer = Trimmed(integer);
        if (integer.Length > field.Length)
        {
            throw new CryptographicException("The ECDSA signature's numbers are longer than the key's.");
        }

        integer.CopyTo(field.Slice(field.Length - integer.Length));
    }

    // Without the leading zeros: P1363 pads to the field's length, DER keeps a zero only to stay positive.
    private static ReadOnlySpan<byte> Trimmed(ReadOnlySpan<byte> integer)
    {
        int start = 0;
        while (start < integer.Length - 1 && integer[start] == 0)
        {
            start++;
        }

        return integer.Slice(start);
    }
}
