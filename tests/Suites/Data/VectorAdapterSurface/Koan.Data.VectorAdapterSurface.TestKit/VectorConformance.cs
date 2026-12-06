using System.Runtime.ExceptionServices;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Testing;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.TestKit;

/// <summary>
/// Vector's single conformance class (vector §9, ARCH-0151). Derives core's <see cref="AdapterConformance"/>
/// directly and holds every vector mandate spec, AODB isolation/annex spec, and surface spec as test methods.
/// Every vector store's test project derives this class once and supplies only its <see cref="IVectorAdapterTestFactory"/>
/// and boot settings — zero capability flags and zero skips for missing capabilities.
/// </summary>
public abstract partial class VectorConformance<TFactory> : AdapterConformance, IAsyncLifetime
    where TFactory : class, IVectorAdapterTestFactory
{
    private const string DefaultVectorSourceNodeId = "vector:default";

    /// <summary>The two routed sources the Database cell drives (ambient shard values).</summary>
    protected const string SourceA = "vshard_a";
    protected const string SourceB = "vshard_b";

    protected static readonly float[] PointA = [1f, 0f, 0f, 0f, 0f, 0f, 0f, 0f];
    protected static readonly float[] PointB = [0f, 1f, 0f, 0f, 0f, 0f, 0f, 0f];

    protected TFactory Factory { get; }
    protected ITestOutputHelper Output { get; }
    protected IntegrationHost? Host { get; private set; }

    private IDisposable? _hostScope;

    protected VectorConformance(TFactory factory, ITestOutputHelper output)
    {
        Factory = factory ?? throw new ArgumentNullException(nameof(factory));
        Output = output ?? throw new ArgumentNullException(nameof(output));
    }

    /// <inheritdoc />
    protected sealed override string Node => DefaultVectorSourceNodeId;

    /// <summary>
    /// Follows <c>vector:default</c> to the elected physical vector source node when present so core's
    /// <see cref="AdapterConformance.ProbeContract"/>, <see cref="AdapterConformance.SecretRedaction"/>, and
    /// <see cref="AdapterConformance.HostClock"/> inspect the live adapter source node.
    /// </summary>
    protected override AdapterNode? ResolveNode(AdapterGraph graph)
    {
        if (!graph.TryGetNode(DefaultVectorSourceNodeId, out var anchor)) return null;
        foreach (var dep in anchor.Declaration.Dependencies)
        {
            if (dep.NodeId is { } id && graph.TryGetNode(id, out var physical)) return physical;
        }
        return anchor;
    }

    /// <summary>Configuration settings for booting a conformance host against the fixture's backing store.</summary>
    protected abstract IReadOnlyDictionary<string, string?> SettingsForBoot();

    /// <summary>
    /// Points the adapter under test at <paramref name="port"/> on loopback with <paramref name="credential"/> for
    /// core probe, secret-redaction, host-clock, and failure-classification specs.
    /// </summary>
    protected abstract void Point(KoanIntegrationHost.Builder host, int port, string credential);

    /// <summary>
    /// Points the adapter at an unreachable target for <see cref="AdapterConformance.ProbeContract"/>,
    /// <see cref="AdapterConformance.SecretRedaction"/>, and <see cref="FailureClassification_classifies_unreachable_store"/>.
    /// Defaults to <see cref="Point"/> for network stores.
    /// </summary>
    protected virtual void PointUnreachable(KoanIntegrationHost.Builder host, int port, string credential)
        => Point(host, port, credential);

    /// <inheritdoc />
    protected sealed override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => Point(host, port, credential);

    /// <inheritdoc />
    protected sealed override void ConfigureUnreachable(KoanIntegrationHost.Builder host, int port, string credential)
        => PointUnreachable(host, port, credential);

    /// <summary>True when <see cref="SettingsForBoot"/> defines <c>VectorReadOnly</c>.</summary>
    protected virtual bool HasReadOnlySource => false;

    /// <summary>True when <see cref="SettingsForBoot"/> defines <c>VectorExternal</c>.</summary>
    protected virtual bool HasExternalSource => false;

    /// <summary>Hook for adapter-specific space declarations added alongside the standard conformance spaces.</summary>
    protected virtual void ConfigureSpaces(KoanApplicationBuilder koan) { }

    /// <summary>Hook for adapters whose writes need settling before the next search.</summary>
    protected virtual Task Settle<TEntity>(string id, float[] query) where TEntity : class, IEntity<string>
        => Task.CompletedTask;

    /// <summary>Hook to tear down an external backend started per spec. Default no-op (shared factory owns container).</summary>
    protected virtual ValueTask DisposeBackend() => ValueTask.CompletedTask;

    public async ValueTask InitializeAsync()
    {
        if (!Factory.IsAvailable) return;
        AggregateConfigs.Reset();
        await Factory.Reset().ConfigureAwait(false);
        Host = await KoanIntegrationHost.Configure()
            .WithSettings(SettingsForBoot())
            .ConfigureServices(services => services.AddKoan(DeclareStandardSpaces))
            .Start(TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
        _hostScope = AppHost.PushScope(Host.Services);
    }

    public async ValueTask DisposeAsync()
    {
        var failures = new List<Exception>();
        try { _hostScope?.Dispose(); }
        catch (Exception ex) { failures.Add(ex); }

        try
        {
            if (Host is not null) await Host.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) { failures.Add(ex); }

        try { await DisposeBackend().ConfigureAwait(false); }
        catch (Exception ex) { failures.Add(ex); }

        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException("Vector conformance host teardown failed.", failures);
    }

    /// <summary>Fails loudly when backing infrastructure is unavailable (no silent skips).</summary>
    protected void RequireBackingStore()
    {
        if (!Factory.IsAvailable || Host is null)
        {
            throw new InvalidOperationException(
                Factory.UnavailableReason ?? "Vector backing store unavailable. Ensure fixture setup completed successfully.");
        }
    }

    protected string NewPartition(string? label = null)
    {
        var suffix = label is null ? string.Empty : $"-{label}";
        return $"vec-{Guid.CreateVersion7():n}{suffix}";
    }

    protected static float[] Point(float x, float y = 0f) => [x, y, 0f, 0f, 0f, 0f, 0f, 0f];

    protected float[] Embed(string category, int seed) =>
        EmbeddingFactory.ForCategory(category, seed, Factory.EmbeddingDimension);

    protected static object? Value(DataObject value, string name) =>
        Assert.Single(value.Properties, property => property.Name == name).Value;

    protected void Space<TEntity>(
        VectorSpaceBuilder<TEntity> space,
        string name,
        VectorMetric metric = VectorMetric.Cosine)
        where TEntity : class, IEntity<string> => space
        .Name(name)
        .Dimensions(Factory.EmbeddingDimension)
        .Metric(metric)
        .Visibility(VectorVisibility.Session);

    protected IVectorSearchRepository<VectorConformancePartitionDoc, string> Repository() =>
        Host!.Services.GetRequiredService<IVectorService>()
            .TryGetRepository<VectorConformancePartitionDoc, string>()
        ?? throw new InvalidOperationException("Vector conformance repository did not resolve.");

    protected async Task<BoundHost> Boot(
        Action<KoanApplicationBuilder>? extraDeclare = null,
        IReadOnlyDictionary<string, string?>? extraSettings = null)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var kv in SettingsForBoot()) settings[kv.Key] = kv.Value;
        if (extraSettings is not null)
        {
            foreach (var kv in extraSettings) settings[kv.Key] = kv.Value;
        }

        var host = await KoanIntegrationHost.Configure()
            .WithSettings(settings)
            .ConfigureServices(services => services.AddKoan(koan =>
            {
                DeclareStandardSpaces(koan);
                extraDeclare?.Invoke(koan);
            }))
            .Start(TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
        return new BoundHost(host);
    }

    protected void DeclareStandardSpaces(KoanApplicationBuilder koan)
    {
        var shared = koan.Data.Source("VectorConformance");
        shared.Vector<VectorConformanceTenantDoc>(space => Space(space, "tenant"));
        shared.Vector<VectorConformancePartitionDoc>(space => Space(space, "partition"));
        shared.Vector<TodoVector>(space => Space(space, "TodosVector"));
        shared.Vector<VectorSimilarityCosineDoc>(space => Space(space, "sim_cosine", VectorMetric.Cosine));
        shared.Vector<VectorSimilarityEuclideanDoc>(space => Space(space, "sim_euclidean", VectorMetric.Euclidean));
        shared.Vector<VectorSimilarityDotProductDoc>(space => Space(space, "sim_dot", VectorMetric.DotProduct));
        shared.Vector<VectorManagedFieldDoc>(space => Space(space, "managed"));

        koan.Data.Source(SourceA).Vector<VectorConformanceShardedDoc>(space => Space(space, "sharded"));
        koan.Data.Source(SourceB).Vector<VectorConformanceShardedDoc>(space => Space(space, "sharded"));

        if (HasReadOnlySource)
            koan.Data.Source("VectorReadOnly").Vector<VectorConformanceReadOnlyDoc>(space => Space(space, "readonly"));
        if (HasExternalSource)
            koan.Data.Source("VectorExternal").Vector<VectorConformanceExternalDoc>(space => Space(space, "external"));

        ConfigureSpaces(koan);
    }

    protected static async Task AssertReadOnlySourcePolicy<TEntity>()
        where TEntity : class, IEntity<string>
    {
        using (EntityContext.Source("VectorReadOnly"))
        {
            await Vector<TEntity>.Sync();
            await Assert.ThrowsAsync<DataSourcePolicyException>(() => Vector<TEntity>.Save("blocked", Point(1)));
            await Assert.ThrowsAsync<DataSourcePolicyException>(() => Vector<TEntity>.Clear());
            await Assert.ThrowsAsync<DataSourcePolicyException>(() => Vector<TEntity>.EnsureCreated());
        }
    }

    protected static async Task AssertExternalSourcePolicy<TEntity>()
        where TEntity : class, IEntity<string>
    {
        using (EntityContext.Source("VectorExternal"))
        {
            Assert.Null(await Vector<TEntity>.Get("missing"));
            await Assert.ThrowsAsync<DataSourcePolicyException>(() => Vector<TEntity>.EnsureCreated());
        }
    }

    protected sealed class FloatToleranceComparer(float tolerance) : IEqualityComparer<float>
    {
        public bool Equals(float left, float right) => Math.Abs(left - right) <= tolerance;
        public int GetHashCode(float value) => 0;
    }

    protected sealed class BoundHost : IAsyncDisposable
    {
        private readonly IntegrationHost _host;
        private readonly IDisposable _scope;

        internal BoundHost(IntegrationHost host)
        {
            _host = host;
            _scope = host.Enter();
        }

        public IServiceProvider Services => _host.Services;

        public async ValueTask DisposeAsync()
        {
            _scope.Dispose();
            await _host.DisposeAsync().ConfigureAwait(false);
        }
    }
}
