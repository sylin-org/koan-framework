using Koan.Core.Naming;
using System.Data.Common;
using Koan.Core;
using Koan.Core.Services;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Abstractions.Transactions;
using Koan.Data.Connector.Cockroach.Infrastructure;
using Koan.Data.Connector.Cockroach.Runtime;
using Koan.Data.Core;
using Koan.Data.Relational;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Npgsql;
using Koan.Data.Relational.Npgsql.Runtime;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Koan.Data.Connector.Cockroach;

[ProviderPriority(13)]
[KoanService(ServiceKind.Database, shortCode: Constants.Provider, name: "CockroachDB",
    ContainerImage = "cockroachdb/cockroach", DefaultTag = "v26.2.3", DefaultPorts = [26257],
    Capabilities = ["protocol=postgres"],
    Volumes = ["./Data/cockroach-26.2:/cockroach/cockroach-data"],
    AppEnv = ["Koan__Data__Cockroach__ConnectionString={scheme}://{host}:{port}", "Koan__Data__Cockroach__Database=Koan"],
    Scheme = "cockroach", Host = "cockroach", EndpointPort = 26257, UriPattern = "cockroach://{host}:{port}",
    LocalScheme = "cockroach", LocalHost = "localhost", LocalPort = 26257, LocalPattern = "cockroach://{host}:{port}")]
