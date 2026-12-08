using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Naming;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Redis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Koan.Data.Vector.Connector.RedisVector;

/// <summary>
/// Creates Redis Search vector stores over the shared Redis connection and declares each vector source as a node:
/// the endpoint, multiplexer, and password are <c>Koan.Redis</c>'s, and this adapter adds only the Search index.
/// </summary>
[ProviderPriority(Infrastructure.Constants.Provider.Priority)]
public sealed class RedisVectorVectorAdapterFactory : IVectorStoreFactory, IDataSourceNodeFactory
{
    internal static readonly FailureMap Failures = RedisAdapter.Failures
        .For<NodeNotReadyException>(
            static error => error.Reason is { } reason ? [reason.ToString()] : [],
            (nameof(AdapterReason.Unreachable), AdapterFailureKind.Unreachable),
            (nameof(AdapterReason.Unauthenticated), AdapterFailureKind.Unauthenticated),
            (nameof(AdapterReason.MissingDependency), AdapterFailureKind.NotFound),
            (nameof(AdapterReason.Misconfigured), AdapterFailureKind.InvalidRequest),
            (nameof(AdapterReason.NotConfigured), AdapterFailureKind.NotFound));

    private readonly IConfiguration _configuration;
    private readonly DataSourceRegistry _sources;
    private readonly IRedisConnectionProvider _connections;
    private readonly RedisVectorOptions _options;

    public RedisVectorVectorAdapterFactory(
        IConfiguration configuration,
        DataSourceRegistry sources,
        IRedisConnectionProvider connections,
        IOptions<RedisVectorOptions> options)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        ArgumentNullException.ThrowIfNull(options);
        _options = Validate(options.Value);

