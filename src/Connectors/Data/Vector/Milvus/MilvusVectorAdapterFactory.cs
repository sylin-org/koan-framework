using System.Globalization;
using System.Text;
using System.Text.Json;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using Koan.Core.Services;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Vector.Connector.Milvus;

[ProviderPriority(Infrastructure.Constants.Provider.Priority)]
[KoanService(ServiceKind.Vector, shortCode: Infrastructure.Constants.Provider.Name, name: "Milvus",
    ContainerImage = "milvusdb/milvus", DefaultTag = "v2.6.20",
    DefaultPorts = new[] { Infrastructure.Constants.Defaults.Port },
    Capabilities = new[] { "protocol=http", "vector-search=true", "filters=scalar", "session-visibility=true" },
    Volumes = new[] { "./Data/milvus-2.6:/var/lib/milvus" },
    AppEnv = new[] { "Koan__Data__Milvus__Endpoint=http://{serviceId}:{port}" },
    HealthEndpoint = "/v2/vectordb/collections/list",
    HealthIntervalSeconds = 5, HealthTimeoutSeconds = 3, HealthRetries = 12,
    Scheme = "http", Host = Infrastructure.Constants.Provider.Name, EndpointPort = Infrastructure.Constants.Defaults.Port,
    UriPattern = "http://{host}:{port}", LocalScheme = "http", LocalHost = "localhost",
    LocalPort = Infrastructure.Constants.Defaults.Port, LocalPattern = "http://{host}:{port}")]
public sealed class MilvusVectorAdapterFactory : IVectorStoreFactory, IDataSourceNodeFactory
{
    private static readonly NameGrammar Grammar = new()
    {
        MaxBytes = 230,
        Casing = NameCasing.AsIs,
        AllowedCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_"
    };

    private readonly IConfiguration _configuration;
    private readonly DataSourceRegistry _sources;
    private readonly MilvusOptions _options;
    private readonly HttpSource _source;

    public MilvusVectorAdapterFactory(
        IConfiguration configuration,
        DataSourceRegistry sources,
        IOptions<MilvusOptions> options)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        ArgumentNullException.ThrowIfNull(options);
        _options = Validate(options.Value);
        _source = new HttpSource(this, configuration, sources, Source(_options));

        StoreProfile = new StoreProfile(
            singleWriterProcess: false,
            memoryResident: false,
            maxMetadataBytes: _options.MaxMetadataBytesPerPoint,
            failures: MilvusHttp.Failures);
        VectorProfile = new VectorProfile(
            maxBatchPoints: _options.MaxBatchPoints,
            maxSearchCandidates: _options.MaxSearchCandidates,
            idForm: StorageIdForm.Hex(64),
            indexedValueForm: IndexedValueForm.Native,
            batchAtomic: false,
            accuracy: VectorSearchAccuracy.Approximate,
            reportsWriteOutcomes: false);
    }

    public string Provider => Infrastructure.Constants.Provider.Name;
    public IReadOnlyCollection<string> Aliases => Infrastructure.Constants.Provider.Aliases;
    public NameGrammar Names => Grammar;
    public StoreProfile StoreProfile { get; }
    public VectorProfile VectorProfile { get; }

    public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new()
    {
        Style = StorageNamingStyle.FullNamespace,
        Separator = "_",
        PartitionSeparator = '_',
        Partition = new PartitionTokenPolicy { GuidFormat = "N", Lowercase = false, AllowedExtraChars = "_" }
    };

    // A source whose database is blank declares a node that fails validation, before its route is read. A reachable
    // node is probed by Milvus's own probe, which lists the database's collections and reads the answer's code.
    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        var name = SourceName(plan.Source);
        var database = Setting(name, "Database", _options.Database);
        if (string.IsNullOrWhiteSpace(database))
        {
            var error = new InvalidOperationException("Milvus database must not be blank.");
            return new DataSourceNodeDescriptor
            {
                Profile = new AdapterProfile { Names = Grammar, Timeout = _source.Declaration.ProbeTimeout },
                Lifecycle = new DataLifecycleSteps(
                    Validate: (_, _) => ValueTask.FromResult(DataTargetValidation.Invalid(
                        AdapterReason.Misconfigured,
                        error.Message,
                        "Configure a non-blank Milvus database.",
                        untilChanged: true,
                        error: () => error)))
            };
        }

        var node = _source.Declare(services, plan);
        if (node.Owner is null)
            return node;

        var token = Setting(name, _source.Declaration.CredentialSetting, _options.Token ?? string.Empty);
        return node with
        {
            Owner = new MilvusSourceProbe(
                _configuration,
                services.GetService<TimeProvider>() ?? TimeProvider.System,
                _source.Declaration.Http,
                database,
                string.IsNullOrWhiteSpace(token) ? null : token)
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

        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        var database = Setting(SourceName(plan.Source), "Database", _options.Database);
        if (string.IsNullOrWhiteSpace(database))
            throw new InvalidOperationException("Milvus database must not be blank.");

        return new MilvusStore<TKey>(() => _source.Http(binding, plan.Source, time), database, _options, time);
    }

    internal static HttpSourceDeclaration Source(MilvusOptions options) => new(
        "Milvus",
        Infrastructure.Constants.Configuration.Section,
        options.Endpoint,
        options.Token,
        MilvusHttp.CreateProfile(options),
        MilvusSourceProbe.ProbePath,
        Grammar)
    {
        CredentialSetting = "Token"
    };

    private static string SourceName(string? source) => string.IsNullOrWhiteSpace(source) ? "Default" : source;

    private string Setting(string source, string key, string fallback) =>
        AdapterConnectionResolver.GetSourceSetting(_configuration, _sources, Provider, source, key, fallback, this);

    private static MilvusOptions Validate(MilvusOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (string.IsNullOrWhiteSpace(value.Database))
            throw new InvalidOperationException("Milvus database must not be blank.");
        if (value.TimeoutSeconds <= 0) throw Invalid(nameof(value.TimeoutSeconds));
        if (value.VisibilityTimeoutSeconds <= 0) throw Invalid(nameof(value.VisibilityTimeoutSeconds));
        if (value.MaxMetadataBytesPerPoint <= 0) throw Invalid(nameof(value.MaxMetadataBytesPerPoint));
        if (value.MaxBatchPoints <= 0) throw Invalid(nameof(value.MaxBatchPoints));
        if (value.MaxClearPoints <= 0) throw Invalid(nameof(value.MaxClearPoints));
        if (value.MaxSearchCandidates <= 1) throw Invalid(nameof(value.MaxSearchCandidates));
        if (value.MaxResponseBytes <= 0) throw Invalid(nameof(value.MaxResponseBytes));
        return value;
    }

    private static InvalidOperationException Invalid(string name) =>
        new($"MilvusOptions.{name} must be greater than zero.");
}

