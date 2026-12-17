namespace PdfOmnibus.Security;

/// <summary>
/// The RC4 stream cipher, which PDF encryption used up to revision 4 (ISO 32000-1, 7.6.2). .NET has no RC4,
/// so it is here: a 256-byte permutation of the key, then a keystream XORed with the data. Encrypting and
/// decrypting are the same operation.
/// </summary>
/// <remarks>RC4 is broken as a cipher; PDF still needs it to read older files.</remarks>
internal static class Rc4
{
    public static byte[] Apply(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data)
    {
        Span<byte> s = stackalloc byte[256];
        for (int i = 0; i < 256; i++)
        {
            s[i] = (byte)i;
        }

        for (int i = 0, j = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
        }

        var output = new byte[data.Length];
        for (int k = 0, i = 0, j = 0; k < data.Length; k++)
        {
            i = (i + 1) & 0xFF;
            j = (j + s[i]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
            output[k] = (byte)(data[k] ^ s[(s[i] + s[j]) & 0xFF]);
        }

        return output;
    }
}
