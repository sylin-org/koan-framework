using Koan.Core.Naming;
using Koan.Core;
using Koan.Core.Services;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Connector.Couchbase.Infrastructure;
using Koan.Data.Connector.Couchbase.Runtime;
using Koan.Data.Core;
using Couchbase;
using Couchbase.Core.IO.Authentication.Authenticators;
using Couchbase.Core.IO.Serializers;
using Couchbase.Diagnostics;
using Couchbase.KeyValue;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace Koan.Data.Connector.Couchbase;

[ProviderPriority(Constants.Priority)]
[KoanService(ServiceKind.Database, shortCode: Constants.Provider, name: "Couchbase",
    ContainerImage = "couchbase/server", DefaultTag = "8.0.2",
    DefaultPorts = [8091, 8092, 8093, 8094, 11210], Capabilities = ["protocol=couchbase"],
    Volumes = ["./Data/couchbase-8.0:/opt/couchbase/var"],
    AppEnv = ["Koan__Data__Couchbase__ConnectionString=couchbase://{host}", "Koan__Data__Couchbase__Bucket=Koan"],
    Scheme = "couchbase", Host = "couchbase", EndpointPort = 8091, UriPattern = "couchbase://{host}",
    LocalScheme = "couchbase", LocalHost = "localhost", LocalPort = 8091, LocalPattern = "couchbase://{host}")]
public sealed class CouchbaseAdapterFactory : IDataAdapterFactory, IDataSourceIntegrationFactory, IDataAdapterSetup
{
    public string Provider => Constants.Provider;
    public IReadOnlyCollection<string> Aliases => [Constants.Alias];
    public IReadOnlyCollection<string> ReferenceIdentities => ["Koan.Data.Connector.Couchbase"];

    public void DescribeClaims(IDataClaims claims) => CouchbaseFeatures.Declare(claims);

    public DataAdapterSetupDescriptor DescribeSetup() => new("Couchbase",
    [
        new(nameof(CouchbaseOptions.ConnectionString), "Connection string", DataProviderSetupFieldKind.ConnectionString,
            Placeholder: "couchbase://localhost"),
        new(nameof(CouchbaseOptions.Bucket), "Bucket", DataProviderSetupFieldKind.Text,
            DefaultValue: new CouchbaseOptions().Bucket),
        new(nameof(CouchbaseOptions.Username), "Username", DataProviderSetupFieldKind.Text, Required: false),
        new(nameof(CouchbaseOptions.Password), "Password", DataProviderSetupFieldKind.Secret, Required: false)
    ]);

    public async Task<DataProviderProbeResult> Probe(
        IServiceProvider services, DataProviderProbeContext candidate, CancellationToken ct = default)
    {
        var connectionString = candidate.Require(nameof(CouchbaseOptions.ConnectionString));
        if (connectionString.Equals("auto", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Couchbase candidate setup requires a concrete connection string.");
        var options = new ClusterOptions
        {
            ConnectionString = connectionString,
            Serializer = SystemTextJsonSerializer.Create(new JsonSerializerOptions())
        };
        var username = candidate.Get(nameof(CouchbaseOptions.Username));
        if (username is not null)
            options.WithAuthenticator(new PasswordAuthenticator(
                username, candidate.Get(nameof(CouchbaseOptions.Password)) ?? string.Empty));
        var cluster = await global::Couchbase.Cluster.ConnectAsync(options).WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var timeout = services.GetRequiredService<IOptions<CouchbaseOptions>>().Value.BootstrapTimeout;
            await cluster.WaitUntilReadyAsync(timeout,
                new WaitUntilReadyOptions().ServiceTypes(ServiceType.KeyValue)).WaitAsync(ct).ConfigureAwait(false);
            var bucket = await cluster.BucketAsync(candidate.Require(nameof(CouchbaseOptions.Bucket)))
                .AsTask().WaitAsync(ct).ConfigureAwait(false);
            await bucket.WaitUntilReadyAsync(timeout,
                new WaitUntilReadyOptions().ServiceTypes(ServiceType.KeyValue)).WaitAsync(ct).ConfigureAwait(false);
            _ = await cluster.PingAsync().WaitAsync(ct).ConfigureAwait(false);
            return DataProviderProbeResult.Ready("The Couchbase cluster and bucket are ready.");
        }
        finally
        {
            cluster.Dispose();
        }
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
        return new CouchbaseSourceIntegration(route, services.GetRequiredService<CouchbaseResourcePool>());
    }

    public IDataRepository<TEntity, TKey> Create<TEntity, TKey>(
        IServiceProvider services,
        string source = Constants.DefaultSource)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var route = ResolveRoute(services, source);
        var mapping = services.GetRequiredService<IDataMappingPlans>().Find<TEntity>(route.Source);
        return new CouchbaseRepository<TEntity, TKey>(
            services,
            this,
            route,
            services.GetRequiredService<CouchbaseResourcePool>(),
            mapping);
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
        // Credential layering, most specific wins: configuration keys, then the cluster's own
        // environment convention, then the de-facto development default (the same credentials
        // discovery health-validates against). Couchbase clusters are created with an admin user,
        // so "no credentials" is not a viable default for zero configuration.
        var username = EmptyAsNull(Setting(configuration, registry, resolvedSource, "Username",
            FirstNonEmpty(defaults.Username, Environment.GetEnvironmentVariable("COUCHBASE_USERNAME")) ?? "Administrator"));
        var password = EmptyAsNull(Setting(configuration, registry, resolvedSource, "Password",
            FirstNonEmpty(defaults.Password, Environment.GetEnvironmentVariable("COUCHBASE_PASSWORD")) ?? "password"));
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

    public NameGrammar Names { get; } = new() { MaxBytes = Constants.MaximumCollectionBytes };

    public StorageNamingCapability GetNamingCapability(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<CouchbaseOptions>>().Value;
        return new StorageNamingCapability
        {
            Style = options.NamingStyle,
            Separator = options.Separator,
            EncodePartitionInName = false,
            NameOverride = entity => !string.IsNullOrWhiteSpace(options.Collection)
                ? options.Collection.Trim()
                : options.CollectionName?.Invoke(entity),
        };
    }

    internal static string FormatScope(string value) => FormatIdentifier(value, Constants.MaximumScopeBytes);
    internal static string FormatCollection(string value) => FormatIdentifier(value, Constants.MaximumCollectionBytes);

    private static string FormatIdentifier(string value, int maximumBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var builder = new System.Text.StringBuilder(value.Length);
        var faithful = true;
        foreach (var character in value)
            if (char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '%') builder.Append(character);
            else { builder.Append('_'); faithful = false; }
        var sanitized = builder.ToString();
        if (faithful && System.Text.Encoding.UTF8.GetByteCount(sanitized) <= maximumBytes) return sanitized;
        var hash = IdentifierComposer.Hash(value);
        return IdentifierComposer.TrimToBytes(sanitized, maximumBytes - hash.Length - 1) + "_" + hash;
    }

    private static string? EmptyAsNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value));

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
