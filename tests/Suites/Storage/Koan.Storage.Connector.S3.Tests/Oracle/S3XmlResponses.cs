using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Koan.Storage.Connector.S3.Tests.Oracle;

/// <summary>S3 REST XML bodies, in the shapes and element names the S3 API reference documents.</summary>
public static class S3XmlResponses
{
    public const string ContentType = "application/xml";
    public const string ListTimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    public static readonly XNamespace S3Namespace = "http://s3.amazonaws.com/doc/2006-03-01/";

    /// <summary>An S3 error document (no namespace, as S3 sends it).</summary>
    public static byte[] Error(string code, string message, string requestId, IEnumerable<(string Name, string? Value)> details)
    {
        var error = new XElement("Error", new XElement("Code", code), new XElement("Message", message));
        foreach (var (name, value) in details)
        {
            if (value is not null) error.Add(new XElement(name, value));
        }

        error.Add(new XElement("RequestId", requestId), new XElement("HostId", requestId));
        return Serialize(error);
    }

    public static byte[] LocationConstraint(string region)
        => Serialize(new XElement(S3Namespace + "LocationConstraint", string.Equals(region, "us-east-1", StringComparison.Ordinal) ? "" : region));

    public static byte[] ListBuckets(IEnumerable<string> buckets)
        => Serialize(new XElement(S3Namespace + "ListAllMyBucketsResult",
            new XElement(S3Namespace + "Owner", new XElement(S3Namespace + "ID", "oracle"), new XElement(S3Namespace + "DisplayName", "oracle")),
            new XElement(S3Namespace + "Buckets", buckets.Select(name => new XElement(S3Namespace + "Bucket",
                new XElement(S3Namespace + "Name", name),
                new XElement(S3Namespace + "CreationDate", DateTimeOffset.UnixEpoch.ToString(ListTimestampFormat, CultureInfo.InvariantCulture)))))));

    public static byte[] InitiateMultipartUpload(string bucket, string key, string uploadId)
        => Serialize(new XElement(S3Namespace + "InitiateMultipartUploadResult",
            new XElement(S3Namespace + "Bucket", bucket),
            new XElement(S3Namespace + "Key", key),
            new XElement(S3Namespace + "UploadId", uploadId)));

    public static byte[] CompleteMultipartUpload(string location, string bucket, string key, string quotedETag)
        => Serialize(new XElement(S3Namespace + "CompleteMultipartUploadResult",
            new XElement(S3Namespace + "Location", location),
            new XElement(S3Namespace + "Bucket", bucket),
            new XElement(S3Namespace + "Key", key),
            new XElement(S3Namespace + "ETag", quotedETag)));

    public static byte[] CopyObject(string quotedETag, DateTimeOffset lastModified)
        => Serialize(new XElement(S3Namespace + "CopyObjectResult",
            new XElement(S3Namespace + "LastModified", lastModified.UtcDateTime.ToString(ListTimestampFormat, CultureInfo.InvariantCulture)),
            new XElement(S3Namespace + "ETag", quotedETag)));

    /// <summary>A ListObjectsV2 page. With <paramref name="urlEncode"/> the key-bearing elements are URL-encoded.</summary>
    public static byte[] ListObjectsV2(
        string bucket,
        string prefix,
        string? delimiter,
        int maxKeys,
        string? continuationToken,
        string? nextContinuationToken,
        string? startAfter,
        bool urlEncode,
        IReadOnlyList<KeyValuePair<string, S3StoredObject>> contents,
        IReadOnlyList<string> commonPrefixes)
    {
        string Encode(string value) => urlEncode ? S3SigV4.UriEncode(value, encodeSlash: false) : value;

        var result = new XElement(S3Namespace + "ListBucketResult",
            new XElement(S3Namespace + "Name", bucket),
            new XElement(S3Namespace + "Prefix", Encode(prefix)),
            new XElement(S3Namespace + "KeyCount", (contents.Count + commonPrefixes.Count).ToString(CultureInfo.InvariantCulture)),
            new XElement(S3Namespace + "MaxKeys", maxKeys.ToString(CultureInfo.InvariantCulture)),
            new XElement(S3Namespace + "IsTruncated", nextContinuationToken is null ? "false" : "true"));
        if (!string.IsNullOrEmpty(delimiter)) result.Add(new XElement(S3Namespace + "Delimiter", Encode(delimiter)));
        if (continuationToken is not null) result.Add(new XElement(S3Namespace + "ContinuationToken", continuationToken));
        if (nextContinuationToken is not null) result.Add(new XElement(S3Namespace + "NextContinuationToken", nextContinuationToken));
        if (startAfter is not null) result.Add(new XElement(S3Namespace + "StartAfter", Encode(startAfter)));
        if (urlEncode) result.Add(new XElement(S3Namespace + "EncodingType", "url"));

        foreach (var (key, stored) in contents)
        {
            result.Add(new XElement(S3Namespace + "Contents",
                new XElement(S3Namespace + "Key", Encode(key)),
                new XElement(S3Namespace + "LastModified", stored.LastModified.UtcDateTime.ToString(ListTimestampFormat, CultureInfo.InvariantCulture)),
                new XElement(S3Namespace + "ETag", stored.QuotedETag),
                new XElement(S3Namespace + "Size", stored.Data.LongLength.ToString(CultureInfo.InvariantCulture)),
                new XElement(S3Namespace + "StorageClass", "STANDARD")));
        }

        foreach (var commonPrefix in commonPrefixes)
        {
            result.Add(new XElement(S3Namespace + "CommonPrefixes", new XElement(S3Namespace + "Prefix", Encode(commonPrefix))));
        }

        return Serialize(result);
    }

    /// <summary>Reads a CompleteMultipartUpload request body into (part number, ETag) pairs; null when malformed.</summary>
    public static IReadOnlyList<(int PartNumber, string ETag)>? ParseCompleteMultipartUpload(byte[] body)
    {
        try
        {
            var document = XDocument.Parse(Encoding.UTF8.GetString(body));
            if (document.Root is null || document.Root.Name.LocalName != "CompleteMultipartUpload") return null;
            var parts = new List<(int, string)>();
            foreach (var part in document.Root.Elements().Where(static element => element.Name.LocalName == "Part"))
            {
                var number = part.Elements().FirstOrDefault(static element => element.Name.LocalName == "PartNumber")?.Value;
                var etag = part.Elements().FirstOrDefault(static element => element.Name.LocalName == "ETag")?.Value;
                if (number is null || etag is null || !int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                {
                    return null;
                }

                parts.Add((parsed, etag.Trim().Trim('"')));
            }

            return parts;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    private static byte[] Serialize(XElement root)
        => Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + root.ToString(SaveOptions.DisableFormatting));
}
