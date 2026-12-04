using System.Globalization;
using System.Text.Json;
using Koan.Core.Failures;
using Koan.Core.Http;

namespace Koan.AI.Connector.Gemini;

/// <summary>
/// Gemini's own failure vocabulary (Ai§2, RA3): the codes Google writes in an error body
/// (<c>{"error":{"code","message","status","details"}}</c>), read most specific first (an <c>ErrorInfo</c> reason, then
/// the status name), what each means, and the wait a <c>RetryInfo</c> detail states, which the retry honours when there
/// is no <c>Retry-After</c> (R16).
/// </summary>
internal static class GeminiFailures
{
    /// <summary>What Google's status names and reasons mean. A status the map does not name means what its HTTP status
    /// means.</summary>
    public static FailureMap Map { get; } = new(
        ("API_KEY_INVALID", AdapterFailureKind.Unauthenticated),
        ("UNAUTHENTICATED", AdapterFailureKind.Unauthenticated),
        ("PERMISSION_DENIED", AdapterFailureKind.Forbidden),
        ("RESOURCE_EXHAUSTED", AdapterFailureKind.RateLimited),
        ("UNAVAILABLE", AdapterFailureKind.Overloaded),
        ("INVALID_ARGUMENT", AdapterFailureKind.InvalidRequest),
        ("FAILED_PRECONDITION", AdapterFailureKind.InvalidRequest),
        ("NOT_FOUND", AdapterFailureKind.NotFound),
        ("DEADLINE_EXCEEDED", AdapterFailureKind.Timeout),
        ("INTERNAL", AdapterFailureKind.Transient));

    /// <summary>The codes in a Google error body, most specific first: each detail's reason, then the status name.
    /// Anything else reads none.</summary>
    /// <param name="body">The failed response's body.</param>
    public static IEnumerable<string> Codes(string body)
    {
        if (Read(body) is not { } error) yield break;
        foreach (var detail in error.Details ?? [])
        {
            if (!string.IsNullOrWhiteSpace(detail.Reason)) yield return detail.Reason;
        }

        if (!string.IsNullOrWhiteSpace(error.Status)) yield return error.Status;
    }

    /// <summary>The wait a <c>RetryInfo</c> detail states (<c>"retryDelay": "21s"</c>), or null when none does.</summary>
    /// <param name="failure">The failed call, its body captured.</param>
    public static TimeSpan? Wait(HttpFailure failure)
        => Wait(failure.Capture);

    /// <summary>The wait in a native Gemini stream error event.</summary>
    public static TimeSpan? Wait(string body)
    {
        foreach (var detail in Read(body)?.Details ?? [])
        {
            if (Duration(detail.RetryDelay) is { } wait) return wait;
        }

        return null;
    }

    /// <summary>The numeric HTTP status embedded in a native Google error envelope.</summary>
    public static System.Net.HttpStatusCode? Status(string body)
    {
        var code = Read(body)?.Code;
        return code is >= 100 and <= 599 ? (System.Net.HttpStatusCode)code.Value : null;
    }

    // A body is one error, or (from a stream that failed before its first event) a list whose first entry is the error.
    private static GeminiFaultBody? Read(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            return body.TrimStart().StartsWith('[')
                ? JsonSerializer.Deserialize(body, GeminiJson.Default.IReadOnlyListGeminiFault)?.FirstOrDefault()?.Error
                : JsonSerializer.Deserialize(body, GeminiJson.Default.GeminiFault)?.Error;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A protobuf duration: seconds with an "s" suffix, fractions allowed ("1.5s").
    private static TimeSpan? Duration(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || !text.EndsWith('s')) return null;
        return double.TryParse(text[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
               seconds >= 0 && seconds < TimeSpan.MaxValue.TotalSeconds
            ? TimeSpan.FromSeconds(seconds)
            : null;
    }
}
