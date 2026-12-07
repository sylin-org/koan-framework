using System.Collections.Concurrent;
using System.Collections.Frozen;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.Sqlite;
using Koan.Data.Core;
using Koan.Data.Relational;
using Koan.Data.Relational.Execution;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Vector.Connector.SqliteVec;

/// <summary>
/// Creates vec0 stores over the SQLite adapter's published connector and declares each source as a node: the route is
/// the SQLite adapter's (its <c>LocalRoute</c>, keeper, and posture), and vec0 is loaded by the connector on every open.
/// </summary>
[ProviderPriority(Infrastructure.Constants.Provider.Priority)]
public sealed class SqliteVecAdapterFactory : IVectorStoreFactory, IDataSourceNodeFactory
{
    private readonly IConfiguration _configuration;
    private readonly DataSourceRegistry _sources;
    private readonly SqliteVecOptions _options;
    private readonly IOptions<SqliteOptions> _sqlite;
    private readonly SqliteVecNative _native = new();
    private readonly ConcurrentDictionary<string, byte> _loading = new(StringComparer.Ordinal);

    public SqliteVecAdapterFactory(
        IConfiguration configuration,
        DataSourceRegistry sources,
        IOptions<SqliteVecOptions> options,
        IOptions<SqliteOptions> sqlite,
        SqliteProvider dialect)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        ArgumentNullException.ThrowIfNull(options);
        _options = Validate(options.Value);
        _sqlite = sqlite ?? throw new ArgumentNullException(nameof(sqlite));
        ArgumentNullException.ThrowIfNull(dialect);

