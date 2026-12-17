using System.Security.Cryptography;
using System.Text;
using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;

namespace PdfOmnibus.Security;

/// <summary>
/// Password-based decryption, the standard security handler (ISO 32000-1, 7.6.3; ISO 32000-2, 7.6.4):
/// revisions 2 to 4 with RC4 or AES-128 keys derived from MD5, revisions 5 and 6 with AES-256 keys from SHA-2.
/// </summary>
/// <remarks>
/// <para>A file has two passwords. The user password opens it under the permissions in /P (often the empty
/// password, for files that only restrict printing or copying). The owner password opens it with every
/// permission. Either one leads to the same file key, which decrypts every string and stream.</para>
/// <para>Revisions 2 to 4 derive a separate key for each object from the file key and the object's number;
/// revisions 5 and 6 use the file key itself.</para>
/// </remarks>
internal sealed class StandardSecurityHandler
{
    // Pads passwords to 32 bytes in revisions 2 to 4 (Algorithm 2, step a).
    internal static readonly byte[] Padding =
    [
        0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
        0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A,
    ];

    private readonly byte[] _key;
    private readonly CryptMethod _strings;
    private readonly CryptMethod _streams;
    private readonly CryptMethod _embeddedFiles;
    private readonly Dictionary<string, CryptMethod> _filters;

    private StandardSecurityHandler(byte[] key, int revision, int permissions, bool owner, bool encryptMetadata, Dictionary<string, CryptMethod> filters, CryptMethod strings, CryptMethod streams, CryptMethod embeddedFiles)
    {
        _key = key;
        Revision = revision;
        IsOwner = owner;
        EncryptMetadata = encryptMetadata;
        _filters = filters;
        _strings = strings;
        _streams = streams;
        _embeddedFiles = embeddedFiles;
        Permissions = owner ? PdfPermissions.All : ToPermissions(permissions, revision);
    }

    public int Revision { get; }

    /// <summary>Opened with the owner password: every permission.</summary>
    public bool IsOwner { get; }

    /// <summary>Whether metadata streams are encrypted too (/EncryptMetadata, default true).</summary>
    public bool EncryptMetadata { get; }

    public PdfPermissions Permissions { get; }

