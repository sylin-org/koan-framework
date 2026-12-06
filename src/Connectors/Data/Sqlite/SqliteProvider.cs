using System.Data.Common;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Services;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Abstractions.Transactions;
using Koan.Data.Connector.Sqlite.Infrastructure;
using Koan.Data.Connector.Sqlite.Runtime;
using Koan.Data.Core;
using Koan.Data.Core.Readiness;
using Koan.Data.Relational;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;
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
    IDataSourceNodeFactory,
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
            var path = LocalRoute.Of(builder.DataSource, "data/Koan.sqlite", root).Path;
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

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        var connector = services.GetRequiredService<SqliteConnector>();
        var defaults = services.GetRequiredService<IOptions<SqliteOptions>>().Value;

        ResolvedRoute resolved;
        try
        {
            resolved = ResolveRoute(services, plan.Source);
        }
        catch (Exception error)
        {
            return new DataSourceNodeDescriptor
            {
                Route = null,
                Owner = null,
                Profile = new AdapterProfile
                {
                    Names = ((INamingProvider)this).Names,
                    Timeout = defaults.BusyTimeout
                },
                Lifecycle = new DataLifecycleSteps(
                    Validate: (_, _) => ValueTask.FromResult(DataTargetValidation.Invalid(
                        AdapterReason.Misconfigured,
                        Redactor.DeIdentify(error.Message),
                        "Configure a valid SQLite connection string.",
                        untilChanged: true,
                        error: () => error)))
            };
        }

        var route = resolved.Route;
        var probe = new RelationalProbe(
            connector,
            this,
            () => route,
            describeReached: async (conn, ct) =>
            {
                var mode = await SqliteConnector.ReadJournalMode(conn, ct).ConfigureAwait(false);
                return mode is null
                    ? null
                    : $"SQLite database reachable (journalMode={mode}, busyTimeout={defaults.BusyTimeout}, synchronous={SqliteConnector.Spell(defaults.Synchronous)}).";
            });

        return new DataSourceNodeDescriptor
        {
            Route = route.Local?.ToString() ?? Redactor.DeIdentify(route.ConnectionString),
            Owner = probe,
            Profile = new AdapterProfile
            {
                Names = ((INamingProvider)this).Names,
                Timeout = defaults.BusyTimeout
            },
            ProvisionConsent = defaults.AllowProductionDdl,
            Lifecycle = new DataLifecycleSteps(
                Validate: (_, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    if (route.Local is not { IsInMemory: false } local)
                        return ValueTask.FromResult(DataTargetValidation.Present);

                    if (Directory.Exists(local.Path))
                    {
                        return ValueTask.FromResult(DataTargetValidation.Invalid(
                            AdapterReason.Misconfigured,
                            $"SQLite database path '{local.Path}' is a directory.",
                            "Configure ConnectionString to a SQLite file path.",
                            untilChanged: true,
                            error: () => new IOException($"SQLite database path '{local.Path}' is a directory.")));
                    }

                    if (File.Exists(local.Path))
                        return ValueTask.FromResult(DataTargetValidation.Present);

                    // Non-creating policies (External, ReadOnly, NoDdl, Validate) validate schema over ConnectionUse.ReadOnly
                    // so missing tables/files raise SchemaMismatchException without touching disk.
                    if (!plan.UsesLegacyProvisioningReadiness || defaults.DdlPolicy != RelationalDdlPolicy.AutoCreate)
                        return ValueTask.FromResult(DataTargetValidation.Present);

                    return ValueTask.FromResult(DataTargetValidation.Missing(
                        $"SQLite database file '{local.Path}' does not exist.",
                        $"Provision or create '{local.Path}' for source '{route.Source}'.",
                        whenUncreatable: () => new FileNotFoundException(
                            $"{plan.StorageLifecycle}/{plan.Access} SQLite source '{route.Source}' requires existing database '{local.Path}'.",
                            local.Path)));
                },
                Provision: async (_, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    if (route.Local is { IsInMemory: false } local)
                        local.EnsureDirectory(isFile: true);
                    await using var conn = await connector.Open(route, ConnectionUse.Dedicated, ct).ConfigureAwait(false);
                    return StepVerdict.Fine;
                },
                Verify: async (_, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    if (route.Local is { IsInMemory: false } local && !File.Exists(local.Path))
                    {
                        if (!plan.UsesLegacyProvisioningReadiness || defaults.DdlPolicy != RelationalDdlPolicy.AutoCreate)
                            return StepVerdict.Fine;
                        return StepVerdict.CouldNot(
                            AdapterReason.Unreachable,
                            $"SQLite database file '{local.Path}' could not be verified after provisioning.",
                            $"Ensure directory '{Path.GetDirectoryName(local.Path)}' is writable.");
                    }

                    var probed = await probe.Probe(route.Local?.ToString() ?? route.ConnectionString, ct)
                        .ConfigureAwait(false);
                    if (!probed.Reachable)
                    {
                        return StepVerdict.CouldNot(
                            probed.Reason ?? AdapterReason.Unreachable,
                            probed.Message,
                            probed.Correction ?? $"Ensure SQLite database for source '{route.Source}' is accessible.");
                    }

                    return string.IsNullOrWhiteSpace(probed.Message)
                        ? StepVerdict.Fine
                        : StepVerdict.FineWith(probed.Message);
                })
        };
    }

    public DataSourceIntegrationDescriptor DescribeSource(string source) => new(
        SourceIntegrationCapabilities.RegisteredRecords | SourceIntegrationCapabilities.RegisteredScalar,
        SourceInspectionCapabilities.ListContainers | SourceInspectionCapabilities.ResolveAddress |
        SourceInspectionCapabilities.DescribeContainer | SourceInspectionCapabilities.SampleRecords,
        ["sql"],
        enforcesReadLanes: true);

    public IDataSourceIntegration CreateSource(IServiceProvider services, string source)
    {
        var resolved = ResolveRoute(services, source);
        var connector = services.GetRequiredService<SqliteConnector>();
        return new RelationalSourceIntegration(
            lane => connector.CreateConnection(resolved.ReadLanes[lane], resolved.Route.Source, nonCreating: true),
            resolved.ReadLanes.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase),
            static async (connection, ct) =>
            {
                await using var pragma = connection.CreateCommand();
                pragma.CommandText = "PRAGMA query_only = ON";
                await pragma.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                return ((SqliteConnection)connection).BeginTransaction(deferred: true);
            },
            new SqliteInspector(resolved.Route, connector, this));
    }

    /// <summary>
    /// One native transaction over the route (DATA-0158): <c>BEGIN IMMEDIATE</c> on a dedicated connection that every
    /// repository, schema and lifecycle read of this route in the calling flow then shares until the scope is disposed.
    /// </summary>
    public ValueTask<IAtomicCommitScope> BeginAtomicCommit(IServiceProvider services, string source, CancellationToken ct)
    {
        var resolved = ResolveRoute(services, source);
        resolved.Plan.Demand(DataOperationEffect.Write, "atomic commit");
        var connector = services.GetRequiredService<SqliteConnector>();
        var transactions = services.GetRequiredService<RelationalTransactionManager>();
        return transactions.BeginAtomic(resolved.Route, connector, this, ct);
    }

    /// <summary>
    /// One native transaction held from the start of a scope (DATA-0166): the same unit as an atomic commit, begun after
    /// this process's other holds of the database have ended, and taking one operation at a time.
    /// </summary>
    public ValueTask<IHeldTransaction> BeginHeld(IServiceProvider services, string source, CancellationToken ct)
    {
        var resolved = ResolveRoute(services, source);
        resolved.Plan.Demand(DataOperationEffect.Write, "held transaction");
        var connector = services.GetRequiredService<SqliteConnector>();
        var transactions = services.GetRequiredService<RelationalTransactionManager>();
        return transactions.BeginHeld(resolved.Route, connector, this, resolved.Options.BusyTimeout, ct);
    }

    public IDataStore<TEntity, TKey> Create<TEntity, TKey>(
        IServiceProvider services,
        IDataStoreBinding binding)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(binding);

        var resolved = ResolveRoute(services, binding.Source);
        var connector = services.GetRequiredService<SqliteConnector>();
        var transactions = services.GetRequiredService<RelationalTransactionManager>();

        return new RelationalStore<TEntity, TKey>(services, binding, new RelationalStoreContext
        {
            Dialect = this,
            Connector = connector,
            Route = resolved.Route,
            SchemaPolicy = new RelationalSchemaPolicy
            {
                Ddl = resolved.Options.DdlPolicy,
                Matching = resolved.Options.SchemaMatching,
                AllowProductionDdl = resolved.Options.AllowProductionDdl,
                DefaultSchema = "main",
                StorageLifecycle = resolved.Plan.StorageLifecycle,
                Access = resolved.Plan.Access
            },
            CreateDdl = () => new SqliteDdlExecutor(resolved.Route, connector, transactions, this),
            JsonTextColumnsQueryable = true
        });
    }

    public string? ResolveStoreIdentity(IServiceProvider services, string source)
    {
        var resolved = ResolveRoute(services, source);
        return services.GetRequiredService<SqliteConnector>().StoreIdentity(resolved.Route.ConnectionString, resolved.Route.Source);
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
        return services.GetRequiredService<SqliteConnector>().ProveDistinct(first.Route, second.Route, ct);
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
        var resolved = ResolveRoute(services, source);
        var allowed = create && RelationalDdlGate.MayCreate(
            services.GetRequiredService<AdapterGraph>(),
            resolved.Plan, resolved.Options.DdlPolicy, resolved.Options.AllowProductionDdl);
        return services.GetRequiredService<SqliteConnector>().ReadMarker(resolved.Route, this, allowed, ct);
    }

    internal ResolvedRoute ResolveRoute(IServiceProvider services, string source)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var registry = services.GetRequiredService<DataSourceRegistry>();
        var connector = services.GetRequiredService<SqliteConnector>();
        var defaults = services.GetRequiredService<IOptions<SqliteOptions>>().Value;
        var resolvedSource = string.IsNullOrWhiteSpace(source) ? Constants.DefaultSource : source;
        var connection = AdapterConnectionResolver.ResolveRoutedConnection(
            configuration, registry, Provider, resolvedSource, defaults.ConnectionString, this);
        var plan = registry.GetPlan(resolvedSource, Provider, connection);
        var route = connector.ResolveRoute(connection, resolvedSource, plan.Access, plan.StorageLifecycle);
        var readLanes = registry.GetSource(resolvedSource)?.ReadLanes?
            .Where(static lane => !string.IsNullOrWhiteSpace(lane.Value.ConnectionString) &&
                                  !string.Equals(lane.Value.ConnectionString, "auto", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(static lane => lane.Key, static lane => lane.Value.ConnectionString,
                StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return new ResolvedRoute(route, defaults, plan, readLanes);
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

    internal sealed record ResolvedRoute(
        RelationalRoute Route,
        SqliteOptions Options,
        DataSourcePlan Plan,
        IReadOnlyDictionary<string, string> ReadLanes);
}
