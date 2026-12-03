using Koan.Core.Naming;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Koan.Core;
using Koan.Core.Services;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Transactions;
using Koan.Data.Connector.SqlServer.Infrastructure;
using Koan.Data.Connector.SqlServer.Runtime;
using Koan.Data.Core;
using Koan.Data.Relational;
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
public sealed class SqlServerAdapterFactory :
    IDataAdapterFactory,
    IDataSourceIntegrationFactory,
    IDataAdapterSetup,
    IAtomicCommitProvider,
    IHeldTransactionProvider,
    IDisposable,
    IAsyncDisposable
{
    private readonly RelationalTransactionHub _transactions = new(new SqlServerTransactionDriver());

    public string Provider => Constants.Provider;
    public IReadOnlyCollection<string> Aliases => [Constants.Service, "microsoft.sqlserver"];
    public IReadOnlyCollection<string> ReferenceIdentities => ["Koan.Data.Connector.SqlServer"];

    public void DescribeClaims(IDataClaims claims) => SqlServerFeatures.Declare(claims);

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
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new SqlCommand("SELECT 1", connection);
        _ = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return DataProviderProbeResult.Ready("The SQL Server target answered a read-only query.");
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
            lane => new SqlConnection(route.ReadLanes[lane]),
            route.ReadLanes.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase),
            static (connection, ct) => connection.BeginTransactionAsync(ct).AsTask(),
            new SqlServerInspector(route));
    }

    public ValueTask<IAtomicCommitScope> BeginAtomicCommit(IServiceProvider services, string source, CancellationToken ct)
    {
        var route = ResolveRoute(services, source);
        route.Plan.Demand(DataOperationEffect.Write, "atomic commit");
        return _transactions.BeginAtomicUnit(route.ConnectionString, route.Source, ct);
    }

    public ValueTask<IHeldTransaction> BeginHeld(IServiceProvider services, string source, CancellationToken ct)
    {
        var route = ResolveRoute(services, source);
        route.Plan.Demand(DataOperationEffect.Write, "held transaction");
        return _transactions.BeginHeldUnit(route.ConnectionString, route.Source, ct);
    }

    public IDataRepository<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider services, string source = Constants.DefaultSource)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var route = ResolveRoute(services, source);
        return new SqlServerRepository<TEntity, TKey>(services, new SqlServerRepositoryOptions
        {
            ConnectionString = route.ConnectionString,
            Source = route.Source,
            Schema = route.Schema,
            DdlPolicy = route.Options.DdlPolicy,
            SchemaMatching = route.Options.SchemaMatching,
            AllowProductionDdl = route.Options.AllowProductionDdl,
            SourcePlan = route.Plan
        }, _transactions);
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
        var readLanes = registry.GetSource(resolvedSource)?.ReadLanes?
            .Where(static lane => !string.IsNullOrWhiteSpace(lane.Value.ConnectionString))
            .ToDictionary(
                static lane => lane.Key,
                static lane => lane.Value.ConnectionString,
                StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return new SqlServerRoute(
            resolvedSource, connection, schema, options,
            registry.GetPlan(resolvedSource, Provider, connection),
            readLanes);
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

    public void Dispose() => _transactions.Dispose();
    public ValueTask DisposeAsync() => _transactions.DisposeAsync();

    private sealed class SqlServerTransactionDriver : IRelationalTransactionDriver
    {
        public TimeSpan HoldWaitTimeout => TimeSpan.FromSeconds(30);

        public string ResolveUnitKey(string connectionString, string source)
        {
            try
            {
                var builder = new SqlConnectionStringBuilder(connectionString);
                return $"{builder.DataSource?.ToLowerInvariant()}|{builder.InitialCatalog?.ToLowerInvariant()}";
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
            var builder = new SqlConnectionStringBuilder(connectionString) { Pooling = false };
            var connection = new SqlConnection(builder.ConnectionString);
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

        public async Task<(DbTransaction Transaction, Func<ValueTask>? ReleaseLock)> BeginHeldTransaction(
            DbConnection connection,
            string unitKey,
            TimeSpan waitTimeout,
            CancellationToken ct)
        {
            var transaction = (SqlTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            try
            {
                var lockTimeoutMs = Math.Max(0, (int)Math.Ceiling(waitTimeout.TotalMilliseconds));
                await using var command = ((SqlConnection)connection).CreateCommand();
                command.Transaction = transaction;
                command.CommandTimeout = Math.Max(30, (int)Math.Ceiling(waitTimeout.TotalSeconds) + 5);
                command.CommandText =
                    "DECLARE @rc int; " +
                    "EXEC @rc = sp_getapplock @Resource = @key, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = @ms; " +
                    "SELECT @rc;";
                command.Parameters.AddWithValue("@key", AppLockResource(unitKey));
                command.Parameters.AddWithValue("@ms", lockTimeoutMs);
                var rc = Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
                if (rc < 0)
                    throw CreateHoldTimeoutException(waitTimeout);
                return (transaction, null);
            }
            catch
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        public Exception CreateHoldTimeoutException(TimeSpan waitTimeout) =>
            new TimeoutException($"Another held transaction kept the SQL Server store for {waitTimeout}.");

        private static string AppLockResource(string unitKey) =>
            "koan:hold:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(unitKey))).ToLowerInvariant();
    }
}

internal sealed record SqlServerRoute(
    string Source,
    string ConnectionString,
    string Schema,
    SqlServerOptions Options,
    DataSourcePlan Plan,
    IReadOnlyDictionary<string, string> ReadLanes);