public sealed partial class CockroachProvider :
    IDataStoreFactory,
    IDataSourceIntegrationFactory,
    IDataAdapterSetup,
    IAtomicCommitProvider,
    IDisposable,
    IAsyncDisposable
{
    private readonly RelationalTransactionHub _transactions = new(new CockroachTransactionDriver());

    public string Provider => Constants.Provider;
    public IReadOnlyCollection<string> Aliases => [Constants.Alias];
    public IReadOnlyCollection<string> ReferenceIdentities => ["Koan.Data.Connector.Cockroach"];
    public StoreProfile Profile => NpgsqlDialectHelper.Store;

    public void DescribeClaims(IDataClaims claims) => RelationalDialectExtensions.DescribeClaims(this, claims);

    public DataAdapterSetupDescriptor DescribeSetup() => new("CockroachDB",
    [
        new(nameof(CockroachOptions.ConnectionString), "Connection string", DataProviderSetupFieldKind.ConnectionString,
            Placeholder: "Host=localhost;Port=26257;Database=Koan;Username=root")
    ]);

    public async Task<DataProviderProbeResult> Probe(
        IServiceProvider services, DataProviderProbeContext candidate, CancellationToken ct = default)
    {
        var connectionString = candidate.Require(nameof(CockroachOptions.ConnectionString));
        if (connectionString.Equals("auto", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("CockroachDB candidate setup requires a concrete connection string.");
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand("SELECT 1", connection);
        _ = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return DataProviderProbeResult.Ready("The CockroachDB target answered a read-only query.");
    }

    public DataSourceIntegrationDescriptor DescribeSource(string source) => new(
        SourceIntegrationCapabilities.RegisteredRecords | SourceIntegrationCapabilities.RegisteredScalar,
        SourceInspectionCapabilities.ListContainers | SourceInspectionCapabilities.ResolveAddress |
        SourceInspectionCapabilities.DescribeContainer | SourceInspectionCapabilities.SampleRecords,
        ["sql"],
        enforcesReadLanes: true);

    public IDataSourceIntegration CreateSource(IServiceProvider services, string source)
    {
        var route = ResolveRoute(services, source);
        return new RelationalSourceIntegration(
            lane => new NpgsqlConnection(route.ReadLanes[lane]),
            route.ReadLanes.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase),
            static async (connection, ct) =>
            {
                var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
                try
                {
                    await using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = "SET TRANSACTION READ ONLY";
                    await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    return transaction;
                }
                catch
                {
                    await transaction.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            },
            new CockroachInspector(route, this));
    }

    public ValueTask<IAtomicCommitScope> BeginAtomicCommit(IServiceProvider services, string source, CancellationToken ct)
    {
        var route = ResolveRoute(services, source);
        route.Plan.Demand(DataOperationEffect.Write, "atomic commit");
        var connector = services.GetRequiredService<NpgsqlConnector>();
        var transactions = services.GetRequiredService<RelationalTransactionManager>();
        var relRoute = new RelationalRoute(route.Source, route.ConnectionString, NpgsqlConnector.ResolveUnitKey(route.ConnectionString, route.SearchPath), route.Plan.Access, route.Plan.StorageLifecycle);
        return transactions.BeginAtomic(relRoute, connector, this, ct);
    }

    public IDataStore<TEntity, TKey> Create<TEntity, TKey>(
        IServiceProvider services,
        IDataStoreBinding binding)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(binding);

        var route = ResolveRoute(services, binding.Source);
        var connector = services.GetRequiredService<NpgsqlConnector>();
        var transactions = services.GetRequiredService<RelationalTransactionManager>();
        var relRoute = new RelationalRoute(
            route.Source,
            route.ConnectionString,
            NpgsqlConnector.ResolveUnitKey(route.ConnectionString, route.SearchPath),
            route.Plan.Access,
            route.Plan.StorageLifecycle);

        return new RelationalStore<TEntity, TKey>(services, binding, new RelationalStoreContext
        {
            Dialect = this,
            Connector = connector,
            Route = relRoute,
            SchemaPolicy = new RelationalSchemaPolicy
            {
                Ddl = route.Options.DdlPolicy,
                Matching = route.Options.SchemaMatching,
                AllowProductionDdl = route.Options.AllowProductionDdl,
                DefaultSchema = route.SearchPath,
                StorageLifecycle = route.Plan.StorageLifecycle,
                Access = route.Plan.Access
            },
            CreateDdl = () => new NpgsqlDdlExecutor(relRoute, connector, transactions, this, verifyIndexes: false),
            JsonTextColumnsQueryable = false
        });
    }

    /// <summary>
    /// The resolved connection and search path, the parts that place a table. The value is a one-way digest; a store
    /// spelled two ways yields two values, so a Move between them is refused (DATA-0143).
    /// </summary>
    public string? ResolveStoreIdentity(IServiceProvider services, string source)
    {
        var route = ResolveRoute(services, source);
        return DataSourceRegistry.IdentityOf($"{Provider}\n{route.ConnectionString}\n{route.SearchPath}");
    }

    internal CockroachRoute ResolveRoute(IServiceProvider services, string source)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var registry = services.GetRequiredService<DataSourceRegistry>();
        var options = services.GetRequiredService<IOptions<CockroachOptions>>().Value;
        var resolvedSource = string.IsNullOrWhiteSpace(source) ? Constants.DefaultSource : source;
        var connection = AdapterConnectionResolver.ResolveRoutedConnection(
            configuration, registry, Provider, resolvedSource, options.ConnectionString, this);
        var searchPath = AdapterConnectionResolver.GetSourceSetting(
            configuration, registry, Provider, resolvedSource, "SearchPath", options.SearchPath, this);
        var readLanes = registry.GetSource(resolvedSource)?.ReadLanes?
            .Where(static lane => !string.IsNullOrWhiteSpace(lane.Value.ConnectionString))
            .ToDictionary(
                static lane => lane.Key,
                static lane => lane.Value.ConnectionString,
                StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return new CockroachRoute(
            resolvedSource,
            connection,
            searchPath,
            options,
            registry.GetPlan(resolvedSource, Provider, connection),
            readLanes);
    }

    public NameGrammar Names { get; } = new() { MaxBytes = 63 };

    public StorageNamingCapability GetNamingCapability(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<CockroachOptions>>().Value;
        return new StorageNamingCapability
        {
            Style = options.NamingStyle,
            Separator = options.Separator,
            PartitionSeparator = '#',
            Partition = new PartitionTokenPolicy { GuidFormat = "N", Lowercase = true },
        };
    }

    public void Dispose() => _transactions.Dispose();
    public ValueTask DisposeAsync() => _transactions.DisposeAsync();

    private sealed class CockroachTransactionDriver : IRelationalTransactionDriver
    {
        public TimeSpan HoldWaitTimeout => TimeSpan.FromSeconds(30);

        public string ResolveUnitKey(string connectionString, string source)
        {
            try
            {
                var builder = new NpgsqlConnectionStringBuilder(connectionString);
                var database = string.IsNullOrWhiteSpace(builder.Database) ? builder.Username : builder.Database;
                var searchPath = (builder.SearchPath ?? string.Empty).Replace(" ", string.Empty).ToLowerInvariant();
                return $"{builder.Host?.ToLowerInvariant()}|{builder.Port}|{database?.ToLowerInvariant()}|{searchPath}";
            }
            catch (ArgumentException)
            {
                return connectionString;
            }
        }

        public async Task<DbConnection> OpenDedicatedConnection(
            string connectionString,
            string source,
            CancellationToken ct)
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
            var connection = new NpgsqlConnection(builder.ConnectionString);
            try
            {
                await connection.OpenAsync(ct).ConfigureAwait(false);
                return connection;
            }
            catch
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        public async Task<DbTransaction> BeginAtomicTransaction(DbConnection connection, CancellationToken ct) =>
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        public Task<(DbTransaction Transaction, Func<ValueTask>? ReleaseLock)> BeginHeldTransaction(
            DbConnection connection,
            string unitKey,
            TimeSpan waitTimeout,
            CancellationToken ct) =>
            throw new NotSupportedException("CockroachDB does not support held transactions.");

        public Exception CreateHoldTimeoutException(TimeSpan waitTimeout) =>
            new TimeoutException($"Another transaction kept the CockroachDB store for {waitTimeout}.");
    }
}

internal sealed record CockroachRoute(
    string Source,
    string ConnectionString,
    string SearchPath,
    CockroachOptions Options,
    DataSourcePlan Plan,
    IReadOnlyDictionary<string, string> ReadLanes);
