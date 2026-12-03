using System.Globalization;
using System.Text.Json;

namespace Koan.AI.Resilience;

/// <summary>
/// The vendor error fields extracted from an error body or stream event. Values are raw (not yet redacted); callers
/// redact before anything leaves the resilience seam.
/// </summary>
/// <param name="Type">OpenAI/Anthropic <c>error.type</c>.</param>
/// <param name="Code">OpenAI/GLM <c>error.code</c> (string or number) or Gemini's numeric <c>error.code</c>.</param>
/// <param name="Status">Gemini <c>error.status</c> (for example <c>RESOURCE_EXHAUSTED</c>).</param>
/// <param name="Reason">Gemini <c>error.details[].reason</c> (for example <c>API_KEY_INVALID</c>).</param>
/// <param name="Message">The vendor's <c>error.message</c>, or a bare string <c>error</c>.</param>
/// <param name="RetryDelay">Gemini <c>error.details[].retryDelay</c>, when present.</param>
internal sealed record AiProviderErrorDetail(
    string? Type,
    string? Code,
    string? Status,
    string? Reason,
    string? Message,
    TimeSpan? RetryDelay)
{
    public static readonly AiProviderErrorDetail Empty = new(null, null, null, null, null, null);

    /// <summary>Whether any vendor field was recognised.</summary>
    public bool IsEmpty => Type is null && Code is null && Status is null && Reason is null && Message is null;

    /// <summary>The identifiers the classifier consults, most specific first.</summary>
    public IEnumerable<string> Identifiers()
    {
        if (Reason is not null) yield return Reason;
        if (Code is not null) yield return Code;
        if (Status is not null) yield return Status;
        if (Type is not null) yield return Type;
    }

    /// <summary>The single code a caller sees: the most specific identifier present.</summary>
    public string? PrimaryCode => Reason ?? (Code is { } code && !IsNumeric(code) ? code : null) ?? Status ?? Type ?? Code;

    /// <summary>
    /// Extracts the vendor error from the OpenAI (<c>{error:{message,type,code}}</c>), Anthropic
    /// (<c>{type:"error",error:{type,message}}</c>), and Gemini (<c>{error:{code,message,status,details}}</c>) shapes,
    /// including a Gemini top-level array and a bare string <c>error</c>. Any other or malformed text yields
    /// <see cref="Empty"/>; this method never throws.
    /// </summary>
    public static AiProviderErrorDetail Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                var first = root.EnumerateArray().FirstOrDefault();
                if (first.ValueKind != JsonValueKind.Object)
                {
                    return Empty;
                }

                root = first;
            }

            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty(AiResilienceConstants.Json.Error, out var error))
            {
                return Empty;
            }

            if (error.ValueKind == JsonValueKind.String)
            {
                return Empty with { Message = error.GetString() };
            }

            if (error.ValueKind != JsonValueKind.Object)
            {
                return Empty;
            }

            string? reason = null;
            TimeSpan? retryDelay = null;
            if (error.TryGetProperty(AiResilienceConstants.Json.Details, out var details) &&
                details.ValueKind == JsonValueKind.Array)
            {
                foreach (var detail in details.EnumerateArray())
                {
                    if (detail.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    reason ??= ReadScalar(detail, AiResilienceConstants.Json.Reason);
                    retryDelay ??= ParseDuration(ReadScalar(detail, AiResilienceConstants.Json.RetryDelay));
                }
            }

            return new AiProviderErrorDetail(
                ReadScalar(error, AiResilienceConstants.Json.Type),
                ReadScalar(error, AiResilienceConstants.Json.Code),
                ReadScalar(error, AiResilienceConstants.Json.Status),
                reason,
                ReadScalar(error, AiResilienceConstants.Json.Message),
                retryDelay);
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    private static string? ReadScalar(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => string.IsNullOrWhiteSpace(value.GetString()) ? null : value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }

    /// <summary>Parses a protobuf-duration string such as <c>30s</c> or <c>1.5s</c> (Gemini's <c>RetryInfo.retryDelay</c>).</summary>
    private static TimeSpan? ParseDuration(string? value)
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

    private static bool IsNumeric(string value) => value.All(char.IsAsciiDigit);
}
