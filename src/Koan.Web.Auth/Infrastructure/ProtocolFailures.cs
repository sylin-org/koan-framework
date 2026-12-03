using Koan.Core.Failures;
using Microsoft.AspNetCore.Authentication;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Koan.Web.Auth.Infrastructure;

/// <summary>
/// The one protocol failure map (ARCH-0151, core layer 5.8): what an OAuth 2 or OIDC error code, or a failed exchange
/// with a provider, means as an <see cref="AdapterFailureKind"/>, and what that kind means to the person signing in as a
/// <see cref="SignInFailure"/>. The seeded schemes' remote failure and a connector's own exchanges classify through it; a
/// connector adds its SDK's codes as data (<see cref="With{TException}"/>), never by matching codes itself.
/// </summary>
/// <remarks>
/// The codes are the protocol's own (RFC 6749 §4.1.2.1 and §5.2, RFC 9126, RFC 9449). ASP.NET's maintained handlers
/// carry a provider's code in the exception's <c>Data["error"]</c>; a connection that failed is unreachable, and one
/// that ran out of time timed out. A failure the back-channel already classified (<see cref="AdapterFailureException"/>)
/// keeps its meaning.
/// </remarks>
public static class ProtocolFailures
{
    /// <summary>The protocol's error codes and what each means.</summary>
    public static IReadOnlyList<(string NativeCode, FailureMeaning Meaning)> Codes { get; } =
    [
        ("access_denied", AdapterFailureKind.Forbidden),
        ("invalid_request", AdapterFailureKind.InvalidRequest),
        ("unauthorized_client", AdapterFailureKind.InvalidRequest),
        ("unsupported_response_type", AdapterFailureKind.InvalidRequest),
        ("unsupported_grant_type", AdapterFailureKind.InvalidRequest),
        ("invalid_scope", AdapterFailureKind.InvalidRequest),
        ("invalid_request_uri", AdapterFailureKind.InvalidRequest),
        ("invalid_request_object", AdapterFailureKind.InvalidRequest),
        ("invalid_dpop_proof", AdapterFailureKind.InvalidRequest),
        ("invalid_client", AdapterFailureKind.Unauthenticated),
        ("invalid_grant", new FailureMeaning(AdapterFailureKind.Unauthenticated, ProtocolFailureKind.GrantRejected)),
        ("server_error", AdapterFailureKind.Overloaded),
        ("temporarily_unavailable", AdapterFailureKind.Overloaded),
    ];

    /// <summary>The map of the protocol's codes, of the maintained handlers' exceptions, and of a failed connection.</summary>
    public static FailureMap Map { get; } = Exceptions(new FailureMap([.. Codes]));

    /// <summary>
    /// The map with a connector SDK's exception <typeparamref name="TException"/>, whose codes are the protocol's and
    /// <paramref name="sdkCodes"/>.
    /// </summary>
    public static FailureMap With<TException>(Func<TException, IEnumerable<string>> readCodes, params (string NativeCode, FailureMeaning Meaning)[] sdkCodes)
        where TException : Exception
        => Exceptions(new FailureMap([.. Codes]).For(readCodes, [.. Codes, .. sdkCodes]));

    /// <summary>
    /// What <paramref name="failure"/> means: an <see cref="AdapterFailureException"/>'s own meaning anywhere in its chain,
    /// else <paramref name="map"/>'s (the protocol map when none is given).
    /// </summary>
    public static FailureMeaning Classify(Exception failure, FailureMap? map = null)
    {
        ArgumentNullException.ThrowIfNull(failure);
        for (var current = failure; current is not null; current = current.InnerException)
        {
            if (current is AdapterFailureException classified) return classified.Meaning;
        }
        return (map ?? Map).Classify(failure, out _);
    }

    /// <summary>
    /// What a failure of kind <paramref name="kind"/> means to the person signing in: a refusal is
    /// <see cref="SignInFailure.AccessDenied"/>; a provider that could not be reached, timed out, was limiting or unable to
    /// serve, or answered unreadably is <see cref="SignInFailure.ProviderUnreachable"/>; a kind the map could not name is
    /// <paramref name="unknown"/>; anything else is <see cref="SignInFailure.Failed"/>.
    /// </summary>
    public static SignInFailure SignIn(AdapterFailureKind kind, SignInFailure unknown = SignInFailure.Failed) => kind switch
    {
        AdapterFailureKind.Forbidden => SignInFailure.AccessDenied,
        AdapterFailureKind.Unreachable or AdapterFailureKind.Timeout or AdapterFailureKind.RateLimited
            or AdapterFailureKind.Overloaded or AdapterFailureKind.InvalidResponse or AdapterFailureKind.Transient
            => SignInFailure.ProviderUnreachable,
        AdapterFailureKind.Unknown => unknown,
        _ => SignInFailure.Failed,
    };

    // The exceptions every map knows, after any SDK type: the maintained handlers' (their code in Data["error"]), a
    // failed connection, and a call that ran out of time.
    private static FailureMap Exceptions(FailureMap map) => map
        .For<AuthenticationFailureException>(DataCode, [.. Codes])
        .For<OpenIdConnectProtocolException>(DataCode, [.. Codes])
        .For<HttpRequestException>(AdapterFailureKind.Unreachable)
        .For<TimeoutException>(AdapterFailureKind.Timeout);

    private static IEnumerable<string> DataCode(Exception failure)
        => failure.Data["error"] is string code ? [code] : [];
}

/// <summary>The auth layer's refinements over <see cref="AdapterFailureKind"/>.</summary>
public enum ProtocolFailureKind
{
    /// <summary>The provider refused the grant (<c>invalid_grant</c>): the code or refresh token is spent, expired or revoked.</summary>
    GrantRejected,
}
