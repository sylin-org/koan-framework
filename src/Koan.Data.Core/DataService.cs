using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Configuration;
using Koan.Data.Core.Polymorphism;
using System.Reflection;
using Koan.Core.Concurrency;
using Koan.Data.Core.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Koan.Data.Core.Model;

namespace Koan.Data.Core;

/// <summary>
/// Default <see cref="IDataService"/> implementation.
/// Uses multi-dimensional caching per (entity, key, adapter, source) combination.
/// </summary>
public sealed class DataService : IDataService
{
    private const string StorageLogCategory = "Koan.Data";

    private readonly IServiceProvider _sp;
    private readonly BoundedMemo<CacheKey, object> _cache;
    private readonly BoundedMemo<(Type Variant, Type Key), object> _variantCache;

    private record CacheKey(
        Type EntityType,
        Type KeyType,
        string Adapter,
        string Source,
        string BindingIdentity,
        bool DefaultDerived);

    public DataService(IServiceProvider services, IOptions<DataRuntimeOptions> options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        _sp = services;
        // A repository whose binding has moved on (a committed cutover, a new content generation) is never asked for
        // again, so it is the least recently used entry and the first one evicted (NK-170).
        _cache = new BoundedMemo<CacheKey, object>(options.Value.RepositoryEntries);
        _variantCache = new BoundedMemo<(Type Variant, Type Key), object>(options.Value.VariantRepositoryEntries);
    }

    /// <inheritdoc />
    public IDataRepository<TEntity, TKey> GetRepository<TEntity, TKey>()
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var descriptor = EntityDescriptor.For(typeof(TEntity));
        if (descriptor.KeyType != typeof(TKey))
        {
            throw new InvalidOperationException(
                $"Entity '{typeof(TEntity).FullName}' uses key '{descriptor.KeyType.FullName}', not '{typeof(TKey).FullName}'.");
        }

        if (descriptor.IsVariant)
        {
            return (IDataRepository<TEntity, TKey>)_variantCache.Get(
                (typeof(TEntity), typeof(TKey)),
                _ => CreateVariantRepository<TEntity, TKey>(descriptor.RootType));
        }

        var sourceRegistry = _sp.GetRequiredService<DataSourceRegistry>();
        var decision = AdapterResolver.ResolveDecisionForEntity<TEntity>(_sp, sourceRegistry);
        var adapter = decision.Adapter;
        var source = decision.Source;
        var binding = decision.Binding
            ?? throw new InvalidOperationException("The resolved Data route did not carry an operation binding.");
        var sourcePlan = binding.Plan;

        var key = new CacheKey(typeof(TEntity), typeof(TKey), adapter, source, binding.RepositoryIdentity, binding.IsDefaultDerived);

