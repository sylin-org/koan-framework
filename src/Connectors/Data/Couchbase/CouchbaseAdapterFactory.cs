using Couchbase;
using Couchbase.Core.Exceptions;
using Couchbase.KeyValue;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using Koan.Core.Services;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.Couchbase.Infrastructure;
using Koan.Data.Connector.Couchbase.Runtime;
using Koan.Data.Core;
using Koan.Data.Core.Scope;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.Couchbase;

[ProviderPriority(Constants.Priority)]
[KoanService(ServiceKind.Database, shortCode: Constants.Provider, name: Constants.DisplayName,
    ContainerImage = "couchbase/server", DefaultTag = "8.0.2",
    DefaultPorts = [8091, 8092, 8093, 8094, 11210], Capabilities = ["protocol=couchbase"],
    Volumes = ["./Data/couchbase-8.0:/opt/couchbase/var"],
    AppEnv = ["Koan__Data__Couchbase__ConnectionString=couchbase://{host}", "Koan__Data__Couchbase__Bucket=Koan"],
    Scheme = "couchbase", Host = Constants.DefaultHost, EndpointPort = Constants.DefaultPort, UriPattern = "couchbase://{host}",
    LocalScheme = "couchbase", LocalHost = Constants.DefaultHost, LocalPort = Constants.DefaultPort, LocalPattern = "couchbase://{host}")]
