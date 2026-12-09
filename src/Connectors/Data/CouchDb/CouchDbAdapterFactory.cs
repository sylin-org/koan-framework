using System.Net;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Http;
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
using Koan.Data.Connector.CouchDb.Infrastructure;
using Koan.Data.Connector.CouchDb.Runtime;
using Koan.Data.Core;
using Koan.Data.Core.Scope;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.CouchDb;

// CouchDB takes only the auto route and the provisioning consent from the HTTP source tool. Its route is its own: a
// couchdb:// or http(s) endpoint may carry the user and password, the source signs in with Basic, the probe asks _up
// as that user, and each binding keeps one client with its database prefix (CouchDbEndpoint, CouchDbRoute).
[ProviderPriority(Constants.Priority)]
[KoanService(ServiceKind.Database, shortCode: Constants.Provider, name: Constants.DisplayName,
    DeploymentKind = DeploymentKind.External,
    DefaultPorts = [Constants.DefaultPort],
    Capabilities = ["protocol=http", "query=mango"],
    LocalScheme = "http", LocalHost = Constants.LocalHost, LocalPort = Constants.DefaultPort,
    LocalPattern = "http://{host}:{port}")]
public sealed class CouchDbAdapterFactory : IDataStoreFactory, IDataSourceNodeFactory, IDataAdapterSetup
{
    public string Provider => Constants.Provider;
    public IReadOnlyCollection<string> Aliases => ["couch"];
    public IReadOnlyCollection<string> ReferenceIdentities => ["Koan.Data.Connector.CouchDb"];
    public NameGrammar Names { get; } = new() { MaxBytes = 238 };
    public StoreProfile Profile { get; } = new(singleWriterProcess: false, memoryResident: false, failures: CouchDbClient.Failures);

    public void DescribeClaims(IDataClaims claims)
    {
        claims.Capability(DataCapabilityIds.Persistency);
        claims.Capability(DataCapabilityIds.QueryLinq);
        claims.Capability(DataCapabilityIds.QueryFilter);
        claims.Capability(DataCapabilityIds.QueryFilterExecution);
        claims.Capability(DataCapabilityIds.WriteBulkRead);
        claims.Capability(DataCapabilityIds.WriteBulkUpsert);
        claims.Capability(DataCapabilityIds.WriteBulkDelete);
        claims.Capability(DataCapabilityIds.WriteInsertOnly);
        claims.Capability(DataCapabilityIds.WriteConditionalReplace);
        claims.Capability(DataCapabilityIds.WriteConditionalDelete);
        claims.Capability(DataCapabilityIds.IsolationRowScoped);
        claims.Capability(DataCapabilityIds.IsolationContainerScoped);
        claims.Capability(DataCapabilityIds.IsolationDatabaseScoped);
    }

    public DataAdapterSetupDescriptor DescribeSetup() => new(Constants.DisplayName,
    [
        new("Endpoint", "CouchDB endpoint", DataProviderSetupFieldKind.ConnectionString,
            Placeholder: "http://127.0.0.1:5984"),
        new(nameof(CouchDbOptions.Database), "Database prefix", DataProviderSetupFieldKind.Text,
            DefaultValue: Constants.DefaultDatabase),
        new(nameof(CouchDbOptions.UserId), "User", DataProviderSetupFieldKind.Text, Required: false),
        new(nameof(CouchDbOptions.Password), "Password", DataProviderSetupFieldKind.Secret, Required: false)
    ]);

