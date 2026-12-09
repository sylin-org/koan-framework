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
using Koan.Data.Connector.Mongo;
using Koan.Data.Core;
using Koan.Data.Core.Naming;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Mongo;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Koan.Data.Vector.Connector.MongoAtlasVector;

/// <summary>
/// Creates Atlas Search vector stores over the Mongo adapter's shared client and declares each vector source as a
/// node: endpoint, multiplexer, and failure meanings are MongoDB's, and this adapter adds only the Atlas index.
/// </summary>
[ProviderPriority(Infrastructure.Constants.Provider.Priority)]
public sealed class MongoAtlasVectorAdapterFactory(
    MongoAdapterFactory mongo,
    IMongoClientProvider clients,
    IOptions<MongoAtlasVectorOptions> options) : IVectorStoreFactory, IDataSourceNodeFactory
{
    private readonly MongoAdapterFactory _mongo = mongo ?? throw new ArgumentNullException(nameof(mongo));
    private readonly IMongoClientProvider _clients = clients ?? throw new ArgumentNullException(nameof(clients));
    private readonly MongoAtlasVectorOptions _options = Validate(options.Value);

    public string Provider => Infrastructure.Constants.Provider.Name;
    public IReadOnlyCollection<string> Aliases => Infrastructure.Constants.Provider.Aliases;
    public NameGrammar Names { get; } = new() { MaxBytes = 120 };

    public StoreProfile StoreProfile { get; } = new(
        singleWriterProcess: false,
        memoryResident: false,
        maxMetadataBytes: options.Value.MaxMetadataBytesPerPoint,
        failures: MongoAdapterFactory.DataFailures);

    public VectorProfile VectorProfile { get; } = new(
        maxBatchPoints: options.Value.MaxBatchPoints,
        maxSearchCandidates: options.Value.MaxSearchCandidates,
        idForm: StorageIdForm.Any,
        indexedValueForm: IndexedValueForm.Native,
        batchAtomic: false,
        accuracy: VectorSearchAccuracy.Exact,
        reportsWriteOutcomes: true);

    public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new()
    {
        Style = StorageNamingStyle.EntityType,
        Separator = "_",
        NameOverride = entity => StorageNameGenerator.Anchor(entity, StorageNamingStyle.EntityType, "_", NameCasing.AsIs) + "_vector",
        PartitionSeparator = '#',
        Partition = new PartitionTokenPolicy { GuidFormat = "N", Lowercase = false },
    };

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        var connection = ConnectionString(services, plan.Source);
        var usesSharedAuto = MongoAdapter.IsAuto(connection);
        // An explicit intent is this source's own placement: the graph resolves it at reach, never by automatic discovery.
        var intent = !usesSharedAuto && MongoAdapter.IsUnresolved(connection);
        string route;
        string? password = null;
        if (usesSharedAuto)
        {
            route = Infrastructure.Constants.Configuration.Automatic;
        }
        else if (intent)
        {
            route = connection.Trim();
        }
        else if (MongoAdapter.TrySanitizeRoute(connection, out var sanitized, out password))
        {
            route = sanitized;
        }
        else
        {
            return new DataSourceNodeDescriptor
            {
                Route = null,
                Owner = null,
                Profile = new AdapterProfile
                {
                    Names = Names,
                    Timeout = TimeSpan.FromSeconds(5)
                },
                Lifecycle = new DataLifecycleSteps(
                    Validate: (_, _) => ValueTask.FromResult(DataTargetValidation.Invalid(
                        AdapterReason.Misconfigured,
                        $"The MongoDB connection string for source '{plan.Source}' could not be parsed.",
                        "Configure a valid mongodb:// or mongodb+srv:// connection string.",
                        untilChanged: true)))
            };
        }

        return new DataSourceNodeDescriptor
        {
            Route = route,
            DiscoveryService = usesSharedAuto || intent ? MongoAdapter.NodeId : null,
            Owner = new MongoAtlasVectorSourceProbe(_clients, usesSharedAuto || intent ? null : connection, route, _options.Database),
            Dependencies = usesSharedAuto ? [NodeDependency.On(MongoAdapter.NodeId)] : [],
            Profile = new AdapterProfile
            {
                Names = Names,
                Timeout = TimeSpan.FromSeconds(5),
                Credential = CredentialResolver.Optional.FromOptions(
                    Infrastructure.Constants.Configuration.PairedConnectionString + " (password)",
                    password)
            }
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
        var connection = ConnectionString(services, plan.Source);
        if (MongoAdapter.IsUnresolved(connection) &&
            binding?.SourceNode?.Route is { Length: > 0 } resolved &&
            !MongoAdapter.IsUnresolved(resolved))
        {
            connection = resolved;
        }

        return new MongoAtlasVectorStore<TKey>(
            _clients,
            connection,
            _options.Database,
            _options);
    }

    // The Mongo adapter owns the route: paired sources, discovery, and the shared client all resolve there.
    // The vector source keeps its own database (and its own Atlas index) on that route.
    private string ConnectionString(IServiceProvider services, string source)
    {
        var route = _mongo.ResolveRoute(services, source);
        return MongoAdapter.IsAuto(route.ConnectionString) &&
               !MongoAdapter.IsAuto(_options.ConnectionString)
            ? _options.ConnectionString
            : route.ConnectionString;
    }

    private static MongoAtlasVectorOptions Validate(MongoAtlasVectorOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (string.IsNullOrWhiteSpace(value.Database)) throw Invalid(nameof(value.Database));
        if (value.MaxMetadataBytesPerPoint <= 0) throw Invalid(nameof(value.MaxMetadataBytesPerPoint));
        if (value.MaxBatchPoints <= 0) throw Invalid(nameof(value.MaxBatchPoints));
        if (value.MaxSearchCandidates <= 0) throw Invalid(nameof(value.MaxSearchCandidates));
        if (value.IndexReadyTimeoutSeconds <= 0) throw Invalid(nameof(value.IndexReadyTimeoutSeconds));
        if (value.MutationVisibilityTimeoutSeconds <= 0) throw Invalid(nameof(value.MutationVisibilityTimeoutSeconds));
        if (value.VisibilityPollMilliseconds <= 0) throw Invalid(nameof(value.VisibilityPollMilliseconds));
        return value;
    }

    private static InvalidOperationException Invalid(string name) =>
        new($"MongoAtlasVectorOptions.{name} must be nonblank or greater than zero.");
}

