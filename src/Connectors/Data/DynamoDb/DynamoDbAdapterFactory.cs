using System.Net;
using System.Net.Sockets;
using Amazon.DynamoDBv2.Model;
using Amazon.Runtime;
using Koan.Aws.Shared;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Core.Security;
using Koan.Core.Services;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.DynamoDb.Infrastructure;
using Koan.Data.Connector.DynamoDb.Runtime;
using Koan.Data.Core;
using Koan.Data.Core.Scope;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.DynamoDb;

[ProviderPriority(Constants.Priority)]
[KoanService(ServiceKind.Database, shortCode: Constants.Provider, name: Constants.DisplayName,
    DeploymentKind = DeploymentKind.External,
    DefaultPorts = [Constants.Emulator.DefaultPort],
    Capabilities = ["protocol=https", "auth=sigv4"],
    LocalScheme = "https", LocalHost = Constants.Emulator.LocalHost, LocalPort = Constants.Emulator.DefaultPort,
    LocalPattern = "https://{host}:{port}")]
public sealed class DynamoDbAdapterFactory : IDataStoreFactory, IDataSourceNodeFactory, IDataAdapterSetup
{
    private static readonly FailureMap NativeFailures = new FailureMap(
            ("ConditionalCheckFailedException", AdapterFailureKind.Conflict),
            ("ResourceNotFoundException", AdapterFailureKind.NotFound),
            ("ResourceInUseException", AdapterFailureKind.Conflict),
            ("ProvisionedThroughputExceededException", AdapterFailureKind.RateLimited),
            ("RequestLimitExceededException", AdapterFailureKind.RateLimited),
            ("ThrottlingException", AdapterFailureKind.RateLimited),
            ("UnrecognizedClientException", AdapterFailureKind.Unauthenticated),
            ("InvalidSignatureException", AdapterFailureKind.Unauthenticated),
            ("ExpiredTokenException", AdapterFailureKind.Unauthenticated),
            ("IncompleteSignature", AdapterFailureKind.Unauthenticated),
            ("MissingAuthenticationTokenException", AdapterFailureKind.Unauthenticated),
            ("AccessDeniedException", AdapterFailureKind.Forbidden),
            ("ValidationException", AdapterFailureKind.InvalidRequest))
        .For<ConditionalCheckFailedException>(AdapterFailureKind.Conflict)
        .For<ResourceNotFoundException>(AdapterFailureKind.NotFound)
        .For<ResourceInUseException>(AdapterFailureKind.Conflict)
        .For<ProvisionedThroughputExceededException>(AdapterFailureKind.RateLimited)
        .For<RequestLimitExceededException>(AdapterFailureKind.RateLimited)
        .For<AmazonServiceException>(
            static ex => string.IsNullOrWhiteSpace(ex.ErrorCode) ? [] : [ex.ErrorCode],
            ("ConditionalCheckFailedException", AdapterFailureKind.Conflict),
            ("ResourceNotFoundException", AdapterFailureKind.NotFound),
            ("ResourceInUseException", AdapterFailureKind.Conflict),
            ("ProvisionedThroughputExceededException", AdapterFailureKind.RateLimited),
            ("RequestLimitExceededException", AdapterFailureKind.RateLimited),
            ("ThrottlingException", AdapterFailureKind.RateLimited),
            ("UnrecognizedClientException", AdapterFailureKind.Unauthenticated),
            ("InvalidSignatureException", AdapterFailureKind.Unauthenticated),
            ("ExpiredTokenException", AdapterFailureKind.Unauthenticated),
            ("AccessDeniedException", AdapterFailureKind.Forbidden),
            ("ValidationException", AdapterFailureKind.InvalidRequest))
        .For<AmazonClientException>(AdapterFailureKind.Unreachable)
        .For<HttpRequestException>(AdapterFailureKind.Unreachable)
        .For<SocketException>(AdapterFailureKind.Unreachable)
        .For<TimeoutException>(AdapterFailureKind.Timeout)
        .For<NodeNotReadyException>(
            static ex => ex.Reason is { } reason ? [reason.ToString()] : [],
            (nameof(AdapterReason.Unreachable), AdapterFailureKind.Unreachable),
            (nameof(AdapterReason.Unauthenticated), AdapterFailureKind.Unauthenticated),
            (nameof(AdapterReason.Misconfigured), AdapterFailureKind.InvalidRequest),
            (nameof(AdapterReason.MissingDependency), AdapterFailureKind.Unreachable));

