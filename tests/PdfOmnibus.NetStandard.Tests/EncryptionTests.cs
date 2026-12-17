using System.Globalization;
using System.Text.Json;
using PdfOmnibus.Objects;
using PdfOmnibus.Security;

namespace PdfOmnibus.NetStandard.Tests;

/// <summary>Encryption by the netstandard2.0 build: RC4 and AES files qpdf made, and files encrypted here.</summary>
public class EncryptionTests
{
    public static TheoryData<string> Encrypted() =>
        [.. Directory.GetFiles(Files.Path("encrypted"), "*.pdf").Select(f => Path.GetFileNameWithoutExtension(f)).OrderBy(f => f, StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Encrypted))]
    public void A_file_decrypts_to_the_streams_qpdf_gives(string name)
    {
        JsonElement expected = JsonDocument.Parse(File.ReadAllText(Files.Path("encrypted", name + ".json"))).RootElement;

        PdfDocument document = PdfDocument.Open(Files.Bytes("encrypted", name + ".pdf"), new PdfOpenOptions { Password = expected.GetProperty("user").GetString(), Strict = true });

        Assert.True(document.IsEncrypted);
        Assert.Equal(expected.GetProperty("pages").GetInt32(), document.Pages.Count);
        // The streams the pages reach: contents, fonts, images; not metadata, object or cross-reference streams.
        Dictionary<int, PdfStream> streams = Files.Streams(document);
        int compared = 0;
        foreach (JsonProperty stream in expected.GetProperty("streams").EnumerateObject())
        {
            if (streams.TryGetValue(int.Parse(stream.Name, CultureInfo.InvariantCulture), out PdfStream? data))
            {
                Assert.True(stream.Value.GetString() == Files.Sha256(data.GetDecodedData()), $"stream {stream.Name}");
                compared++;
            }
        }

        Assert.True(compared >= 3, $"{compared} streams compared");

        PdfDocument original = PdfDocument.Open(Files.Path(expected.GetProperty("from").GetString()!.Split('/')));
        Assert.Equal(original.Pages.Select(p => p.ExtractText()), document.Pages.Select(p => p.ExtractText()));
    }

    [Theory]
    [InlineData(EncryptionMethod.Aes256, "user")]
    [InlineData(EncryptionMethod.Aes256, "owner")]
    [InlineData(EncryptionMethod.Aes128, "user")]
    [InlineData(EncryptionMethod.Aes128, "owner")]
    public void A_file_encrypted_here_opens_with_either_password(EncryptionMethod method, string password)
    {
        var document = new PdfDocument();
        document.AddPage().Content.BeginText().SetFont(Fonts.StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("Vertraulich").EndText();
        document.Encryption = new PdfEncryption("user", "owner", PdfPermissions.Print, method);

        PdfDocument opened = PdfDocument.Open(Files.Saved(document), new PdfOpenOptions { Password = password, Strict = true });

        Assert.True(opened.IsEncrypted);
        Assert.Contains("Vertraulich", opened.Pages[0].ExtractText());
        Assert.Equal(password == "owner" ? PdfPermissions.All : PdfPermissions.Print, opened.Permissions);
    }

    [Fact]
    public void A_wrong_password_is_refused()
    {
        var document = new PdfDocument();
        document.AddPage();
        document.Encryption = new PdfEncryption("user", "owner");

        Assert.ThrowsAny<Exception>(() => PdfDocument.Open(Files.Saved(document), new PdfOpenOptions { Password = "guess" }));
    }
}