internal sealed class MongoAtlasVectorSourceProbe(
    IMongoClientProvider clients,
    string? configuredConnectionString,
    string displayRoute,
    string database) : IAdapterProbe
{
    private const string Correction =
        "Start MongoDB Atlas (or Atlas Local), or configure ConnectionStrings:Mongo with a reachable endpoint.";

    public async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        var effective = configuredConnectionString is not null &&
                        string.Equals(route, displayRoute, StringComparison.Ordinal)
            ? configuredConnectionString
            : route;
        try
        {
            var target = clients.GetDatabase(effective, database);
            _ = await target.RunCommandAsync<BsonDocument>(
                    new BsonDocument("ping", 1), cancellationToken: ct)
                .ConfigureAwait(false);
            try
            {
                _ = await target.RunCommandAsync<BsonDocument>(
                        new BsonDocument
                        {
                            { "aggregate", Infrastructure.Constants.Wire.HealthCollection },
                            { "pipeline", new BsonArray { new BsonDocument("$listSearchIndexes", new BsonDocument()) } },
                            { "cursor", new BsonDocument() }
                        },
                        cancellationToken: ct)
                    .ConfigureAwait(false);
            }
            catch (MongoCommandException error) when (error.Code == 26)
            {
                // NamespaceNotFound still proves Atlas Search recognized the native stage.
            }
            catch (MongoCommandException error)
            {
                return ProbeResult.Failed(
                    AdapterReason.MissingDependency,
                    $"MongoDB answered, but Atlas Search is unavailable ({error.Code}).",
                    "Use MongoDB Atlas or Atlas Local for MongoAtlasVector, or choose another vector adapter.");
            }
            return ProbeResult.Reached("MongoDB Atlas answered and offers Search.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ProbeResult.Failed(AdapterReason.Unreachable, "MongoAtlasVector probe did not answer in time.", Correction);
        }
        catch (Exception error)
        {
            var reason = MongoAdapter.IsAuto(effective)
                ? AdapterReason.MissingDependency
                : Reason(error);
            return ProbeResult.Failed(
                reason,
                $"{error.GetType().Name}: {Redactor.DeIdentify(error.Message)}",
                reason == AdapterReason.MissingDependency
                    ? "Configure ConnectionStrings:Mongo or start MongoDB for discovery."
                    : Correction);
        }
    }

    private static AdapterReason Reason(Exception error)
    {
        var meaning = MongoAdapterFactory.DataFailures.Classify(error, out _);
        return meaning.Kind == AdapterFailureKind.Unknown
            ? AdapterReason.Unreachable
            : AdapterReason.From(meaning.Kind);
    }
}