    public async Task<DataProviderProbeResult> Probe(
        IServiceProvider services, DataProviderProbeContext candidate, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var raw = candidate.Get("Endpoint") ?? candidate.Require("ConnectionString");
        if (HttpSource.IsAuto(raw))
            throw new ArgumentException("CouchDB candidate setup requires a concrete http(s) or couchdb:// endpoint.");

        var parsed = CouchDbEndpoint.Parse(raw);
        var user = candidate.Get(nameof(CouchDbOptions.UserId)) ?? parsed.UserId;
        var password = candidate.Get(nameof(CouchDbOptions.Password)) ?? parsed.Password;
        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        var probe = new CouchDbSourceProbe(services.GetRequiredService<IConfiguration>(), time, user, password);
        var result = await probe.Probe(raw, ct).ConfigureAwait(false);
        return result.Reachable
            ? DataProviderProbeResult.Reachable("The CouchDB endpoint answered _up.")
            : new DataProviderProbeResult(DataProviderProbeStatus.Unavailable, result.Message, result.Correction);
    }

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        CouchDbRoute route;
        try
        {
            route = ResolveRoute(services, plan.Source);
        }
        catch (ArgumentException error)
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
                        error.Message,
                        "Configure a valid CouchDB http(s) or couchdb:// endpoint.",
                        untilChanged: true,
                        error: () => error)))
            };
        }

        return new DataSourceNodeDescriptor
        {
            Route = route.Unresolved ?? route.HttpEndpoint!.ToString(),
            DiscoveryService = Constants.Provider,
            Owner = new CouchDbSourceProbe(
                services.GetRequiredService<IConfiguration>(),
                services.GetService<TimeProvider>() ?? TimeProvider.System,
                route.UserId,
                route.Password),
            Profile = new AdapterProfile
            {
                Names = Names,
                Timeout = TimeSpan.FromSeconds(5),
                Credential = CredentialResolver.Optional.FromOptions(
                    $"{Constants.Configuration.Section}:Password",
                    route.Password),
                Http = CouchDbClient.HttpProfile
            },
            ProvisionConsent = HttpSource.Consents(plan.Settings)
        };
    }

    public IDataStore<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider services, IDataStoreBinding binding)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(binding);

        var route = ResolveRoute(services, binding.Source);
        var configuration = services.GetRequiredService<IConfiguration>();
        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        var client = binding.Slot(() => new CouchDbClient(
            () => ResolveHttp(configuration, binding, route, time),
            route.UserId,
            () => ResolvePassword(configuration, binding, route)));

        return new CouchDbStore<TEntity, TKey>(
            route,
            client,
            services.GetRequiredService<DataScopePlan>());
    }

    public string? ResolveStoreIdentity(IServiceProvider services, string source)
    {
        var route = ResolveRoute(services, source);
        var placement = route.Unresolved ?? route.HttpEndpoint?.ToString() ?? string.Empty;
        return DataSourceRegistry.IdentityOf($"{Provider}\n{placement}\n{route.DatabasePrefix}");
    }

    public StorageNamingCapability GetNamingCapability(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<CouchDbOptions>>().Value;
        return new StorageNamingCapability
        {
            Style = options.NamingStyle,
            Separator = options.Separator,
            PartitionSeparator = '_',
            Partition = PartitionTokenPolicy.Default
        };
    }

    internal CouchDbRoute ResolveRoute(IServiceProvider services, string source)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var registry = services.GetRequiredService<DataSourceRegistry>();
        var options = services.GetRequiredService<IOptions<CouchDbOptions>>().Value;
        var resolvedSource = string.IsNullOrWhiteSpace(source) ? Constants.DefaultSource : source;

        var configuredEndpoint = AdapterConnectionResolver.ResolveRoutedConnection(
            configuration, registry, Provider, resolvedSource, options.Endpoint, this);

        Uri? baseUri = null;
        string? embeddedUser = null;
        string? embeddedPassword = null;
        // auto or an explicit intent: the source node resolves it at reach, and a store reads the node's route.
        var unresolved = HttpSource.IsAuto(configuredEndpoint) ? HttpSource.Automatic
            : HttpSource.IsUnresolved(configuredEndpoint) ? configuredEndpoint!.Trim()
            : null;
        if (unresolved is null)
        {
            var parsed = CouchDbEndpoint.Parse(configuredEndpoint!);
            baseUri = parsed.HttpEndpoint;
            embeddedUser = parsed.UserId;
            embeddedPassword = parsed.Password;
        }

        var database = AdapterConnectionResolver.GetSourceSetting(
            configuration, registry, Provider, resolvedSource,
            nameof(CouchDbOptions.Database), options.Database, this);
        if (string.IsNullOrWhiteSpace(database))
            database = Constants.DefaultDatabase;

        var user = AdapterConnectionResolver.GetSourceSetting(
            configuration, registry, Provider, resolvedSource,
            nameof(CouchDbOptions.UserId), options.UserId, this);
        if (string.IsNullOrWhiteSpace(user))
            user = embeddedUser;

        var password = AdapterConnectionResolver.GetSourceSetting(
            configuration, registry, Provider, resolvedSource,
            nameof(CouchDbOptions.Password), options.Password, this);
        if (string.IsNullOrEmpty(password))
            password = embeddedPassword;

        var plan = registry.GetPlan(resolvedSource, Provider, unresolved ?? baseUri!.ToString());
        return new CouchDbRoute(
            resolvedSource,
            baseUri,
            database.Trim(),
            user,
            password,
            unresolved,
            plan);
    }

    private static AdapterHttp ResolveHttp(
        IConfiguration configuration,
        IDataStoreBinding binding,
        CouchDbRoute route,
        TimeProvider time)
    {
        if (binding.SourceNode.Http is { } bound)
            return bound;

        var uri = route.HttpEndpoint
            ?? (binding.SourceNode.Route is { Length: > 0 } resolved && !HttpSource.IsUnresolved(resolved)
                ? CouchDbEndpoint.Parse(resolved).HttpEndpoint
                : throw new InvalidOperationException(
                    $"CouchDB source '{route.Source}' has not resolved an endpoint route yet."));

        return AdapterHttp.Create(CouchDbClient.HttpProfile, uri, ResolvePassword(configuration, binding, route), time);
    }

    private static Secret? ResolvePassword(IConfiguration configuration, IDataStoreBinding binding, CouchDbRoute route)
    {
        if (binding.SourceNode.Credential is { } bound)
            return bound;

        CredentialResolver.Optional
            .FromOptions($"{Constants.Configuration.Section}:Password", route.Password)
            .TryResolve(configuration, out var secret, out _);
        return secret;
    }
}