        StoreProfile = new StoreProfile(
            singleWriterProcess: false,
            memoryResident: false,
            maxMetadataBytes: _options.MaxMetadataBytesPerPoint,
            failures: Failures);
        VectorProfile = new VectorProfile(
            maxBatchPoints: _options.MaxBatchPoints,
            maxSearchCandidates: _options.MaxSearchCandidates,
            idForm: StorageIdForm.Any,
            indexedValueForm: IndexedValueForm.Native,
            batchAtomic: false,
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
        Separator = "_",
        NameOverride = entity => StorageNameGenerator.Anchor(entity, StorageNamingStyle.EntityType, "_", NameCasing.AsIs) + "_vector",
        PartitionSeparator = '#',
        Partition = new PartitionTokenPolicy { GuidFormat = "N", Lowercase = false }
    };

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        var configured = ResolveConnectionString(plan.Source);
        var usesSharedAuto = IsAuto(configured);
        string route;
        string? password = null;
        if (usesSharedAuto)
        {
            route = Infrastructure.Constants.Configuration.Automatic;
        }
        else
        {
            try
            {
                var parsed = ConfigurationOptions.Parse(configured);
                password = parsed.Password;
                route = parsed.ToString(includePassword: false);
            }
            catch (Exception error) when (error is ArgumentException or FormatException)
            {
                return new DataSourceNodeDescriptor
                {
                    Route = null,
                    Owner = null,
                    Profile = new AdapterProfile
                    {
                        Names = ((INamingProvider)this).Names,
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

        var probe = new RedisVectorSourceProbe(
            _connections,
            services.GetRequiredService<RedisAdapter>(),
            usesSharedAuto ? null : configured,
            route);
        return new DataSourceNodeDescriptor
        {
            Route = route,
            DiscoveryService = "redis",
            Owner = probe,
            Dependencies = usesSharedAuto ? [NodeDependency.On(RedisAdapter.NodeId)] : [],
            Profile = new AdapterProfile
            {
                Names = ((INamingProvider)this).Names,
                Timeout = TimeSpan.FromSeconds(5),
                Credential = CredentialResolver.Optional.FromOptions("ConnectionStrings:Redis (password)", password)
            },
            Lifecycle = new DataLifecycleSteps(
                Validate: async (node, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    var active = IsAuto(route) ? node.Route ?? Infrastructure.Constants.Configuration.Automatic : configured;
                    try
                    {
                        await _connections.GetConnection(active).GetDatabase()
                            .PingAsync()
                            .WaitAsync(ct)
                            .ConfigureAwait(false);
                        return DataTargetValidation.Present;
                    }
                    catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        var reason = Reason(error);
                        return DataTargetValidation.Invalid(
                            reason,
                            Redactor.DeIdentify(error.Message),
                            Correction(reason),
                            untilChanged: reason is AdapterReason.Misconfigured or AdapterReason.Unauthenticated,
                            error: () => error);
                    }
                },
                Provision: (_, _) => ValueTask.FromResult(StepVerdict.FineWith("the shared Redis source owns provisioning")),
                Verify: async (node, ct) =>
                {
                    var probed = await probe.Probe(node.Route ?? route, ct).ConfigureAwait(false);
                    if (!probed.Reachable)
                        return StepVerdict.CouldNot(
                            probed.Reason ?? AdapterReason.Unreachable,
                            probed.Message,
                            probed.Correction ?? Correction(AdapterReason.Unreachable));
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
        return new RedisVectorStore<TKey>(_connections.GetConnection(ResolveConnectionString(plan.Source)), _options);
    }

    private string ResolveConnectionString(string source)
    {
        var name = string.IsNullOrWhiteSpace(source) ? "Default" : source;
        var paired = string.Equals(
            _sources.GetSource(name)?.Adapter,
            Infrastructure.Constants.Provider.PairedRedis,
            StringComparison.OrdinalIgnoreCase);
        return AdapterConnectionResolver.ResolveRoutedConnection(
            _configuration,
            _sources,
            paired ? Infrastructure.Constants.Provider.PairedRedis : Provider,
            name,
            _connections.DefaultConnectionString,
            this);
    }

    internal static bool IsAuto(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        string.Equals(value.Trim(), Infrastructure.Constants.Configuration.Automatic, StringComparison.OrdinalIgnoreCase);

    private static AdapterReason Reason(Exception error)
    {
        var meaning = RedisAdapter.Failures.Classify(error, out _);
        return meaning.Kind == AdapterFailureKind.Unknown
            ? AdapterReason.Unreachable
            : AdapterReason.From(meaning.Kind);
    }

    private static string Correction(AdapterReason reason) => reason switch
    {
        AdapterReason.Unauthenticated => "Configure the Redis password in the connection string (password=...).",
        AdapterReason.Misconfigured => "Use StackExchange.Redis configuration syntax, for example 'localhost:6379'.",
        _ => "Start Redis at this address, or configure ConnectionStrings:Redis with a reachable endpoint."
    };

    private static RedisVectorOptions Validate(RedisVectorOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.MaxMetadataBytesPerPoint <= 0) throw Invalid(nameof(value.MaxMetadataBytesPerPoint));
        if (value.MaxBatchPoints <= 0) throw Invalid(nameof(value.MaxBatchPoints));
        if (value.MaxSearchCandidates <= 0) throw Invalid(nameof(value.MaxSearchCandidates));
        return value;
    }

    private static InvalidOperationException Invalid(string name) =>
        new($"RedisVectorOptions.{name} must be greater than zero.");
}

internal sealed class RedisVectorSourceProbe(
    IRedisConnectionProvider connections,
    RedisAdapter redis,
    string? configuredConnectionString,
    string displayRoute) : IAdapterProbe
{
    public async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        var effective = configuredConnectionString is not null &&
                        string.Equals(route, displayRoute, StringComparison.Ordinal)
            ? configuredConnectionString
            : route;
        // The raw RESP probe owns the reachability bound; only a reachable endpoint gets a multiplexer.
        if (!RedisVectorVectorAdapterFactory.IsAuto(effective))
        {
            var reach = await redis.Probe(effective, ct).ConfigureAwait(false);
            if (!reach.Reachable) return reach;
        }

        try
        {
            var database = connections.GetConnection(effective).GetDatabase();
            try
            {
                _ = await database.ExecuteAsync(
                        Infrastructure.Constants.Commands.Info,
                        Infrastructure.Constants.Wire.HealthProbeIndex)
                    .WaitAsync(ct)
                    .ConfigureAwait(false);
                return ProbeResult.Reached("Redis Search answered FT.INFO.");
            }
            catch (RedisServerException error) when (
                error.Message.Contains("Unknown Index name", StringComparison.OrdinalIgnoreCase) ||
                error.Message.Contains("no such index", StringComparison.OrdinalIgnoreCase))
            {
                return ProbeResult.Reached("Redis Search answered FT.INFO.");
            }
            catch (RedisServerException error) when (error.Message.Contains("unknown command", StringComparison.OrdinalIgnoreCase))
            {
                return ProbeResult.Failed(
                    AdapterReason.MissingDependency,
                    "Redis answered, but the Search module is not loaded.",
                    "Use Redis Stack (or a Redis server with the Search and vector modules) for RedisVector.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                "RedisVector probe did not answer in the time given.",
                Correction(AdapterReason.Unreachable));
        }
        catch (Exception error)
        {
            var reason = RedisVectorVectorAdapterFactory.IsAuto(effective)
                ? AdapterReason.MissingDependency
                : Reason(error);
            return ProbeResult.Failed(
                reason,
                $"{error.GetType().Name}: {Redactor.DeIdentify(error.Message)}",
                reason == AdapterReason.MissingDependency
                    ? "Configure ConnectionStrings:Redis or start Redis for discovery."
                    : Correction(reason));
        }
    }

    private static AdapterReason Reason(Exception error)
    {
        var meaning = RedisAdapter.Failures.Classify(error, out _);
        return meaning.Kind == AdapterFailureKind.Unknown
            ? AdapterReason.Unreachable
            : AdapterReason.From(meaning.Kind);
    }

    private static string Correction(AdapterReason reason) => reason switch
    {
        AdapterReason.Unauthenticated => "Configure the Redis password in the connection string (password=...).",
        AdapterReason.Misconfigured => "Use StackExchange.Redis configuration syntax, for example 'localhost:6379'.",
        _ => "Start Redis at this address, or configure ConnectionStrings:Redis with a reachable endpoint."
    };
}
