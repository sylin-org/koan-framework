namespace Koan.Storage.Connector.S3.Tests.Oracle;

/// <summary>An object held by the oracle: bytes, content type, the S3 entity tag (unquoted), last-modified time, and the
/// <c>x-amz-meta-koan-name</c> user metadata a PutObject carried.</summary>
public sealed record S3StoredObject(byte[] Data, string ContentType, string ETag, DateTimeOffset LastModified, string? GivenName = null)
{
    public string QuotedETag => "\"" + ETag + "\"";
}
