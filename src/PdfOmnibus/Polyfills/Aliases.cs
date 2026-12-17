// The netstandard2.0 build uses PdfOmnibus's own RFC 3161 classes where .NET's are missing: the code names
// .NET's, and on .NET Framework these aliases stand for them.
global using Rfc3161TimestampRequest = PdfOmnibus.Signatures.Rfc3161Request;
global using Rfc3161TimestampToken = PdfOmnibus.Signatures.Rfc3161Token;
global using Rfc3161TimestampTokenInfo = PdfOmnibus.Signatures.Rfc3161TokenInfo;