    /// <summary>Checks the password against the encryption dictionary and derives the file key.</summary>
    /// <exception cref="PdfPasswordException">Neither the user nor the owner password.</exception>
    /// <exception cref="NotSupportedException">Another security handler (such as certificates), or an unknown algorithm.</exception>
    public static StandardSecurityHandler Create(PdfDictionary encrypt, ReadOnlySpan<byte> firstId, string? password, Func<PdfObject?, PdfObject?> resolve)
    {
        T? Get<T>(string key)
            where T : PdfObject => resolve(encrypt[key]) as T;

        string filter = Get<PdfName>("Filter")?.Value ?? "";
        if (filter != "Standard")
        {
            throw new NotSupportedException($"The file is encrypted with the {filter} security handler; only password encryption (Standard) is supported.");
        }

        int version = (int)(Get<PdfInteger>("V")?.Value ?? 0);
        int revision = (int)(Get<PdfInteger>("R")?.Value ?? 0);
        byte[] o = Get<PdfString>("O")?.Bytes.ToArray() ?? throw new PdfParseException("The encryption dictionary has no /O", 0);
        byte[] u = Get<PdfString>("U")?.Bytes.ToArray() ?? throw new PdfParseException("The encryption dictionary has no /U", 0);
        int p = (int)(Get<PdfInteger>("P")?.Value ?? -1);
        bool encryptMetadata = Get<PdfBoolean>("EncryptMetadata")?.Value ?? true;

        // The algorithms: one for everything (V 1 and 2), or named crypt filters (V 4 and 5).
        var filters = new Dictionary<string, CryptMethod> { ["Identity"] = CryptMethod.None };
        CryptMethod strings, streams, embeddedFiles;
        int keyBytes;
        switch (version)
        {
            case 1 or 2:
                keyBytes = version == 1 ? 5 : (int)(Get<PdfInteger>("Length")?.Value ?? 40) / 8;
                strings = streams = embeddedFiles = CryptMethod.Rc4;
                break;
            case 4 or 5:
                // Version 4: /Length in bits, else the stream filter's /Length (bytes when below 40), else 128 bits,
                // as pdf.js reads it. RC4 crypt filters can be 40-bit.
                keyBytes = version == 5 ? 32
                    : Get<PdfInteger>("Length") is { Value: > 0 } bits ? (int)bits.Value / 8
                    : resolve(Get<PdfDictionary>("CF")?[Get<PdfName>("StmF")?.Value ?? "StdCF"]) is PdfDictionary { } standard
                        && resolve(standard["Length"]) is PdfInteger { Value: > 0 } length ? (int)(length.Value < 40 ? length.Value : length.Value / 8)
                    : 16;
                if (Get<PdfDictionary>("CF") is { } cryptFilters)
                {
                    foreach (var (name, value) in cryptFilters)
                    {
                        filters[name.Value] = (resolve(value) as PdfDictionary)?["CFM"] is PdfName { Value: var method } ? method switch
                        {
                            "None" => CryptMethod.None,
                            "V2" => CryptMethod.Rc4,
                            "AESV2" => CryptMethod.Aes128,
                            "AESV3" => CryptMethod.Aes256,
                            _ => throw new NotSupportedException($"The crypt filter method {method} is not supported."),
                        } : CryptMethod.None;
                    }
                }

                CryptMethod Named(string key) => Get<PdfName>(key)?.Value is { } name
                    ? filters.TryGetValue(name, out CryptMethod method) ? method : throw new PdfParseException($"The encryption dictionary's /{key} names a crypt filter it doesn't define: {name}", 0)
                    : CryptMethod.None;
                strings = Named("StrF");
                streams = Named("StmF");
                embeddedFiles = Get<PdfName>("EFF") is null ? streams : Named("EFF");
                break;
            default:
                throw new NotSupportedException($"Encryption version {version} is not supported.");
        }

        // Revisions 2 to 4 take the key from an MD5 hash: 16 bytes at most, whatever a damaged /Length asks for.
        keyBytes = Math.Clamp(keyBytes, 5, revision <= 4 ? 16 : 32);
        string given = password ?? "";
        byte[]? key;
        bool owner;
        if (revision is 5 or 6)
        {
            byte[] oe = Get<PdfString>("OE")?.Bytes.ToArray() ?? [];
            byte[] ue = Get<PdfString>("UE")?.Bytes.ToArray() ?? [];
            byte[] secret = Secret(given);
            owner = (key = OwnerKey256(secret, o, u, oe, revision)) is not null;
            key ??= UserKey256(secret, u, ue, revision);
        }
        else if (revision is >= 2 and <= 4)
        {
            byte[] id = firstId.ToArray();
            owner = (key = OwnerKey(given, o, u, p, id, keyBytes, revision, encryptMetadata)) is not null;
            key ??= UserKey(Pad(Encoding.Latin1.GetBytes(given)), o, u, p, id, keyBytes, revision, encryptMetadata);
        }
        else
        {
            throw new NotSupportedException($"Revision {revision} of the standard security handler is not supported.");
        }

        if (key is null && strings == CryptMethod.None && streams == CryptMethod.None)
        {
            // Only embedded files are encrypted (/AuthEvent /EFOpen): the document opens without the password,
            // and its attachments stay encrypted.
            return new StandardSecurityHandler([], revision, p, owner: false, encryptMetadata, filters, strings, streams, embeddedFiles);
        }

        if (key is null)
        {
            throw new PdfPasswordException(password is null
                ? "The file is encrypted with a password. Give it in PdfOpenOptions.Password."
                : "The password is neither the file's user password nor its owner password.");
        }

        return new StandardSecurityHandler(key, revision, p, owner, encryptMetadata, filters, strings, streams, embeddedFiles);
    }

    /// <summary>Decrypts a string of an object.</summary>
    public byte[] DecryptString(ReadOnlySpan<byte> data, PdfReference owner) => Decrypt(_strings, data, owner);

    /// <summary>
    /// Decrypts a stream's data: with the crypt filter its /Filter names, if any, else with the one for
    /// embedded files or streams. Metadata streams are left alone when /EncryptMetadata is false.
    /// </summary>
    public byte[] DecryptStream(PdfStream stream, ReadOnlySpan<byte> data, PdfReference owner, string? cryptFilter)
    {
        CryptMethod method = cryptFilter is not null
            ? _filters.GetValueOrDefault(cryptFilter, _streams)
            : stream.Dictionary["Type"] is PdfName { Value: "EmbeddedFile" } ? _embeddedFiles
            : !EncryptMetadata && stream.Dictionary["Type"] is PdfName { Value: "Metadata" } ? CryptMethod.None
            : _streams;
        return Decrypt(method, data, owner);
    }

    private byte[] Decrypt(CryptMethod method, ReadOnlySpan<byte> data, PdfReference owner) => method switch
    {
        CryptMethod.None => data.ToArray(),
        _ when _key.Length == 0 => data.ToArray(), // opened without the key: an attachment stays encrypted
        CryptMethod.Rc4 => Rc4.Apply(ObjectKey(owner, aes: false), data),
        CryptMethod.Aes128 => AesDecrypt(ObjectKey(owner, aes: true), data),
        CryptMethod.Aes256 => AesDecrypt(_key, data),
        _ => throw new InvalidOperationException(),
    };

