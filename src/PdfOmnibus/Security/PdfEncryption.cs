namespace PdfOmnibus.Security;

/// <summary>The cipher of an encrypted file.</summary>
public enum EncryptionMethod
{
    /// <summary>AES with a 256-bit key: revision 6 of the standard security handler (PDF 2.0, and Acrobat X on). The one to use.</summary>
    Aes256,

    /// <summary>AES with a 128-bit key: revision 4 (PDF 1.6), for readers that predate AES-256.</summary>
    Aes128,
}

/// <summary>
/// How <see cref="PdfDocument.Save(Stream)"/> encrypts a file (ISO 32000-1, 7.6; ISO 32000-2, 7.6.4): with a
/// password to open it, a password to lift its restrictions, and what readers may do without that one.
/// </summary>
/// <param name="UserPassword">
/// The password that opens the file, with only <paramref name="Permissions"/>. Empty: anyone can open it, and
/// the encryption only enforces the permissions (as far as the reader honors them).
/// </param>
/// <param name="OwnerPassword">The password that opens the file with every permission. It should differ from the user password.</param>
/// <param name="Permissions">What readers with the user password may do.</param>
/// <param name="Method">The cipher; AES-256 unless old readers must open the file.</param>
public sealed record PdfEncryption(string UserPassword, string OwnerPassword, PdfPermissions Permissions = PdfPermissions.All, EncryptionMethod Method = EncryptionMethod.Aes256);
