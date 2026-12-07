using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Stores;

namespace Koan.Data.Vector.Abstractions.Stores;

/// <summary>Factory contract for rebuilt vector stores implementing <see cref="IVectorStore{TKey}"/> (V4).</summary>
public interface IVectorStoreFactory : IVectorAdapterFactory
{
    StoreProfile StoreProfile { get; }
    VectorProfile VectorProfile { get; }

    IVectorStore<TKey> CreateStore<TEntity, TKey>(
        IServiceProvider services,
        IDataStoreBinding binding,
        VectorSpacePlan plan)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull;
}
