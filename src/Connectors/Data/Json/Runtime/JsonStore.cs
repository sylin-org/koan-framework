using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Core.Routes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Stores;

namespace Koan.Data.Connector.Json.Runtime;

/// <summary>Aggregate-array JSON layout implemented directly over the record primitives.</summary>
internal sealed class JsonStore<TEntity, TKey>(
    JsonRoute route, JsonFileRegistry files, DataScopePlan scope)
    : IDataStore<TEntity, TKey>, IInsertOnly<TEntity, TKey>, IConditionalReplace<TEntity, TKey>,
      IConditionalRemove<TKey>, IBulkRead<TEntity, TKey>, IBulkWrite<TEntity, TKey>, IBulkRemove<TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private static readonly Type RootType = EntityDescriptor.For(typeof(TEntity)).RootType;
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private readonly IReadOnlyList<DataScopeField> _scopeFields = scope.For(RootType).Fields;
    public int? MaxItems => null;
    public int? MaxKeys => null;

    public async Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        var path = route.FileFor(container.Value);
        var snapshot = await Snapshot(path, ct).ConfigureAwait(false);
        return snapshot.TryGetValue(key.Text, out var json) ? Materialize(json, path) : null;
    }

    public async Task<IReadOnlyList<StoredRecord<TEntity>?>> ReadMany(
        IReadOnlyList<RecordKey<TKey>> keys,
        ContainerName container,
        CancellationToken ct = default)
    {
        var path = route.FileFor(container.Value);
        var snapshot = await Snapshot(path, ct).ConfigureAwait(false);
        var results = new StoredRecord<TEntity>?[keys.Count];
        for (var i = 0; i < keys.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            results[i] = snapshot.TryGetValue(keys[i].Text, out var json) ? Materialize(json, path) : null;
        }
        return results;
    }

    public async Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
    {
        var encoded = Encode(record);
        await Commit(container, (_, records) => { records[key.Text] = encoded; return true; }, static _ => true, ct).ConfigureAwait(false);
    }

    public async Task<bool> Insert(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
    {
        var encoded = Encode(record);
        return await Commit(container, (_, records) =>
        {
            if (records.ContainsKey(key.Text)) return false;
            records.Add(key.Text, encoded);
            return true;
        }, static result => result, ct).ConfigureAwait(false);
    }

    public async Task<bool> Replace(RecordKey<TKey> key, StoredRecord<TEntity> record, Filter guard, ContainerName container, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(guard);
        var matches = StoredRecordFilter.Compile<TEntity>(guard, exact: true);
        var encoded = Encode(record);
        return await Commit(container, (path, records) =>
        {
            if (!records.TryGetValue(key.Text, out var current) || !matches(Materialize(current, path))) return false;
            records[key.Text] = encoded;
            return true;
        }, static result => result, ct).ConfigureAwait(false);
    }

    public async Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
        => await Commit(container, (_, records) => records.Remove(key.Text), static result => result, ct).ConfigureAwait(false);

    public async Task<bool> Remove(RecordKey<TKey> key, Filter guard, ContainerName container, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(guard);
        var matches = StoredRecordFilter.Compile<TEntity>(guard);
        return await Commit(container, (path, records) =>
        {
            if (!records.TryGetValue(key.Text, out var current) || !matches(Materialize(current, path))) return false;
            return records.Remove(key.Text);
        }, static result => result, ct).ConfigureAwait(false);
    }

    public Task WriteMany(IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> records, ContainerName container, CancellationToken ct)
    {
        if (records.Count == 0) return Task.CompletedTask;
        var encoded = records.Select(item => (item.Key.Text, Json: Encode(item.Record))).ToArray();
        return Commit(container, (_, current) => { foreach (var row in encoded) current[row.Text] = row.Json; return true; }, static _ => true, ct);
    }

    public async Task<int> RemoveMany(IReadOnlyList<RecordKey<TKey>> keys, ContainerName container, CancellationToken ct)
        => await Commit(container, (_, records) => { var count = 0; foreach (var key in keys) { ct.ThrowIfCancellationRequested(); if (records.Remove(key.Text)) count++; } return count; }, static count => count > 0, ct).ConfigureAwait(false);

    public async IAsyncEnumerable<StoredRecord<TEntity>> Scan(ScanRequest request, ContainerName container,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var path = route.FileFor(container.Value);
        var snapshot = await Snapshot(path, ct).ConfigureAwait(false);
        foreach (var json in snapshot.Values)
        {
            ct.ThrowIfCancellationRequested();
            yield return Materialize(json, path);
        }
    }

    public async Task<long?> Clear(ContainerName container, CancellationToken ct)
        => await Commit(container, (_, records) => { var count = records.Count; records.Clear(); return (long)count; }, static _ => true, ct).ConfigureAwait(false);

    private async Task<Dictionary<string, string>> Snapshot(string path, CancellationToken ct)
    {
        var slot = files.Get(path);
        if (slot.Snapshot is { } warm) return Compatible(warm, path);
        await slot.Gate.WaitAsync(ct).ConfigureAwait(false);
        try { return SnapshotLocked(slot); }
        finally { slot.Gate.Release(); }
    }

    private Dictionary<string, string> SnapshotLocked(JsonFileSlot slot)
    {
        if (slot.Snapshot is { } ready) return Compatible(ready, slot.Path);
        if (!File.Exists(slot.Path))
        {
            if (route.Policy.StorageLifecycle == Koan.Data.Abstractions.Sources.StorageLifecycle.External)
            {
                if (!Directory.Exists(route.DirectoryPath)) throw new DirectoryNotFoundException($"External JSON source '{route.Source}' requires existing directory '{route.DirectoryPath}'; Koan will not create it.");
                throw new FileNotFoundException($"External JSON entity file '{slot.Path}' does not exist; Koan will not create it.", slot.Path);
            }
            if (route.Policy.Access == Koan.Data.Abstractions.Sources.DataSourceAccess.ReadOnly && !Directory.Exists(route.DirectoryPath))
                throw new DirectoryNotFoundException($"Read-only JSON source '{route.Source}' requires existing directory '{route.DirectoryPath}'.");
            var empty = new Dictionary<string, string>(StringComparer.Ordinal);
            slot.Publish(new JsonFileSnapshot(RootType, typeof(TKey), empty));
            return empty;
        }
        if (new FileInfo(slot.Path).Length > Infrastructure.Constants.Provider.MaximumFileBytes)
            throw new InvalidDataException($"Koan JSON entity file '{slot.Path}' exceeds the 64 MiB safety bound.");
        try
        {
            var array = JsonNode.Parse(File.ReadAllText(slot.Path, Utf8)) as JsonArray ?? throw new JsonException("JSON store root must be an array.");
            var rows = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var token in array)
            {
                if (token is not JsonObject document) throw new JsonException("Every JSON store item must be an object.");
                var entity = EntityJsonSerialization.MaterializeStored(document, typeof(TEntity)) as TEntity ?? throw new JsonException("JSON store item has an incompatible Entity root.");
                var text = EntityDescriptor.FormatKey(entity.Id) ?? throw new InvalidDataException("JSON Entity identity has no stable text form.");
                if (!rows.TryAdd(text, document.ToJsonString())) throw new InvalidDataException($"JSON entity file '{slot.Path}' contains duplicate identity '{entity.Id}'.");
            }
            slot.Publish(new JsonFileSnapshot(RootType, typeof(TKey), rows));
            return rows;
        }
        catch (JsonException exception) { throw new InvalidDataException($"Koan JSON could not read '{slot.Path}' because it does not contain a valid entity store; corrupt storage is never treated as empty.", exception); }
    }

    private Dictionary<string, string> Compatible(JsonFileSnapshot snapshot, string path)
    {
        if (snapshot.RootType == RootType && snapshot.KeyType == typeof(TKey) && snapshot.Records is Dictionary<string, string> rows) return rows;
        throw new InvalidDataException($"JSON entity file '{path}' is already owned by root '{snapshot.RootType.FullName}' with key '{snapshot.KeyType.FullName}'.");
    }

    private async Task<TResult> Commit<TResult>(ContainerName container, Func<string, Dictionary<string, string>, TResult> mutate, Func<TResult, bool> persist, CancellationToken ct)
    {
        route.Policy.Demand(DataOperationEffect.Write, "persist JSON entity data");
        ct.ThrowIfCancellationRequested();
        var path = route.FileFor(container.Value);
        if (route.Policy.StorageLifecycle == Koan.Data.Abstractions.Sources.StorageLifecycle.External && !File.Exists(path))
            throw new FileNotFoundException($"External JSON entity file '{path}' does not exist; Koan will not create it.", path);
        var slot = files.Get(path);
        await slot.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var candidate = new Dictionary<string, string>(SnapshotLocked(slot), StringComparer.Ordinal);
            var result = mutate(path, candidate);
            if (!persist(result)) return result;
            await Persist(path, candidate, ct).ConfigureAwait(false);
            slot.Publish(new JsonFileSnapshot(RootType, typeof(TKey), candidate));
            return result;
        }
        finally { slot.Gate.Release(); }
    }

    private async Task Persist(string path, IReadOnlyDictionary<string, string> records, CancellationToken ct)
    {
        if (route.Policy.StorageLifecycle == Koan.Data.Abstractions.Sources.StorageLifecycle.External && !File.Exists(path))
            throw new FileNotFoundException($"External JSON entity file '{path}' does not exist; Koan will not create it.", path);
        var payload = "[" + string.Join(",", records.Values) + "]";
        if (Utf8.GetByteCount(payload) > Infrastructure.Constants.Provider.MaximumFileBytes)
            throw new InvalidOperationException("JSON aggregate file exceeds the 64 MiB safety bound.");
        if (route.Policy.StorageLifecycle == Koan.Data.Abstractions.Sources.StorageLifecycle.Managed) Directory.CreateDirectory(route.DirectoryPath);
        var temp = $"{path}.{Guid.CreateVersion7():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(temp, payload, Utf8, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await LocalRoute.Replace(temp, path, ct).ConfigureAwait(false);
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    private StoredRecord<TEntity> Materialize(string json, string path)
    {
        var document = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException($"JSON record in '{path}' is not an object.");
        var managed = Koan.Data.Core.ManagedFieldJsonInjector.ExtractManaged(document, typeof(TEntity), _scopeFields);
        var entity = EntityJsonSerialization.MaterializeStored(document, typeof(TEntity)) as TEntity ?? throw new InvalidDataException($"JSON record could not materialize '{RootType.FullName}'.");
        return new StoredRecord<TEntity>(entity, managed);
    }

    private static string Encode(StoredRecord<TEntity> record)
    {
        var document = EntityJsonSerialization.SerializeDocumentObject(record.Entity);
        Koan.Data.Core.ManagedFieldJsonInjector.InjectManaged(document, record.Managed);
        return document.ToJsonString();
    }
}