internal sealed class CouchDbSourceProbe(IConfiguration configuration, TimeProvider time, string? fallbackUser, string? fallbackPassword) : IAdapterProbe
{
    private const string Correction =
        "Verify the CouchDB endpoint is running and reachable, and check UserId/Password or endpoint credentials.";

    public async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        if (HttpSource.IsAuto(route))
        {
            return ProbeResult.Failed(
                AdapterReason.MissingDependency,
                "CouchDB endpoint is set to 'auto' and no backing instance was discovered.",
                Correction);
        }

        Uri baseUri;
        string? embeddedUser;
        string? embeddedPass;
        try
        {
            (baseUri, embeddedUser, embeddedPass) = CouchDbEndpoint.Parse(route);
        }
        catch (ArgumentException ex)
        {
            return ProbeResult.Failed(
                AdapterReason.Misconfigured,
                ex.Message,
                Correction);
        }

        var user = embeddedUser ?? fallbackUser;
        CredentialResolver.Optional
            .FromOptions($"{Constants.Configuration.Section}:Password", embeddedPass ?? fallbackPassword)
            .TryResolve(configuration, out var secret, out _);

        using var http = AdapterHttp.Create(
            CouchDbClient.HttpProfile with { Retry = RetrySchedule.None },
            baseUri,
            secret,
            time);

        try
        {
            await CouchDbClient.ProbeUp(http, baseUri, user, secret, ct).ConfigureAwait(false);
            return ProbeResult.Reached($"CouchDB endpoint '{baseUri}' answered _up.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"CouchDB endpoint '{baseUri}' did not answer before the timeout.",
                Correction);
        }
        catch (AdapterFailureException ex)
        {
            var reason = ex.Kind switch
            {
                AdapterFailureKind.Unauthenticated or AdapterFailureKind.Forbidden => AdapterReason.Unauthenticated,
                AdapterFailureKind.InvalidRequest => AdapterReason.Misconfigured,
                _ => AdapterReason.Unreachable
            };
            return ProbeResult.Failed(
                reason,
                $"CouchDB endpoint '{baseUri}' failed health probe ({ex.NativeCode ?? ex.Kind.ToString()}).",
                Correction);
        }
    }
}
