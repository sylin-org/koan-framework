using Microsoft.Extensions.DependencyInjection;
using Koan.Data.Abstractions;
using Koan.Data.Core.Model;

namespace Koan.Data.Core;

public sealed class AggregateConfig<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly IServiceProvider _services;

    public string Provider => AdapterResolver.ResolveDecisionForEntity<TEntity>(
        _services,
        _services.GetRequiredService<DataSourceRegistry>()).Adapter;
    /// <summary>The Entity's identity member.</summary>
    public EntityMember Id { get; }

    public IDataRepository<TEntity, TKey> Repository =>
        _services.GetRequiredService<IDataService>().GetRepository<TEntity, TKey>();

    internal AggregateConfig(EntityMember id, IServiceProvider sp)
    {
        _services = sp;
        Id = id;
    }
}
