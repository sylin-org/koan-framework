using Microsoft.Extensions.DependencyInjection;
using Koan.Core.Composition;
using Koan.Core.Semantics.Contributions;

namespace Koan.Core.Semantics;

/// <summary>Owns semantic composition state for exactly one service collection until it freezes.</summary>
/// <remarks>
/// The session travels with its descriptor, so a collection copied before it freezes (<c>StartKoan()</c> copies the
/// caller's descriptors into a new host builder) carries the same session. Everything the session writes therefore goes
/// to the collection whose outermost <see cref="Enter()"/> is open, never to the collection it was first created for: a
/// plan committed into an abandoned collection would leave the running host on an empty plan (NK-035).
/// </remarks>
internal sealed class SemanticCompositionSession
{
    private IServiceCollection _services;
    private readonly object _gate = new();
    private int _compositionDepth;
    private int _coreConfigured;
    private int _moduleInitialization;
    private int _entityConfigurationsInvoked;
    private Exception? _moduleInitializationFailure;
    private Exception? _compositionFailure;
    private readonly Dictionary<Type, IScheduledContributionTarget> _scheduledTargets = [];
    private int _contributionFinalization;
    private bool _frozen;
    private readonly Dictionary<IServiceCollection, Dictionary<Type, object>> _catalogs =
        new(ReferenceEqualityComparer.Instance);

    private SemanticCompositionSession(IServiceCollection services)
    {
        _services = services;
    }

    /// <summary>
    /// The startup timeline of the host this session composes. Module initialization marks it at compose time and the
    /// built host resolves the same instance, so a compose never marks a host another flow already bound.
    /// </summary>
    public Hosting.Bootstrap.KoanStartupTimelineState Timeline { get; } = new();

    /// <summary>
    /// Replaces the per-assembly registry manifest loader for this composition only. A spec sets it on the collection it
    /// composes to reach the manifest-invoker failure path; the assembly closure computed with it is never shared with
    /// another host.
    /// </summary>
    public Action<System.Reflection.Assembly>? ManifestLoader { get; set; }

    public SemanticHostConstitution? Constitution { get; private set; }

    public SemanticModuleRuntime? Modules { get; private set; }

    public bool IsFrozen
    {
        get
        {
            lock (_gate) return _frozen;
        }
    }

    /// <summary>True while an <see cref="Enter()"/> lease is open, so module work can tell whether it will be compiled.</summary>
    public bool IsComposing
    {
        get
        {
            lock (_gate) return _compositionDepth > 0;
        }
    }

    public static SemanticCompositionSession GetOrCreate(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        lock (services)
        {
            var existing = Find(services);
            if (existing is not null) return existing;

            var created = new SemanticCompositionSession(services);
            services.AddSingleton(created);
            return created;
        }
    }

