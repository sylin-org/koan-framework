using System.Data.Common;
using FirebirdSql.Data.FirebirdClient;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using Koan.Core.Services;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Abstractions.Transactions;
using Koan.Data.Connector.Firebird.Infrastructure;
using Koan.Data.Connector.Firebird.Runtime;
using Koan.Data.Core;
using Koan.Data.Core.Readiness;
using Koan.Data.Relational;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.Firebird;

[ProviderPriority(14)]
[KoanService(ServiceKind.Database, shortCode: Constants.Provider, name: "Firebird",
    ContainerImage = "firebirdsql/firebird", DefaultTag = "5.0.4",
    DefaultPorts = [3050], Capabilities = ["protocol=firebird"],
    Env = ["FIREBIRD_ROOT_PASSWORD", "FIREBIRD_DATABASE"], Volumes = ["./Data/firebird:/var/lib/firebird/data"],
    AppEnv = ["Koan__Data__Firebird__ConnectionString=firebird://{host}:{port}"],
    Scheme = "firebird", Host = "firebird", EndpointPort = 3050, UriPattern = "firebird://{host}:{port}",
    LocalScheme = "firebird", LocalHost = "localhost", LocalPort = 3050, LocalPattern = "firebird://{host}:{port}")]
public sealed partial class FirebirdProvider :
    IDataStoreFactory,
    IDataSourceNodeFactory,
    IDataSourceIntegrationFactory,
    IDataAdapterSetup,
    IAtomicCommitProvider,
    IHeldTransactionProvider
{
    public string Provider => Constants.Provider;
    public IReadOnlyCollection<string> Aliases => [];
    public IReadOnlyCollection<string> ReferenceIdentities => ["Koan.Data.Connector.Firebird"];
    public StoreProfile Profile => ProfileData;

    public void DescribeClaims(IDataClaims claims) => RelationalDialectExtensions.DescribeClaims(this, claims);

    public DataAdapterSetupDescriptor DescribeSetup() => new("Firebird",
    [
        new(nameof(FirebirdOptions.ConnectionString), "Connection string", DataProviderSetupFieldKind.ConnectionString,
            Placeholder: "Database=localhost:Koan;User=SYSDBA;Password=...")
    ]);

    public async Task<DataProviderProbeResult> Probe(
        IServiceProvider services, DataProviderProbeContext candidate, CancellationToken ct = default)
    {
        var connectionString = candidate.Require(nameof(FirebirdOptions.ConnectionString));
        if (connectionString.Equals("auto", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Firebird candidate setup requires a concrete connection string.");
        await using var connection = new FbConnection(FirebirdConnector.Build(connectionString).ConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM RDB$DATABASE";
        _ = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return DataProviderProbeResult.Ready("The Firebird target answered a read-only query.");
    }

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        var connector = services.GetRequiredService<FirebirdConnector>();
        var route = ResolveRoute(services, plan.Source);
        var auto = IsAuto(route.ConnectionString);
        var password = FirebirdConnector.ExtractPassword(route.ConnectionString);
        var credential = password is not null
            ? CredentialResolver.Optional.FromOptions(Constants.Configuration.Password, password)
            : CredentialResolver.NoneExpected;

        string ActiveConnection(AdapterNode node) =>
            auto && node.Route is { } discovered
                ? WithDatabase(discovered, route.Database)
                : route.ConnectionString;

        return new DataSourceNodeDescriptor
        {
            Route = auto ? "auto" : FirebirdConnector.DisplayRoute(route.ConnectionString),
            DiscoveryService = auto ? Constants.Service : null,
            Owner = new FirebirdProbe(this, route.ConnectionString, route.Database, auto),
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
                            $"Firebird source '{route.Source}' did not resolve a connection string.",
                            "Configure Koan:Data:Firebird:ConnectionString or start Firebird discovery.");
                    }

                    FbConnectionStringBuilder builder;
                    try
                    {
                        builder = FirebirdConnector.Build(active);
                    }
                    catch (ArgumentException error)
                    {
                        return DataTargetValidation.Invalid(
                            AdapterReason.Misconfigured,
                            Redactor.DeIdentify(error.Message),
                            "Configure a valid Firebird connection string.",
                            untilChanged: true,
                            error: () => error);
                    }

                    if (string.IsNullOrWhiteSpace(builder.Database))
                    {
                        return DataTargetValidation.Invalid(
                            AdapterReason.Misconfigured,
                            $"Firebird source '{route.Source}' does not select a database.",
                            "Configure Database or include it in the connection string.",
                            untilChanged: true);
                    }

                    try
                    {
                        if (await FirebirdConnector.DatabaseExists(active, ct).ConfigureAwait(false))
                            return DataTargetValidation.Present;

                        return DataTargetValidation.Missing(
                            $"Firebird database '{builder.Database}' does not exist.",
                            $"Provision or create Firebird database '{builder.Database}' for source '{route.Source}'.",
                            whenUncreatable: () => new InvalidOperationException(
                                $"{route.Plan.StorageLifecycle}/{route.Plan.Access} Firebird source '{route.Source}' requires existing database '{builder.Database}'."));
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
                            $"Ensure Firebird at '{FirebirdConnector.DisplayRoute(active)}' is reachable.",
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
                        UnitKey = FirebirdConnector.ResolveUnitKey(active)
                    };
                    await using var conn = await connector.Open(targetRoute, ConnectionUse.ReadOnly, ct)
                        .ConfigureAwait(false);
                    await using var command = conn.CreateCommand();
                    command.CommandText = "SELECT 1 FROM RDB$DATABASE";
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
        var connector = services.GetRequiredService<FirebirdConnector>();
        return new RelationalSourceIntegration(
            lane => connector.CreateConnection(route.ReadLanes[lane]),
            route.ReadLanes.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase),
            // Read lanes are enforced by the engine: a read-only transaction rejects the first write.
            (connection, ct) => connector.BeginReadOnlyTransaction(connection, ct).AsTask(),
            new FirebirdInspector(route.Relational, connector, this));
    }

    public ValueTask<IAtomicCommitScope> BeginAtomicCommit(IServiceProvider services, string source, CancellationToken ct)
    {
        var route = ResolveRoute(services, source);
        route.Plan.Demand(DataOperationEffect.Write, "atomic commit");
        var connector = services.GetRequiredService<FirebirdConnector>();
        var transactions = services.GetRequiredService<RelationalTransactionManager>();
        return transactions.BeginAtomic(route.Relational, connector, this, ct);
    }

    public ValueTask<IHeldTransaction> BeginHeld(IServiceProvider services, string source, CancellationToken ct)
    {
        var route = ResolveRoute(services, source);
        route.Plan.Demand(DataOperationEffect.Write, "held transaction");
        var connector = services.GetRequiredService<FirebirdConnector>();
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
        var connector = services.GetRequiredService<FirebirdConnector>();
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
                // Firebird uses no SQL schema qualifiers; "main" keeps ResolveQualifier unqualified and provides a stable catalog token.
                DefaultSchema = "main",
                StorageLifecycle = route.Plan.StorageLifecycle,
                Access = route.Plan.Access
            },
            CreateDdl = () => new FirebirdDdlExecutor(route.Relational, connector, transactions, this)
        });
    }

    /// <summary>
    /// The resolved connection, normalized with its database. The value is a one-way digest; a server spelled two ways
    /// yields two values, so a Move between them is refused (DATA-0143).
    /// </summary>
    public string? ResolveStoreIdentity(IServiceProvider services, string source)
    {
        var route = ResolveRoute(services, source);
        return DataSourceRegistry.IdentityOf($"{Provider}\n{route.ConnectionString}");
    }

    internal FirebirdRoute ResolveRoute(IServiceProvider services, string source)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var registry = services.GetRequiredService<DataSourceRegistry>();
        var options = services.GetRequiredService<IOptions<FirebirdOptions>>().Value;
        var resolvedSource = string.IsNullOrWhiteSpace(source) ? Constants.DefaultSource : source;
        var connection = AdapterConnectionResolver.ResolveRoutedConnection(
            configuration, registry, Provider, resolvedSource, options.ConnectionString, this);

        string database;
        if (IsAuto(connection))
        {
            database = ResolveDatabase(
                configuration, registry, resolvedSource, connectionDatabase: string.Empty, options.Database);
            connection = "auto";
        }
        else
        {
            var builder = FirebirdConnector.Build(connection);
            database = ResolveDatabase(
                configuration, registry, resolvedSource, builder.Database, options.Database);
            builder.Database = database;
            connection = builder.ConnectionString;
        }

        var plan = registry.GetPlan(resolvedSource, Provider, connection);
        var readLanes = registry.GetSource(resolvedSource)?.ReadLanes?
            .Where(static lane => !string.IsNullOrWhiteSpace(lane.Value.ConnectionString))
            .ToDictionary(
                static lane => lane.Key,
                lane => NormalizeReadLane(lane.Value.ConnectionString, database, resolvedSource, lane.Key),
                StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var relational = new RelationalRoute(
            resolvedSource,
            connection,
            FirebirdConnector.ResolveUnitKey(connection),
            plan.Access,
            plan.StorageLifecycle);
        return new FirebirdRoute(resolvedSource, connection, database, options, plan, relational, readLanes);
    }

    public NameGrammar Names { get; } = new() { MaxBytes = Infrastructure.Constants.MaxIdentifierBytes };

    public StorageNamingCapability GetNamingCapability(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<FirebirdOptions>>().Value;
        return new StorageNamingCapability
        {
            Style = options.NamingStyle,
            Separator = options.Separator,
            PartitionSeparator = '#',
            Partition = new PartitionTokenPolicy { GuidFormat = "N", Lowercase = true },
        };
    }

    private static string WithDatabase(string connectionString, string database)
    {
        var builder = FirebirdConnector.Build(connectionString);
        if (!string.IsNullOrWhiteSpace(database))
            builder.Database = database;
        return builder.ConnectionString;
    }

    private static string NormalizeReadLane(string connection, string database, string source, string lane)
    {
        if (IsAuto(connection))
            throw new InvalidOperationException(
                $"Firebird read lane '{lane}' on source '{source}' must resolve to a concrete connection string.");
        var builder = FirebirdConnector.Build(connection);
        if (string.IsNullOrWhiteSpace(builder.Database)) builder.Database = database;
        return builder.ConnectionString;
    }

    private string ResolveDatabase(
        IConfiguration configuration,
        DataSourceRegistry registry,
        string source,
        string connectionDatabase,
        string defaultDatabase)
    {
        var fallback = string.IsNullOrWhiteSpace(connectionDatabase) ? defaultDatabase : connectionDatabase;
        if (string.Equals(source, Constants.DefaultSource, StringComparison.OrdinalIgnoreCase))
            return AdapterConnectionResolver.GetSourceSetting(
                configuration, registry, Provider, source, nameof(FirebirdOptions.Database), fallback, this);

        var definition = registry.GetSource(source);
        var sourceBelongsToProvider = string.IsNullOrWhiteSpace(definition?.Adapter) ||
                                      string.Equals(definition.Adapter, Provider, StringComparison.OrdinalIgnoreCase) ||
                                      Aliases.Contains(definition.Adapter, StringComparer.OrdinalIgnoreCase);

        if (sourceBelongsToProvider &&
            definition?.Settings.TryGetValue(nameof(FirebirdOptions.Database), out var sourceDatabase) == true)
            return sourceDatabase;

        var providerDatabase = configuration[
            $"Koan:Data:Sources:{source}:{Provider}:{nameof(FirebirdOptions.Database)}"];
        if (!string.IsNullOrWhiteSpace(providerDatabase)) return providerDatabase;

        if (HasConcreteNamedConnection(configuration, definition, source, sourceBelongsToProvider) &&
            !string.IsNullOrWhiteSpace(connectionDatabase))
            return connectionDatabase;

        return AdapterConnectionResolver.GetSourceSetting(
            configuration, registry, Provider, source, nameof(FirebirdOptions.Database), fallback, this);
    }

    private bool HasConcreteNamedConnection(
        IConfiguration configuration,
        DataSourceRegistry.SourceDefinition? definition,
        string source,
        bool sourceBelongsToProvider)
    {
        if (sourceBelongsToProvider && IsConcrete(definition?.ConnectionString)) return true;
        if (IsConcrete(configuration[$"Koan:Data:Sources:{source}:{Provider}:ConnectionString"])) return true;
        return sourceBelongsToProvider && IsConcrete(configuration.GetConnectionString(source));
    }

    private static bool IsConcrete(string? connection) => !IsAuto(connection);

    private static bool IsAuto(string? connection) =>
        string.IsNullOrWhiteSpace(connection) ||
        string.Equals(connection.Trim(), "auto", StringComparison.OrdinalIgnoreCase);

    private sealed class FirebirdProbe(FirebirdProvider provider, string configuredConnectionString, string database, bool auto) : IAdapterProbe
    {
        public ValueTask<ProbeResult> Probe(string route, CancellationToken ct) =>
            FirebirdConnector.ProbeMaintenance(
                auto ? WithDatabase(route, database) : configuredConnectionString,
                provider,
                ct);
    }
}

internal sealed record FirebirdRoute(
    string Source,
    string ConnectionString,
    string Database,
    FirebirdOptions Options,
    DataSourcePlan Plan,
    RelationalRoute Relational,
    IReadOnlyDictionary<string, string> ReadLanes);
