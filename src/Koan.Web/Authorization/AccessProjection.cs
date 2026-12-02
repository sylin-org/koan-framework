using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.Web.Infrastructure;

namespace Koan.Web.Authorization;

/// <summary>
/// SEC-0004 (§C) — the well-known keys for the per-row capability projection (the <c>can:[]</c> manifest, the
/// honesty counterweight to allow-by-default). A surface opts a request INTO the projection (REST via
/// <c>?access=true</c>, the MCP edge by default) and reads the computed manifest back to render it in its own
/// idiom — one computation in the shared endpoint, two faces.
/// </summary>
public static class AccessProjection
{
    /// <summary>Context item a surface sets to opt a request INTO the per-row projection (the MCP edge sets it by
    /// default; REST sets it from <c>?access=true</c>). Presence is the opt-in; the value is unused.</summary>
    public const string RequestKey = "Koan.Access.Project";

    /// <summary>Context item the endpoint writes the computed manifest to (id → <c>{ can }</c>), for a surface to
    /// render — the REST <c>access</c> sidecar and the MCP tool-result <c>access</c> metadata both read it.</summary>
    public const string ManifestKey = "Koan.Access.Manifest";

    /// <summary>The REST query toggle (<c>?access=true</c>) that opts a collection response into the <c>access</c>
    /// sidecar. Mirrors the existing <c>?all=true</c> boolean toggle, and is decoupled from <c>?with=</c>
    /// relationship expansion (which is gated separately by <c>AllowRelationshipExpansion</c>).</summary>
    public const string QueryToggle = "access";

    internal static object Wrap(object payload, Dictionary<string, object> manifest)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var payloadType = payload.GetType();
        if (payloadType.IsValueType)
        {
            return new ValueAccessEnvelope(payload, payloadType, manifest);
        }

        return Activator.CreateInstance(typeof(Envelope<>).MakeGenericType(payloadType), payload, manifest)!;
    }

    private sealed record Envelope<T>(
        [property: JsonPropertyName("items")] T Items,
        [property: JsonPropertyName("access")] Dictionary<string, object> Access) : IWrappedPayload
    {
        [JsonIgnore]
        object? IWrappedPayload.Inner => Items;

        object IWrappedPayload.Rewrap(object? transformed)
            => transformed is null ? new Envelope<object?>(null, Access) : Wrap(transformed, Access);
    }

    [JsonConverter(typeof(ValueAccessEnvelopeConverter))]
    private sealed class ValueAccessEnvelope(object items, Type itemsType, Dictionary<string, object> access) : IWrappedPayload
    {
        public object Items { get; } = items;
        public Type ItemsType { get; } = itemsType;
        public Dictionary<string, object> Access { get; } = access;

        object? IWrappedPayload.Inner => Items;

        object IWrappedPayload.Rewrap(object? transformed)
            => transformed is null ? new Envelope<object?>(null, Access) : Wrap(transformed, Access);
    }

    private sealed class ValueAccessEnvelopeConverter : JsonConverter<ValueAccessEnvelope>
    {
        public ValueAccessEnvelopeConverter() { }

        public override ValueAccessEnvelope Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => throw new NotSupportedException("Access envelopes are outbound-only response wrappers.");

        public override void Write(Utf8JsonWriter writer, ValueAccessEnvelope value, JsonSerializerOptions options)
        {
            var ignoreNull = options.DefaultIgnoreCondition is JsonIgnoreCondition.WhenWritingNull or JsonIgnoreCondition.WhenWritingDefault;
            writer.WriteStartObject();
            if (value.Items is not null || !ignoreNull)
            {
                writer.WritePropertyName("items");
                JsonSerializer.Serialize(writer, value.Items, value.ItemsType, options);
            }
            if (value.Access is not null || !ignoreNull)
            {
                writer.WritePropertyName("access");
                JsonSerializer.Serialize(writer, value.Access, options);
            }
            writer.WriteEndObject();
        }
    }
}
