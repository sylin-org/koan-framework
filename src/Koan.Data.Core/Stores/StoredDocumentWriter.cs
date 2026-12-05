using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Scope;

namespace Koan.Data.Core.Stores;

/// <summary>
/// Builds and reads stored JSON bodies for record stores (data §6, Stored body):
/// owns serialization, polymorphic type discriminators, managed isolation stamps, and expiry restoration
/// over <see cref="EntityJsonSerialization"/> and <see cref="ManagedFieldJsonInjector"/>.
/// </summary>
public static class StoredDocumentWriter
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    /// <summary>Builds a mutable <see cref="JsonObject"/> carrying the Entity body and its managed scope values.</summary>
    public static JsonObject WriteObject<TEntity>(
        StoredRecord<TEntity> record,
        JsonSerializerOptions? options = null)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(record);
        JsonObject document;
        if (options is null)
        {
            document = EntityJsonSerialization.SerializeDocumentObject(record.Entity);
        }
        else
        {
            var utf8 = JsonSerializer.SerializeToUtf8Bytes(record.Entity, record.Entity.GetType(), options);
            document = JsonNode.Parse(utf8, new JsonNodeOptions { PropertyNameCaseInsensitive = false }) as JsonObject
                ?? throw new InvalidDataException($"Entity node serialization produced no object for '{typeof(TEntity).FullName}'.");
        }
        ManagedFieldJsonInjector.InjectManaged(document, record.Managed);
        return document;
    }

    /// <summary>Renders a <see cref="StoredRecord{TEntity}"/> to compact JSON text.</summary>
    public static string WriteJson<TEntity>(
        StoredRecord<TEntity> record,
        JsonSerializerOptions? options = null)
        where TEntity : class
        => WriteObject(record, options).ToJsonString();

    /// <summary>Renders a <see cref="StoredRecord{TEntity}"/> to UTF-8 encoded JSON bytes.</summary>
    public static byte[] WriteUtf8<TEntity>(
        StoredRecord<TEntity> record,
        JsonSerializerOptions? options = null)
        where TEntity : class
        => Utf8.GetBytes(WriteJson(record, options));

    /// <summary>Materializes a <see cref="StoredRecord{TEntity}"/> from an already-parsed <see cref="JsonObject"/>.</summary>
    public static StoredRecord<TEntity> Read<TEntity>(
        JsonObject document,
        IReadOnlyList<DataScopeField>? scopeFields = null,
        JsonSerializerOptions? options = null,
        DateTimeOffset? expiresAt = null)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(document);
        var nominalType = typeof(TEntity);
        var managed = ManagedFieldJsonInjector.ExtractManaged(document, nominalType, scopeFields);
        var entity = EntityJsonSerialization.MaterializeStored(document, nominalType, options) as TEntity
            ?? throw new InvalidDataException($"Stored JSON document could not materialize '{nominalType.FullName}'.");
        return new StoredRecord<TEntity>(entity, managed, expiresAt);
    }

    /// <summary>Parses JSON text and materializes a <see cref="StoredRecord{TEntity}"/>.</summary>
    public static StoredRecord<TEntity> Read<TEntity>(
        string json,
        IReadOnlyList<DataScopeField>? scopeFields = null,
        JsonSerializerOptions? options = null,
        DateTimeOffset? expiresAt = null)
        where TEntity : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        JsonObject? document;
        try
        {
            document = JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Stored JSON record for '{typeof(TEntity).FullName}' is invalid JSON.", ex);
        }
        if (document is null)
            throw new InvalidDataException($"Stored JSON record for '{typeof(TEntity).FullName}' is not an object.");
        return Read<TEntity>(document, scopeFields, options, expiresAt);
    }

    /// <summary>Parses UTF-8 JSON bytes and materializes a <see cref="StoredRecord{TEntity}"/>.</summary>
    public static StoredRecord<TEntity> Read<TEntity>(
        ReadOnlySpan<byte> utf8Json,
        IReadOnlyList<DataScopeField>? scopeFields = null,
        JsonSerializerOptions? options = null,
        DateTimeOffset? expiresAt = null)
        where TEntity : class
    {
        JsonObject? document;
        try
        {
            document = JsonNode.Parse(utf8Json) as JsonObject;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Stored UTF-8 JSON record for '{typeof(TEntity).FullName}' is invalid JSON.", ex);
        }
        if (document is null)
            throw new InvalidDataException($"Stored UTF-8 JSON record for '{typeof(TEntity).FullName}' is not an object.");
        return Read<TEntity>(document, scopeFields, options, expiresAt);
    }
}
