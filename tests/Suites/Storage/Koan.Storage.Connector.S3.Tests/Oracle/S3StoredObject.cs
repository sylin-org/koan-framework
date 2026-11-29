namespace Koan.Storage.Connector.S3.Tests.Oracle;

/// <summary>An object held by the oracle: bytes, content type, the S3 entity tag (unquoted), and last-modified time.</summary>
public sealed record S3StoredObject(byte[] Data, string ContentType, string ETag, DateTimeOffset LastModified)
{
    public string QuotedETag => "\"" + ETag + "\"";
}
