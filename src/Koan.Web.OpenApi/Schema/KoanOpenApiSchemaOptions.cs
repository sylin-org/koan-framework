using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Koan.Core.Json;
using Koan.Data.Core.Polymorphism;

namespace Koan.Web.OpenApi.Schema;

/// <summary>
/// Configures the <see cref="System.Text.Json"/> options consumed by <c>Microsoft.AspNetCore.OpenApi</c>
/// (<c>Microsoft.AspNetCore.Http.Json.JsonOptions</c>) to align generated OpenAPI 3.1 schemas with Koan's
/// canonical STJ wire contract (camelCase properties, exact dictionary keys, string enums,
/// <c>ShouldSerialize&lt;PropName&gt;()</c>, and <c>__koan_type</c> entity polymorphism).
/// </summary>
public static class KoanOpenApiSchemaOptions
{
    /// <summary>Configures <paramref name="json"/> with Koan's STJ wire and schema conventions.</summary>
    public static void Apply(JsonSerializerOptions json)
    {
        ArgumentNullException.ThrowIfNull(json);

        var wire = KoanJson.CreateWireOptions();
        json.PropertyNamingPolicy = wire.PropertyNamingPolicy;
        json.DictionaryKeyPolicy = wire.DictionaryKeyPolicy;
        json.PropertyNameCaseInsensitive = wire.PropertyNameCaseInsensitive;
        json.DefaultIgnoreCondition = wire.DefaultIgnoreCondition;
        json.AllowOutOfOrderMetadataProperties = wire.AllowOutOfOrderMetadataProperties;
        json.PreferredObjectCreationHandling = wire.PreferredObjectCreationHandling;

        if (!json.Converters.Any(static c => c is JsonStringEnumConverter))
        {
            json.Converters.Add(new JsonStringEnumConverter());
        }

        var resolver = json.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver();
        json.TypeInfoResolver = resolver.WithAddedModifier(static typeInfo =>
        {
            KoanJsonModifiers.ApplyBase(typeInfo);
            EntityJsonSerialization.ApplyPolymorphismMetadata(typeInfo);
        });
    }
}
