using System.Net;
using Koan.Core.Failures;

namespace Koan.Core.Http;

/// <summary>
/// A call through <see cref="AdapterHttp"/> that failed, as the profile's <see cref="HttpProfile.Fail"/> receives it to
/// build the family's exception. Nothing in it carries a secret: <see cref="Capture"/> has already passed through
/// <see cref="Redactor"/>.
/// </summary>
public sealed record HttpFailure
{
    /// <summary>The meaning, classified from the response's codes and status through the profile's map.</summary>
    public required FailureMeaning Meaning { get; init; }

    /// <summary>The core kind of <see cref="Meaning"/>.</summary>
    public AdapterFailureKind Kind => Meaning.Kind;

    /// <summary>The response status, or null when no response arrived (a connection failure or the timeout).</summary>
    public HttpStatusCode? Status { get; init; }

    /// <summary>The native code the meaning came from (a vendor code, or the status), or null when none was read.</summary>
    public string? NativeCode { get; init; }

    /// <summary>Whether repeating the call is safe: its kind is transient and the call was declared
    /// <see cref="RetryScope.Safe"/>.</summary>
    public bool RetrySafe { get; init; }

    /// <summary>The wait the server asked for (<c>Retry-After</c> or <c>retry-after-ms</c>), when it said.</summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>How many times the call was sent, retries included (at least 1).</summary>
    public int Attempts { get; init; } = 1;

    /// <summary>
    /// At most <see cref="Redactor.CaptureLimit"/> bytes of the failed response, with the profile's secret headers and
    /// query keys and every key-shaped token removed, on one line. Null when the response had no body, no response
    /// arrived, or the call was marked never captured.
    /// </summary>
    public string? Capture { get; init; }
}
