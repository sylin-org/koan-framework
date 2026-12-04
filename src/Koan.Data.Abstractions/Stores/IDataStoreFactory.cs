namespace Koan.Data.Abstractions.Stores;

/// <summary>Creates a primitive record store on the elected source.</summary>
public interface IDataStoreFactory : IRecordStoreFactory
{
    StoreProfile Profile { get; }

    IDataStore<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider services, IDataStoreBinding binding)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull;
}
