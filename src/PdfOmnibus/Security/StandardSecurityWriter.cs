using System.Security.Cryptography;
using System.Text;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Security;

/// <summary>
/// Encrypting a file as it is written, with the standard security handler (ISO 32000-1, 7.6.3; ISO 32000-2, 7.6.4):
/// the encryption dictionary that lets readers check a password and find the file key, and the encryption of every
/// string and stream with that key. The algorithms are <see cref="StandardSecurityHandler"/>'s, run the other way.
/// </summary>
/// <remarks>
/// <para><b>Revision 6 (AES-256):</b> the file key is random. /U and /O hold a hash of each password with a random
/// salt, for checking it; /UE and /OE hold the file key, encrypted with a hash of the password and a second salt;
/// /Perms holds the permissions, encrypted with the file key, so they can't be changed unnoticed.</para>
/// <para><b>Revision 4 (AES-128):</b> /O is the padded user password encrypted with a key from the owner password; the
/// file key is an MD5 hash of the user password, /O, the permissions and the file's ID; /U proves it.</para>
/// <para>Strings and streams are encrypted into copies, so the document itself stays readable and can be saved again.</para>
/// </remarks>
internal sealed class StandardSecurityWriter
{
    private readonly byte[] _key;
    private readonly bool _aes256;

    private StandardSecurityWriter(byte[] key, bool aes256, PdfDictionary dictionary)
    {
        _key = key;
        _aes256 = aes256;
        Dictionary = dictionary;
    }

    /// <summary>The encryption dictionary, for the trailer's /Encrypt; written unencrypted.</summary>
    public PdfDictionary Dictionary { get; }

    /// <param name="encryption">The passwords, permissions and method.</param>
    /// <param name="firstId">The first half of the file's /ID: revision 4 derives the key from it.</param>
    public static StandardSecurityWriter Create(PdfEncryption encryption, ReadOnlySpan<byte> firstId)
    {
        ArgumentNullException.ThrowIfNull(encryption);
        ArgumentNullException.ThrowIfNull(encryption.UserPassword);
        ArgumentException.ThrowIfNullOrEmpty(encryption.OwnerPassword);

        // Table 22: bits 1-2 are 0, bits 7-8 and 13-32 are 1, the rest say what is allowed.
        int p = unchecked((int)0xFFFFF0C0) | (int)(encryption.Permissions & PdfPermissions.All);
        return encryption.Method == EncryptionMethod.Aes256
            ? Revision6(encryption, p)
            : Revision4(encryption, p, firstId.ToArray());
    }

    private static StandardSecurityWriter Revision6(PdfEncryption encryption, int p)
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        byte[] user = StandardSecurityHandler.Secret(encryption.UserPassword), owner = StandardSecurityHandler.Secret(encryption.OwnerPassword);

        byte[] userSalts = RandomNumberGenerator.GetBytes(16); // validation salt, then key salt
        byte[] u = [.. StandardSecurityHandler.Hash(user, userSalts.AsSpan(0, 8), [], 6), .. userSalts];
        byte[] ue = Wrap(StandardSecurityHandler.Hash(user, userSalts.AsSpan(8, 8), [], 6), key);

        byte[] ownerSalts = RandomNumberGenerator.GetBytes(16);
        byte[] o = [.. StandardSecurityHandler.Hash(owner, ownerSalts.AsSpan(0, 8), u, 6), .. ownerSalts];
        byte[] oe = Wrap(StandardSecurityHandler.Hash(owner, ownerSalts.AsSpan(8, 8), u, 6), key);

        // /Perms: P (little-endian), FF FF FF FF, T for encrypted metadata, "adb", 4 random bytes; AES-256 in ECB mode.
        byte[] perms = [(byte)p, (byte)(p >> 8), (byte)(p >> 16), (byte)(p >> 24), 0xFF, 0xFF, 0xFF, 0xFF, (byte)'T', (byte)'a', (byte)'d', (byte)'b', .. RandomNumberGenerator.GetBytes(4)];
        using var aes = Aes.Create();
        aes.Key = key;
        perms = aes.EncryptEcb(perms, PaddingMode.None);

