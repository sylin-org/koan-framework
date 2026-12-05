namespace Koan.Data.Abstractions.Capabilities;

/// <summary>
/// Transitional non-interface traits for legacy <see cref="IDataRepository{TEntity,TKey}"/> adapters that are not
/// yet rebuilt onto <see cref="Stores.IDataStore{TEntity,TKey}"/> and the data §5 capability interfaces.
/// </summary>
public sealed record DataRepositoryTraits(
    bool Persistent = false,
    bool BulkRead = false,
    bool BulkWrite = false,
    bool BulkRemove = false,
    bool AtomicBatch = false,
    bool AtomicCommit = false,
    bool HeldTransaction = false,
    bool FastClear = false,
    bool NativeExpiry = false,
    bool RowScoped = false,
    bool ContainerScoped = false,
    bool DatabaseScoped = false,
    bool SchemaInvestigation = false,
    bool ColumnsLayout = false);

/// <summary>Exposes legacy non-interface repository traits until the adapter moves onto <see cref="Stores.IDataStore{TEntity,TKey}"/>.</summary>
public interface IDataRepositoryTraits
{
    DataRepositoryTraits Traits { get; }
}
