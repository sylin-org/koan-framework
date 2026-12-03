using Koan.Core.Failures;
using Koan.Core.Nodes;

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

    /// <summary>
    /// When a <see cref="RetryScope.Safe"/> call is sent again: <see cref="RetrySchedule.Delay"/> is the wait when the
    /// server named none, <see cref="RetrySchedule.MaxDelay"/> cuts a longer <c>Retry-After</c>, and
    /// <see cref="RetrySchedule.MaxAttempts"/> counts retries after the first send, 0 to 9; it must be stated. Default:
    /// 1 s doubling to 30 s, at most 2 retries. <see cref="RetrySchedule.None"/> turns retry off.
    /// </summary>
    public RetrySchedule Retry { get; init; } = new()
    {
        FirstDelay = TimeSpan.FromSeconds(1),
        MaxDelay = TimeSpan.FromSeconds(30),
        MaxAttempts = 2
    };

    /// <summary>The header the credential is sent in (<c>Authorization</c>, <c>x-api-key</c>), or null for none. It is
    /// sent only to the bound route's origin, and is secret whether or not <see cref="SecretHeaders"/> names it.</summary>
    public string? CredentialHeader { get; init; }

    /// <summary>The scheme written before the credential (<c>Bearer</c>), or null to send the value alone.</summary>
    public string? CredentialScheme { get; init; }

    /// <summary>
    /// Fixed headers sent with every request to the bound route's origin (a vendor's API version, a client header). A
    /// request that sets one itself keeps its own value. Not for secrets: a name that is the credential header or always
    /// secret (<c>Authorization</c>, <c>Proxy-Authorization</c>, <c>Cookie</c>) is refused when the client is created.
    /// </summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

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

    /// <summary>
    /// Reads the wait a server states in a failed response's body rather than in <c>Retry-After</c> (a quota's retry
    /// delay). Asked only when the response carries no <c>Retry-After</c>, with <see cref="HttpFailure.Capture"/> holding
    /// at most <see cref="Redactor.CaptureLimit"/> bytes of the body, redacted. A retry waits no longer than
    /// <see cref="RetrySchedule.MaxDelay"/>, as for the header; a negative wait is none. Null reads none.
    /// </summary>
    public Func<HttpFailure, TimeSpan?>? RetryWait { get; init; }

    /// <summary>Builds the family's exception for a failed call. Null throws an
    /// <see cref="AdapterFailureException"/>.</summary>
    public Func<HttpFailure, AdapterFailureException>? Fail { get; init; }

    /// <summary>
    /// The endpoint is chosen by a user or a document rather than by configuration: redirects are not followed, and a
    /// name that resolves to a loopback, private, link-local or otherwise non-public address is refused before the
    /// connection opens.
    /// </summary>
    public bool UserDirected { get; init; }

    /// <summary>
    /// The most bytes a successful response's body may carry, or null for no bound. A larger body fails the call as
    /// <see cref="AdapterFailureKind.InvalidResponse"/>: at once when its <c>Content-Length</c> says so, otherwise as the
    /// read passes the bound. A failed response is bounded by its capture instead.
    /// </summary>
    public long? MaxResponseBytes { get; init; }

    /// <summary>
    /// The path of a PEM file whose roots are trusted besides the system's (an emulator's per-run <c>ca.pem</c>, a
    /// private endpoint's CA), or null for system trust alone. Only a chain the system rejects is repaired, by
    /// <see cref="RootTrust"/>, reading the file again on each repair; a name mismatch still fails, and validation is
    /// never off.
    /// </summary>
    public string? TrustedRoots { get; init; }
}
