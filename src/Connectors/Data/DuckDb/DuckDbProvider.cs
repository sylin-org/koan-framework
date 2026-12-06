using System.Data;
using System.Data.Common;
using DuckDB.NET.Data;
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
using Koan.Data.Analytics;
using Koan.Data.Connector.DuckDb.Infrastructure;
using Koan.Data.Connector.DuckDb.Runtime;
using Koan.Data.Core;
using Koan.Data.Core.Readiness;
using Koan.Data.Relational;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.DuckDb;

[ProviderPriority(Constants.Priority)]
[KoanService(ServiceKind.Database, shortCode: Constants.Provider, name: "DuckDB",
    DeploymentKind = DeploymentKind.InProcess,
    Capabilities = ["protocol=file"],
    Volumes = ["./Data/duckdb:/data"],
    AppEnv = ["Koan__Data__DuckDb__ConnectionString=Data Source=/data/app.duckdb"],
    Scheme = "file", Host = "", EndpointPort = 0,
    UriPattern = "Data Source={path}", LocalScheme = "file", LocalHost = "", LocalPort = 0,
    LocalPattern = "Data Source={path}")]
public sealed partial class DuckDbProvider :
    IDataStoreFactory,
    IDataSourceNodeFactory,
    IDataSourceIntegrationFactory,
    IDataAdapterSetup,
    IAtomicCommitProvider,
    IHeldTransactionProvider
{
    public string Provider => Constants.Provider;
    public IReadOnlyCollection<string> Aliases => ["duckdb"];
    public IReadOnlyCollection<string> ReferenceIdentities => ["Koan.Data.Connector.DuckDb"];
    public StoreProfile Profile => ProfileData;

    internal static bool HandlesProvider(string provider) =>
        string.Equals(provider, Constants.Provider, StringComparison.OrdinalIgnoreCase);

    public void DescribeClaims(IDataClaims claims) => RelationalDialectExtensions.DescribeClaims(this, claims);

    public DataAdapterSetupDescriptor DescribeSetup() => new("DuckDB",
    [
        new(nameof(DuckDbOptions.ConnectionString), "Connection string",
            DataProviderSetupFieldKind.ConnectionString, Placeholder: "Data Source=data/app.duckdb")
    ]);

    public async Task<DataProviderProbeResult> Probe(
        IServiceProvider services,
        DataProviderProbeContext candidate,
        CancellationToken ct = default)
    {
        var connectionString = candidate.Require(nameof(DuckDbOptions.ConnectionString));
        if (connectionString.Equals("auto", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("DuckDB candidate setup requires a concrete connection string.");
        var connector = services.GetRequiredService<DuckDbConnector>();
        var (path, memory) = DuckDbConnector.DescribeSource(connectionString);
        if (!memory && !string.IsNullOrWhiteSpace(path) && !path.Contains("://", StringComparison.Ordinal))
        {
            var anchored = connector.AnchorDataSource(path);
            if (!File.Exists(anchored))
            {
                var parent = Path.GetDirectoryName(anchored);
                if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
                    throw new DirectoryNotFoundException();
                return DataProviderProbeResult.Reachable(
                    "The DuckDB database can be provisioned at the submitted file path.");
            }
        }

        await using var connection = memory
            ? new DuckDBConnection("Data Source=:memory:")
            : connector.CreateConnection(connectionString, "CandidateSetup", nonCreating: true);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        _ = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return DataProviderProbeResult.Ready("The DuckDB target answered a read-only query.");
    }

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        var connector = services.GetRequiredService<DuckDbConnector>();
        var resolved = ResolveRoute(services, plan.Source);
        var route = resolved.Route;
        var defaults = resolved.Options;
        var probe = new RelationalProbe(connector, this, () => route);

        return new DataSourceNodeDescriptor
        {
            Route = route.Local?.ToString() ?? Redactor.DeIdentify(route.ConnectionString),
            Owner = probe,
            Profile = new AdapterProfile
            {
                Names = NameGrammar.Unbounded,
                Timeout = TimeSpan.FromSeconds(30)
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
                            $"DuckDB database path '{local.Path}' is a directory.",
                            "Configure ConnectionString to a DuckDB file path.",
                            untilChanged: true,
                            error: () => new IOException($"DuckDB database path '{local.Path}' is a directory.")));
                    }

                    if (File.Exists(local.Path))
                        return ValueTask.FromResult(DataTargetValidation.Present);

                    if (!plan.UsesLegacyProvisioningReadiness || defaults.DdlPolicy != RelationalDdlPolicy.AutoCreate)
                        return ValueTask.FromResult(DataTargetValidation.Present);

                    return ValueTask.FromResult(DataTargetValidation.Missing(
                        $"DuckDB database file '{local.Path}' does not exist.",
                        $"Provision or create '{local.Path}' for source '{route.Source}'.",
                        whenUncreatable: () => new FileNotFoundException(
                            $"{plan.StorageLifecycle}/{plan.Access} DuckDB source '{route.Source}' requires existing database '{local.Path}'.",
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
                            $"DuckDB database file '{local.Path}' could not be verified after provisioning.",
                            $"Ensure directory '{Path.GetDirectoryName(local.Path)}' is writable.");
                    }

                    var probed = await probe.Probe(route.Local?.ToString() ?? route.ConnectionString, ct)
                        .ConfigureAwait(false);
                    if (!probed.Reachable)
                    {
                        return StepVerdict.CouldNot(
                            probed.Reason ?? AdapterReason.Unreachable,
                            probed.Message,
                            probed.Correction ?? $"Ensure DuckDB database for source '{route.Source}' is accessible.");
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
        var connector = services.GetRequiredService<DuckDbConnector>();
        return new RelationalSourceIntegration(
            lane => connector.CreateConnection(resolved.ReadLanes[lane], resolved.Route.Source, nonCreating: true),
            resolved.ReadLanes.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase),
            static async (connection, ct) =>
            {
                await using var begin = connection.CreateCommand();
                begin.CommandText = "BEGIN TRANSACTION READ ONLY";
                await begin.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                return new ReadOnlyTransaction((DuckDBConnection)connection);
            },
            new DuckDbInspector(resolved.Route, connector, this));
    }

    public ValueTask<IAtomicCommitScope> BeginAtomicCommit(IServiceProvider services, string source, CancellationToken ct)
    {
        var resolved = ResolveRoute(services, source);
        resolved.Plan.Demand(DataOperationEffect.Write, "atomic commit");
        var connector = services.GetRequiredService<DuckDbConnector>();
        var transactions = services.GetRequiredService<RelationalTransactionManager>();
        return transactions.BeginAtomic(resolved.Route, connector, this, ct);
    }

    public ValueTask<IHeldTransaction> BeginHeld(IServiceProvider services, string source, CancellationToken ct)
    {
        var resolved = ResolveRoute(services, source);
        resolved.Plan.Demand(DataOperationEffect.Write, "held transaction");
        var connector = services.GetRequiredService<DuckDbConnector>();
        var transactions = services.GetRequiredService<RelationalTransactionManager>();
        return transactions.BeginHeld(resolved.Route, connector, this, TimeSpan.FromSeconds(30), ct);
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
        var connector = services.GetRequiredService<DuckDbConnector>();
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
            CreateDdl = () => new DuckDbDdlExecutor(resolved.Route, connector, transactions, this),
            JsonTextColumnsQueryable = true
        });
    }

    /// <summary>
    /// The resolved connection, which names the database file. The value is a one-way digest; a file spelled two ways
    /// yields two values, so a Move between them is refused (DATA-0143).
    /// </summary>
    public string? ResolveStoreIdentity(IServiceProvider services, string source)
    {
        var route = ResolveRoute(services, source).Route;
        return DataSourceRegistry.IdentityOf($"{Provider}\n{route.Local?.Path ?? route.ConnectionString}");
    }

    internal ResolvedRoute ResolveRoute(IServiceProvider services, string source)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var registry = services.GetRequiredService<DataSourceRegistry>();
        var connector = services.GetRequiredService<DuckDbConnector>();
        var defaults = services.GetRequiredService<IOptions<DuckDbOptions>>().Value;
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
        var options = services.GetRequiredService<IOptions<DuckDbOptions>>().Value;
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
        DuckDbOptions Options,
        DataSourcePlan Plan,
        IReadOnlyDictionary<string, string> ReadLanes);

    private sealed class ReadOnlyTransaction(DuckDBConnection connection) : DbTransaction
    {
        private bool _completed;

        protected override DbConnection DbConnection => connection;
        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;

        public override void Commit()
        {
            ObjectDisposedException.ThrowIf(_completed, this);
            Execute("COMMIT");
            _completed = true;
        }

        public override void Rollback()
        {
            ObjectDisposedException.ThrowIf(_completed, this);
            Execute("ROLLBACK");
            _completed = true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_completed)
            {
                try { Execute("ROLLBACK"); }
                catch { /* closed/aborted already rolls back */ }
                _completed = true;
            }
            base.Dispose(disposing);
        }

        private void Execute(string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }
}