    public string Provider => Constants.Provider;
    public IReadOnlyCollection<string> Aliases => [];
    public IReadOnlyCollection<string> ReferenceIdentities => ["Koan.Data.Connector.DynamoDb"];
    public NameGrammar Names { get; } = new() { MaxBytes = Constants.Storage.MaximumTableName };
    public StoreProfile Profile { get; } = new(singleWriterProcess: false, memoryResident: false, failures: NativeFailures);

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
        new("ConnectionString", "Connection string", DataProviderSetupFieldKind.ConnectionString,
            Placeholder: "Endpoint=https://127.0.0.1:9297;AccessKey=...;SecretKey=...;Region=us-east-1;CaCertificatePath=..."),
        new(nameof(DynamoDbOptions.TablePrefix), "Table prefix", DataProviderSetupFieldKind.Text, Required: false,
            DefaultValue: new DynamoDbOptions().TablePrefix)
    ]);

    /// <summary>Lists one table name to prove endpoint, TLS trust, and SigV4 identity; never creates anything.</summary>
    public async Task<DataProviderProbeResult> Probe(
        IServiceProvider services, DataProviderProbeContext candidate, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var connection = AwsRoute.Parse(candidate.Require("ConnectionString"));
        if (connection.IsAutomatic)
            throw new ArgumentException("DynamoDB candidate setup requires a concrete connection string.");

        var result = await DynamoDbSourceProbe.ProbeConnection(connection, ct).ConfigureAwait(false);
        if (!result.Reachable)
        {
            return new DataProviderProbeResult(
                DataProviderProbeStatus.Unavailable,
                result.Message,
                result.Correction);
        }

        return DataProviderProbeResult.Reachable(
            "The DynamoDB endpoint answered; tables are provisioned during managed activation.");
    }

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        DynamoDbRoute route;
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
                        "Configure valid DynamoDB connection settings.",
                        untilChanged: true,
                        error: () => error)))
            };
        }

        var consent = ParseConsent(plan.Settings, "AllowProductionProvisioning")
            || ParseConsent(plan.Settings, "AllowProductionDdl");

        return new DataSourceNodeDescriptor
        {
            Route = route.Connection.Placement,
            Owner = new DynamoDbSourceProbe(route.Connection),
            Profile = new AdapterProfile
            {
                Names = Names,
                Timeout = TimeSpan.FromSeconds(5),
                Credential = CredentialResolver.Optional.FromOptions(
                    route.Origin == Constants.Origins.AwsEmulator
                        ? "aws-emulator (SecretKey)"
                        : $"{Constants.Configuration.Section}:SecretKey",
                    route.Connection.SecretKey)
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
        if (services.GetRequiredService<IDataMappingPlans>().Find<TEntity>(route.Source) is not null)
        {
            throw new MappingCompilationException(route.Source, typeof(TEntity),
                "This DynamoDB adapter does not honor explicit mapping plans yet: an explicit map would have to keep " +
                "framework-managed row fields isolated inside a mapped item. Use the default entity mapping on this store.");
        }

        return new DynamoDbStore<TEntity, TKey>(
            route,
            services.GetRequiredService<DynamoDbClients>(),
            services.GetRequiredService<DataScopePlan>(),
            services.GetService<TimeProvider>() ?? TimeProvider.System);
    }

    /// <summary>
    /// The placement (endpoint, or region when the regional AWS endpoint is used) and table prefix — the parts
    /// that decide which tables a source opens. Credentials do not. The value is a one-way digest.
    /// </summary>
    public string? ResolveStoreIdentity(IServiceProvider services, string source)
    {
        var route = ResolveRoute(services, source);
        return DataSourceRegistry.IdentityOf($"{Provider}\n{route.Connection.Placement}\n{route.TablePrefix}");
    }

    internal DynamoDbRoute ResolveRoute(IServiceProvider services, string source)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var registry = services.GetRequiredService<DataSourceRegistry>();
        var options = services.GetRequiredService<IOptions<DynamoDbOptions>>().Value;
        var resolvedSource = string.IsNullOrWhiteSpace(source) ? Constants.DefaultSource : source;

        var connectionText = AdapterConnectionResolver.ResolveRoutedConnection(
            configuration, registry, Provider, resolvedSource, options.ConnectionString, this);
        var parsed = AwsRoute.Parse(connectionText);
        var typed = AwsRoute.Create(
            options.Endpoint, options.AccessKey, options.SecretKey, options.Region, options.CaCertificatePath);

        AwsRoute connection;
        string origin;
        if (!parsed.IsAutomatic)
        {
            connection = parsed.Over(typed);
            origin = Constants.Origins.Configured;
        }
        else if (!typed.IsAutomatic)
        {
            connection = typed;
            origin = Constants.Origins.Configured;
        }
        else if (services.GetRequiredService<DynamoDbEmulatorAdoption>().Decision.Endpoint is { } emulator)
        {
            connection = AwsRoute.Create(
                emulator.EndpointUrl.ToString(),
                emulator.AccessKey,
                emulator.SecretKey,
                emulator.Region,
                emulator.CaCertificatePath);
            origin = Constants.Origins.AwsEmulator;
        }
        else
        {
            connection = AwsRoute.Empty;
            origin = Constants.Origins.SdkDefaultChain;
        }

        var prefix = AdapterConnectionResolver.GetSourceSetting(
            configuration, registry, Provider, resolvedSource,
            nameof(DynamoDbOptions.TablePrefix), options.TablePrefix, this);
        if (string.IsNullOrWhiteSpace(prefix)) prefix = Constants.DefaultTablePrefix;

        return new DynamoDbRoute(
            resolvedSource,
            connection,
            origin,
            prefix.Trim(),
            options.MaxScanItems,
            registry.GetPlan(resolvedSource, Provider, connection.Placement));
    }

    public StorageNamingCapability GetNamingCapability(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<DynamoDbOptions>>().Value;
        return new StorageNamingCapability
        {
            Style = options.NamingStyle,
            Separator = options.Separator,
            PartitionSeparator = Constants.Naming.PartitionSeparator,
            Partition = PartitionTokenPolicy.Default,
        };
    }

    private static bool ParseConsent(IReadOnlyDictionary<string, string> settings, string key)
        => settings.TryGetValue(key, out var raw) && bool.TryParse(raw, out var allowed) && allowed;
}
