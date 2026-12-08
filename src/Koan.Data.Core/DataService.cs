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
/// Default <see cref="IDataService"/> implementation. A root Entity's repository is its source binding's facade
/// (<see cref="SourceBindings"/>): one route resolution finds the binding, which creates its facade once.
/// </summary>
public sealed class DataService : IDataService
{
    private const string StorageLogCategory = "Koan.Data";

    private readonly IServiceProvider _sp;
    private readonly BoundedMemo<(Type Variant, Type Key), object> _variantCache;
    private SourceBindings? _bindings;

    public DataService(IServiceProvider services, IOptions<DataRuntimeOptions> options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        _sp = services;
        _variantCache = new BoundedMemo<(Type Variant, Type Key), object>(options.Value.VariantRepositoryEntries);
    }

    // A binding whose route has moved on (a committed cutover, a new content generation) is never asked for again, so
    // it is the least recently used entry and the first one evicted (NK-170).
    private SourceBindings Bindings => _bindings ??= _sp.GetRequiredService<SourceBindings>();

    /// <inheritdoc />
    public IDataRepository<TEntity, TKey> GetRepository<TEntity, TKey>()
        where TEntity : class, IEntity<TKey>
        where TKey : notnull =>
        GetRepositoryCore<TEntity, TKey>(activate: true);

    internal IDataRepository<TEntity, TKey> GetRepositoryWithoutActivating<TEntity, TKey>()
        where TEntity : class, IEntity<TKey>
        where TKey : notnull =>
        GetRepositoryCore<TEntity, TKey>(activate: false);

    private IDataRepository<TEntity, TKey> GetRepositoryCore<TEntity, TKey>(bool activate)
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

        var binding = Bindings.For(typeof(TEntity));
        if (activate) binding.Activate();
        return binding.Repository<TEntity, TKey>(CreateRepository<TEntity, TKey>);
    }

    private IDataRepository<TEntity, TKey> CreateRepository<TEntity, TKey>(SourceBinding sourceBinding)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var factory = sourceBinding.Factory;
        var source = sourceBinding.Source;
        var binding = sourceBinding.Route;
        var sourcePlan = binding.Plan;

        var path = sourceBinding.Decorate<TEntity, TKey>();

        // Wrap once with the Data-owned semantic boundary: source policy, isolation, transforms,
        // write stamps and Lifecycle. The provisioning-ready seam is used only for Managed + ReadWrite;
        // constrained sources require adapter-earned non-creating readiness.
        var readContributors = Pipeline.ReadScopeFold.Ordered(_sp.GetServices<Pipeline.IReadFilterContributor>());
        var lifecycle = ResolveLifecyclePlan<TEntity>();
        var scope = _sp.GetRequiredService<Scope.DataScopePlan>().For(typeof(TEntity));
        var fieldTransforms = _sp.GetRequiredService<Pipeline.StorageFieldTransformPlan>();
        var changeSinks = _sp.GetServices<Pipeline.IEntityChangeSink>().ToArray();
        var isProviderGeneratedId = sourceBinding.Mapping?.Identity.IsGenerated == true;

        // DATA-0183: the storage policy is one function of this route decision, the same one EntityStoragePolicies.For
        // resolves for the outward surfaces. Its non-default elections become facts once per repository.
        var storagePolicy = EffectiveStoragePolicy.Resolve(typeof(TEntity), sourcePlan);
        var columnsLayoutSupported = storagePolicy.Layout != StorageLayout.Columns ||
            path.Capabilities.Bound.ColumnsLayout;
        StorageFacts.RecordPolicy(_sp, typeof(TEntity), storagePolicy, columnsLayoutSupported);
        if (!columnsLayoutSupported)
        {
            StorageFacts.RecordLayoutNotApplicable(_sp, typeof(TEntity), storagePolicy, factory.Provider);
            _sp.GetService<ILoggerFactory>()?.CreateLogger(StorageLogCategory)
                .LogInformation("{Notice}", StorageFacts.LayoutNotApplicableSummary(typeof(TEntity), factory.Provider));
        }

        // A row converter applies only where the Columns layout is honoured; elsewhere it is inert and says so (T3b).
        if (Model.EntityDescriptor.For(typeof(TEntity)).Policy.RowConverter is { } rowConverter &&
            (storagePolicy.Layout != StorageLayout.Columns || !columnsLayoutSupported))
            StorageFacts.RecordConverterNotApplicable(_sp, typeof(TEntity), storagePolicy, rowConverter.ConverterType);

        var facade = new EntityInterceptorPipeline<TEntity, TKey>(
            path,
            readContributors,
            lifecycle,
            scope,
            fieldTransforms,
            sourcePlan,
            _sp.GetRequiredService<DataOperationHorizon>(),
            binding,
            _sp.GetRequiredService<DefaultDataRouteAuthority>().IsCurrent,
            changeSinks,
            isProviderGeneratedId,
            storagePolicy: storagePolicy,
            catalog: _sp.GetRequiredService<Model.EntityCatalog>(),
            sourceBinding: sourceBinding,
            services: _sp);

        // Repository construction is the activation boundary: inspection and route description remain pure, while
        // any runtime path that actually asks for a repository makes that provider/source visible to readiness.
        _sp.GetService<DataDiagnostics>()?.Observe(new EntityConfigInfo(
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

        return (Axes.IAxisScopeDiagnostics)Bindings.For(typeof(TEntity))
            .Repository<TEntity, TKey>(CreateRepository<TEntity, TKey>);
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
        Model.EntityDescriptor? entity = null;
        foreach (var contributor in contributors)
        {
            if (!contributor.AppliesTo(entity ??= Model.EntityDescriptor.For(typeof(TEntity)))) continue;
            merged ??= Lifecycle.EntityLifecyclePlan<TEntity>.CloneOrNew(plan);
            contributor.Configure(new Lifecycle.EntityLifecycleBuilder<TEntity>(merged));
        }

        // A contributor's transitions are validated by this host's evaluator, as the declared plans were at start.
        if (merged is not null) Lifecycle.TransitionAccessDeclarations.Validate(merged, _sp);
        return merged ?? plan;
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
