using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Koan.Core.Json;

/// <summary>
/// Canonical <see cref="System.Text.Json"/> options factories for Koan wire and admission serialization.
/// </summary>
public static class KoanJson
{
    /// <summary>Frozen default wire options (identical to <see cref="JsonDefaults.Options"/>).</summary>
    public static JsonSerializerOptions WireOptions => JsonDefaults.Options;

    /// <summary>
    /// Creates a fresh, mutable <see cref="JsonSerializerOptions"/> configured with Koan's standard wire rules
    /// so callers (Web, MCP, adapters) can add domain converters/modifiers before freezing.
    /// </summary>
    public static JsonSerializerOptions CreateWireOptions()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(KoanJsonModifiers.ApplyBase);

        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DictionaryKeyPolicy = null,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            ReferenceHandler = ReferenceHandler.IgnoreCycles,
            AllowOutOfOrderMetadataProperties = true,
            PreferredObjectCreationHandling = JsonObjectCreationHandling.Replace,
            TypeInfoResolver = resolver,
        };
        options.Converters.Add(new KoanEnumJsonConverterFactory(allowIntegerValues: true));
        options.Converters.Add(KoanAdditiveCollectionConverterFactory.Instance);
        return options;
    }

    /// <summary>
    /// Creates a mutable <see cref="JsonSerializerOptions"/> for patch/input admission: camelCase properties,
    /// exact dictionary keys, <see cref="JsonIgnoreCondition.Never"/>, strict named-only enums
    /// (<c>allowIntegerValues: false</c>), additive collections, and NO private-setter restoration.
    /// </summary>
    public static JsonSerializerOptions CreateAdmissionOptions()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(KoanJsonModifiers.ApplyBase);

        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DictionaryKeyPolicy = null,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            AllowOutOfOrderMetadataProperties = true,
            PreferredObjectCreationHandling = JsonObjectCreationHandling.Replace,
            TypeInfoResolver = resolver,
        };
        options.Converters.Add(new KoanEnumJsonConverterFactory(allowIntegerValues: false));
        options.Converters.Add(KoanAdditiveCollectionConverterFactory.Instance);
        return options;
    }
}
