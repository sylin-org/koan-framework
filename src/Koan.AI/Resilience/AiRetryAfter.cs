using System.Globalization;

namespace Koan.AI.Resilience;

/// <summary>
/// Reads the wait a provider asked for from a response: <c>Retry-After</c> as delta-seconds or an HTTP-date, then the
/// <c>retry-after-ms</c> extension. Dates in the past mean "now" (zero).
/// </summary>
internal static class AiRetryAfter
{
    /// <summary>Returns the requested wait, or null when the response named none.</summary>
    public static TimeSpan? Read(HttpResponseMessage response, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(response);

        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta)
        {
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        }

        if (header?.Date is { } date)
        {
            var wait = date - now;
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }

        if (response.Headers.TryGetValues(AiResilienceConstants.Headers.RetryAfterMilliseconds, out var values))
        {
            foreach (var value in values)
            {
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var milliseconds) &&
                    milliseconds >= 0 &&
                    milliseconds < TimeSpan.MaxValue.TotalMilliseconds)
                {
                    return TimeSpan.FromMilliseconds(milliseconds);
                }
            }
        }

        return null;
    }

    /// <summary>Parses a protobuf-duration string such as <c>30s</c> or <c>1.5s</c> (Gemini's <c>RetryInfo.retryDelay</c>).</summary>
    public static TimeSpan? ParseDuration(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (!trimmed.EndsWith(AiResilienceConstants.Json.SecondsSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return double.TryParse(trimmed[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
               seconds >= 0 &&
               seconds < TimeSpan.MaxValue.TotalSeconds
            ? TimeSpan.FromSeconds(seconds)
            : null;
    }
}
