using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Scope;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Redis.Runtime;

internal sealed class RedisMappingCodec<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly MappingPlan _mapping;

    internal RedisMappingCodec(IServiceProvider services, string source, MappingPlan mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        if (mapping.Identity.IsGenerated)
            throw new MappingCompilationException(source, typeof(TEntity),
                "Redis keys are application-assigned. Remove Generated() or assign the complete entity key before Save().");
        var scope = services.GetRequiredService<DataScopePlan>().For(typeof(TEntity));
        if (scope.HasLogicalFields || ManagedFieldRegistry.ForType(typeof(TEntity)).Count != 0)
            throw new MappingCompilationException(source, typeof(TEntity),
                "An explicit Redis map cannot preserve framework-managed record fields. Use a separate managed container axis.");
        if (mapping.Container.Namespace.Count > 0)
            throw new MappingCompilationException(source, typeof(TEntity),
                "Redis containers have one name and do not accept Namespace segments.");
        _mapping = mapping;
    }

    internal string MappedContainer => _mapping.Container.Name;
    internal bool IsCompositeIdentity => _mapping.Identity.IsComposite;

    internal JsonObject Create(TEntity entity)
    {
        var document = new JsonObject();
        Apply(document, entity, MappingWriteOperation.Insert);
        return document;
    }

    internal void Apply(JsonObject document, TEntity entity, MappingWriteOperation operation)
    {
        foreach (var value in _mapping.Write(entity, operation).Values)
            Set(document, value.Path, Json(value.Value));
    }

    internal TEntity Read(string json)
    {
        var document = JsonNode.Parse(json) as JsonObject
            ?? throw new JsonException("Redis record must be an object.");
        var values = new List<MappedValue>(_mapping.Bindings.Count);
        foreach (var binding in _mapping.Bindings)
            if (TryGet(document, binding.PhysicalPath, out var token))
                values.Add(new MappedValue(binding.Id, binding.PhysicalPath, binding.Shape, RedisJson.Neutral(token)));
        return _mapping.Hydrate<TEntity>(values);
    }

    internal string Identity(TKey id)
    {
        var values = _mapping.WriteIdentity(id).Values
            .Select(static value => KeyValuePair.Create(value.Path.ToString(), Json(value.Value)));
        return new JsonObject(values).ToJsonString();
    }

    private static void Set(JsonObject root, PhysicalPath path, JsonNode? value)
    {
        var names = new[] { path.Name }.Concat(path.Segments).ToArray();
        var current = root;
        for (var index = 0; index < names.Length - 1; index++)
        {
            if (current[names[index]] is not JsonObject child)
            {
                child = new JsonObject();
                current[names[index]] = child;
            }
            current = child;
        }
        current[names[^1]] = value;
    }

    private static bool TryGet(JsonObject root, PhysicalPath path, out JsonNode? value)
    {
        if (!root.TryGetPropertyValue(path.Name, out var current))
        {
            value = null;
            return false;
        }
        foreach (var segment in path.Segments)
        {
            if (current is not JsonObject obj || !obj.TryGetPropertyValue(segment, out current))
            {
                value = null;
                return false;
            }
        }
        value = current;
        return true;
    }

    private static JsonNode? Json(object? value) => value switch
    {
        null => null,
        JsonNode node => node.DeepClone(),
        DataObject data => new JsonObject(data.Properties.Select(property => KeyValuePair.Create(property.Name, Json(property.Value)))),
        DataArray data => new JsonArray(data.Items.Select(Json).ToArray()),
        byte[] bytes => JsonValue.Create(Convert.ToBase64String(bytes)),
        _ => JsonSerializer.SerializeToNode(value, value.GetType())
    };
}

internal static class RedisJson
{
    internal static object? Neutral(JsonNode? value) => value switch
    {
        null => null,
        JsonObject obj => new DataObject(obj.Select(property => new DataProperty(property.Key, Neutral(property.Value)))),
        JsonArray arr => new DataArray(arr.Select(Neutral)),
        JsonValue scalar => Scalar(scalar),
        _ => throw new InvalidDataException($"Redis returned unsupported JSON node '{value.GetType().Name}'.")
    };

    private static object? Scalar(JsonValue scalar)
    {
        if (scalar.TryGetValue<JsonElement>(out var element))
        {
            return element.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number => element.TryGetInt64(out var integer) ? (object)integer : element.GetDouble(),
                JsonValueKind.String => element.GetString(),
                _ => element.GetRawText()
            };
        }

        return scalar.GetValueKind() switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => scalar.TryGetValue<long>(out var integer) ? (object)integer : scalar.GetValue<double>(),
            JsonValueKind.String => scalar.GetValue<string>(),
            _ => scalar.ToJsonString()
        };
    }
}
