using System.Text;
using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;
using PdfOmnibus.Security;

namespace PdfOmnibus.Tests;

/// <summary>
/// Encrypting on save with the standard security handler: AES-256 (revision 6) and AES-128 (revision 4), user
/// and owner passwords, permissions (ISO 32000-1, 7.6; ISO 32000-2, 7.6.4). PdfOmnibus's own reader opens what it
/// wrote; qpdf, pypdf and poppler open the Document sample's encrypted copies in the validate-pdfs CI job.
/// </summary>
public class EncryptOnWriteTests
{
    private const string Title = "Quarterly figures (confidential)";
    private const string Text = "Revenue grew by 12 percent";

    public static TheoryData<EncryptionMethod, bool> Methods() => new()
    {
        { EncryptionMethod.Aes256, false },
        { EncryptionMethod.Aes256, true },
        { EncryptionMethod.Aes128, false },
        { EncryptionMethod.Aes128, true },
    };

    private static PdfDocument Sample(bool compressStructure)
    {
        var document = new PdfDocument { CompressStructure = compressStructure };
        document.Info.Title = Title;
        document.AddPage().Content.BeginText().SetFont(Fonts.StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText(Text).EndText();
        document.AddPage();
        return document;
    }

    private static byte[] Saved(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public void The_user_password_opens_the_file_with_its_permissions(EncryptionMethod method, bool compressStructure)
    {
        PdfDocument document = Sample(compressStructure);
        document.Encryption = new PdfEncryption("user", "owner", PdfPermissions.Print | PdfPermissions.CopyContent, method);

        PdfDocument opened = PdfDocument.Open(Saved(document), new PdfOpenOptions { Password = "user", Strict = true });

        Assert.True(opened.IsEncrypted);
        Assert.Equal(PdfPermissions.Print | PdfPermissions.CopyContent, opened.Permissions);
        Assert.Equal(2, opened.Pages.Count);
        Assert.Equal(Title, opened.Info.Title);
        Assert.Equal(Text, opened.Pages[0].ExtractText().Trim());
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public void The_owner_password_opens_it_with_every_permission(EncryptionMethod method, bool compressStructure)
    {
        PdfDocument document = Sample(compressStructure);
        document.Encryption = new PdfEncryption("user", "owner", PdfPermissions.Print, method);

        PdfDocument opened = PdfDocument.Open(Saved(document), new PdfOpenOptions { Password = "owner", Strict = true });

        Assert.Equal(PdfPermissions.All, opened.Permissions);
        Assert.Equal(Text, opened.Pages[0].ExtractText().Trim());
    }

    [Theory]
    [InlineData(EncryptionMethod.Aes256)]
    [InlineData(EncryptionMethod.Aes128)]
    public void Without_the_password_the_file_does_not_open(EncryptionMethod method)
    {
        PdfDocument document = Sample(compressStructure: false);
        document.Encryption = new PdfEncryption("user", "owner", Method: method);
        byte[] file = Saved(document);

        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(file));
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(file, new PdfOpenOptions { Password = "wrong" }));
    }

    [Theory]
    [InlineData(EncryptionMethod.Aes256)]
    [InlineData(EncryptionMethod.Aes128)]
    public void An_empty_user_password_opens_without_asking_but_keeps_the_restrictions(EncryptionMethod method)
    {
        PdfDocument document = Sample(compressStructure: false);
        document.Encryption = new PdfEncryption("", "owner", PdfPermissions.Print, method);

        PdfDocument opened = PdfDocument.Open(Saved(document));

        Assert.True(opened.IsEncrypted);
        Assert.Equal(PdfPermissions.Print, opened.Permissions);
        Assert.Equal(Title, opened.Info.Title);
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public void Strings_and_streams_are_not_readable_in_the_file(EncryptionMethod method, bool compressStructure)
    {
        PdfDocument document = Sample(compressStructure);
        document.CompressContent = false;
        byte[] plain = Saved(document);
        document.Encryption = new PdfEncryption("user", "owner", Method: method);

        string file = Encoding.Latin1.GetString(Saved(document));

        Assert.Contains("Revenue", Encoding.Latin1.GetString(plain), StringComparison.Ordinal); // the check would see it
        Assert.DoesNotContain("Revenue", file, StringComparison.Ordinal);
        Assert.DoesNotContain("Quarterly", file, StringComparison.Ordinal);
        Assert.DoesNotContain("<x:xmpmeta", file, StringComparison.Ordinal); // the XMP metadata stream too
        Assert.Contains("/Encrypt", file, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(EncryptionMethod.Aes256, 6, "AESV3")]
    [InlineData(EncryptionMethod.Aes128, 4, "AESV2")]
    public void The_encryption_dictionary_is_the_standard_handlers(EncryptionMethod method, int revision, string cipher)
    {
        PdfDocument document = Sample(compressStructure: true);
        document.Encryption = new PdfEncryption("user", "owner", PdfPermissions.Print, method);
        var resolver = new ObjectResolver(Saved(document), strict: true, password: "user");

        var encrypt = (PdfDictionary)resolver.Resolve(resolver.Trailer["Encrypt"])!;

        Assert.Equal("Standard", ((PdfName)encrypt["Filter"]!).Value);
        Assert.Equal(revision, ((PdfInteger)encrypt["R"]!).Value);
        Assert.Equal(cipher, ((PdfName)((PdfDictionary)((PdfDictionary)encrypt["CF"]!)["StdCF"]!)["CFM"]!).Value);
        // Table 22: the reserved bits are 1, bit 3 (print) is set and bit 4 (modify) is not.
        long p = ((PdfInteger)encrypt["P"]!).Value;
        Assert.Equal(unchecked((int)0xFFFFF0C4), (int)p);
        Assert.Equal(2, ((PdfArray)resolver.Resolve(resolver.Trailer["ID"])!).Count);
    }

    [Fact]
    public void Each_save_has_its_own_key_and_reuses_the_encryption_dictionarys_object()
    {
        PdfDocument document = Sample(compressStructure: false);
        document.Encryption = new PdfEncryption("user", "owner");
        byte[] first = Saved(document), second = Saved(document);

        Assert.NotEqual(first, second);
        Assert.Equal(Text, PdfDocument.Open(second, new PdfOpenOptions { Password = "user" }).Pages[0].ExtractText().Trim());
        Assert.Equal(document.Objects.Count, PdfDocument.Open(second, new PdfOpenOptions { Password = "user" }).Objects.Count);
    }

    [Fact]
    public void Turning_encryption_off_again_saves_a_plain_file()
    {
        PdfDocument document = Sample(compressStructure: false);
        document.Encryption = new PdfEncryption("user", "owner");
        Saved(document);
        document.Encryption = null;

        PdfDocument opened = PdfDocument.Open(Saved(document), new PdfOpenOptions { Strict = true });

        Assert.False(opened.IsEncrypted);
        Assert.Equal(Text, opened.Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void An_opened_encrypted_file_is_encrypted_again_with_new_passwords()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "encrypted");
        string source = Directory.GetFiles(folder, "*.pdf").Order().First();
        PdfDocument original = PdfDocument.Open(source, new PdfOpenOptions { Password = "user" });
        string text = original.Pages[0].ExtractText();

        original.Encryption = new PdfEncryption("new user", "new owner", PdfPermissions.Print);
        PdfDocument reopened = PdfDocument.Open(Saved(original), new PdfOpenOptions { Password = "new user", Strict = true });

        Assert.Equal(original.Pages.Count, reopened.Pages.Count);
        Assert.Equal(text, reopened.Pages[0].ExtractText());
        Assert.Equal(PdfPermissions.Print, reopened.Permissions);
    }

    [Fact]
    public void Unicode_passwords_work_with_AES_256()
    {
        PdfDocument document = Sample(compressStructure: false);
        document.Encryption = new PdfEncryption("Grüße ½", "Ωμέγα");

        Assert.Equal(Title, PdfDocument.Open(Saved(document), new PdfOpenOptions { Password = "Grüße ½" }).Info.Title);
        Assert.Equal(PdfPermissions.All, PdfDocument.Open(Saved(document), new PdfOpenOptions { Password = "Ωμέγα" }).Permissions);
    }

    [Fact]
    public void An_update_can_not_add_encryption()
    {
        PdfDocument opened = PdfDocument.Open(Saved(Sample(compressStructure: false)));
        opened.Encryption = new PdfEncryption("user", "owner");

        Assert.Throws<NotSupportedException>(() => opened.SaveIncremental(new MemoryStream()));
    }

    [Fact]
    public void An_owner_password_is_required()
    {
        PdfDocument document = Sample(compressStructure: false);
        document.Encryption = new PdfEncryption("user", "");

        Assert.Throws<ArgumentException>(() => Saved(document));
    }
}