    // Algorithm 1: MD5 of the file key, the object number (3 bytes) and generation (2 bytes), low byte first,
    // and "sAlT" for AES; then the first n + 5 bytes, at most 16.
    private byte[] ObjectKey(PdfReference owner, bool aes)
    {
        int n = owner.ObjectNumber, g = owner.Generation;
        byte[] input = [.. _key, (byte)n, (byte)(n >> 8), (byte)(n >> 16), (byte)g, (byte)(g >> 8), .. aes ? "sAlT"u8 : []];
        return MD5.HashData(input)[..Math.Min(_key.Length + 5, 16)];
    }

    // AES in CBC mode, the first 16 bytes being the initialization vector, padded as in PKCS #7. Damaged data
    // is decrypted as far as it goes: a partial last block is dropped, and bad padding is kept.
    private static byte[] AesDecrypt(byte[] key, ReadOnlySpan<byte> data)
    {
        if (data.Length < 32)
        {
            return []; // at most the initialization vector: no data
        }

        using var aes = Aes.Create();
        aes.Key = key;
        int blocks = (data.Length - 16) / 16 * 16;
        byte[] plain = aes.DecryptCbc(data.Slice(16, blocks), data[..16], PaddingMode.None);
        int pad = plain[^1];
        return pad is >= 1 and <= 16 && plain.AsSpan(plain.Length - pad).IndexOfAnyExcept((byte)pad) < 0 ? plain[..^pad] : plain;
    }

    // ---------------------------------------------------------------- revisions 2 to 4

    internal static byte[] Pad(byte[] password) => [.. password.AsSpan(0, Math.Min(32, password.Length)), .. Padding.AsSpan(0, 32 - Math.Min(32, password.Length))];

    // Algorithm 2: the file key from a (padded) user password.
    internal static byte[] FileKey(byte[] paddedPassword, byte[] o, int p, byte[] id, int keyBytes, int revision, bool encryptMetadata)
    {
        byte[] input = [.. paddedPassword, .. o.AsSpan(0, Math.Min(32, o.Length)), (byte)p, (byte)(p >> 8), (byte)(p >> 16), (byte)(p >> 24), .. id,
            .. revision >= 4 && !encryptMetadata ? [0xFF, 0xFF, 0xFF, 0xFF] : Array.Empty<byte>()];
        byte[] hash = MD5.HashData(input);
        int n = revision == 2 ? 5 : keyBytes;
        if (revision >= 3)
        {
            for (int i = 0; i < 50; i++)
            {
                hash = MD5.HashData(hash.AsSpan(0, n));
            }
        }

        return hash[..n];
    }

    // Algorithms 4, 5 and 6: the key, if the padded password is the user password, which /U confirms.
    private static byte[]? UserKey(byte[] paddedPassword, byte[] o, byte[] u, int p, byte[] id, int keyBytes, int revision, bool encryptMetadata)
    {
        byte[] key = FileKey(paddedPassword, o, p, id, keyBytes, revision, encryptMetadata);
        if (revision == 2)
        {
            return Rc4.Apply(key, Padding).AsSpan().SequenceEqual(u.AsSpan(0, Math.Min(32, u.Length))) ? key : null;
        }

        byte[] check = Rc4.Apply(key, MD5.HashData([.. Padding, .. id]));
        for (int i = 1; i <= 19; i++)
        {
            check = Rc4.Apply(XorKey(key, i), check);
        }

        return u.Length >= 16 && check.AsSpan(0, 16).SequenceEqual(u.AsSpan(0, 16)) ? key : null;
    }

    // Algorithm 7: the owner password decrypts /O to the user password, which then gives the key.
    private static byte[]? OwnerKey(string password, byte[] o, byte[] u, int p, byte[] id, int keyBytes, int revision, bool encryptMetadata)
    {
        byte[] hash = MD5.HashData(Pad(Encoding.Latin1.GetBytes(password)));
        int n = revision == 2 ? 5 : keyBytes;
        if (revision >= 3)
        {
            for (int i = 0; i < 50; i++)
            {
                hash = MD5.HashData(hash);
            }
        }

        byte[] rc4Key = hash[..n];
        byte[] userPassword = o.AsSpan(0, Math.Min(32, o.Length)).ToArray();
        if (revision == 2)
        {
            userPassword = Rc4.Apply(rc4Key, userPassword);
        }
        else
        {
            for (int i = 19; i >= 0; i--)
            {
                userPassword = Rc4.Apply(XorKey(rc4Key, i), userPassword);
            }
        }

        return UserKey(userPassword, o, u, p, id, keyBytes, revision, encryptMetadata);
    }

    internal static byte[] XorKey(byte[] key, int value) => [.. key.Select(b => (byte)(b ^ value))];

    // ---------------------------------------------------------------- revisions 5 and 6 (AES-256)

