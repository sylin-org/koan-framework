using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Scope;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Redis.Runtime;

internal sealed class RedisEntityPlan<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly MappingPlan? _mapping;
    private readonly IReadOnlyList<DataScopeField> _scopeFields;

    internal RedisEntityPlan(IServiceProvider services, string source, MappingPlan? mapping)
    {
        _mapping = mapping;
        if (mapping?.Identity.IsGenerated == true)
            throw new MappingCompilationException(source, typeof(TEntity),
                "Redis keys are application-assigned. Remove Generated() or assign the complete entity key before Save().");
        var scope = services.GetRequiredService<DataScopePlan>().For(typeof(TEntity));
        _scopeFields = scope.Fields;
        if (mapping is not null && (scope.HasLogicalFields || ManagedFieldRegistry.ForType(typeof(TEntity)).Count != 0))
            throw new MappingCompilationException(source, typeof(TEntity),
                "An explicit Redis map cannot preserve framework-managed record fields. Use a separate managed container axis.");
        if (mapping?.Container.Namespace.Count > 0)
            throw new MappingCompilationException(source, typeof(TEntity),
                "Redis containers have one name and do not accept Namespace segments.");
    }

    internal MappingPlan? Mapping => _mapping;
    internal string? MappedContainer => _mapping?.Container.Name;

    internal JsonObject Create(TEntity entity)
    {
        if (_mapping is null)
        {
            var managedDocument = EntityJsonSerialization.SerializeDocumentObject(entity);
            ManagedFieldJsonInjector.InjectManaged(managedDocument, ManagedFieldWriteScope.Effective);
            return managedDocument;
        }
        var document = new JsonObject();
        Apply(document, entity, MappingWriteOperation.Insert);
        return document;
    }

    internal void Apply(JsonObject document, TEntity entity, MappingWriteOperation operation)
    {
        if (_mapping is null) throw new InvalidOperationException("Managed Redis entities use whole-document replacement.");
        foreach (var value in _mapping.Write(entity, operation).Values)
            Set(document, value.Path, Json(value.Value));
    }

    internal TEntity Read(string json)
        => ReadRecord(json).Entity;

    internal RedisRecord<TEntity> ReadRecord(string json)
    {
        if (_mapping is null)
        {
            var managedDocument = JsonNode.Parse(json) as JsonObject
                ?? throw new JsonException("Redis record must be an object.");
            var managed = ManagedFieldJsonInjector.ExtractManaged(managedDocument, typeof(TEntity), _scopeFields);
            return new RedisRecord<TEntity>(
                (TEntity)EntityJsonSerialization.Materialize(
                    managedDocument,
                    typeof(TEntity)),
                managed);
        }
        var document = JsonNode.Parse(json) as JsonObject
            ?? throw new JsonException("Redis record must be an object.");
        var values = new List<MappedValue>(_mapping.Bindings.Count);
        foreach (var binding in _mapping.Bindings)
            if (TryGet(document, binding.PhysicalPath, out var token))
                values.Add(new MappedValue(binding.Id, binding.PhysicalPath, binding.Shape, RedisJson.Neutral(token)));
        return new RedisRecord<TEntity>(_mapping.Hydrate<TEntity>(values), null);
    }

    internal string Identity(TKey id)
    {
        if (_mapping?.Identity.IsComposite == true)
        {
            var values = _mapping.WriteIdentity(id).Values
                .Select(static value => KeyValuePair.Create(value.Path.ToString(), Json(value.Value)));
            return new JsonObject(values).ToJsonString();
        }
        return id switch
        {
            string value => value,
            Guid value => value.ToString("D"),
            IFormattable value => value.ToString(null, CultureInfo.InvariantCulture) ?? "",
            _ => JsonSerializer.Serialize(id)
        };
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

internal sealed record RedisRecord<TEntity>(TEntity Entity, IReadOnlyDictionary<string, object?>? Managed);

internal static class RedisKeyLayout
{
    internal static string Encode(string value)
    {
        if (value.Length is > 0 and <= 256 && value.All(static character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or '~'))
            return value;
        return "b64-" + Convert.ToBase64String(Encoding.UTF8.GetBytes(value))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    internal static string Prefix(string source, int database, string container)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(source + "\n" + database + "\n" + container));
        var tag = Convert.ToHexString(bytes.AsSpan(0, 12)).ToLowerInvariant();
        return "koan:{" + tag + "}";
    }
}
