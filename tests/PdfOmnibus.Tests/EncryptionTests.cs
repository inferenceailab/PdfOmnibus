using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;
using PdfOmnibus.Security;

namespace PdfOmnibus.Tests;

/// <summary>
/// Opening encrypted files: the standard security handler's revisions 2 to 6, with RC4, AES-128 and AES-256,
/// user and owner passwords (ISO 32000-1, 7.6; ISO 32000-2, 7.6.4). The fixtures are producer fixtures qpdf
/// encrypted, with what qpdf reads from them once decrypted: tools/fixtures/make_encrypted_fixtures.py.
/// </summary>
public class EncryptionTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "encrypted");

    public static TheoryData<string> Encrypted() => [.. Directory.GetFiles(Folder, "*.pdf").Select(f => Path.GetFileNameWithoutExtension(f)!).Order()];

    private static JsonElement Expected(string name) => JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, name + ".json"))).RootElement;

    private static byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(Folder, name + ".pdf"));

    [Theory]
    [MemberData(nameof(Encrypted))]
    public void Every_string_and_stream_decrypts_as_qpdf_decrypts_it(string name)
    {
        JsonElement expected = Expected(name);
        var resolver = new ObjectResolver(Bytes(name), strict: true, password: expected.GetProperty("user").GetString());

        foreach (JsonProperty entry in expected.GetProperty("objects").EnumerateObject().Where(e => e.Name.StartsWith("obj:", StringComparison.Ordinal)))
        {
            string[] parts = entry.Name[4..].Split(' ');
            PdfObject? value = resolver.Resolve(new PdfReference(int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture)));
            if (entry.Value.TryGetProperty("stream", out JsonElement stream))
            {
                ObjectResolverTests.AssertSame(stream.GetProperty("dict"), Assert.IsType<PdfStream>(value).Dictionary, entry.Name);
            }
            else
            {
                ObjectResolverTests.AssertSame(entry.Value.GetProperty("value"), value, entry.Name);
            }
        }

        foreach (JsonProperty stream in expected.GetProperty("streams").EnumerateObject())
        {
            var data = (PdfStream)resolver.Resolve(new PdfReference(int.Parse(stream.Name, CultureInfo.InvariantCulture), 0))!;
            Assert.True(stream.Value.GetString() == Convert.ToHexStringLower(SHA256.HashData(data.GetDecodedData())), $"stream {stream.Name}");
        }
    }

    [Theory]
    [MemberData(nameof(Encrypted))]
    public void The_user_password_opens_with_the_files_permissions(string name)
    {
        JsonElement expected = Expected(name);
        PdfDocument original = PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", expected.GetProperty("from").GetString()!));

        PdfDocument document = PdfDocument.Open(Bytes(name), new PdfOpenOptions { Password = expected.GetProperty("user").GetString(), Strict = true });

        Assert.True(document.IsEncrypted);
        Assert.Equal(expected.GetProperty("pages").GetInt32(), document.Pages.Count);
        Assert.Equal(original.Info.Title, document.Info.Title);
        Assert.Equal(original.Pages.Select(p => (p.Width, p.Height)), document.Pages.Select(p => (p.Width, p.Height)));
        int p = expected.GetProperty("P").GetInt32();
        if (!name.StartsWith("r2", StringComparison.Ordinal))
        {
            Assert.Equal((PdfPermissions)p & PdfPermissions.All, document.Permissions);
        }

        Assert.Empty(document.Warnings);
    }

    [Theory]
    [MemberData(nameof(Encrypted))]
    public void The_owner_password_opens_with_every_permission(string name)
    {
        PdfDocument document = PdfDocument.Open(Bytes(name), new PdfOpenOptions { Password = "owner" });

        Assert.Equal(PdfPermissions.All, document.Permissions);
        Assert.Equal("PdfLib parser fixture", document.Info.Title);
    }

    [Theory]
    [MemberData(nameof(Encrypted))]
    public void A_missing_or_wrong_password_is_refused(string name)
    {
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(Bytes(name), new PdfOpenOptions { Password = "wrong" }));
        if (Expected(name).GetProperty("user").GetString() != "")
        {
            Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(Bytes(name)));
        }
    }

    [Fact]
    public void An_empty_user_password_opens_without_one_but_keeps_restrictions()
    {
        PdfDocument document = PdfDocument.Open(Bytes("r3-empty-user-password"));

        Assert.True(document.IsEncrypted);
        Assert.Equal("PdfLib parser fixture", document.Info.Title);
        Assert.False(document.Permissions.HasFlag(PdfPermissions.Print));
        Assert.False(document.Permissions.HasFlag(PdfPermissions.CopyContent));
        Assert.True(document.Permissions.HasFlag(PdfPermissions.Annotate));
    }

    [Fact]
    public void Revision_2_permissions_cover_the_bits_it_lacks()
    {
        // P = -4: every bit allowed; revision 2 has no bits 9 to 12, so bits 3 to 6 stand in for them.
        PdfDocument document = PdfDocument.Open(Bytes("r2-rc4-40"), new PdfOpenOptions { Password = "user" });

        Assert.Equal(PdfPermissions.All, document.Permissions);
    }

    [Fact]
    public void Clear_metadata_stays_clear()
    {
        // /EncryptMetadata false: the XMP stream was written unencrypted, and must be read as it is.
        PdfDocument document = PdfDocument.Open(Bytes("r4-aes-128-clear-metadata"), new PdfOpenOptions { Password = "user" });

        var metadata = (PdfStream)document.Objects.Resolve((PdfReference)document.Catalog["Metadata"]!);
        Assert.StartsWith("<?xpacket", Encoding.UTF8.GetString(metadata.GetDecodedData()).TrimStart('﻿'), StringComparison.Ordinal);
    }

    [Fact]
    public void Unicode_passwords_are_UTF8_for_AES_256()
    {
        Assert.Equal(2, PdfDocument.Open(Bytes("r6-unicode-password"), new PdfOpenOptions { Password = "Grüße" }).Pages.Count);
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(Bytes("r6-unicode-password"), new PdfOpenOptions { Password = "Grusse" }));
    }

    [Fact]
    public void Unencrypted_files_have_every_permission() =>
        Assert.Equal((false, PdfPermissions.All), (new PdfDocument().IsEncrypted, new PdfDocument().Permissions));

    [Theory]
    [InlineData("Key", "Plaintext", "BBF316E8D940AF0AD3")]
    [InlineData("Wiki", "pedia", "1021BF0420")]
    [InlineData("Secret", "Attack at dawn", "45A01F645FC35B383552544B9BF5")]
    public void Rc4_matches_the_published_test_vectors(string key, string plain, string cipher)
    {
        Assert.Equal(cipher, Convert.ToHexString(Rc4.Apply(Encoding.ASCII.GetBytes(key), Encoding.ASCII.GetBytes(plain))));
        Assert.Equal(plain, Encoding.ASCII.GetString(Rc4.Apply(Encoding.ASCII.GetBytes(key), Convert.FromHexString(cipher))));
    }

    [Fact]
    public void A_stream_can_opt_out_of_encryption_with_the_Identity_crypt_filter()
    {
        // An incremental update to an AES file adds two unencrypted streams, each naming the Identity crypt
        // filter first in its /Filter chain: one explicitly, followed by ASCIIHex; one by default (no /Name).
        byte[] file = Bytes("r4-aes-128");
        string text = Encoding.Latin1.GetString(file);
        string previous = Regex.Match(text[text.LastIndexOf("startxref", StringComparison.Ordinal)..], @"startxref\s+(\d+)").Groups[1].Value;
        int n = int.Parse(Regex.Matches(text, @"/Size (\d+)")[^1].Groups[1].Value, CultureInfo.InvariantCulture);
        string hex = Convert.ToHexString("Hello, world"u8) + ">";
        var update = new StringBuilder();
        int first = file.Length + update.Length;
        update.Append(CultureInfo.InvariantCulture, $"{n} 0 obj\n<< /Length {hex.Length} /Filter [/Crypt /ASCIIHexDecode] /DecodeParms [<< /Name /Identity >> null] >>\nstream\n{hex}\nendstream\nendobj\n");
        int second = file.Length + update.Length;
        update.Append(CultureInfo.InvariantCulture, $"{n + 1} 0 obj\n<< /Length 5 /Filter /Crypt >>\nstream\nplain\nendstream\nendobj\n");
        int xref = file.Length + update.Length;
        update.Append(CultureInfo.InvariantCulture, $"xref\n{n} 2\n{first:D10} 00000 n\r\n{second:D10} 00000 n\r\ntrailer\n<< /Size {n + 2} /Prev {previous} >>\nstartxref\n{xref}\n%%EOF\n");
        PdfDocument document = PdfDocument.Open([.. file, .. Encoding.Latin1.GetBytes(update.ToString())], new PdfOpenOptions { Password = "user", Strict = true });

        var explicitIdentity = (PdfStream)document.Objects.Resolve(new PdfReference(n, 0));
        var defaultIdentity = (PdfStream)document.Objects.Resolve(new PdfReference(n + 1, 0));

        Assert.Equal("Hello, world", Encoding.ASCII.GetString(explicitIdentity.GetDecodedData()));
        Assert.Equal("ASCIIHexDecode", ((PdfName)Assert.Single((PdfArray)explicitIdentity.Dictionary["Filter"]!)).Value); // /Crypt is undone
        Assert.Equal("plain", Encoding.ASCII.GetString(defaultIdentity.GetDecodedData()));
        Assert.Null(defaultIdentity.Dictionary["Filter"]);
        Assert.Equal("PdfLib parser fixture", document.Info.Title); // the rest is still decrypted
    }

    [Fact]
    public void Certificate_encryption_is_not_supported()
    {
        // The same file, its encryption dictionary claiming the public-key handler.
        byte[] file = Bytes("r4-aes-128");
        int filter = file.AsSpan().IndexOf("/Filter /Standard"u8);
        Assert.True(filter > 0);
        "/Filter /PubSec  "u8.CopyTo(file.AsSpan(filter));

        Assert.Throws<NotSupportedException>(() => PdfDocument.Open(file, new PdfOpenOptions { Password = "user" }));
    }
}
