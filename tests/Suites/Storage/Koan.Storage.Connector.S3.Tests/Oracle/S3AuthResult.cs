namespace Koan.Storage.Connector.S3.Tests.Oracle;

/// <summary>
/// The outcome of verifying one request: the mode it used, the verdict, and — on refusal — the HTTP status and S3
/// error code the oracle answers with (the codes Amazon S3 and the AWS Emulator use for the same refusal).
/// </summary>
public sealed record S3AuthResult(
    S3AuthMode Mode,
    S3AuthVerdict Verdict,
    int Status,
    string? ErrorCode,
    string? Message,
    string? ContentSha256)
{
    public bool Accepted => Verdict == S3AuthVerdict.Verified;

    public static S3AuthResult Verified(S3AuthMode mode, string? contentSha256)
        => new(mode, S3AuthVerdict.Verified, 200, null, null, contentSha256);

    public static S3AuthResult Refused(
        S3AuthMode mode,
        S3AuthVerdict verdict,
        int status,
        string errorCode,
        string message,
        string? contentSha256 = null)
        => new(mode, verdict, status, errorCode, message, contentSha256);
}
