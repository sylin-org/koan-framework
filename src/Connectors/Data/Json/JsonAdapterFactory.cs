using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.Json.Runtime;
using Koan.Data.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.Json;

[ProviderPriority(Infrastructure.Constants.Provider.Priority)]
public sealed class JsonAdapterFactory : IDataStoreFactory, IDataAdapterSetup, IDataSourceNodeFactory
{
    // A container name becomes a file name, and every file Koan emits is lower case (LocalRoute.Spell): the name is
    // issued lower case here so that what the framework calls the container is what is on disk.
    private static readonly NameGrammar Grammar = new() { MaxBytes = 100, Casing = NameCasing.Lower };
    private static readonly FailureMap NativeFailures = new FailureMap()
        .For<NodeNotReadyException>(
            static ex => ex.Reason is { } reason ? [reason.ToString()] : [],
            (nameof(AdapterReason.Unreachable), AdapterFailureKind.Unreachable));

    public string Provider => Infrastructure.Constants.Provider.Name;
    public bool IsAutomaticFloor => true;
    public IReadOnlyCollection<string> ReferenceIdentities =>
        [Infrastructure.Constants.Provider.ReferenceIdentity];
    NameGrammar INamingProvider.Names => Grammar;
    public StoreProfile Profile { get; } = new(singleWriterProcess: true, failures: NativeFailures);

    public void DescribeClaims(IDataClaims claims)
    {
        claims.Capability(DataCapabilityIds.QueryLinq);
        claims.Capability(DataCapabilityIds.QueryFilter);
        claims.Capability(DataCapabilityIds.QueryFilterExecution);
        claims.Capability(DataCapabilityIds.Persistency);
        claims.Capability(DataCapabilityIds.WriteConditionalReplace);
        claims.Capability(DataCapabilityIds.WriteConditionalDelete);
        claims.Capability(DataCapabilityIds.WriteInsertOnly);
        claims.Capability(DataCapabilityIds.WriteBulkRead);
        claims.Capability(DataCapabilityIds.WriteBulkUpsert);
        claims.Capability(DataCapabilityIds.WriteBulkDelete);
        claims.Capability(DataCapabilityIds.IsolationRowScoped);
        claims.Capability(DataCapabilityIds.IsolationContainerScoped);
        claims.Capability(DataCapabilityIds.IsolationDatabaseScoped);
    }

    public DataAdapterSetupDescriptor DescribeSetup() => new("JSON files",
    [
        new(nameof(JsonDataOptions.DirectoryPath), "Directory", DataProviderSetupFieldKind.Directory,
            DefaultValue: new JsonDataOptions().DirectoryPath, Placeholder: Infrastructure.Constants.Storage.DefaultDirectorySetting)
    ]);

    public async Task<DataProviderProbeResult> Probe(
        IServiceProvider services,
        DataProviderProbeContext candidate,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var directory = Path.GetFullPath(candidate.Require(nameof(JsonDataOptions.DirectoryPath)));
        if (!Directory.Exists(directory))
        {
            var parent = Path.GetDirectoryName(directory);
            if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
                throw new DirectoryNotFoundException();
            _ = Directory.EnumerateFileSystemEntries(parent).Take(1).ToArray();
            return DataProviderProbeResult.Reachable(
                "The JSON directory can be provisioned beneath an existing parent directory.");
        }

        _ = Directory.EnumerateFileSystemEntries(directory).Take(1).ToArray();
        var probe = Path.Combine(directory, $".__koan-setup-{Guid.CreateVersion7():N}.tmp");
        await using (var stream = new FileStream(
                         probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1,
                         FileOptions.Asynchronous | FileOptions.DeleteOnClose))
            await stream.FlushAsync(ct).ConfigureAwait(false);
        if (File.Exists(probe)) File.Delete(probe);
        return DataProviderProbeResult.Ready("The JSON directory is readable and writable.");
    }

    public IDataStore<TEntity, TKey> Create<TEntity, TKey>(
        IServiceProvider services,
        IDataStoreBinding binding)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(binding);
        var resolvedSource = ResolveSource(binding.Source);
        if (services.GetRequiredService<IDataMappingPlans>().Find<TEntity>(resolvedSource) is not null)
        {
            throw new NotSupportedException(
                $"JSON does not expose a physical compatibility-mapping surface for '{typeof(TEntity).Name}'. " +
                "Remove Map<T>(...) or route the source to an adapter that supports physical mappings.");
        }

        var route = ResolveRoute(services, resolvedSource);

