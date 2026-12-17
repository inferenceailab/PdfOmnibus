using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;

namespace PdfOmnibus.Signatures;

/// <summary>
/// A timestamp authority (RFC 3161): it signs that a hash existed at a time. A signature timestamped this way is a
/// PAdES B-T signature (ETSI EN 319 142-1, 5.4): it proves the signature was made before the time the authority
/// gives, which the signer's own clock can't.
/// </summary>
public interface ITimestamper
{
    /// <summary>
    /// The timestamp token for <paramref name="hash"/>: a DER-encoded CMS SignedData holding the authority's
    /// TSTInfo (RFC 3161, 2.4.2), as a timestamp authority's response carries it.
    /// </summary>
    byte[] GetToken(byte[] hash, HashAlgorithmName hashAlgorithm);
}

/// <summary>Asks a timestamp authority over HTTP (RFC 3161, 3.4): a timestamp query posted to its address.</summary>
/// <example><code>
/// var options = new PdfSignatureOptions { Timestamper = new HttpTimestamper(new Uri("http://timestamp.example.org")) };
/// </code></example>
/// <param name="address">The authority's address.</param>
/// <param name="client">The client to send the query with; a shared one when null.</param>
public sealed class HttpTimestamper(Uri address, HttpClient? client = null) : ITimestamper
{
    private static readonly Lazy<HttpClient> Shared = new(() => new HttpClient { Timeout = TimeSpan.FromSeconds(30) });

    /// <exception cref="HttpRequestException">The authority can't be reached or answers with an HTTP error.</exception>
    /// <exception cref="CryptographicException">The answer isn't a granted timestamp of this hash with this query's nonce.</exception>
    public byte[] GetToken(byte[] hash, HashAlgorithmName hashAlgorithm)
    {
        ArgumentNullException.ThrowIfNull(hash);
        byte[] nonce = RandomNumberGenerator.GetBytes(8);
        nonce[0] = (byte)((nonce[0] & 0x7F) | 0x01); // a positive number that keeps all 8 bytes
        Rfc3161TimestampRequest request = Rfc3161TimestampRequest.CreateFromHash(hash, hashAlgorithm, nonce: nonce, requestSignerCertificates: true);
        using var content = new ByteArrayContent(request.Encode());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/timestamp-query");
        using var message = new HttpRequestMessage(HttpMethod.Post, address) { Content = content };
        using HttpResponseMessage response = (client ?? Shared.Value).Send(message);
        response.EnsureSuccessStatusCode();
        using var body = new MemoryStream();
        response.Content.ReadAsStream().CopyTo(body);

        // ProcessResponse checks the status, the nonce and the hash, and gives the token.
        return request.ProcessResponse(body.ToArray(), out _).AsSignedCms().Encode();
    }
}
