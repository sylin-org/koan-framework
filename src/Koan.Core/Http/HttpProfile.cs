using Koan.Core.Failures;

namespace Koan.Core.Http;

/// <summary>
/// What an <see cref="AdapterHttp"/> needs to know about the calls it makes (ARCH-0151, core layer 5.5): the timeout,
/// the retry bounds, where the credential goes, which headers and query keys are secret, what the server's failures
/// mean, and whether the endpoint is directed by a user. A plain value: an adapter declares one, and a component that is
/// not an adapter can pass one too.
/// </summary>
public sealed record HttpProfile
{
    /// <summary>The longest one call may take, retry waits included. There is no call without one.</summary>
    public required TimeSpan Timeout { get; init; }

    /// <summary>Sends per call including the first, 1 to 10 (default 3). 1 turns retry off.</summary>
    public int MaxAttempts { get; init; } = 3;

    /// <summary>The first wait when the server named none (default 1 s); it doubles per retry.</summary>
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest single wait (default 30 s); a longer <c>Retry-After</c> is cut to it.</summary>
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The header the credential is sent in (<c>Authorization</c>, <c>x-api-key</c>), or null for none. It is
    /// sent only to the bound route's origin, and is secret whether or not <see cref="SecretHeaders"/> names it.</summary>
    public string? CredentialHeader { get; init; }

    /// <summary>The scheme written before the credential (<c>Bearer</c>), or null to send the value alone.</summary>
    public string? CredentialScheme { get; init; }

    /// <summary>Request headers whose values never reach a capture. <c>Authorization</c>, <c>Proxy-Authorization</c>
    /// and <c>Cookie</c> always count.</summary>
    public IReadOnlyList<string> SecretHeaders { get; init; } = [];

    /// <summary>Query parameters whose values never reach a capture.</summary>
    public IReadOnlyList<string> SecretQueryKeys { get; init; } = [];

    /// <summary>
    /// What the server's failures mean. A failed response is classified by each code <see cref="ReadCodes"/> finds in
    /// its body, then by its status as decimal text, then by the core meaning of the status. Null uses the core meaning.
    /// </summary>
    public FailureMap? Failures { get; init; }

    /// <summary>Reads the server's own error codes from a failed response's body (at most
    /// <see cref="Redactor.CaptureLimit"/> bytes), most specific first. Null reads none.</summary>
    public Func<string, IEnumerable<string>>? ReadCodes { get; init; }

    /// <summary>Builds the family's exception for a failed call. Null throws an
    /// <see cref="AdapterFailureException"/>.</summary>
    public Func<HttpFailure, AdapterFailureException>? Fail { get; init; }

    /// <summary>
    /// The endpoint is chosen by a user or a document rather than by configuration: redirects are not followed, and a
    /// name that resolves to a loopback, private, link-local or otherwise non-public address is refused before the
    /// connection opens.
    /// </summary>
    public bool UserDirected { get; init; }
}