        StoreProfile = new StoreProfile(
            singleWriterProcess: true,
            failures: dialect.Store.Failures,
            maxMetadataBytes: _options.MaxMetadataBytesPerPoint);
        VectorProfile = new VectorProfile(
            metrics: FrozenSet.ToFrozenSet([VectorMetric.Cosine, VectorMetric.Euclidean]),
            maxBatchPoints: int.MaxValue,
            maxSearchCandidates: _options.MaxSearchCandidates,
            idForm: StorageIdForm.Any,
            batchAtomic: true,
            accuracy: VectorSearchAccuracy.Exact,
            reportsWriteOutcomes: true);
    }

    public string Provider => Infrastructure.Constants.Provider.Name;
    public IReadOnlyCollection<string> Aliases => Infrastructure.Constants.Provider.Aliases;
    public StoreProfile StoreProfile { get; }
    public VectorProfile VectorProfile { get; }

    public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new()
    {
        Style = StorageNamingStyle.EntityType,
        PartitionSeparator = '#',
        Partition = PartitionTokenPolicy.Default
    };

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);
        var connector = services.GetRequiredService<SqliteConnector>();
        var dialect = services.GetRequiredService<SqliteProvider>();
        var profile = new AdapterProfile
        {
            Names = ((INamingProvider)this).Names,
            Timeout = _sqlite.Value.BusyTimeout
        };

        RelationalRoute route;
        try
        {
            route = Route(connector, plan.Source, plan);
        }
        catch (Exception error)
        {
            return new DataSourceNodeDescriptor
            {
                Profile = profile,
                Lifecycle = new DataLifecycleSteps(
                    Validate: (_, _) => ValueTask.FromResult(DataTargetValidation.Invalid(
                        AdapterReason.Misconfigured,
                        Redactor.DeIdentify(error.Message),
                        "Configure a valid SQLite connection string for SqliteVec, or pair it with a SQLite source.",
                        untilChanged: true,
                        error: () => error)))
            };
        }

        var probe = new RelationalProbe(connector, dialect, () => route, "SELECT vec_version()");
        return new DataSourceNodeDescriptor
        {
            Route = route.Local?.ToString() ?? Redactor.DeIdentify(route.ConnectionString),
            Owner = probe,
            Profile = profile,
            ProvisionConsent = plan.Settings.TryGetValue(Infrastructure.Constants.Configuration.ProvisionConsent, out var raw) &&
                               bool.TryParse(raw, out var consent) && consent,
            Lifecycle = new DataLifecycleSteps(
                Validate: (_, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    if (route.Local is not { IsInMemory: false } local || File.Exists(local.Path))
                        return ValueTask.FromResult(DataTargetValidation.Present);
                    if (Directory.Exists(local.Path))
                        return ValueTask.FromResult(DataTargetValidation.Invalid(
                            AdapterReason.Misconfigured,
                            $"SqliteVec database path '{local.Path}' is a directory.",
                            "Configure ConnectionString to a SQLite file path.",
                            untilChanged: true));
                    return ValueTask.FromResult(DataTargetValidation.Missing(
                        $"SqliteVec database file '{local.Path}' does not exist.",
                        $"Provision or create '{local.Path}' for source '{route.Source}'.",
                        whenUncreatable: () => new FileNotFoundException(
                            $"{plan.StorageLifecycle}/{plan.Access} SqliteVec source '{route.Source}' requires existing database '{local.Path}'.",
                            local.Path)));
                },
                Provision: async (_, ct) =>
                {
                    if (route.Local is { IsInMemory: false } local) local.EnsureDirectory(isFile: true);
                    await using var connection = await connector.Open(route, ConnectionUse.Dedicated, ct).ConfigureAwait(false);
                    return StepVerdict.Fine;
                },
                Verify: async (_, ct) =>
                {
                    var probed = await probe.Probe(route.Local?.ToString() ?? route.ConnectionString, ct).ConfigureAwait(false);
                    if (!probed.Reachable)
                        return StepVerdict.CouldNot(
                            probed.Reason ?? AdapterReason.Unreachable,
                            probed.Message,
                            probed.Correction ?? $"Ensure the SqliteVec database for source '{route.Source}' is accessible.");
                    return string.IsNullOrWhiteSpace(probed.Message) ? StepVerdict.Fine : StepVerdict.FineWith(probed.Message);
                })
        };
    }

    public IVectorStore<TKey> CreateStore<TEntity, TKey>(
        IServiceProvider services,
        IDataStoreBinding binding,
        VectorSpacePlan plan)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);
        var connector = services.GetRequiredService<SqliteConnector>();
        return new SqliteVecStore<TKey>(
            connector,
            services.GetRequiredService<SqliteProvider>(),
            Route(connector, plan.Source, binding?.Plan));
    }

    // A source with no connection of its own pairs with the same-named SQLite source; vec0 joins every connection the
    // connector opens for that database, once per route.
    private RelationalRoute Route(SqliteConnector connector, string source, DataSourcePlan? plan)
    {
        var name = string.IsNullOrWhiteSpace(source) ? "Default" : source;
        var connection = AdapterConnectionResolver.ResolveRoutedConnection(
            _configuration, _sources, Provider, name, _options.ConnectionString, this);
        if (IsAutomatic(connection))
            connection = AdapterConnectionResolver.ResolveRoutedConnection(
                _configuration, _sources, Infrastructure.Constants.Provider.PairedDataProvider, name,
                _sqlite.Value.ConnectionString, this);
        plan ??= _sources.GetPlan(name, Provider, connection);
        var route = connector.ResolveRoute(connection, name, plan.Access, plan.StorageLifecycle);
        if (_loading.TryAdd(route.UnitKey, 0)) connector.OnOpen(route, _native.Load);
        return route;
    }

    private static bool IsAutomatic(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        string.Equals(value.Trim(), Infrastructure.Constants.Configuration.Automatic, StringComparison.OrdinalIgnoreCase);

    private static SqliteVecOptions Validate(SqliteVecOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.MaxMetadataBytesPerPoint <= 0)
            throw new InvalidOperationException("SqliteVecOptions.MaxMetadataBytesPerPoint must be greater than zero.");
        if (value.MaxSearchCandidates is <= 0 or > Infrastructure.Constants.Native.MaxNearest)
            throw new InvalidOperationException(
                $"SqliteVecOptions.MaxSearchCandidates must be between 1 and {Infrastructure.Constants.Native.MaxNearest}, vec0's ceiling for one search.");
        return value;
    }
}
