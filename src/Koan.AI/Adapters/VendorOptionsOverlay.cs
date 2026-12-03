using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Core.Failures;

namespace Koan.AI.Adapters;

/// <summary>
/// Lays a caller's vendor options over the payload an adapter built (Ai§5 T6): a value replaces the member of the same
/// name, an object over an object merges member by member, and a null removes the member. A protected key (the model,
/// the stream switch, or one the adapter names) is the layer's to set, so naming it is refused before anything is sent.
/// </summary>
public static class VendorOptionsOverlay
{
    /// <summary>The keys every adapter protects: the request names its model, and the verb decides whether it streams.</summary>
    public static IReadOnlyList<string> Protected { get; } = ["model", "stream"];

    /// <summary>Lays <paramref name="vendor"/> over <paramref name="payload"/>.</summary>
    /// <param name="payload">The payload the adapter built; changed in place.</param>
    /// <param name="vendor">The caller's vendor options, or null.</param>
    /// <param name="provider">The provider id a refusal names.</param>
    /// <param name="protectedKeys">Keys the adapter protects beyond <see cref="Protected"/>.</param>
    /// <exception cref="AdapterFailureException">A vendor option names a protected key (<see cref="AdapterFailureKind.InvalidRequest"/>).</exception>
    public static void Apply(
        JsonObject payload,
        IEnumerable<KeyValuePair<string, JsonElement>>? vendor,
        string provider,
        params IReadOnlyList<string> protectedKeys)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (vendor is null) return;

        foreach (var (key, value) in vendor)
        {
            if (Protected.Contains(key, StringComparer.Ordinal) || protectedKeys.Contains(key, StringComparer.Ordinal))
            {
                throw new AdapterFailureException(
                    AdapterFailureKind.InvalidRequest,
                    nativeCode: null,
                    retrySafe: false,
                    $"The vendor option '{key}' is set by Koan for '{provider}' and cannot be overridden. " +
                    "Name the model on the request, and choose streaming by calling the stream verb.",
                    nodeId: Resilience.AiFailure.NodeIdOf(provider));
            }

            Lay(payload, key, value);
        }
    }

    private static void Lay(JsonObject target, string key, JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            target.Remove(key);
            return;
        }

        if (value.ValueKind == JsonValueKind.Object && target[key] is JsonObject existing)
        {
            foreach (var member in value.EnumerateObject()) Lay(existing, member.Name, member.Value);
            return;
        }

        target[key] = JsonNode.Parse(value.GetRawText());
    }
}
