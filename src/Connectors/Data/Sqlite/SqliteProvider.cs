using System.Data.Common;
using Koan.Core;
using Koan.Core.Services;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Abstractions.Transactions;
using Koan.Data.Connector.Sqlite.Infrastructure;
using Koan.Data.Connector.Sqlite.Runtime;
using Koan.Data.Core;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Orchestration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.Sqlite;

[ProviderPriority(10)]
[KoanService(ServiceKind.Database, shortCode: Constants.Provider, name: "SQLite",
    DeploymentKind = DeploymentKind.InProcess,
    Capabilities = ["protocol=file"],
    Volumes = ["./Data/sqlite:/data"],
    AppEnv = ["Koan__Data__Sqlite__ConnectionString=Data Source=/data/app.db"],
    Scheme = "file", Host = "", EndpointPort = 0,
    UriPattern = "Data Source={path}", LocalScheme = "file", LocalHost = "", LocalPort = 0,
    LocalPattern = "Data Source={path}")]
public sealed partial class SqliteProvider :
    IDataStoreFactory,
    IDataSourceIntegrationFactory,
    IDataAdapterSetup,
    IAtomicCommitProvider,
    IHeldTransactionProvider
{
    public string Provider => Constants.Provider;
    public IReadOnlyCollection<string> Aliases => ["sqlite3"];
    public IReadOnlyCollection<string> ReferenceIdentities => ["Koan.Data.Connector.Sqlite"];
    public StoreProfile Profile => ProfileData;

    internal static bool HandlesProvider(string provider) =>
        string.Equals(provider, Constants.Provider, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(provider, "sqlite3", StringComparison.OrdinalIgnoreCase);

    public void DescribeClaims(IDataClaims claims) => RelationalDialectExtensions.DescribeClaims(this, claims);

    public DataAdapterSetupDescriptor DescribeSetup() => new("SQLite",
    [
        new(nameof(SqliteOptions.ConnectionString), "Connection string",
            DataProviderSetupFieldKind.ConnectionString, Placeholder: "Data Source=data/app.db")
    ]);

    public async Task<DataProviderProbeResult> Probe(
        IServiceProvider services,
        DataProviderProbeContext candidate,
        CancellationToken ct = default)
    {
        var connectionString = candidate.Require(nameof(SqliteOptions.ConnectionString));
        if (connectionString.Equals("auto", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("SQLite candidate setup requires a concrete connection string.");
        var builder = new SqliteConnectionStringBuilder(connectionString);
        var memory = builder.Mode == SqliteOpenMode.Memory ||
                     builder.DataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase);
        if (!memory && !builder.DataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            var root = services.GetService<IHostEnvironment>()?.ContentRootPath;
            var path = Path.IsPathRooted(builder.DataSource) || string.IsNullOrWhiteSpace(root)
                ? Path.GetFullPath(builder.DataSource)
                : Path.GetFullPath(Path.Combine(root, builder.DataSource));
            if (!File.Exists(path))
            {
                var parent = Path.GetDirectoryName(path);
                if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
                    throw new DirectoryNotFoundException();
                return DataProviderProbeResult.Reachable(
                    "The SQLite database can be provisioned at the submitted file path.");
            }
            builder.DataSource = path;
            builder.Mode = SqliteOpenMode.ReadOnly;
        }

        await using var connection = new SqliteConnection(builder.ToString());
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        _ = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return DataProviderProbeResult.Ready("The SQLite target answered a read-only query.");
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
        var connections = services.GetRequiredService<SqliteConnections>();
        return new RelationalSourceIntegration(
            lane => connections.Create(route.ReadLanes[lane], route.Source, nonCreating: true),
            route.ReadLanes.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase),
            static async (connection, ct) =>
            {
                await using var pragma = connection.CreateCommand();
                pragma.CommandText = "PRAGMA query_only = ON";
                await pragma.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                return ((SqliteConnection)connection).BeginTransaction(deferred: true);
            },
            new SqliteInspector(route, connections, this));
    }

    /// <summary>
    /// One native transaction over the route (DATA-0158): <c>BEGIN IMMEDIATE</c> on a dedicated connection that every
    /// repository, schema and lifecycle read of this route in the calling flow then shares until the scope is disposed.
    /// </summary>
    public ValueTask<IAtomicCommitScope> BeginAtomicCommit(IServiceProvider services, string source, CancellationToken ct)
    {
        var route = ResolveRoute(services, source);
        route.Policy.Demand(DataOperationEffect.Write, "atomic commit");
        return services.GetRequiredService<SqliteConnections>().BeginUnit(route.ConnectionString, route.Source, ct);
    }

    /// <summary>
    /// One native transaction held from the start of a scope (DATA-0166): the same unit as an atomic commit, begun after
    /// this process's other holds of the database have ended, and taking one operation at a time.
    /// </summary>
    public ValueTask<IHeldTransaction> BeginHeld(IServiceProvider services, string source, CancellationToken ct)
    {
        var route = ResolveRoute(services, source);
        route.Policy.Demand(DataOperationEffect.Write, "held transaction");
        return services.GetRequiredService<SqliteConnections>().BeginHeldUnit(route.ConnectionString, route.Source, ct);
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
        var connections = services.GetRequiredService<SqliteConnections>();
        var isReadOnly = route.Policy.Access == DataSourceAccess.ReadOnly;
        var preserveJournal = route.Policy.StorageLifecycle == StorageLifecycle.External || isReadOnly;

        return new RelationalStore<TEntity, TKey>(services, binding, new RelationalStoreOperations
        {
            Dialect = this,
            SchemaPolicy = new RelationalSchemaPolicy
            {
                Ddl = route.Options.DdlPolicy,
                Matching = route.Options.SchemaMatching,
                AllowProductionDdl = route.Options.AllowProductionDdl,
                DefaultSchema = "main",
                StorageLifecycle = route.Policy.StorageLifecycle,
                Access = route.Policy.Access
            },
            OpenConnection = async ct => await connections.Open(
                route.ConnectionString,
                route.Source,
                ct,
                nonCreating: isReadOnly,
                preserveJournalMode: preserveJournal).ConfigureAwait(false),
            OpenReadOnlySession = ct => OpenReadOnlySqliteSession(
                connections, route, isReadOnly, preserveJournal, ct),
            BeginLocalTransaction = static (conn, immediate, ct) => immediate
                ? ValueTask.FromResult<DbTransaction>(((SqliteConnection)conn).BeginTransaction(deferred: false))
                : conn.BeginTransactionAsync(ct),
            CurrentTransactionUnit = () => connections.CurrentUnit(route.ConnectionString, route.Source),
            CreateDdl = () => new SqliteDdlExecutor(route, connections, this),
            JsonTextColumnsQueryable = true
        });
    }

    private static async Task<RelationalSession> OpenReadOnlySqliteSession(
        SqliteConnections connections,
        SqliteRoute route,
        bool isReadOnly,
        bool preserveJournal,
        CancellationToken ct)
    {
        if (connections.CurrentUnit(route.ConnectionString, route.Source) is { IsHeld: true } unit)
        {
            var turn = await unit.Enter(ct).ConfigureAwait(false);
            try
            {
                await SetQueryOnly(unit.Connection, unit.Transaction, on: true, ct).ConfigureAwait(false);
                return new RelationalSession(
                    unit.Connection,
                    unit.Transaction,
                    ownedConnection: false,
                    inCallerTransaction: true,
                    ownedTransaction: false,
                    turn: turn,
                    onDisposeAsync: () => new ValueTask(
                        SetQueryOnly(unit.Connection, unit.Transaction, on: false, CancellationToken.None)));
            }
            catch
            {
                turn.Dispose();
                throw;
            }
        }

        var connection = await connections.Open(
                route.ConnectionString,
                route.Source,
                ct,
                nonCreating: isReadOnly,
                pooled: false,
                preserveJournalMode: preserveJournal)
            .ConfigureAwait(false);
        try
        {
            await SetQueryOnly(connection, transaction: null, on: true, ct).ConfigureAwait(false);
            return new RelationalSession(
                connection,
                transaction: null,
                ownedConnection: true,
                inCallerTransaction: false);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static Task SetQueryOnly(DbConnection connection, DbTransaction? transaction, bool on, CancellationToken ct) =>
        AdoCommands.Execute(
            connection,
            on ? QueryOnlyOnPragma : QueryOnlyOffPragma,
            parameters: null,
            transaction,
            ct);

    public string? ResolveStoreIdentity(IServiceProvider services, string source)
    {
        var route = ResolveRoute(services, source);
        return services.GetRequiredService<SqliteConnections>().StoreIdentity(route.ConnectionString, route.Source);
    }

    /// <summary>
    /// Two sources whose identities differ are proven apart when either is an in-memory database (one per source and
    /// connection, which Koan keeps itself), when either file does not exist yet, or when both files take SQLite's write
    /// lock at once. Nothing is written. A URI data source is not proven.
    /// </summary>
    public ValueTask<bool> ProveDistinctStores(
        IServiceProvider services,
        string source,
        string other,
        CancellationToken ct = default)
    {
        var first = ResolveRoute(services, source);
        var second = ResolveRoute(services, other);
        return services.GetRequiredService<SqliteConnections>()
            .ProveDistinct(first.ConnectionString, second.ConnectionString, ct);
    }

    /// <summary>
    /// The id in the database's reserved <c>__koan_store</c> table (DATA-0148). It is created only where the source may
    /// create a table (Managed + ReadWrite, <c>DdlPolicy=AutoCreate</c>, the production DDL gate); otherwise it is read.
    /// </summary>
    public ValueTask<string?> ReadStoreMarker(
        IServiceProvider services,
        string source,
        bool create,
        CancellationToken ct = default)
    {
        var route = ResolveRoute(services, source);
        var allowed = create && Koan.Data.Relational.Orchestration.RelationalDdlGate.MayCreate(
            services.GetRequiredService<Koan.Core.Nodes.AdapterGraph>(),
            route.Policy, route.Options.DdlPolicy, route.Options.AllowProductionDdl);
        return services.GetRequiredService<SqliteConnections>().ReadMarker(route.ConnectionString, route.Source, allowed, ct);
    }

    internal SqliteRoute ResolveRoute(IServiceProvider services, string source)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var registry = services.GetRequiredService<DataSourceRegistry>();
        var defaults = services.GetRequiredService<IOptions<SqliteOptions>>().Value;
        var resolvedSource = string.IsNullOrWhiteSpace(source) ? Constants.DefaultSource : source;
        var connection = AdapterConnectionResolver.ResolveRoutedConnection(
            configuration, registry, Provider, resolvedSource, defaults.ConnectionString, this);
        var readLanes = registry.GetSource(resolvedSource)?.ReadLanes?
            .Where(static lane => !string.IsNullOrWhiteSpace(lane.Value.ConnectionString) &&
                                  !string.Equals(lane.Value.ConnectionString, "auto", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(static lane => lane.Key, static lane => lane.Value.ConnectionString,
                StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return new SqliteRoute(
            resolvedSource,
            connection,
            defaults,
            registry.GetPlan(resolvedSource, Provider, connection),
            readLanes);
    }

    public StorageNamingCapability GetNamingCapability(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<SqliteOptions>>().Value;
        return new StorageNamingCapability
        {
            Style = options.NamingStyle,
            Separator = options.Separator,
            PartitionSeparator = '#',
            Partition = PartitionTokenPolicy.Default
        };
    }
}