public sealed class CouchbaseAdapterFactory
    : IDataStoreFactory, IDataSourceNodeFactory, IDataSourceIntegrationFactory, IDataAdapterSetup
{
    private static readonly NameGrammar ScopeNames = new()
    {
        MaxBytes = Constants.MaximumScopeBytes,
        AllowedCharacters = Constants.AllowedIdentifierChars
    };

    public string Provider => Constants.Provider;
    public IReadOnlyCollection<string> Aliases => [Constants.Alias];
    public IReadOnlyCollection<string> ReferenceIdentities => ["Koan.Data.Connector.Couchbase"];
    public NameGrammar Names { get; } = new()
    {
        MaxBytes = Constants.MaximumCollectionBytes,
        AllowedCharacters = Constants.AllowedIdentifierChars
    };
    public StoreProfile Profile { get; } = new(
        maxKeyBytes: Constants.MaximumKeyBytes,
        failures: CouchbaseClusters.Failures);

    public void DescribeClaims(IDataClaims claims)
    {
        claims.Capability(DataCapabilityIds.Persistency);
        claims.Capability(DataCapabilityIds.QueryLinq);
        claims.Capability(DataCapabilityIds.QueryFilter);
        claims.Capability(DataCapabilityIds.QueryFilterExecution);
        claims.Capability(DataCapabilityIds.QueryProviderBoundedPaging);
        claims.Capability(DataCapabilityIds.QueryFastCount);
        claims.Capability(DataCapabilityIds.QueryOptimizedCount);
        claims.Capability(DataCapabilityIds.WriteBulkRead);
        claims.Capability(DataCapabilityIds.WriteInsertOnly);
        claims.Capability(DataCapabilityIds.WriteConditionalReplace);
        claims.Capability(DataCapabilityIds.WriteConditionalDelete);
        claims.Capability(DataCapabilityIds.WriteRevisionedWrite);
        claims.Capability(DataCapabilityIds.RetentionTtlIndex);
        claims.Capability(DataCapabilityIds.IsolationRowScoped);
        claims.Capability(DataCapabilityIds.IsolationContainerScoped);
        claims.Capability(DataCapabilityIds.IsolationDatabaseScoped);
    }

    public DataAdapterSetupDescriptor DescribeSetup() => new(Constants.DisplayName,
    [
        new(nameof(CouchbaseOptions.ConnectionString), "Connection string", DataProviderSetupFieldKind.ConnectionString,
            Placeholder: "couchbase://localhost"),
        new(nameof(CouchbaseOptions.Bucket), "Bucket", DataProviderSetupFieldKind.Text,
            DefaultValue: Constants.DefaultBucket),
        new(nameof(CouchbaseOptions.Username), "Username", DataProviderSetupFieldKind.Text, Required: false),
        new(nameof(CouchbaseOptions.Password), "Password", DataProviderSetupFieldKind.Secret, Required: false)
    ]);

    public async Task<DataProviderProbeResult> Probe(
        IServiceProvider services, DataProviderProbeContext candidate, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var connectionString = candidate.Require(nameof(CouchbaseOptions.ConnectionString));
        var bucketName = candidate.Require(nameof(CouchbaseOptions.Bucket));
        if (IsAuto(connectionString))
            throw new ArgumentException("Couchbase candidate setup requires a concrete connection string.");

        var timeout = services.GetRequiredService<IOptions<CouchbaseOptions>>().Value.BootstrapTimeout;
        var username = candidate.Get(nameof(CouchbaseOptions.Username));
        var password = candidate.Get(nameof(CouchbaseOptions.Password));
        await CouchbaseClusters.ProbeRoute(
            connectionString,
            username,
            password,
            bucketName,
            timeout,
            ct).ConfigureAwait(false);
        return DataProviderProbeResult.Ready("The Couchbase cluster and bucket are ready.");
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
        return new CouchbaseSourceIntegration(route, services.GetRequiredService<CouchbaseClusters>());
    }

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        var route = ResolveRoute(services, plan.Source);
        var consent = ParseConsent(plan.Settings, "AllowProductionProvisioning")
            || ParseConsent(plan.Settings, "AllowProductionDdl");

        return new DataSourceNodeDescriptor
        {
            Route = IsAuto(route.ConnectionString) ? "auto" : route.ConnectionString,
            DiscoveryService = Constants.Provider,
            Owner = new CouchbaseSourceProbe(route.Username, route.Password, TimeSpan.FromSeconds(5)),
            Profile = new AdapterProfile
            {
                Names = Names,
                Timeout = TimeSpan.FromSeconds(5),
                Credential = CredentialResolver.Optional.FromOptions(
                    Constants.Configuration.Password,
                    route.Password)
            },
            ProvisionConsent = consent
        };
    }

    public IDataStore<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider services, IDataStoreBinding binding)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(binding);

        var route = ResolveRoute(services, binding.Source);
        if (IsAuto(route.ConnectionString) &&
            binding.SourceNode.Route is { Length: > 0 } discovered &&
            !IsAuto(discovered))
        {
            route = route with { ConnectionString = discovered };
        }

        var mapping = services.GetRequiredService<IDataMappingPlans>().Find<TEntity>(route.Source);
        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        return new CouchbaseStore<TEntity, TKey>(
            route,
            services.GetRequiredService<CouchbaseClusters>(),
            services.GetRequiredService<DataScopePlan>(),
            mapping,
            time);
    }

    /// <summary>
    /// The resolved cluster connection, bucket and scope, the parts that place a collection. The value is a one-way
    /// digest; a cluster spelled two ways yields two values, so a Move between them is refused (DATA-0143).
    /// </summary>
    public string? ResolveStoreIdentity(IServiceProvider services, string source)
    {
        var route = ResolveRoute(services, source);
        return DataSourceRegistry.IdentityOf($"{Provider}\n{route.ConnectionString}\n{route.Bucket}\n{route.DefaultScope}");
    }

    public StorageNamingCapability GetNamingCapability(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<CouchbaseOptions>>().Value;
        return new StorageNamingCapability
        {
            Style = options.NamingStyle,
            Separator = options.Separator,
            NameOverride = entity => !string.IsNullOrWhiteSpace(options.Collection)
                ? options.Collection.Trim()
                : options.CollectionName?.Invoke(entity),
        };
    }

    internal static string FormatScope(string value)
        => IdentifierComposer.Sanitize(value, ScopeNames);

    internal static string FormatCollection(string value)
        => IdentifierComposer.Sanitize(
            value,
            new NameGrammar
            {
                MaxBytes = Constants.MaximumCollectionBytes,
                AllowedCharacters = Constants.AllowedIdentifierChars
            });

    internal CouchbaseRoute ResolveRoute(IServiceProvider services, string source)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var registry = services.GetRequiredService<DataSourceRegistry>();
        var defaults = services.GetRequiredService<IOptions<CouchbaseOptions>>().Value;
        var resolvedSource = string.IsNullOrWhiteSpace(source) ? Constants.DefaultSource : source;
        var connection = AdapterConnectionResolver.ResolveRoutedConnection(
            configuration, registry, Provider, resolvedSource, defaults.ConnectionString, this);
        var bucket = Setting(configuration, registry, resolvedSource, "Bucket", defaults.Bucket);
        var scope = Setting(configuration, registry, resolvedSource, "Scope", defaults.Scope);

        // R20: resolve from config, options, or environment without hardcoded credential defaults.
        var username = EmptyAsNull(Setting(configuration, registry, resolvedSource, "Username",
            FirstNonEmpty(defaults.Username, Environment.GetEnvironmentVariable("COUCHBASE_USERNAME")) ?? string.Empty));
        var password = EmptyAsNull(Setting(configuration, registry, resolvedSource, "Password",
            FirstNonEmpty(defaults.Password, Environment.GetEnvironmentVariable("COUCHBASE_PASSWORD")) ?? string.Empty));

        var definition = registry.GetSource(resolvedSource);
        var lanes = definition?.ReadLanes?
            .Where(static lane => !string.IsNullOrWhiteSpace(lane.Value.ConnectionString))
            .ToDictionary(static lane => lane.Key, static lane => lane.Value.ConnectionString, StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        return new CouchbaseRoute(
            resolvedSource,
            connection,
            bucket,
            scope,
            defaults.Collection,
            username,
            password,
            defaults.QueryTimeout,
            defaults.BootstrapTimeout,
            defaults.BootstrapPollInterval,
            ResolveDurability(defaults.Durability),
            definition?.StorageLifecycle ?? StorageLifecycle.Managed,
            definition?.Access ?? DataSourceAccess.ReadWrite,
            registry.GetPlan(resolvedSource, Provider, connection),
            lanes);
    }

    private string Setting(
        IConfiguration configuration,
        DataSourceRegistry registry,
        string source,
        string key,
        string fallback) => AdapterConnectionResolver.GetSourceSetting(
            configuration, registry, Provider, source, key, fallback, this);

    internal static bool IsAuto(string? value)
        => string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), "auto", StringComparison.OrdinalIgnoreCase);

    private static string? EmptyAsNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value));

    private static bool ParseConsent(IReadOnlyDictionary<string, string> settings, string key)
        => settings.TryGetValue(key, out var raw) && bool.TryParse(raw, out var allowed) && allowed;

    private static DurabilityLevel ResolveDurability(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return DurabilityLevel.None;
        if (Enum.TryParse<DurabilityLevel>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
            return parsed;
        throw new InvalidOperationException(
            $"Couchbase durability '{value}' is invalid. Use None, Majority, MajorityAndPersistToActive, or PersistToMajority.");
    }
}