    // Passwords are UTF-8 after SASLprep (RFC 4013), at most 127 bytes (ISO 32000-2, 7.6.4.3.3): characters
    // "commonly mapped to nothing", such as the soft hyphen, are removed; other spaces become U+0020; then NFKC.
    // SASLprep's checks for forbidden characters are left out: they would only refuse a password.
    internal static byte[] Secret(string password)
    {
        var mapped = new StringBuilder(password.Length);
        foreach (char c in password)
        {
            if (c is '­' or '͏' or '᠆' or (>= '᠋' and <= '᠍') or (>= '​' and <= '‍') or '⁠' or (>= '︀' and <= '️') or '﻿')
            {
                continue; // RFC 3454, B.1
            }

            mapped.Append(c is ' ' or ' ' or (>= ' ' and <= ' ') or ' ' or ' ' or '　' ? ' ' : c); // C.1.2
        }

        byte[] bytes = Encoding.UTF8.GetBytes(mapped.ToString().Normalize(NormalizationForm.FormKC));
        return bytes.Length > 127 ? bytes[..127] : bytes;
    }

    // /U and /O are a 32-byte hash, an 8-byte validation salt and an 8-byte key salt; /UE and /OE hold the
    // file key, encrypted with a hash of the password and the key salt.
    private static byte[]? UserKey256(byte[] password, byte[] u, byte[] ue, int revision)
    {
        if (u.Length < 48 || ue.Length < 32 || !Hash(password, u.AsSpan(32, 8), [], revision).AsSpan().SequenceEqual(u.AsSpan(0, 32)))
        {
            return null;
        }

        return UnwrapKey(Hash(password, u.AsSpan(40, 8), [], revision), ue);
    }

    private static byte[]? OwnerKey256(byte[] password, byte[] o, byte[] u, byte[] oe, int revision)
    {
        if (o.Length < 48 || u.Length < 48 || oe.Length < 32 || !Hash(password, o.AsSpan(32, 8), u.AsSpan(0, 48), revision).AsSpan().SequenceEqual(o.AsSpan(0, 32)))
        {
            return null;
        }

        return UnwrapKey(Hash(password, o.AsSpan(40, 8), u.AsSpan(0, 48), revision), oe);
    }

    private static byte[] UnwrapKey(byte[] key, byte[] wrapped)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.DecryptCbc(wrapped.AsSpan(0, 32), new byte[16], PaddingMode.None);
    }

    // Revision 5: SHA-256 of password, salt and user data. Revision 6 (Algorithm 2.B): that, then at least 64
    // rounds of AES-128 encryption and SHA-256, -384 or -512, chosen by the data, until the last byte says stop.
    internal static byte[] Hash(byte[] password, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> userData, int revision)
    {
        byte[] k = SHA256.HashData([.. password, .. salt, .. userData]);
        if (revision == 5)
        {
            return k;
        }

        using var aes = Aes.Create();
        for (int round = 0; ; round++)
        {
            byte[] block = [.. password, .. k, .. userData];
            byte[] k1 = new byte[block.Length * 64];
            for (int i = 0; i < 64; i++)
            {
                block.CopyTo(k1, i * block.Length);
            }

            aes.Key = k[..16];
            byte[] e = aes.EncryptCbc(k1, k.AsSpan(16, 16), PaddingMode.None);
            int sum = 0;
            for (int i = 0; i < 16; i++)
            {
                sum += e[i];
            }

            k = (sum % 3) switch
            {
                0 => SHA256.HashData(e),
                1 => SHA384.HashData(e),
                _ => SHA512.HashData(e),
            };

            if (round >= 63 && e[^1] <= round - 31)
            {
                return k[..32];
            }
        }
    }

    // Table 22: for revision 2, the later bits don't exist; the older ones decide those operations too.
    private static PdfPermissions ToPermissions(int p, int revision)
    {
        var permissions = (PdfPermissions)p & PdfPermissions.All;
        if (revision == 2)
        {
            permissions &= PdfPermissions.Print | PdfPermissions.Modify | PdfPermissions.CopyContent | PdfPermissions.Annotate;
            if ((permissions & PdfPermissions.Print) != 0)
            {
                permissions |= PdfPermissions.PrintHighQuality;
            }

            if ((permissions & PdfPermissions.Modify) != 0)
            {
                permissions |= PdfPermissions.Assemble;
            }

            if ((permissions & PdfPermissions.CopyContent) != 0)
            {
                permissions |= PdfPermissions.ExtractForAccessibility;
            }

            if ((permissions & PdfPermissions.Annotate) != 0)
            {
                permissions |= PdfPermissions.FillForms;
            }
        }

        return permissions;
    }

    private enum CryptMethod
    {
        None,
        Rc4,
        Aes128,
        Aes256,
    }
}
