using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Optimization;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Scope;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.CouchDb.Runtime;

/// <summary>
/// The entity as a CouchDB document. The default path serializes the whole entity with System.Text.Json —
/// camelCase properties, framework-managed discriminators injected as top-level fields (so a Mango
/// selector can enforce row isolation), and the temporal encodings every Koan store shares. The
/// store's reserved <c>_id</c> carries the identity; <c>_rev</c> never reaches entity state.
///
/// <para>Explicit maps are refused for now: a declared map must keep framework-managed fields
/// isolated, and CouchDB has no generated-column route to mirror a mapped subtree for row isolation.
/// The refusal names the gap rather than shipping a map that silently loses it.</para>
/// </summary>
internal sealed class CouchDbEntityPlan<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly JsonSerializerOptions _json;
    private readonly string _identityJsonName;

    public CouchDbEntityPlan(IServiceProvider services)
    {
        Optimization = global::Koan.Data.Core.Model.EntityDescriptor.For(typeof(TEntity)).StorageOptimization;
        IdentityName = global::Koan.Data.Core.Model.EntityDescriptor.For(typeof(TEntity)).Identity.Name;
        var scope = services.GetRequiredService<DataScopePlan>().For(typeof(TEntity));
        _hasManaged = scope.HasLogicalFields || ManagedFieldRegistry.ForType(typeof(TEntity)).Count != 0;
        _identityJsonName = JsonNamingPolicy.CamelCase.ConvertName(IdentityName);

        var options = ComparableScalarEncoding.Apply(new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DictionaryKeyPolicy = null,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            PreferredObjectCreationHandling = JsonObjectCreationHandling.Replace,
            AllowOutOfOrderMetadataProperties = true,
        }, scope.Fields);
        options.MakeReadOnly(populateMissingResolver: true);
        _json = options;
    }

    private readonly bool _hasManaged;

    public StorageOptimizationInfo Optimization { get; }
    public string IdentityName { get; }
    public bool SupportsMappingPlans => false;

    public void DemandNoMappingPlan(MappingPlan? mapping, string source)
    {
        if (mapping is null) return;
        throw new MappingCompilationException(source, typeof(TEntity),
            "This CouchDB adapter does not honor explicit mapping plans yet: it cannot keep framework-managed " +
            "row fields isolated under a declared map. Use the default entity mapping on this store.");
    }

    /// <summary>
    /// The storage key framework-managed discriminators live under. CouchDB rejects any top-level
    /// member that starts with an underscore, and managed storage names are underscore-prefixed, so
    /// they ride in a legal <c>koan</c> subdocument on write and are hoisted back on read — the
    /// selector path (<see cref="ManagedFieldPath"/>) reads them there.
    /// </summary>
    internal const string ManagedMember = "koan";

    public static string ManagedFieldPath(string storageName) => $"{ManagedMember}.{storageName}";

    /// <summary>The document body for one entity, without the reserved identity key.</summary>
    public JsonObject Write(TEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var payload = JsonSerializer.SerializeToNode(entity, entity.GetType(), _json) as JsonObject
            ?? throw new InvalidDataException($"CouchDB serialization of '{typeof(TEntity).FullName}' did not produce an object.");
        var identityProp = payload.FirstOrDefault(property =>
            string.Equals(property.Key, _identityJsonName, StringComparison.OrdinalIgnoreCase));
        if (identityProp.Key is null)
        {
            throw new InvalidDataException(
                $"CouchDB could not locate identity '{IdentityName}' while serializing '{typeof(TEntity).FullName}'.");
        }
        var body = new JsonObject();
        foreach (var property in payload)
        {
            if (string.Equals(property.Key, "_rev", StringComparison.Ordinal)) continue;
            if (string.Equals(property.Key, identityProp.Key, StringComparison.Ordinal)) continue;
            body[property.Key] = property.Value?.DeepClone();
        }
        HoistUnderscoreMembers(body);
        return body;
    }

    private static void HoistUnderscoreMembers(JsonObject body)
    {
        var reserved = body
            .Where(static property => property.Key.StartsWith("_", StringComparison.Ordinal))
            .Select(static property => property.Key)
            .ToArray();
        if (reserved.Length == 0) return;
        if (!body.TryGetPropertyValue(ManagedMember, out var existingKoan) || existingKoan is not JsonObject koan)
        {
            koan = new JsonObject();
            body[ManagedMember] = koan;
        }
        foreach (var key in reserved)
        {
            body.TryGetPropertyValue(key, out var value);
            body.Remove(key);
            koan[key] = value;
        }
    }

    public TEntity Read(JsonObject document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var payload = (JsonObject)document.DeepClone();
        if (payload.TryGetPropertyValue(Infrastructure.Constants.Storage.Identity, out var identity))
        {
            payload.Remove(Infrastructure.Constants.Storage.Identity);
            payload[_identityJsonName] = identity;
        }
        payload.Remove(Infrastructure.Constants.Storage.Rev);
        if (payload.TryGetPropertyValue(ManagedMember, out var koanNode) && koanNode is JsonObject koan)
        {
            payload.Remove(ManagedMember);
            foreach (var property in koan.ToArray())
            {
                koan.Remove(property.Key);
                payload[property.Key] = property.Value;
            }
        }
        return (TEntity)EntityJsonSerialization.Materialize(payload, typeof(TEntity), _json);
    }

    /// <summary>The identity as the store's <c>_id</c> string, in a lossless invariant form.</summary>
    public string IdentityId(TKey id)
    {
        ArgumentNullException.ThrowIfNull(id);
        var key = DocumentValueConversion.ToStringInvariant(id);
        if (string.IsNullOrEmpty(key))
            throw new ArgumentException("CouchDB document _id cannot be empty.", nameof(id));
        return key;
    }

    public string IdentityId(TEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return IdentityId(entity.Id);
    }

    public TKey ParseIdentity(string id) =>
        (TKey)DocumentValueConversion.ToClr(id, typeof(TKey));

    /// <summary>The guard a scoped write must satisfy, evaluated on the stored document.</summary>
    public bool MatchesWriteGuard(JsonObject stored)
    {
        var guard = ManagedFieldWriteScope.Current;
        if (guard is null || guard.Count == 0) return true;
        foreach (var pair in guard)
        {
            JsonNode? actualNode = null;
            if (stored.TryGetPropertyValue(ManagedMember, out var koanNode) &&
                koanNode is JsonObject koan &&
                koan.TryGetPropertyValue(pair.Key, out var nested))
            {
                actualNode = nested;
            }
            else if (stored.TryGetPropertyValue(pair.Key, out var direct))
            {
                actualNode = direct;
            }

            if (!JsonNodeEquals(actualNode, pair.Value)) return false;
        }
        return true;
    }

    private bool JsonNodeEquals(JsonNode? actualNode, object? expected)
    {
        if (actualNode is null && expected is null) return true;
        if (actualNode is null || expected is null) return false;
        var expectedNode = expected as JsonNode
            ?? JsonSerializer.SerializeToNode(ComparableScalarEncoding.EncodeComparand(expected), _json);
        if (JsonNode.DeepEquals(actualNode, expectedNode)) return true;

        var actualString = ScalarString(actualNode);
        var expectedString = Convert.ToString(expected, CultureInfo.InvariantCulture);
        return actualString is not null && string.Equals(actualString, expectedString, StringComparison.Ordinal);
    }

    private static string? ScalarString(JsonNode node) => node.GetValueKind() switch
    {
        JsonValueKind.String => node.GetValue<string>(),
        JsonValueKind.True => "True",
        JsonValueKind.False => "False",
        JsonValueKind.Number => node.ToJsonString(),
        _ => null
    };
}

/// <summary>Conversions between the store's JSON values and CLR forms, without a driver to lean on.</summary>
internal static class DocumentValueConversion
{
    public static string ToStringInvariant(object value) => value switch
    {
        string s => s,
        Guid g => g.ToString("D"),
        IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString() ?? throw new InvalidOperationException(
            $"The identity value '{value}' has no invariant string form for CouchDB _id.")
    };

    public static object ToClr(string id, Type type)
    {
        var value = Nullable.GetUnderlyingType(type) ?? type;
        if (value == typeof(string)) return id;
        if (value == typeof(Guid)) return Guid.Parse(id);
        return Convert.ChangeType(id, value, System.Globalization.CultureInfo.InvariantCulture);
    }
}
