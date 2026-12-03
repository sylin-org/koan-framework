namespace Koan.Core.Failures;

/// <summary>
/// A store or provider refused or failed a call, classified from its native code (ARCH-0151, core layer 5.8). It
/// carries what every caller can act on without knowing the store: the <see cref="Meaning"/> (the core
/// <see cref="Kind"/> and, where a family refines it, the family's kind), the <see cref="NativeCode"/> it came from,
/// whether repeating the call is safe, how long the store asked the caller to wait, and the node that failed.
/// </summary>
/// <remarks>
/// A family refines a failure through <see cref="FailureMeaning.FamilyKind"/> (its own enum over the core kinds, as a
/// <see cref="FailureMap"/> classifies it) and derives no exception of its own. The message is the producer's corrective
/// sentence: it must not contain a credential, a request header value, or the store's raw response.
/// </remarks>
public class AdapterFailureException : Exception
{
    /// <summary>Creates a classified adapter failure.</summary>
    /// <param name="meaning">What the failure means: a core kind (converted implicitly), or a core kind refined by the
    /// family's kind.</param>
    /// <param name="nativeCode">The store's own code the kind was classified from, or null when it gave none.</param>
    /// <param name="retrySafe">Whether repeating this call is safe: the kind permits it and the call is declared
    /// safe to repeat. Only the producer knows both.</param>
    /// <param name="message">The corrective message.</param>
    /// <param name="retryAfter">How long the store asked the caller to wait, when it said; negative becomes zero.</param>
    /// <param name="innerException">The native exception, when there is one.</param>
    /// <param name="nodeId">The id of the node that failed, when the producer knows it.</param>
    public AdapterFailureException(
        FailureMeaning meaning,
        string? nativeCode,
        bool retrySafe,
        string message,
        TimeSpan? retryAfter = null,
        Exception? innerException = null,
        string? nodeId = null)
        : base(message, innerException)
    {
        Meaning = meaning;
        NodeId = string.IsNullOrWhiteSpace(nodeId) ? null : nodeId.Trim();
        NativeCode = string.IsNullOrWhiteSpace(nativeCode) ? null : nativeCode.Trim();
        RetrySafe = retrySafe;
        RetryAfter = retryAfter is { } wait && wait < TimeSpan.Zero ? TimeSpan.Zero : retryAfter;
    }

    /// <summary>What the failure means: the core kind, and the family's kind where the family refines it.</summary>
    public FailureMeaning Meaning { get; }

    /// <summary>The core kind of the failure (<see cref="Meaning"/>'s).</summary>
    public AdapterFailureKind Kind => Meaning.Kind;

    /// <summary>The id of the node that failed, or null when the producer did not know it.</summary>
    public string? NodeId { get; }

    /// <summary>The store's own code, or null when it gave none.</summary>
    public string? NativeCode { get; }

    /// <summary>Whether repeating this call is safe.</summary>
    public bool RetrySafe { get; }

    /// <summary>How long the store asked the caller to wait before trying again, when it said so.</summary>
    public TimeSpan? RetryAfter { get; }
}
