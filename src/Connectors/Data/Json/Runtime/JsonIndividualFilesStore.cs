using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Core.Routes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Model;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Stores;

namespace Koan.Data.Connector.Json.Runtime;

/// <summary>Independent JSON entity files implemented directly over the record primitives.</summary>
internal sealed partial class JsonIndividualFilesStore<TEntity, TKey>(
    JsonRoute route, JsonIndividualFileRegistry files, DataScopePlan scope, ContainerName baseContainer)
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
        DemandReadableRoot();
        var locator = Locator(container);
        var path = Address(locator.PathFor(key.Text), container);
        var gate = files.Gate(path);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await ReadRecord(locator, path, key.Identity, validateIdentity: true, ct).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    public async Task<IReadOnlyList<StoredRecord<TEntity>?>> ReadMany(
        IReadOnlyList<RecordKey<TKey>> keys,
        ContainerName container,
        CancellationToken ct = default)
    {
        DemandReadableRoot();
        var results = new StoredRecord<TEntity>?[keys.Count];
        for (var i = 0; i < keys.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            results[i] = await Read(keys[i], container, ct).ConfigureAwait(false);
        }
        return results;
    }

    public async Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
    {
        route.Policy.Demand(DataOperationEffect.Write, "persist an individual JSON entity file");
        var path = Address(Locator(container).PathFor(key.Text), container);
        await WithFile(path, ct, async () => { await Persist(path, Encode(record), ct).ConfigureAwait(false); return true; }).ConfigureAwait(false);
    }

    public async Task<bool> Insert(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
    {
        route.Policy.Demand(DataOperationEffect.Write, "insert an individual JSON entity file");
        var path = Address(Locator(container).PathFor(key.Text), container);
        return await WithFile(path, ct, async () =>
        {
            if (File.Exists(path)) return false;
            await Persist(path, Encode(record), ct).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }

    public async Task<bool> Replace(RecordKey<TKey> key, StoredRecord<TEntity> record, Filter guard, ContainerName container, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(guard);
        route.Policy.Demand(DataOperationEffect.Write, "replace an individual JSON entity file");
        var matches = StoredRecordFilter.Compile<TEntity>(guard, exact: true);
        var locator = Locator(container);
        var path = Address(locator.PathFor(key.Text), container);
        return await WithFile(path, ct, async () =>
        {
            var current = await ReadRecord(locator, path, key.Identity, validateIdentity: true, ct).ConfigureAwait(false);
            if (current is null || !matches(current)) return false;
            await Persist(path, Encode(record), ct).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }

    public async Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        route.Policy.Demand(DataOperationEffect.Write, "remove an individual JSON entity file");
        var path = Address(Locator(container).PathFor(key.Text), container);
        return await WithFile(path, ct, () =>
        {
            if (!File.Exists(path)) return Task.FromResult(false);
            File.Delete(path);
            files.ReleaseAddress(path);
            return Task.FromResult(true);
        }).ConfigureAwait(false);
    }

    public async Task<bool> Remove(RecordKey<TKey> key, Filter guard, ContainerName container, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(guard);
        route.Policy.Demand(DataOperationEffect.Write, "remove an individual JSON entity file");
        var matches = StoredRecordFilter.Compile<TEntity>(guard);
        var locator = Locator(container);
        var path = Address(locator.PathFor(key.Text), container);
        return await WithFile(path, ct, async () =>
        {
            var current = await ReadRecord(locator, path, key.Identity, validateIdentity: true, ct).ConfigureAwait(false);
            if (current is null || !matches(current)) return false;
            File.Delete(path);
            files.ReleaseAddress(path);
            return true;
        }).ConfigureAwait(false);
    }

    public async Task WriteMany(IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> records, ContainerName container, CancellationToken ct)
    {
        foreach (var row in records) { ct.ThrowIfCancellationRequested(); await Write(row.Key, row.Record, container, ct).ConfigureAwait(false); }
    }

    public async Task<int> RemoveMany(IReadOnlyList<RecordKey<TKey>> keys, ContainerName container, CancellationToken ct)
    {
        var removed = 0;
        foreach (var key in keys) { ct.ThrowIfCancellationRequested(); if (await Remove(key, container, ct).ConfigureAwait(false)) removed++; }
        return removed;
    }

    public async IAsyncEnumerable<StoredRecord<TEntity>> Scan(ScanRequest request, ContainerName container,
        [EnumeratorCancellation] CancellationToken ct)
    {
        DemandReadableRoot();
        var locator = Locator(container);
        var seen = new HashSet<TKey>();
        foreach (var discovered in locator.EnumeratePaths())
        {
            ct.ThrowIfCancellationRequested();
            var path = Address(discovered, container);
            var gate = files.Gate(path);
            await gate.WaitAsync(ct).ConfigureAwait(false);
            StoredRecord<TEntity>? record;
            try { record = await ReadRecord(locator, path, default!, validateIdentity: false, ct).ConfigureAwait(false); }
            finally { gate.Release(); }
            if (record is null) continue;
            if (!seen.Add(record.Entity.Id)) throw new InvalidDataException($"JSON individual-file source '{route.Source}' contains duplicate identity '{record.Entity.Id}'.");
            yield return record;
        }
    }

    public async Task<long?> Clear(ContainerName container, CancellationToken ct)
    {
        route.Policy.Demand(Koan.Data.Abstractions.Sources.DataOperationEffect.Write, "clear individual JSON entity files");
        DemandReadableRoot();
        var locator = Locator(container);
        var paths = locator.EnumeratePaths().Select(path => Address(path, container)).Distinct(JsonFileRegistry.PathComparer).ToArray();
        // Validate all files before the first deletion; malformed storage never becomes a successful partial clear.
        foreach (var path in paths) { ct.ThrowIfCancellationRequested(); await WithFile(path, ct, async () => { _ = await ReadRecord(locator, path, default!, false, ct).ConfigureAwait(false); return true; }).ConfigureAwait(false); }
        long removed = 0;
        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            if (await WithFile(path, ct, () =>
            {
                if (!File.Exists(path)) return Task.FromResult(false);
                File.Delete(path);
                files.ReleaseAddress(path);
                return Task.FromResult(true);
            }).ConfigureAwait(false)) removed++;
        }
        return removed;
    }

    private FileLocator Locator(ContainerName container)
    {
        var locator = new FileLocator(route.DirectoryPath, route.IndividualFilePath, container.Value);
        if (!locator.UsesStorageToken && !JsonFileRegistry.PathComparer.Equals(container.Value, baseContainer.Value))
            throw new InvalidOperationException(
                $"JSON IndividualFilePath '{route.IndividualFilePath}' omits '{{storage}}' and cannot isolate partition " +
                $"or container '{container.Value}'. Include '{{storage}}' or use an unpartitioned dedicated source.");
        return locator;
    }

    private string Address(string path, ContainerName container)
        => files.ClaimAddress(path, container.Value, RootType, typeof(TKey));

    private void DemandReadableRoot()
    {
        if (Directory.Exists(route.DirectoryPath)) return;
        if (route.Policy.StorageLifecycle == Koan.Data.Abstractions.Sources.StorageLifecycle.External)
            throw new DirectoryNotFoundException($"External JSON source '{route.Source}' requires existing directory '{route.DirectoryPath}'; Koan will not create it.");
        if (route.Policy.Access == Koan.Data.Abstractions.Sources.DataSourceAccess.ReadOnly)
            throw new DirectoryNotFoundException($"Read-only JSON source '{route.Source}' requires existing directory '{route.DirectoryPath}'; Koan will not create it.");
    }

    private async Task<TResult> WithFile<TResult>(string path, CancellationToken ct, Func<Task<TResult>> work)
    {
        ct.ThrowIfCancellationRequested();
        var gate = files.Gate(path);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (route.Policy.StorageLifecycle == Koan.Data.Abstractions.Sources.StorageLifecycle.External && !File.Exists(path))
                throw new FileNotFoundException($"External JSON entity file '{path}' does not exist; Koan will not create it.", path);
            return await work().ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private async Task<StoredRecord<TEntity>?> ReadRecord(FileLocator locator, string path, TKey expected, bool validateIdentity, CancellationToken ct)
    {
        if (!File.Exists(path)) return null;
        var length = new FileInfo(path).Length;
        if (length > Infrastructure.Constants.Provider.MaximumFileBytes) throw new InvalidDataException($"Koan JSON entity file '{path}' exceeds the 64 MiB safety bound.");
        try
        {
            var document = JsonNode.Parse(await File.ReadAllTextAsync(path, Utf8, ct).ConfigureAwait(false)) as JsonObject ?? throw new JsonException("JSON record must be an object.");
            var managed = Koan.Data.Core.ManagedFieldJsonInjector.ExtractManaged(document, typeof(TEntity), _scopeFields);
            var entity = EntityJsonSerialization.MaterializeStored(document, typeof(TEntity)) as TEntity ?? throw new JsonException("JSON record has an incompatible Entity root.");
            if (validateIdentity && !EqualityComparer<TKey>.Default.Equals(entity.Id, expected)) throw new InvalidDataException($"JSON entity file '{path}' contains identity '{entity.Id}', not requested identity '{expected}'.");
            var text = EntityDescriptor.FormatKey(entity.Id)
                ?? throw new InvalidDataException($"JSON entity file '{path}' contains identity '{entity.Id}' with no stable text form.");
            var canonical = locator.PathFor(text);
            if (!JsonFileRegistry.PathComparer.Equals(canonical, Path.GetFullPath(path)))
                throw new InvalidDataException($"JSON entity file '{path}' contains identity '{entity.Id}', which maps to '{canonical}'. Repair the file placement or stored identity deliberately; ambiguous storage is never accepted.");
            return new StoredRecord<TEntity>(entity, managed);
        }
        catch (JsonException exception) { throw new InvalidDataException($"Koan JSON could not read '{path}' because it does not contain a valid Entity object.", exception); }
    }

    private async Task Persist(string path, string payload, CancellationToken ct)
    {
        route.Policy.Demand(Koan.Data.Abstractions.Sources.DataOperationEffect.Write, "persist an individual JSON entity file");
        if (Utf8.GetByteCount(payload) > Infrastructure.Constants.Provider.MaximumFileBytes) throw new InvalidOperationException("JSON record exceeds the 64 MiB safety bound.");
        var parent = Path.GetDirectoryName(path) ?? throw new InvalidOperationException("JSON entity file has no parent directory.");
        if (route.Policy.StorageLifecycle == Koan.Data.Abstractions.Sources.StorageLifecycle.Managed) Directory.CreateDirectory(parent);
        var temp = $"{path}.{Guid.CreateVersion7():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(temp, payload, Utf8, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await LocalRoute.Replace(temp, path, ct).ConfigureAwait(false);
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    private static string Encode(StoredRecord<TEntity> record)
    {
        var document = EntityJsonSerialization.SerializeDocumentObject(record.Entity);
        Koan.Data.Core.ManagedFieldJsonInjector.InjectManaged(document, record.Managed);
        return document.ToJsonString();
    }
}
