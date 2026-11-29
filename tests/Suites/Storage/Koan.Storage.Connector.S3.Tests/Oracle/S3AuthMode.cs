namespace Koan.Storage.Connector.S3.Tests.Oracle;

/// <summary>How a request presented its identity to the oracle.</summary>
public enum S3AuthMode
{
    /// <summary>No <c>Authorization</c> header and no <c>X-Amz-Algorithm</c> query parameter.</summary>
    Anonymous = 0,

    /// <summary><c>Authorization: AWS4-HMAC-SHA256 Credential=..., SignedHeaders=..., Signature=...</c>.</summary>
    Header = 1,

    /// <summary>Query-string (presigned URL) authentication: <c>X-Amz-Algorithm</c>, <c>X-Amz-Signature</c>, ....</summary>
    Presigned = 2,

    /// <summary>The request never reached authentication (for example a virtual-hosted-style host).</summary>
    NotEvaluated = 3,
}