internal sealed record CouchbaseRoute(
    string Source,
    string ConnectionString,
    string Bucket,
    string DefaultScope,
    string? FixedCollection,
    string? Username,
    string? Password,
    TimeSpan QueryTimeout,
    TimeSpan BootstrapTimeout,
    TimeSpan BootstrapPollInterval,
    DurabilityLevel Durability,
    StorageLifecycle StorageLifecycle,
    DataSourceAccess Access,
    DataSourcePlan Plan,
    IReadOnlyDictionary<string, string> ReadLanes);

internal sealed class CouchbaseSourceProbe(
    string? fallbackUser,
    string? fallbackPassword,
    TimeSpan defaultTimeout) : IAdapterProbe
{
    private const string Correction =
        "Verify the Couchbase cluster is running and reachable, and check Username/Password or connection settings.";

    public async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        if (CouchbaseAdapterFactory.IsAuto(route))
        {
            return ProbeResult.Failed(
                AdapterReason.MissingDependency,
                "Couchbase connection string is set to 'auto' and no backing cluster was configured.",
                Correction);
        }

        try
        {
            await CouchbaseClusters.ProbeRoute(
                route,
                fallbackUser,
                fallbackPassword,
                bucketName: null,
                defaultTimeout,
                ct).ConfigureAwait(false);
            return ProbeResult.Reached($"Couchbase cluster at '{route}' answered ping.");
        }
        catch (AuthenticationFailureException)
        {
            return ProbeResult.Failed(
                AdapterReason.Unauthenticated,
                $"Couchbase cluster at '{route}' rejected authentication.",
                Correction);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidArgumentException)
        {
            return ProbeResult.Failed(
                AdapterReason.Misconfigured,
                ex.Message,
                Correction);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"Couchbase cluster at '{route}' did not answer before the timeout.",
                Correction);
        }
        catch (Exception ex)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"Couchbase cluster at '{route}' is unreachable: {ex.Message}",
                Correction);
        }
    }
}