        return route.Layout switch
        {
            JsonStorageLayout.Aggregate => new JsonStore<TEntity, TKey>(
                route,
                services.GetRequiredService<JsonFileRegistry>(),
                services.GetRequiredService<Koan.Data.Core.Scope.DataScopePlan>()),
            JsonStorageLayout.IndividualFiles => new JsonIndividualFilesStore<TEntity, TKey>(
                route,
                services.GetRequiredService<JsonIndividualFileRegistry>(),
                services.GetRequiredService<Koan.Data.Core.Scope.DataScopePlan>(),
                binding.BaseContainer),
            _ => throw new InvalidOperationException(
                $"JSON layout '{route.Layout}' is not supported for source '{resolvedSource}'.")
        };
    }

    /// <summary>
    /// The source's resolved directory, by the route's own identity: spellings the platform treats as one directory
    /// are one store. Both layouts write beneath it, so the directory is the store.
    /// </summary>
    public string? ResolveStoreIdentity(IServiceProvider services, string source)
    {
        var route = ResolveRoute(services, source);
        return DataSourceRegistry.IdentityOf("json\n" + route.Local.Identity);
    }

    /// <summary>
    /// A directory that does not exist yet cannot be one that does. Two existing directories are not proven apart: a
    /// link, a junction or a path prefix can name one directory two ways, and telling them apart would mean writing a
    /// marker into the store (NK-305, DATA-0143).
    /// </summary>
    public ValueTask<bool> ProveDistinctStores(
        IServiceProvider services,
        string source,
        string other,
        CancellationToken ct = default)
    {
        return ValueTask.FromResult(
            !Directory.Exists(ResolveRoute(services, source).DirectoryPath) ||
            !Directory.Exists(ResolveRoute(services, other).DirectoryPath));
    }

    /// <summary>
    /// The id in the reserved <c>__koan_store</c> file of the source's directory (DATA-0148). The file has no
    /// <c>.json</c> extension, so no layout reads it as an entity set. It is created only for a Managed + ReadWrite
    /// source; any other source reads it and never creates it or the directory.
    /// </summary>
    public async ValueTask<string?> ReadStoreMarker(
        IServiceProvider services,
        string source,
        bool create,
        CancellationToken ct = default)
    {
        var route = ResolveRoute(services, source);
        var path = Path.Combine(route.DirectoryPath, StoreMarker.Name);
        if (!File.Exists(path))
        {
            if (!create || route.Policy.StorageLifecycle != StorageLifecycle.Managed ||
                route.Policy.Access != DataSourceAccess.ReadWrite)
                return null;
            route.Local.EnsureDirectory();
            try
            {
                await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await using var writer = new StreamWriter(stream);
                await writer.WriteAsync(StoreMarker.NewId().AsMemory(), ct).ConfigureAwait(false);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Another writer created it first; its id is the marker.
            }
        }

        var marker = (await File.ReadAllTextAsync(path, ct).ConfigureAwait(false)).Trim();
        return marker.Length == 0 ? null : marker;
    }

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        JsonRoute route;
        try
        {
            route = ResolveRoute(services, ResolveSource(plan.Source));
        }
        catch (InvalidOperationException error)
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
                        error.Message,
                        "Configure valid Koan:Data:Json source settings.",
                        untilChanged: true,
                        error: () => error)))
            };
        }

        var consent = ParseConsent(plan.Settings, "AllowProductionProvisioning")
            || ParseConsent(plan.Settings, "AllowProductionDdl");

        return new DataSourceNodeDescriptor
        {
            Route = route.DirectoryPath,
            Owner = JsonSourceProbe.Instance,
            Profile = new AdapterProfile
            {
                Names = ((INamingProvider)this).Names,
                Timeout = TimeSpan.FromSeconds(5)
            },
            ProvisionConsent = consent,
            Lifecycle = new DataLifecycleSteps(
                Validate: (_, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    if (File.Exists(route.DirectoryPath))
                    {
                        return ValueTask.FromResult(DataTargetValidation.Invalid(
                            AdapterReason.Misconfigured,
                            $"JSON directory path '{route.DirectoryPath}' is occupied by a file.",
                            "Configure DirectoryPath to a directory path.",
                            untilChanged: true,
                            error: () => new IOException(
                                $"JSON directory path '{route.DirectoryPath}' is occupied by a file.")));
                    }

                    if (Directory.Exists(route.DirectoryPath))
                        return ValueTask.FromResult(DataTargetValidation.Present);

                    return ValueTask.FromResult(DataTargetValidation.Missing(
                        $"JSON directory '{route.DirectoryPath}' does not exist.",
                        $"Create '{route.DirectoryPath}' or allow automatic provisioning for source '{route.Source}'.",
                        whenUncreatable: () => new DirectoryNotFoundException(
                            $"{route.Policy.StorageLifecycle}/{route.Policy.Access} JSON source '{route.Source}' requires existing directory '{route.DirectoryPath}'; Koan will not create it.")));
                },
                Provision: (_, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    route.Local.EnsureDirectory();
                    return ValueTask.FromResult(StepVerdict.Fine);
                },
                Verify: (_, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    return ValueTask.FromResult(Directory.Exists(route.DirectoryPath)
                        ? StepVerdict.Fine
                        : StepVerdict.CouldNot(
                            AdapterReason.Unreachable,
                            $"JSON directory '{route.DirectoryPath}' could not be verified after provisioning.",
                            $"Ensure directory '{route.DirectoryPath}' exists and is accessible."));
                })
        };
    }

    private static bool ParseConsent(IReadOnlyDictionary<string, string> settings, string key)
        => settings.TryGetValue(key, out var raw) && bool.TryParse(raw, out var allowed) && allowed;

    public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new()
    {
        Style = StorageNamingStyle.EntityType,
        PartitionSeparator = Infrastructure.Constants.Storage.PartitionSeparator,
        // A case-folding store, like the relational adapters that lower-case identifiers: a partition token is lower
        // case, and a scope-axis value or routed source with an upper-case letter is refused by the name issuer.
        Partition = PartitionTokenPolicy.Default with { Lowercase = true }
    };

    private JsonRoute ResolveRoute(IServiceProvider services, string source)
        => JsonRoute.Resolve(
            services.GetRequiredService<IConfiguration>(),
            services.GetRequiredService<DataSourceRegistry>(),
            services.GetRequiredService<IOptions<JsonDataOptions>>().Value,
            this,
            ResolveSource(source));

    private static string ResolveSource(string? source)
        => string.IsNullOrWhiteSpace(source) ? Infrastructure.Constants.Provider.DefaultSource : source;
}
