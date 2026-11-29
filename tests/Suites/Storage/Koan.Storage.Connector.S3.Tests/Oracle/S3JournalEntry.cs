namespace Koan.Storage.Connector.S3.Tests.Oracle;

/// <summary>
/// One request as the oracle saw it and answered it: what crossed the wire (method, raw path and query, the
/// <c>Range</c> and <c>x-amz-copy-source</c> headers, the declared payload hash, the body length), how it
/// authenticated and the independent verdict, the operation it was dispatched as, and the status and S3 error code
/// it was answered with.
/// </summary>
public sealed record S3JournalEntry(
    long Sequence,
    string Method,
    string RawPath,
    string RawQuery,
    string? Bucket,
    string? Key,
    S3Operation Operation,
    S3AuthMode AuthMode,
    S3AuthVerdict Verdict,
    int Status,
    string? ErrorCode,
    string? Range,
    string? CopySource,
    string? ContentSha256,
    long BodyLength)
{
    public bool Verified => Verdict == S3AuthVerdict.Verified;

    public bool HasQueryParameter(string name)
        => S3SigV4.ParseQuery(RawQuery).Any(parameter => string.Equals(parameter.Key, name, StringComparison.Ordinal));
}