        return (IDataRepository<TEntity, TKey>)_cache.Get(
            key,
            _ => CreateRepository<TEntity, TKey>(decision, sourcePlan, binding));
    }

    private object CreateRepository<TEntity, TKey>(
        AdapterResolutionDecision decision,
        DataSourcePlan sourcePlan,
        DataRouteBinding binding)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var factory = decision.Factory;
        var source = decision.Source;

        // Selection is the activation boundary, including failed first use. From this point the
        // application depends on this route, so readiness must report it even when repository
        // construction or the first provider operation cannot connect.
        var diagnostics = _sp.GetService<DataDiagnostics>();
        diagnostics?.ObserveSourcePlan(sourcePlan, DataClaimSet.Describe(factory, source));
        diagnostics?.ObserveParticipation(
            factory.Provider,
            source,
            binding.IsDefaultDerived
                ? DataAdapterParticipationRole.DefaultDerived
                : DataAdapterParticipationRole.Explicit);

        // Create repository with source context
        var repo = factory.Create<TEntity, TKey>(_sp, source);

        // Provider/module decorators sit inside the Data-owned facade. They may cache or specialize
        // physical access, but cannot bypass guards, isolation, transforms, or Lifecycle by returning
        // early. The facade is therefore the one unavoidable application-facing repository boundary.
        var decorated = ApplyDecorators(typeof(TEntity), typeof(TKey), repo, binding, _sp);

        // Wrap once with the Data-owned semantic boundary: source policy, guards, isolation, transforms,
        // write stamps and Lifecycle. The provisioning-ready seam is used only for Managed + ReadWrite;
        // constrained sources require adapter-earned non-creating readiness.
        var guards = _sp.GetServices<Pipeline.IStorageGuard>().ToArray();
        var readContributors = _sp.GetServices<Pipeline.IReadFilterContributor>().ToArray();
        var lifecycle = ResolveLifecyclePlan<TEntity>();
        var scope = _sp.GetRequiredService<Scope.DataScopePlan>().For(typeof(TEntity));
        var fieldTransforms = _sp.GetRequiredService<Pipeline.StorageFieldTransformPlan>();
        var changeSinks = _sp.GetServices<Pipeline.IEntityChangeSink>().ToArray();
        var isProviderGeneratedId = _sp.GetService<IDataMappingPlans>()?.Find(source, typeof(TEntity))?.Identity.IsGenerated == true;

        // DATA-0183: the storage policy is one function of this route decision, the same one EntityStoragePolicies.For
        // resolves for the outward surfaces. Its non-default elections become facts once per repository.
        var storagePolicy = EffectiveStoragePolicy.Resolve(typeof(TEntity), sourcePlan);
        var columnsLayoutSupported = storagePolicy.Layout != StorageLayout.Columns ||
            DataCaps.Describe(repo, repo.GetType().Name).Has(DataCaps.Schema.ColumnsLayout);
        StorageFacts.RecordPolicy(_sp, typeof(TEntity), storagePolicy, columnsLayoutSupported);
        if (!columnsLayoutSupported)
        {
            StorageFacts.RecordLayoutNotApplicable(_sp, typeof(TEntity), storagePolicy, factory.Provider);
            _sp.GetService<ILoggerFactory>()?.CreateLogger(StorageLogCategory)
                .LogInformation("{Notice}", StorageFacts.LayoutNotApplicableSummary(typeof(TEntity), factory.Provider));
        }

        // A row converter applies only where the Columns layout is honoured; elsewhere it is inert and says so (T3b).
        if (typeof(TEntity).GetCustomAttribute<RowConverterAttribute>(inherit: false) is { } rowConverter &&
            (storagePolicy.Layout != StorageLayout.Columns || !columnsLayoutSupported))
            StorageFacts.RecordConverterNotApplicable(_sp, typeof(TEntity), storagePolicy, rowConverter.ConverterType);

        var facade = new EntityInterceptorPipeline<TEntity, TKey>(
            decorated,
            guards,
            readContributors,
            lifecycle,
            scope,
            fieldTransforms,
            sourcePlan,
            _sp.GetRequiredService<DataOperationHorizon>(),
            binding,
            () => AdapterResolver.ResolveDecisionForEntity<TEntity>(
                _sp, _sp.GetRequiredService<DataSourceRegistry>()).Binding,
            changeSinks,
            isProviderGeneratedId,
            storagePolicy: storagePolicy,
            identity: repo as IStoreGeneratedIdentity,
            catalog: _sp.GetRequiredService<Model.EntityCatalog>());

        // Repository construction is the activation boundary: inspection and route description remain pure, while
        // any runtime path that actually asks for a repository makes that provider/source visible to readiness.
        diagnostics?.Observe(new EntityConfigInfo(
            typeof(TEntity).FullName ?? typeof(TEntity).Name,
            typeof(TKey).FullName ?? typeof(TKey).Name,
            factory.Provider,
            Model.EntityDescriptor.For(typeof(TEntity)).Identity.Name));

        return facade;
    }

    /// <inheritdoc />
    public Axes.IAxisScopeDiagnostics GetScopeDiagnostics<TEntity, TKey>()
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var descriptor = EntityDescriptor.For(typeof(TEntity));
        if (descriptor.IsVariant)
        {
            // The root's generated operations inspect the root under its own (TRoot, TKey) (ARCH-0150).
            return Model.EntityOperations.For(descriptor.RootType).GetScopeDiagnosticsUntyped(this);
        }

        // Mirror GetRepository's raw-adapter resolution but return the UNDECORATED facade (the diagnostic authority that
        // holds the raw adapter for the IQueryRepository check). Cheap + connection-free: capability description is
        // static. Not cached — Explain / the boot pre-flight call it rarely, never on a hot path.
        var sourceRegistry = _sp.GetRequiredService<DataSourceRegistry>();
        var decision = AdapterResolver.ResolveDecisionForEntity<TEntity>(_sp, sourceRegistry);
        var source = decision.Source;
        var binding = decision.Binding
            ?? throw new InvalidOperationException("The resolved Data route did not carry an operation binding.");
        var sourcePlan = binding.Plan;
        var factory = decision.Factory;
        _sp.GetService<DataDiagnostics>()?.ObserveSourcePlan(sourcePlan, DataClaimSet.Describe(factory, source));
        var repo = factory.Create<TEntity, TKey>(_sp, source);
        var guards = _sp.GetServices<Pipeline.IStorageGuard>().ToArray();
        var readContributors = _sp.GetServices<Pipeline.IReadFilterContributor>().ToArray();
        var lifecycle = ResolveLifecyclePlan<TEntity>();
        var scope = _sp.GetRequiredService<Scope.DataScopePlan>().For(typeof(TEntity));
        var fieldTransforms = _sp.GetRequiredService<Pipeline.StorageFieldTransformPlan>();
        return new EntityInterceptorPipeline<TEntity, TKey>(
            repo,
            guards,
            readContributors,
            lifecycle,
            scope,
            fieldTransforms,
            sourcePlan,
            _sp.GetRequiredService<DataOperationHorizon>(),
            binding,
            catalog: _sp.GetRequiredService<Model.EntityCatalog>());
    }

    /// <inheritdoc />
    public Direct.IDirectSession Direct(string? source = null, string? adapter = null)
    {
        var svc = _sp.GetService<Direct.IDirectDataService>()
            ?? throw new InvalidOperationException("IDirectDataService not registered. Koan Data registers it by default (ARCH-0090 §1); compose the host with AddKoan().");
        return svc.Direct(source, adapter);
    }

    /// <summary>Applies an Entity instruction's source ceiling before repository/provider construction.</summary>
    internal void DemandForEntity<TEntity>(DataOperationEffect effect, string operation)
        where TEntity : class
    {
        var sourceRegistry = _sp.GetRequiredService<DataSourceRegistry>();
        var decision = AdapterResolver.ResolveDecisionForEntity<TEntity>(_sp, sourceRegistry);
        sourceRegistry.GetPlan(decision.Source, decision.Adapter).Demand(effect, operation);
    }

    private Lifecycle.EntityLifecyclePlan<TEntity>? ResolveLifecyclePlan<TEntity>()
        where TEntity : class
    {
        var plan = _sp.GetService<Lifecycle.EntityLifecyclePlan<TEntity>>();
        var contributors = _sp.GetServices<Lifecycle.IEntityLifecycleContributor>();
        Lifecycle.EntityLifecyclePlan<TEntity>? merged = null;
        foreach (var contributor in contributors)
        {
            if (!contributor.AppliesTo(typeof(TEntity))) continue;
            merged ??= Lifecycle.EntityLifecyclePlan<TEntity>.CloneOrNew(plan);
            contributor.Configure(new Lifecycle.EntityLifecycleBuilder<TEntity>(merged));
        }

        return merged ?? plan;
    }

    private static IDataRepository<TEntity, TKey> ApplyDecorators<TEntity, TKey>(
        Type entityType,
        Type keyType,
        IDataRepository<TEntity, TKey> repository,
        DataRouteBinding binding,
        IServiceProvider services)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var decorators = services.GetService<IEnumerable<Decorators.IDataRepositoryDecorator>>();
        if (decorators is null)
        {
            return repository;
        }

        object current = repository;
        var context = new Decorators.DataRepositoryDecorationContext(
            binding.Plan.Source,
            binding.Plan.Adapter,
            binding.Namespace);

        foreach (var decorator in decorators)
        {
            var result = decorator is Decorators.IDataRouteAwareRepositoryDecorator routeAware
                ? routeAware.TryDecorate(entityType, keyType, current, context, services)
                : decorator.TryDecorate(entityType, keyType, current, services);
            if (result is not null)
            {
                current = result;
            }
        }

        return (IDataRepository<TEntity, TKey>)current;
    }

    // The variant shares its root's key, which this caller names statically; the root's generated operations name the
    // root, so the view closes over (TRoot, TVariant, TKey) with no generic method built at run time (ARCH-0150).
    private IDataRepository<TVariant, TKey> CreateVariantRepository<TVariant, TKey>(Type rootType)
        where TVariant : class, IEntity<TKey>
        where TKey : notnull
    {
        EntityTypeCatalog.Register(typeof(TVariant));
        var factory = Model.EntityOperations.For(rootType) as Model.IEntityVariantRepositoryFactory<TKey>
            ?? throw new InvalidOperationException(
                $"Could not create the '{typeof(TVariant).FullName}' view of Entity root '{rootType.FullName}': the root's " +
                $"operations do not use the key type '{typeof(TKey).FullName}'.");
        return factory.CreateVariantRepository<TVariant>(this);
    }

}