// Milvus's probe stays its own: it POSTs the database it lists and reads a failure from the answer's code, where
// the HTTP source tool's probe is a GET read by status alone.
internal sealed class MilvusSourceProbe(
    IConfiguration configuration,
    TimeProvider time,
    HttpProfile httpProfile,
    string database,
    string? fallbackToken) : IAdapterProbe
{
    private const string Correction =
        "Verify Milvus is running and reachable, and check Koan:Data:Milvus:Endpoint, Database, and Token.";
    internal const string ProbePath = "/v2/vectordb/collections/list";

    public async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        if (HttpSource.IsAuto(route))
        {
            return ProbeResult.Failed(
                AdapterReason.MissingDependency,
                "Milvus endpoint is set to 'auto' and no backing instance was discovered.",
                Correction);
        }

        Uri endpoint;
        try
        {
            endpoint = HttpSource.NormalizeEndpoint(route, "Milvus");
        }
        catch (InvalidOperationException ex)
        {
            return ProbeResult.Failed(AdapterReason.Misconfigured, ex.Message, Correction);
        }

        CredentialResolver.Optional
            .FromOptions(Infrastructure.Constants.Configuration.Keys.Token, fallbackToken)
            .TryResolve(configuration, out var secret, out _);

        using var http = AdapterHttp.Create(
            httpProfile with { Retry = RetrySchedule.None },
            endpoint,
            secret,
            time);

        var body = Encoding.UTF8.GetBytes($$"""{"dbName":{{MilvusFilterSpelling.FormatStringLiteral(database)}}}""");
        try
        {
            using var request = MilvusHttp.JsonRequest(HttpMethod.Post, ProbePath, body);
            using var response = await http.Send(request, RetryScope.Never, neverCapture: true, ct: ct)
                .ConfigureAwait(false);
            using var document = await MilvusHttp.ReadJson(response, ct).ConfigureAwait(false);
            if (document?.RootElement is { ValueKind: JsonValueKind.Object } root &&
                root.TryGetProperty("code", out var codeProp) &&
                ((codeProp.ValueKind == JsonValueKind.Number && codeProp.TryGetInt64(out var code) && code is not 0 and not 200) ||
                 (codeProp.ValueKind == JsonValueKind.String &&
                  long.TryParse(codeProp.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out code) &&
                  code is not 0 and not 200)))
            {
                var codeText = code.ToString(CultureInfo.InvariantCulture);
                var kind = MilvusHttp.Failures.Classify(codeText).Kind;
                return ProbeResult.Failed(
                    MapReason(kind),
                    $"Milvus health probe failed ({codeText}).",
                    Correction);
            }

            return ProbeResult.Reached("Milvus answered /v2/vectordb/collections/list.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                "Milvus did not answer /v2/vectordb/collections/list before the probe timeout.",
                Correction);
        }
        catch (AdapterFailureException ex)
        {
            return ProbeResult.Failed(
                MapReason(ex.Kind),
                $"Milvus health probe failed ({ex.NativeCode ?? ex.Kind.ToString()}).",
                Correction);
        }
    }

    private static AdapterReason MapReason(AdapterFailureKind kind) => kind switch
    {
        AdapterFailureKind.Unauthenticated or AdapterFailureKind.Forbidden => AdapterReason.Unauthenticated,
        AdapterFailureKind.InvalidRequest => AdapterReason.Misconfigured,
        _ => AdapterReason.Unreachable
    };
}
