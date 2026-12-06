using System.Data.Common;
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
using Koan.Data.Connector.SqlServer.Infrastructure;
using Koan.Data.Connector.SqlServer.Runtime;
using Koan.Data.Core;
using Koan.Data.Core.Readiness;
using Koan.Data.Relational;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.SqlServer;

[ProviderPriority(15)]
[KoanService(ServiceKind.Database, shortCode: Constants.Service, name: "SQL Server",
    ContainerImage = "mcr.microsoft.com/mssql/server", DefaultTag = "2025-CU6-GDR1-ubuntu-24.04",
    DefaultPorts = [1433], Capabilities = ["protocol=mssql"],
    Env = ["ACCEPT_EULA=Y", "MSSQL_SA_PASSWORD"], Volumes = ["./Data/mssql-2025:/var/opt/mssql"],
    AppEnv = ["Koan__Data__SqlServer__ConnectionString={scheme}://{host}:{port}"],
    Scheme = "mssql", Host = "mssql", EndpointPort = 1433, UriPattern = "mssql://{host}:{port}",
    LocalScheme = "mssql", LocalHost = "localhost", LocalPort = 1433, LocalPattern = "mssql://{host}:{port}")]
public sealed partial class SqlServerProvider :
    IDataStoreFactory,
    IDataSourceNodeFactory,
    IDataSourceIntegrationFactory,
    IDataAdapterSetup,
    IAtomicCommitProvider,
    IHeldTransactionProvider
{
    private const string MaintenanceDatabase = "master";

    public string Provider => Constants.Provider;
    public IReadOnlyCollection<string> Aliases => [Constants.Service, "microsoft.sqlserver"];
    public IReadOnlyCollection<string> ReferenceIdentities => ["Koan.Data.Connector.SqlServer"];
    public StoreProfile Profile => ProfileData;

    public void DescribeClaims(IDataClaims claims) => RelationalDialectExtensions.DescribeClaims(this, claims);

    public DataAdapterSetupDescriptor DescribeSetup() => new("SQL Server",
    [
        new(nameof(SqlServerOptions.ConnectionString), "Connection string", DataProviderSetupFieldKind.ConnectionString,
            Placeholder: "Server=localhost;Database=Koan;User Id=sa;Password=...")
    ]);

    public async Task<DataProviderProbeResult> Probe(
        IServiceProvider services, DataProviderProbeContext candidate, CancellationToken ct = default)
    {
        var connectionString = candidate.Require(nameof(SqlServerOptions.ConnectionString));
        if (connectionString.Equals("auto", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("SQL Server candidate setup requires a concrete connection string.");
        await using var connection = new SqlConnection(SqlServerConnector.Build(connectionString).ConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new SqlCommand("SELECT 1", connection);
        _ = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return DataProviderProbeResult.Ready("The SQL Server target answered a read-only query.");
    }

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        var connector = services.GetRequiredService<SqlServerConnector>();
        var route = ResolveRoute(services, plan.Source);
        var auto = IsAuto(route.ConnectionString);
        var password = SqlServerConnector.ExtractPassword(route.ConnectionString);
        var credential = password is not null
            ? CredentialResolver.Optional.FromOptions(Constants.Configuration.Password, password)
            : CredentialResolver.NoneExpected;

        var probe = new RelationalProbe(
            connector,
            this,
            probedRoute =>
            {
                var target = auto ? probedRoute : route.ConnectionString;
                var maintenance = SqlServerConnector.MaintenanceConnectionString(target);
                return new RelationalRoute(
                    route.Source,
                    maintenance,
                    SqlServerConnector.ResolveUnitKey(maintenance),
                    route.Plan.Access,
                    route.Plan.StorageLifecycle);
            },
            probeSql: "SELECT 1",
            describeReached: (_, _) => ValueTask.FromResult<string?>("SQL Server answered a read-only probe."));

        string ActiveConnection(AdapterNode node) =>
            auto ? node.Route ?? route.ConnectionString : route.ConnectionString;

        return new DataSourceNodeDescriptor
        {
            Route = auto ? "auto" : SqlServerConnector.DisplayRoute(route.ConnectionString),
            DiscoveryService = auto ? Constants.Service : null,
            Owner = probe,
            Profile = new AdapterProfile
            {
                Names = ((INamingProvider)this).Names,
                Timeout = TimeSpan.FromSeconds(10),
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
                            $"SQL Server source '{route.Source}' did not resolve a connection string.",
                            "Configure Koan:Data:SqlServer:ConnectionString or start SQL Server discovery.");
                    }

                    SqlConnectionStringBuilder builder;
                    try
                    {
                        builder = SqlServerConnector.Build(active);
                    }
                    catch (ArgumentException error)
                    {
                        return DataTargetValidation.Invalid(
                            AdapterReason.Misconfigured,
                            Redactor.DeIdentify(error.Message),
                            "Configure a valid SQL Server connection string.",
                            untilChanged: true,
                            error: () => error);
                    }

                    try
                    {
                        if (await SqlServerConnector.DatabaseExists(active, ct).ConfigureAwait(false))
                            return DataTargetValidation.Present;

                        var dbName = string.IsNullOrWhiteSpace(builder.InitialCatalog) ? MaintenanceDatabase : builder.InitialCatalog;
                        return DataTargetValidation.Missing(
                            $"SQL Server database '{dbName}' does not exist.",
                            $"Provision or create SQL Server database '{dbName}' for source '{route.Source}'.",
                            whenUncreatable: () => new InvalidOperationException(
                                $"{route.Plan.StorageLifecycle}/{route.Plan.Access} SQL Server source '{route.Source}' requires existing database '{dbName}'."));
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
                            $"Ensure SQL Server at '{SqlServerConnector.DisplayRoute(active)}' is reachable.",
                            untilChanged: reason is AdapterReason.Misconfigured or AdapterReason.Unauthenticated);
                    }
                },
                Provision: async (node, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    await CreateDatabase(ActiveConnection(node), ct).ConfigureAwait(false);
                    return StepVerdict.Fine;
                },
                Verify: async (node, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    var active = ActiveConnection(node);
                    var targetRoute = route.Relational with
                    {
                        ConnectionString = active,
                        UnitKey = SqlServerConnector.ResolveUnitKey(active)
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
        var connector = services.GetRequiredService<SqlServerConnector>();
        return new RelationalSourceIntegration(
            lane => connector.CreateConnection(route.ReadLanes[lane]),
            route.ReadLanes.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase),
            static (connection, ct) => connection.BeginTransactionAsync(ct).AsTask(),
            new SqlServerInspector(route.Relational, route.Schema, connector, this));
    }

    public ValueTask<IAtomicCommitScope> BeginAtomicCommit(IServiceProvider services, string source, CancellationToken ct)
    {
        var route = ResolveRoute(services, source);
        route.Plan.Demand(DataOperationEffect.Write, "atomic commit");
        var connector = services.GetRequiredService<SqlServerConnector>();
        var transactions = services.GetRequiredService<RelationalTransactionManager>();
        return transactions.BeginAtomic(route.Relational, connector, this, ct);
    }

    public ValueTask<IHeldTransaction> BeginHeld(IServiceProvider services, string source, CancellationToken ct)
    {
        var route = ResolveRoute(services, source);
        route.Plan.Demand(DataOperationEffect.Write, "held transaction");
        var connector = services.GetRequiredService<SqlServerConnector>();
        var transactions = services.GetRequiredService<RelationalTransactionManager>();
        return transactions.BeginHeld(route.Relational, connector, this, TimeSpan.FromSeconds(30), ct);
    }

    public IDataStore<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider services, IDataStoreBinding binding)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(binding);

        var route = ResolveRoute(services, binding.Source);
        var connector = services.GetRequiredService<SqlServerConnector>();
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
                DefaultSchema = route.Schema,
                StorageLifecycle = route.Plan.StorageLifecycle,
                Access = route.Plan.Access
            },
            CreateDdl = () => new SqlServerDdlExecutor(route.Relational, connector, transactions, this),
            JsonTextColumnsQueryable = true
        });
    }

    /// <summary>
    /// The resolved connection and schema, the parts that place a table. The value is a one-way digest; a server spelled
    /// two ways yields two values, so a Move between them is refused (DATA-0143).
    /// </summary>
    public string? ResolveStoreIdentity(IServiceProvider services, string source)
    {
        var route = ResolveRoute(services, source);
        return DataSourceRegistry.IdentityOf($"{Provider}\n{route.ConnectionString}\n{route.Schema}");
    }

    internal SqlServerRoute ResolveRoute(IServiceProvider services, string source)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var registry = services.GetRequiredService<DataSourceRegistry>();
        var options = services.GetRequiredService<IOptions<SqlServerOptions>>().Value;
        var resolvedSource = string.IsNullOrWhiteSpace(source) ? Constants.DefaultSource : source;
        var connection = AdapterConnectionResolver.ResolveRoutedConnection(
            configuration, registry, Provider, resolvedSource, options.ConnectionString, this);
        var schema = AdapterConnectionResolver.GetSourceSetting(
            configuration, registry, Provider, resolvedSource, "Schema", options.Schema, this);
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
            SqlServerConnector.ResolveUnitKey(connection),
            plan.Access,
            plan.StorageLifecycle);
        return new SqlServerRoute(resolvedSource, connection, schema, options, plan, relational, readLanes);
    }

    public NameGrammar Names { get; } = new() { MaxBytes = 128 };

    public StorageNamingCapability GetNamingCapability(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<SqlServerOptions>>().Value;
        return new StorageNamingCapability
        {
            Style = options.NamingStyle,
            Separator = options.Separator,
            PartitionSeparator = '#',
            Partition = new PartitionTokenPolicy { GuidFormat = "N", Lowercase = true },
        };
    }

    private static bool IsAuto(string? connectionString) =>
        string.IsNullOrWhiteSpace(connectionString) ||
        string.Equals(connectionString.Trim(), "auto", StringComparison.OrdinalIgnoreCase);
}

internal sealed record SqlServerRoute(
    string Source,
    string ConnectionString,
    string Schema,
    SqlServerOptions Options,
    DataSourcePlan Plan,
    RelationalRoute Relational,
    IReadOnlyDictionary<string, string> ReadLanes);
