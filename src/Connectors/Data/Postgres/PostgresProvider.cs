using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Core.Security;
using Koan.Core.Services;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Abstractions.Transactions;
using Koan.Data.Connector.Postgres.Infrastructure;
using Koan.Data.Connector.Postgres.Runtime;
using Koan.Data.Core;
using Koan.Data.Core.Readiness;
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

namespace Koan.Data.Connector.Postgres;

[ProviderPriority(14)]
[KoanService(ServiceKind.Database, shortCode: Constants.Provider, name: "PostgreSQL",
    ContainerImage = "postgres", DefaultTag = "18.4", DefaultPorts = [5432],
    Capabilities = ["protocol=postgres"],
    Volumes = ["./Data/postgres-18:/var/lib/postgresql"],
    AppEnv = ["Koan__Data__Postgres__ConnectionString={scheme}://{host}:{port}", "Koan__Data__Postgres__Database=Koan"],
    Scheme = "postgres", Host = "postgres", EndpointPort = 5432, UriPattern = "postgres://{host}:{port}",
    LocalScheme = "postgres", LocalHost = "localhost", LocalPort = 5432, LocalPattern = "postgres://{host}:{port}")]
public sealed partial class PostgresProvider :
    IDataStoreFactory,
    IDataSourceNodeFactory,
    IDataSourceIntegrationFactory,
    IDataAdapterSetup,
    IAtomicCommitProvider,
    IHeldTransactionProvider
{
    private const string MaintenanceDatabase = "postgres";

    public string Provider => Constants.Provider;
    public IReadOnlyCollection<string> Aliases => ["postgresql", "npgsql"];
    public IReadOnlyCollection<string> ReferenceIdentities => ["Koan.Data.Connector.Postgres"];
    public StoreProfile Profile => NpgsqlDialectHelper.Store;

    public void DescribeClaims(IDataClaims claims) => RelationalDialectExtensions.DescribeClaims(this, claims);

    public DataAdapterSetupDescriptor DescribeSetup() => new("PostgreSQL",
    [
        new(nameof(PostgresOptions.ConnectionString), "Connection string", DataProviderSetupFieldKind.ConnectionString,
            Placeholder: "Host=localhost;Database=Koan;Username=postgres;Password=...")
    ]);

    public async Task<DataProviderProbeResult> Probe(
        IServiceProvider services, DataProviderProbeContext candidate, CancellationToken ct = default)
    {
        var connectionString = candidate.Require(nameof(PostgresOptions.ConnectionString));
        if (connectionString.Equals("auto", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("PostgreSQL candidate setup requires a concrete connection string.");
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand("SELECT 1", connection);
        _ = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return DataProviderProbeResult.Ready("The PostgreSQL target answered a read-only query.");
    }

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        var connector = services.GetRequiredService<NpgsqlConnector>();
        var route = ResolveRoute(services, plan.Source);
        var auto = IsAuto(route.ConnectionString);
        var password = NpgsqlConnector.ExtractPassword(route.ConnectionString);
        var credential = password is not null
            ? CredentialResolver.Optional.FromOptions(Constants.Configuration.Password, password)
            : CredentialResolver.NoneExpected;

        var probe = new RelationalProbe(
            connector,
            this,
            probedRoute =>
            {
                var target = auto ? probedRoute : route.ConnectionString;
                var maintenance = NpgsqlConnector.MaintenanceConnectionString(target, MaintenanceDatabase);
                return new RelationalRoute(
                    route.Source,
                    maintenance,
                    NpgsqlConnector.ResolveUnitKey(maintenance, route.SearchPath),
                    route.Plan.Access,
                    route.Plan.StorageLifecycle);
            },
            probeSql: "SELECT 1",
            describeReached: (_, _) => ValueTask.FromResult<string?>("PostgreSQL server answered a read-only probe."));

        string ActiveConnection(AdapterNode node) =>
            auto ? node.Route ?? route.ConnectionString : route.ConnectionString;

        return new DataSourceNodeDescriptor
        {
            Route = auto ? "auto" : NpgsqlConnector.DisplayRoute(route.ConnectionString),
            DiscoveryService = auto ? Constants.Provider : null,
            Owner = probe,
            Profile = new AdapterProfile
            {
                Names = ((INamingProvider)this).Names,
                Timeout = TimeSpan.FromSeconds(5),
                Credential = credential
            },
            ProvisionConsent = route.Options.AllowProductionDdl,
            Lifecycle = new DataLifecycleSteps(
                Validate: async (node, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    var active = ActiveConnection(node);
                    if (IsAuto(active))
                    {
                        return DataTargetValidation.Invalid(
                            AdapterReason.NotConfigured,
                            $"PostgreSQL source '{route.Source}' did not resolve a connection string.",
                            "Configure Koan:Data:Postgres:ConnectionString or start PostgreSQL discovery.");
                    }

                    NpgsqlConnectionStringBuilder builder;
                    try
                    {
                        builder = NpgsqlConnector.Build(active);
                    }
                    catch (ArgumentException error)
                    {
                        return DataTargetValidation.Invalid(
                            AdapterReason.Misconfigured,
                            Redactor.DeIdentify(error.Message),
                            "Configure a valid PostgreSQL connection string.",
                            untilChanged: true,
                            error: () => error);
                    }

                    try
                    {
                        if (await NpgsqlDialectHelper.DatabaseExists(active, MaintenanceDatabase, ct).ConfigureAwait(false))
                            return DataTargetValidation.Present;

                        var dbName = builder.Database;
                        return DataTargetValidation.Missing(
                            $"PostgreSQL database '{dbName}' does not exist.",
                            $"Provision or create PostgreSQL database '{dbName}' for source '{route.Source}'.",
                            whenUncreatable: () => new InvalidOperationException(
                                $"{route.Plan.StorageLifecycle}/{route.Plan.Access} PostgreSQL source '{route.Source}' requires existing database '{dbName}'."));
                    }
                    catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        var reason = AdapterReason.Unreachable;
                        var meaning = Profile.Failures?.Classify(error, out _);
                        if (meaning is { Kind: not AdapterFailureKind.Unknown } m)
                            reason = AdapterReason.From(m.Kind);
                        return DataTargetValidation.Invalid(
                            reason,
                            Redactor.DeIdentify(error.Message),
                            $"Ensure PostgreSQL at '{NpgsqlConnector.DisplayRoute(active)}' is reachable.",
                            untilChanged: reason is AdapterReason.Misconfigured or AdapterReason.Unauthenticated);
                    }
                },
                Provision: async (node, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    var active = ActiveConnection(node);
                    await CreateDatabase(active, ct).ConfigureAwait(false);
                    return StepVerdict.Fine;
                },
                Verify: async (node, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    var active = ActiveConnection(node);
                    var targetRoute = route.Relational with
                    {
                        ConnectionString = active,
                        UnitKey = NpgsqlConnector.ResolveUnitKey(active, route.SearchPath)
                    };
                    await using var conn = await connector.Open(targetRoute, ConnectionUse.ReadOnly, ct)
                        .ConfigureAwait(false);
                    await using var command = conn.CreateCommand();
                    command.CommandText = "SELECT 1";
                    _ = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
                    return StepVerdict.Fine;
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
        var route = ResolveRoute(services, source);
        var connector = services.GetRequiredService<NpgsqlConnector>();
        return new RelationalSourceIntegration(
            lane => connector.CreateConnection(route.ReadLanes[lane]),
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
            new PostgresInspector(route, connector, this));
    }

    public ValueTask<IAtomicCommitScope> BeginAtomicCommit(IServiceProvider services, string source, CancellationToken ct)
    {
        var route = ResolveRoute(services, source);
        route.Plan.Demand(DataOperationEffect.Write, "atomic commit");
        var connector = services.GetRequiredService<NpgsqlConnector>();
        var transactions = services.GetRequiredService<RelationalTransactionManager>();
        return transactions.BeginAtomic(route.Relational, connector, this, ct);
    }

    public ValueTask<IHeldTransaction> BeginHeld(IServiceProvider services, string source, CancellationToken ct)
    {
        var route = ResolveRoute(services, source);
        route.Plan.Demand(DataOperationEffect.Write, "held transaction");
        var connector = services.GetRequiredService<NpgsqlConnector>();
        var transactions = services.GetRequiredService<RelationalTransactionManager>();
        return transactions.BeginHeld(route.Relational, connector, this, TimeSpan.FromSeconds(30), ct);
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

        return new RelationalStore<TEntity, TKey>(services, binding, new RelationalStoreContext
        {
            Dialect = this,
            Connector = connector,
            Route = route.Relational,
            SchemaPolicy = new RelationalSchemaPolicy
            {
                Ddl = route.Options.DdlPolicy,
                Matching = route.Options.SchemaMatching,
                AllowProductionDdl = route.Options.AllowProductionDdl,
                DefaultSchema = route.SearchPath,
                StorageLifecycle = route.Plan.StorageLifecycle,
                Access = route.Plan.Access
            },
            CreateDdl = () => new NpgsqlDdlExecutor(route.Relational, connector, transactions, this, verifyIndexes: true),
            JsonTextColumnsQueryable = false
        });
    }

    /// <summary>
    /// Server, port, database and search path: the parts that place a table. Credentials and pool settings do not,
    /// so two spellings of one database compare equal. An unparsable connection falls back to its plan identity.
    /// </summary>
    public string? ResolveStoreIdentity(IServiceProvider services, string source)
    {
        var route = ResolveRoute(services, source);
        var schema = (route.SearchPath ?? string.Empty).Replace(" ", string.Empty).ToLowerInvariant();
        string server;
        try
        {
            var builder = NpgsqlConnector.Build(route.ConnectionString);
            var database = string.IsNullOrWhiteSpace(builder.Database) ? builder.Username : builder.Database;
            server = $"{builder.Host?.ToLowerInvariant()}|{builder.Port}|{database?.ToLowerInvariant()}";
        }
        catch (ArgumentException)
        {
            server = route.Plan.ConnectionIdentity;
        }
        return DataSourceRegistry.IdentityOf($"{server}|{schema}");
    }

    /// <summary>
    /// Asks the servers, through an advisory lock keyed by database, whether the two routes reach one database
    /// (<see cref="NpgsqlStoreProof"/>). Different databases, or one database under different schemas, are proven apart.
    /// </summary>
    public ValueTask<bool> ProveDistinctStores(
        IServiceProvider services,
        string source,
        string other,
        CancellationToken ct = default)
    {
        var first = ResolveRoute(services, source);
        var second = ResolveRoute(services, other);
        return NpgsqlStoreProof.Distinct(first.ConnectionString, first.SearchPath, second.ConnectionString, second.SearchPath, ct);
    }

    /// <summary>
    /// The id in the reserved <c>__koan_store</c> table of the route's schema (DATA-0148). It is created only where the
    /// source may create a table (Managed + ReadWrite, <c>DdlPolicy=AutoCreate</c>, the production DDL gate); otherwise
    /// it is read.
    /// </summary>
    public ValueTask<string?> ReadStoreMarker(
        IServiceProvider services,
        string source,
        bool create,
        CancellationToken ct = default)
    {
        var route = ResolveRoute(services, source);
        var allowed = create && RelationalDdlGate.MayCreate(
            services.GetRequiredService<AdapterGraph>(),
            route.Plan, route.Options.DdlPolicy, route.Options.AllowProductionDdl);
        return NpgsqlStoreMarker.Read(route.ConnectionString, route.SearchPath, this, this, allowed, ct);
    }

    internal PostgresRoute ResolveRoute(IServiceProvider services, string source)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var registry = services.GetRequiredService<DataSourceRegistry>();
        var options = services.GetRequiredService<IOptions<PostgresOptions>>().Value;
        var resolvedSource = string.IsNullOrWhiteSpace(source) ? Constants.DefaultSource : source;
        var connection = AdapterConnectionResolver.ResolveRoutedConnection(
            configuration, registry, Provider, resolvedSource, options.ConnectionString, this);
        var searchPath = AdapterConnectionResolver.GetSourceSetting(
            configuration, registry, Provider, resolvedSource, "SearchPath", options.SearchPath, this);
        var plan = registry.GetPlan(resolvedSource, Provider, connection);
        var readLanes = registry.GetSource(resolvedSource)?.ReadLanes?
            .Where(static lane => !string.IsNullOrWhiteSpace(lane.Value.ConnectionString))
            .ToDictionary(
                static lane => lane.Key,
                static lane => lane.Value.ConnectionString,
                StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var relational = new RelationalRoute(
            resolvedSource,
            connection,
            NpgsqlConnector.ResolveUnitKey(connection, searchPath),
            plan.Access,
            plan.StorageLifecycle);
        return new PostgresRoute(
            resolvedSource,
            connection,
            searchPath,
            options,
            plan,
            readLanes,
            relational);
    }

    public NameGrammar Names { get; } = new() { MaxBytes = 63 };

    public StorageNamingCapability GetNamingCapability(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<PostgresOptions>>().Value;
        return new StorageNamingCapability
        {
            Style = options.NamingStyle,
            Separator = options.Separator,
            PartitionSeparator = '#',
            Partition = new PartitionTokenPolicy { GuidFormat = "N", Lowercase = true },
        };
    }

    private static bool IsAuto(string value) =>
        string.IsNullOrWhiteSpace(value) ||
        string.Equals(value.Trim(), "auto", StringComparison.OrdinalIgnoreCase);
}

internal sealed record PostgresRoute(
    string Source,
    string ConnectionString,
    string SearchPath,
    PostgresOptions Options,
    DataSourcePlan Plan,
    IReadOnlyDictionary<string, string> ReadLanes,
    RelationalRoute Relational);
