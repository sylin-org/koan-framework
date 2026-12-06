using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Executes native full-text lexical search, rebuild, and status operations against an explicit container.</summary>
public interface ILexicalStore<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    Task<IReadOnlyList<LexicalMatch<TKey>>> Search(
        LexicalQuery query,
        Filter? scope,
        ContainerName container,
        CancellationToken ct = default);

    Task<long> Rebuild(ContainerName container, CancellationToken ct = default);

    Task<LexicalIndexStatus> Status(ContainerName container, CancellationToken ct = default);
}