        var dictionary = Common(p, "AESV3", 32, 5, 6, 256);
        dictionary["O"] = Hex(o);
        dictionary["U"] = Hex(u);
        dictionary["OE"] = Hex(oe);
        dictionary["UE"] = Hex(ue);
        dictionary["Perms"] = Hex(perms);
        return new StandardSecurityWriter(key, aes256: true, dictionary);
    }

    private static StandardSecurityWriter Revision4(PdfEncryption encryption, int p, byte[] id)
    {
        const int KeyBytes = 16;

        // Algorithm 3: /O, the padded user password encrypted 20 times with keys from the owner password.
        byte[] hash = MD5.HashData(StandardSecurityHandler.Pad(Encoding.Latin1.GetBytes(encryption.OwnerPassword)));
        for (int i = 0; i < 50; i++)
        {
            hash = MD5.HashData(hash);
        }

        byte[] ownerKey = hash[..KeyBytes];
        byte[] paddedUser = StandardSecurityHandler.Pad(Encoding.Latin1.GetBytes(encryption.UserPassword));
        byte[] o = Rc4.Apply(ownerKey, paddedUser);
        for (int i = 1; i <= 19; i++)
        {
            o = Rc4.Apply(StandardSecurityHandler.XorKey(ownerKey, i), o);
        }

        // Algorithm 2 for the file key, then Algorithm 5 for /U: the hash of the padding and ID, encrypted 20 times.
        byte[] key = StandardSecurityHandler.FileKey(paddedUser, o, p, id, KeyBytes, 4, encryptMetadata: true);
        byte[] u = Rc4.Apply(key, MD5.HashData([.. StandardSecurityHandler.Padding, .. id]));
        for (int i = 1; i <= 19; i++)
        {
            u = Rc4.Apply(StandardSecurityHandler.XorKey(key, i), u);
        }

        var dictionary = Common(p, "AESV2", KeyBytes, 4, 4, 128);
        dictionary["O"] = Hex(o);
        dictionary["U"] = Hex([.. u, .. RandomNumberGenerator.GetBytes(16)]); // 16 bytes that count, 16 arbitrary
        return new StandardSecurityWriter(key, aes256: false, dictionary);
    }

    // What both revisions write: one crypt filter for strings and streams alike, and the permissions.
    private static PdfDictionary Common(int p, string method, int keyBytes, int version, int revision, int bits) => new()
    {
        ["Filter"] = new PdfName("Standard"),
        ["V"] = new PdfInteger(version),
        ["R"] = new PdfInteger(revision),
        ["Length"] = new PdfInteger(bits),
        ["CF"] = new PdfDictionary
        {
            ["StdCF"] = new PdfDictionary { ["AuthEvent"] = new PdfName("DocOpen"), ["CFM"] = new PdfName(method), ["Length"] = new PdfInteger(keyBytes) },
        },
        ["StmF"] = new PdfName("StdCF"),
        ["StrF"] = new PdfName("StdCF"),
        ["P"] = new PdfInteger(p),
    };

    /// <summary>
    /// The object as it is written encrypted: every string in it and its stream's data, in a copy. Cross-reference
    /// streams are never encrypted (7.5.8.2), nor a signature's /Contents (7.6.2), which is signed as written.
    /// </summary>
    public PdfObject Encrypt(PdfReference owner, PdfObject value) => value switch
    {
        PdfStream { Dictionary: var d } when d["Type"] is PdfName { Value: "XRef" } => value,
        PdfStream stream => new PdfStream(Encrypt(stream.Data, owner), (PdfDictionary)Encrypt(owner, stream.Dictionary)),
        PdfString text => new PdfString(Encrypt(text.Bytes.ToArray(), owner), PdfStringFormat.Hexadecimal),
        PdfArray array => new PdfArray(array.Select(item => Encrypt(owner, item))),
        PdfDictionary dictionary => dictionary.Aggregate(new PdfDictionary(), (copy, entry) =>
        {
            bool signature = dictionary["Type"] is PdfName { Value: "Sig" or "DocTimeStamp" } && entry.Key.Value == "Contents";
            copy[entry.Key] = signature ? entry.Value : Encrypt(owner, entry.Value);
            return copy;
        }),
        _ => value,
    };

    // AES-CBC with a random initialization vector in front and PKCS #7 padding (7.6.2): the file key for AES-256,
    // for AES-128 a key per object (Algorithm 1, with "sAlT").
    private byte[] Encrypt(byte[] data, PdfReference owner)
    {
        byte[] key = _aes256 ? _key : ObjectKey(owner);
        byte[] iv = RandomNumberGenerator.GetBytes(16);
        using var aes = Aes.Create();
        aes.Key = key;
        return [.. iv, .. aes.EncryptCbc(data, iv, PaddingMode.PKCS7)];
    }

    private byte[] ObjectKey(PdfReference owner)
    {
        int n = owner.ObjectNumber, g = owner.Generation;
        return MD5.HashData([.. _key, (byte)n, (byte)(n >> 8), (byte)(n >> 16), (byte)g, (byte)(g >> 8), .. "sAlT"u8])[..Math.Min(_key.Length + 5, 16)];
    }

    // The file key encrypted for /UE or /OE: AES-256 in CBC mode with a zero vector and no padding.
    private static byte[] Wrap(byte[] key, byte[] fileKey)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptCbc(fileKey, new byte[16], PaddingMode.None);
    }

    private static PdfString Hex(byte[] bytes) => new(bytes, PdfStringFormat.Hexadecimal);
}
