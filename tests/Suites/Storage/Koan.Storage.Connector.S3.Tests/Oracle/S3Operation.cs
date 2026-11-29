namespace Koan.Storage.Connector.S3.Tests.Oracle;

/// <summary>The S3 REST operation the oracle recognized a request as.</summary>
public enum S3Operation
{
    Unsupported = 0,
    ListBuckets,
    CreateBucket,
    HeadBucket,
    DeleteBucket,
    GetBucketLocation,
    ListObjectsV2,
    ListObjectsV1,
    PutObject,
    CopyObject,
    InitiateMultipartUpload,
    UploadPart,
    CompleteMultipartUpload,
    AbortMultipartUpload,
    GetObject,
    HeadObject,
    DeleteObject,

    /// <summary>Refused before dispatch: the bucket was carried in the host name (virtual-hosted style).</summary>
    VirtualHostRejected,
}
