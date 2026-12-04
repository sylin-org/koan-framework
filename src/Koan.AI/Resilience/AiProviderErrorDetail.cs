using System.Text.Json;

namespace Koan.AI.Resilience;

/// <summary>A bounded diagnostic message read from a generic JSON error envelope. Native codes and provider
/// metadata come from the adapter's declared readers.</summary>
internal sealed record AiProviderErrorDetail(string? Message, bool IsError)
{
    public static readonly AiProviderErrorDetail Empty = new(null, false);

    /// <summary>Reads only the diagnostic message; malformed and provider-specific fields are ignored.</summary>
    public static AiProviderErrorDetail Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Empty;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                var first = root.EnumerateArray().FirstOrDefault();
                if (first.ValueKind != JsonValueKind.Object) return Empty;
                root = first;
            }
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var error))
            {
                if (error.ValueKind == JsonValueKind.String) return new(error.GetString(), true);
                if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var message) &&
                    message.ValueKind == JsonValueKind.String) return new(message.GetString(), true);
                if (error.ValueKind == JsonValueKind.Object) return new(null, true);
            }
            return Empty;
        }
        catch (JsonException) { return Empty; }
    }
}
