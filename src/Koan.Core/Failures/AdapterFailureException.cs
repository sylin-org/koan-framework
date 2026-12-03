namespace Koan.Core.Failures;

/// <summary>
/// A store or provider refused or failed a call, classified from its native code (ARCH-0151, core layer 5.8). It
/// carries what every caller can act on without knowing the store: the <see cref="Kind"/>, the
/// <see cref="NativeCode"/> it came from, whether repeating the call is safe, and how long the store asked the caller
/// to wait.
/// </summary>
/// <remarks>
/// A family derives its own exception from this one to keep its vocabulary and the detail only it can state. The
/// message is the producer's corrective sentence: it must not contain a credential, a request header value, or the
/// store's raw response.
/// </remarks>
public class AdapterFailureException : Exception
{
    /// <summary>Creates a classified adapter failure.</summary>
    /// <param name="kind">What the failure means.</param>
    /// <param name="nativeCode">The store's own code the kind was classified from, or null when it gave none.</param>
    /// <param name="retrySafe">Whether repeating this call is safe: the kind permits it and the call is declared
    /// safe to repeat. Only the producer knows both.</param>
    /// <param name="message">The corrective message.</param>
    /// <param name="retryAfter">How long the store asked the caller to wait, when it said; negative becomes zero.</param>
    /// <param name="innerException">The native exception, when there is one.</param>
    public AdapterFailureException(
        AdapterFailureKind kind,
        string? nativeCode,
        bool retrySafe,
        string message,
        TimeSpan? retryAfter = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
        NativeCode = string.IsNullOrWhiteSpace(nativeCode) ? null : nativeCode.Trim();
        RetrySafe = retrySafe;
        RetryAfter = retryAfter is { } wait && wait < TimeSpan.Zero ? TimeSpan.Zero : retryAfter;
    }

    /// <summary>What the failure means.</summary>
    public AdapterFailureKind Kind { get; }

    /// <summary>The store's own code, or null when it gave none.</summary>
    public string? NativeCode { get; }

    /// <summary>Whether repeating this call is safe.</summary>
    public bool RetrySafe { get; }

    /// <summary>How long the store asked the caller to wait before trying again, when it said so.</summary>
    public TimeSpan? RetryAfter { get; }
}
