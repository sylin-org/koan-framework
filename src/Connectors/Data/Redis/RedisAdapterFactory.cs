using System.Globalization;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Core.Security;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.Redis.Infrastructure;
using Koan.Data.Connector.Redis.Runtime;
using Koan.Data.Core;
using Koan.Data.Core.Scope;
using Koan.Redis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Koan.Data.Connector.Redis;

[ProviderPriority(Constants.Priority)]
public sealed class RedisAdapterFactory
    : IDataStoreFactory, IDataSourceNodeFactory, IDataSourceIntegrationFactory, IDataAdapterSetup
{
    private static readonly NameGrammar Grammar = new() { MaxBytes = 128 };

    private static readonly FailureMap NativeFailures = RedisAdapter.Failures
        .For<NodeNotReadyException>(
            static ex => ex.Reason is { } reason ? [reason.ToString()] : [],
            (nameof(AdapterReason.Unreachable), AdapterFailureKind.Unreachable),
            (nameof(AdapterReason.Unauthenticated), AdapterFailureKind.Unauthenticated),
            (nameof(AdapterReason.Misconfigured), AdapterFailureKind.InvalidRequest),
            (nameof(AdapterReason.MissingDependency), AdapterFailureKind.Unreachable));

    public string Provider => Constants.Provider;
    public IReadOnlyCollection<string> Aliases => [Constants.Alias];
    public IReadOnlyCollection<string> ReferenceIdentities => ["Koan.Data.Connector.Redis"];
    NameGrammar INamingProvider.Names => Grammar;
    public StoreProfile Profile { get; } = new(singleWriterProcess: false, memoryResident: false, failures: NativeFailures);

    public void DescribeClaims(IDataClaims claims)
    {
        claims.Capability(DataCapabilityIds.QueryLinq);
        claims.Capability(DataCapabilityIds.QueryFilter);
        claims.Capability(DataCapabilityIds.QueryFilterExecution);
        claims.Capability(DataCapabilityIds.WriteConditionalReplace);
        claims.Capability(DataCapabilityIds.WriteConditionalDelete);
        claims.Capability(DataCapabilityIds.WriteInsertOnly);
        claims.Capability(DataCapabilityIds.WriteBulkRead);
        claims.Capability(DataCapabilityIds.WriteBulkUpsert);
        claims.Capability(DataCapabilityIds.WriteBulkDelete);
        claims.Capability(DataCapabilityIds.WriteFastRemove);
        claims.Capability(DataCapabilityIds.RetentionTtlIndex);
        claims.Capability(DataCapabilityIds.IsolationRowScoped);
        claims.Capability(DataCapabilityIds.IsolationContainerScoped);
        claims.Capability(DataCapabilityIds.IsolationDatabaseScoped);
    }

    public DataAdapterSetupDescriptor DescribeSetup() => new("Redis",
    [
        new("ConnectionString", "Connection string", DataProviderSetupFieldKind.ConnectionString,
            Placeholder: "localhost:6379"),
        new(nameof(RedisOptions.Database), "Database", DataProviderSetupFieldKind.Integer,
            Required: false, DefaultValue: new RedisOptions().Database.ToString(CultureInfo.InvariantCulture))
    ]);

    public async Task<DataProviderProbeResult> Probe(
        IServiceProvider services, DataProviderProbeContext candidate, CancellationToken ct = default)
    {
        var connectionString = candidate.Require("ConnectionString");
        if (connectionString.Equals("auto", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Redis candidate setup requires a concrete connection string.");
        var database = candidate.GetInt32(nameof(RedisOptions.Database), new RedisOptions().Database);
        if (database < 0) throw new ArgumentException("Redis Database must be zero or greater.");
        var result = await services.GetRequiredService<RedisAdapter>().Probe(connectionString, ct).ConfigureAwait(false);
        if (!result.Reachable)
            throw new InvalidOperationException($"{result.Message} {result.Correction}".Trim());
        return DataProviderProbeResult.Ready("The selected Redis database answered a ping.");
    }

    public DataSourceIntegrationDescriptor DescribeSource(string source) => new(
        SourceIntegrationCapabilities.RegisteredRecords | SourceIntegrationCapabilities.RegisteredScalar,
        SourceInspectionCapabilities.None,
        ["function"],
        enforcesReadLanes: true);

    public IDataStore<TEntity, TKey> Create<TEntity, TKey>(
        IServiceProvider services,
        IDataStoreBinding binding)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(binding);
        var route = ResolveRoute(services, binding.Source, binding.SourceNode);
        var plan = services.GetRequiredService<IDataMappingPlans>().Find<TEntity>(route.Source);
        var codec = plan is null ? null : new RedisMappingCodec<TEntity, TKey>(services, route.Source, plan);
        var time = services.GetService<TimeProvider>()
            ?? services.GetService<AdapterGraph>()?.Time
            ?? TimeProvider.System;
        return new RedisStore<TEntity, TKey>(
            route,
            services.GetRequiredService<DataScopePlan>(),
            codec,
            time);
    }

    public IDataSourceIntegration CreateSource(IServiceProvider services, string source) =>
        new RedisSourceIntegration(ResolveRoute(services, source));

    /// <summary>
    /// The resolved endpoint and logical database, the parts that place a key. It reads configuration only and never
    /// opens a connection. The value is a one-way digest; an endpoint spelled two ways yields two values, so a Move
    /// between them is refused (DATA-0143).
    /// </summary>
    public string? ResolveStoreIdentity(IServiceProvider services, string source)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var registry = services.GetRequiredService<DataSourceRegistry>();
        var defaults = services.GetRequiredService<IOptions<RedisOptions>>().Value;
        var resolvedSource = string.IsNullOrWhiteSpace(source) ? Constants.DefaultSource : source;
        var connection = AdapterConnectionResolver.ResolveRoutedConnection(
            configuration, registry, Provider, resolvedSource,
            services.GetRequiredService<IRedisConnectionProvider>().DefaultConnectionString, this);
        var database = Setting(configuration, registry, resolvedSource, "Database", defaults.Database);
        return DataSourceRegistry.IdentityOf($"{Provider}\n{connection.Trim()}\n{database}");
    }

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        var configuration = services.GetRequiredService<IConfiguration>();
        var registry = services.GetRequiredService<DataSourceRegistry>();
        var connections = services.GetRequiredService<IRedisConnectionProvider>();
        var configured = AdapterConnectionResolver.ResolveRoutedConnection(
            configuration, registry, Provider, plan.Source, connections.DefaultConnectionString, this);

        string route;
        string? password = null;
        var usesSharedAuto = IsAuto(configured);
        if (usesSharedAuto)
        {
            route = "auto";
        }
        else
        {
            try
            {
                var options = ConfigurationOptions.Parse(configured);
                password = options.Password;
                route = options.ToString(includePassword: false);
            }
            catch (Exception error) when (error is ArgumentException or FormatException)
            {
                return new DataSourceNodeDescriptor
                {
                    Route = null,
                    Owner = null,
                    Profile = new AdapterProfile
                    {
                        Names = Grammar,
                        Timeout = TimeSpan.FromSeconds(5)
                    },
                    Lifecycle = new DataLifecycleSteps(
                        Validate: (_, _) => ValueTask.FromResult(DataTargetValidation.Invalid(
                            AdapterReason.Misconfigured,
                            $"The Redis connection string for source '{plan.Source}' could not be parsed.",
                            "Use StackExchange.Redis configuration syntax, for example 'localhost:6379'.",
                            untilChanged: true,
                            error: () => error)))
                };
            }
        }

        return new DataSourceNodeDescriptor
        {
            Route = route,
            DiscoveryService = "redis",
            Owner = services.GetRequiredService<RedisAdapter>(),
            Dependencies = usesSharedAuto ? [NodeDependency.On(RedisAdapter.NodeId)] : [],
            Profile = new AdapterProfile
            {
                Names = Grammar,
                Timeout = TimeSpan.FromSeconds(5),
                Credential = CredentialResolver.Optional.FromOptions("ConnectionStrings:Redis (password)", password)
            }
        };
    }

    internal RedisRoute ResolveRoute(IServiceProvider services, string source, AdapterNode? sourceNode = null)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var registry = services.GetRequiredService<DataSourceRegistry>();
        var defaults = services.GetRequiredService<IOptions<RedisOptions>>().Value;
        Validate(defaults);
        var resolvedSource = string.IsNullOrWhiteSpace(source) ? Constants.DefaultSource : source;
        var connections = services.GetRequiredService<IRedisConnectionProvider>();
        var connectionString = AdapterConnectionResolver.ResolveRoutedConnection(
            configuration, registry, Provider, resolvedSource, connections.DefaultConnectionString, this);
        var database = Setting(configuration, registry, resolvedSource, "Database", defaults.Database);
        var rawMaxQuery = Setting<string?>(configuration, registry, resolvedSource, "MaxQueryEntries", null);
        int? maxQuery = string.IsNullOrWhiteSpace(rawMaxQuery)
            ? defaults.MaxQueryEntries
            : int.TryParse(rawMaxQuery.Trim(), CultureInfo.InvariantCulture, out var parsedMaxQuery)
                ? parsedMaxQuery
                : throw new InvalidOperationException($"Redis MaxQueryEntries '{rawMaxQuery}' must be a positive integer.");
        var maxBulk = Setting(configuration, registry, resolvedSource, "MaxBulkEntries", defaults.MaxBulkEntries);
        if (database < 0) throw new InvalidOperationException("Redis Database must be zero or greater.");
        if (maxQuery is <= 0 || maxBulk <= 0)
            throw new InvalidOperationException("Redis MaxQueryEntries and MaxBulkEntries must be positive.");
        var definition = registry.GetSource(resolvedSource);
        var lanes = definition?.ReadLanes?
            .Where(static lane => !string.IsNullOrWhiteSpace(lane.Value.ConnectionString))
            .ToDictionary(static lane => lane.Key, static lane => lane.Value.ConnectionString, StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return new RedisRoute(
            resolvedSource,
            connectionString,
            database,
            maxQuery,
            maxBulk,
            definition?.StorageLifecycle ?? StorageLifecycle.Managed,
            definition?.Access ?? DataSourceAccess.ReadWrite,
            registry.GetPlan(resolvedSource, Provider, connectionString),
            lanes,
            connections,
            sourceNode);
    }

    public StorageNamingCapability GetNamingCapability(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<RedisOptions>>().Value;
        return new StorageNamingCapability
        {
            Style = options.NamingStyle,
            Separator = options.Separator,
            PartitionSeparator = '#',
            Partition = PartitionTokenPolicy.Default,
            EncodePartitionInName = true
        };
    }

    private T Setting<T>(IConfiguration configuration, DataSourceRegistry registry, string source, string key, T fallback) =>
        AdapterConnectionResolver.GetSourceSetting(configuration, registry, Provider, source, key, fallback, this);

    private static void Validate(RedisOptions options)
    {
        if (options.MaxQueryEntries is <= 0 || options.MaxBulkEntries <= 0)
            throw new InvalidOperationException("Redis MaxQueryEntries and MaxBulkEntries must be positive.");
    }

    internal static bool IsAuto(string? value)
        => string.IsNullOrWhiteSpace(value) ||
           string.Equals(value.Trim(), "auto", StringComparison.OrdinalIgnoreCase);
}

internal sealed record RedisRoute(
    string Source,
    string ConnectionString,
    int Database,
    int? MaxQueryEntries,
    int MaxBulkEntries,
    StorageLifecycle StorageLifecycle,
    DataSourceAccess Access,
    DataSourcePlan Plan,
    IReadOnlyDictionary<string, string> ReadLanes,
    IRedisConnectionProvider Connections,
    AdapterNode? SourceNode = null)
{
    internal IDatabase Data => Connections.GetConnection(EffectiveConnectionString).GetDatabase(Database);

    private string EffectiveConnectionString
        => RedisAdapterFactory.IsAuto(ConnectionString) &&
           SourceNode?.Route is { Length: > 0 } nodeRoute &&
           !RedisAdapterFactory.IsAuto(nodeRoute)
            ? nodeRoute
            : ConnectionString;
}