    /// <summary>The session that travels with <paramref name="services"/>, without creating one.</summary>
    /// <remarks>The session is among the first descriptors of a Koan collection, so the forward walk stops early.</remarks>
    public static SemanticCompositionSession? Find(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        lock (services)
        {
            foreach (var descriptor in services)
            {
                if (descriptor.ServiceType == typeof(SemanticCompositionSession)
                    && !descriptor.IsKeyedService
                    && descriptor.ImplementationInstance is SemanticCompositionSession session)
                {
                    return session;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Finds the composed catalog <typeparamref name="T"/> that <paramref name="services"/> holds, or adds the one
    /// <paramref name="create"/> makes as an instance singleton. A declaration (<paramref name="operation"/> set) is
    /// refused once this composition has frozen: the catalog then belongs to a built host and no longer changes.
    /// </summary>
    public T FindOrAddCatalog<T>(IServiceCollection services, Func<T> create, string? operation) where T : class
        => FindOrAddCatalog(services, create, operation, aliases: []);

    /// <summary>
    /// As <see cref="FindOrAddCatalog{T}(IServiceCollection, Func{T}, string?)"/>; a catalog this call creates is also
    /// registered under each of <paramref name="aliases"/> as the same instance.
    /// </summary>
    public T FindOrAddCatalog<T>(IServiceCollection services, Func<T> create, string? operation, IReadOnlyList<Type> aliases)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(aliases);
        lock (services)
        {
            if (operation is not null && IsFrozen)
            {
                throw new InvalidOperationException(
                    $"{operation} must be declared while Koan is composing the application, and this application's " +
                    "composition is already complete. Place the declaration inside builder.Services.AddKoan(() => { ... }), " +
                    "an IConfiguredEntity.Configure method or a Koan module registration method.");
            }

            var index = CatalogIndex(services);
            if (index.TryGetValue(typeof(T), out var known)) return (T)known;

            var catalog = ScanCatalog<T>(services);
            if (catalog is null)
            {
                catalog = create() ?? throw new InvalidOperationException(
                    $"The factory for composed catalog '{typeof(T).FullName}' returned null.");
                foreach (var alias in aliases)
                {
                    if (alias is null || !alias.IsInstanceOfType(catalog))
                        throw new ArgumentException(
                            $"Composed catalog '{typeof(T).FullName}' cannot be registered as '{alias?.FullName ?? "null"}'.",
                            nameof(aliases));
                }

                services.AddSingleton(catalog);
                foreach (var alias in aliases) services.AddSingleton(alias, catalog);
            }

            index[typeof(T)] = catalog;
            return catalog;
        }
    }

    /// <summary>The composed catalog <typeparamref name="T"/> that <paramref name="services"/> holds, without adding one.</summary>
    public T? FindCatalog<T>(IServiceCollection services) where T : class
    {
        ArgumentNullException.ThrowIfNull(services);
        lock (services)
        {
            var index = CatalogIndex(services);
            if (index.TryGetValue(typeof(T), out var known)) return (T)known;

            var catalog = ScanCatalog<T>(services);
            if (catalog is not null) index[typeof(T)] = catalog;
            return catalog;
        }
    }

    /// <summary>
    /// The instance singleton of <typeparamref name="T"/> in <paramref name="services"/>; the last one wins, as in DI.
    /// A collection copied from another carries its catalogs as descriptors, so the scan finds them on first use.
    /// </summary>
    public static T? ScanCatalog<T>(IServiceCollection services) where T : class
    {
        T? found = null;
        foreach (var descriptor in services)
        {
            if (descriptor.ServiceType == typeof(T)
                && !descriptor.IsKeyedService
                && descriptor.ImplementationInstance is T instance)
            {
                found = instance;
            }
        }

        return found;
    }

    // One Type -> instance index per collection this session composes. Keyed by collection, never shared across
    // collections: a copy made before freezing starts empty and fills from its own descriptors.
    private Dictionary<Type, object> CatalogIndex(IServiceCollection services)
    {
        lock (_gate)
        {
            if (!_catalogs.TryGetValue(services, out var index))
            {
                index = [];
                _catalogs[services] = index;
            }

            return index;
        }
    }

    /// <summary>Opens a lease that writes into the collection this session currently belongs to.</summary>
    public CompositionLease Enter()
    {
        IServiceCollection owner;
        lock (_gate) owner = _services;
        return Enter(owner);
    }

    /// <summary>
    /// Opens a lease for <paramref name="services"/>. The outermost lease decides the collection that receives the
    /// constitution, the compiled plans and the compilation snapshot.
    /// </summary>
    public CompositionLease Enter(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        lock (_gate)
        {
            ThrowIfCompositionFaulted();
            if (_frozen)
            {
                throw new InvalidOperationException(
                    "This Koan application composition is already frozen. Put business declarations in the initial AddKoan(() => ...) call.");
            }

            if (_compositionDepth == 0)
            {
                _services = services;
            }
            else if (!ReferenceEquals(_services, services))
            {
                throw new InvalidOperationException(
                    "A Koan composition is already open for another service collection that shares this composition session. " +
                    "Compose one collection at a time: finish AddKoan() before copying its descriptors into another collection.");
            }

            _compositionDepth++;
            return new CompositionLease(this);
        }
    }

    public bool TryConfigureCore() => Interlocked.CompareExchange(ref _coreConfigured, 1, 0) == 0;

    public bool TryBeginEntityConfiguration() => Interlocked.CompareExchange(ref _entityConfigurationsInvoked, 1, 0) == 0;

    public void ScheduleContributions<TTarget, TPlan>(
        Func<SemanticId, TTarget> targetForOwner,
        Func<TPlan> freeze,
        Action<IServiceCollection, TPlan> commit)
    {
        ArgumentNullException.ThrowIfNull(targetForOwner);
        ArgumentNullException.ThrowIfNull(freeze);
        ArgumentNullException.ThrowIfNull(commit);

        lock (_gate)
        {
            ThrowIfCompositionFaulted();
            if (_frozen || _contributionFinalization != 0)
            {
                throw new InvalidOperationException(
                    "Semantic contribution targets must be scheduled before the successful outermost AddKoan declaration completes.");
            }

            if (!_scheduledTargets.TryAdd(
                    typeof(TTarget),
                    new ScheduledContributionTarget<TTarget, TPlan>(targetForOwner, freeze, commit)))
            {
                throw new InvalidOperationException(
                    $"Semantic contribution target '{typeof(TTarget).FullName}' already has a compiler for this host. Keep one concern-owned target compiler.");
            }
        }
    }

    public bool TryBeginModuleInitialization()
    {
        if (Volatile.Read(ref _moduleInitialization) == 3)
        {
            var failure = _moduleInitializationFailure;
            throw new InvalidOperationException(
                "The previous Koan module initialization failed for this service collection. " +
                "Fix the reported cause and start with a new service collection; partial registration cannot be retried safely." +
                (failure is null ? string.Empty : $" Original failure: {failure.Message}"),
                failure);
        }

        return Interlocked.CompareExchange(ref _moduleInitialization, 1, 0) == 0;
    }

    public void FailModuleInitialization(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        _moduleInitializationFailure = failure;
        Volatile.Write(ref _moduleInitialization, 3);
        FailComposition(failure);
    }

    public void FailComposition(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        lock (_gate) _compositionFailure ??= failure;
    }

    public void CompleteModuleInitialization(
        KoanApplicationReferenceManifest manifest,
        SemanticHostConstitution constitution,
        SemanticModuleRuntime modules)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(constitution);
        ArgumentNullException.ThrowIfNull(modules);

        Constitution = constitution;
        Modules = modules;
        IServiceCollection target;
        lock (_gate) target = _services;
        target.AddSingleton(manifest);
        target.AddSingleton(constitution);
        target.AddSingleton(modules);
        Volatile.Write(ref _moduleInitialization, 2);
    }

    private void Exit(bool complete)
    {
        var finalize = false;
        lock (_gate)
        {
            if (_compositionDepth <= 0) return;
            finalize = complete && _compositionDepth == 1 && _contributionFinalization == 0;
        }

        if (finalize) FinalizeContributions();

        lock (_gate)
        {
            _compositionDepth--;
            if (complete && _compositionDepth == 0) _frozen = true;
        }
    }

    private void PrepareCompletion()
    {
        var finalize = false;
        lock (_gate)
        {
            ThrowIfCompositionFaulted();
            finalize = _compositionDepth == 1 && _contributionFinalization == 0;
        }

        if (finalize) FinalizeContributions();
    }

    private void FinalizeContributions()
    {
        IScheduledContributionTarget[] scheduled;
        SemanticHostConstitution? constitution = null;
        SemanticModuleRuntime? modules = null;
        IServiceCollection target;
        lock (_gate)
        {
            ThrowIfCompositionFaulted();
            target = _services;
            if (_contributionFinalization == 2) return;
            if (_contributionFinalization != 0)
            {
                throw new InvalidOperationException("Semantic contribution targets are already being finalized for this host.");
            }

            scheduled = _scheduledTargets.Values
                .OrderBy(static target => target.TargetType.AssemblyQualifiedName, StringComparer.Ordinal)
                .ToArray();
            if (scheduled.Length > 0)
            {
                if (Constitution is null || Modules is null)
                {
                    var failure = new InvalidOperationException(
                        "Koan cannot compile semantic contributions before the host constitution and active retained modules exist.");
                    _contributionFinalization = 3;
                    _compositionFailure ??= failure;
                    throw failure;
                }

                constitution = Constitution;
                modules = Modules;
            }
            _contributionFinalization = 1;
        }

        try
        {
            var pending = scheduled
                .Select(target => target.Compile(constitution!, modules!))
                .ToArray();
            var snapshot = new SemanticContributionCompilationSnapshot(
                pending.Select(static result => result.Snapshot));

            foreach (var result in pending) result.Commit(target);
            target.AddSingleton(snapshot);

            lock (_gate) _contributionFinalization = 2;
        }
        catch (Exception exception)
        {
            lock (_gate)
            {
                _contributionFinalization = 3;
                _compositionFailure ??= exception;
            }

            throw;
        }
    }

    private void ThrowIfCompositionFaulted()
    {
        if (_compositionFailure is null) return;
        throw new InvalidOperationException(
            "Koan application composition failed after the service collection may have changed. " +
            "Fix the reported cause and start with a new service collection; partial composition cannot be retried safely. " +
            $"Original failure: {_compositionFailure.Message}",
            _compositionFailure);
    }

    internal sealed class CompositionLease : IDisposable
    {
        private SemanticCompositionSession? _owner;
        private bool _complete;

        internal CompositionLease(SemanticCompositionSession owner)
        {
            _owner = owner;
        }

        public void Complete()
        {
            _owner?.PrepareCompletion();
            _complete = true;
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.Exit(_complete);
        }
    }

    private interface IScheduledContributionTarget
    {
        Type TargetType { get; }

        SemanticPendingContributionResult Compile(
            SemanticHostConstitution constitution,
            SemanticModuleRuntime modules);
    }

    private sealed class ScheduledContributionTarget<TTarget, TPlan>(
        Func<SemanticId, TTarget> targetForOwner,
        Func<TPlan> freeze,
        Action<IServiceCollection, TPlan> commit) : IScheduledContributionTarget
    {
        public Type TargetType => typeof(TTarget);

        public SemanticPendingContributionResult Compile(
            SemanticHostConstitution constitution,
            SemanticModuleRuntime modules)
        {
            var snapshot = SemanticContributionCompiler.Compile(
                constitution,
                modules,
                targetForOwner);
            var plan = freeze();
            return new SemanticPendingContributionResult(
                snapshot,
                services => commit(services, plan));
        }
    }
}
