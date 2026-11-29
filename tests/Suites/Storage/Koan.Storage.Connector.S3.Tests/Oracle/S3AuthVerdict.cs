namespace Koan.Storage.Connector.S3.Tests.Oracle;

/// <summary>The oracle's independent Signature Version 4 verdict for one request.</summary>
public enum S3AuthVerdict
{
    /// <summary>The signature was recomputed from the request and matched.</summary>
    Verified = 0,
    Anonymous,
    UnknownAccessKey,
    SignatureMismatch,
    Expired,
    MalformedAuthorization,
    WrongRegion,
    RequestTimeTooSkewed,
    UnsignedAmzHeader,
    PayloadHashMismatch,
    MissingContentSha256,
    StreamingPayloadUnsupported,
    ConflictingAuthentication,
    NotEvaluated,
}
