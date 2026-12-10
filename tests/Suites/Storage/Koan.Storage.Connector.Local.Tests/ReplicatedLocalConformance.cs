using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Storage.Abstractions;
using Koan.Storage.Connector.Local.Infrastructure;
using Koan.Storage.Routing;
using Koan.Storage.Streams;
using Koan.Storage.TestKit;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Storage.Connector.Local.Tests;

/// <summary>
/// The storage kit on a replicated profile over Local and Local (ARCH-0151, storage layer 7): the profile elects
/// <see cref="LocalDurable"/>, a second Local store in a directory of its own standing as the durable tier, and the
/// referenced Local store is the cache. Every spec drives the replicated store (the wrapper profiles wrap it too), and core's specs answer for its node,
/// <c>storage:replicated:kit</c>.
/// </summary>
public sealed class ReplicatedLocalConformance : StorageProviderConformance
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "koan-replica-kit-" + Guid.NewGuid().ToString("N"));

    protected override string Store => LocalDurable.StoreName;

    protected override string Node => $"storage:replicated:{Profile}";

    protected override IBlobStore Elected(IServiceProvider services)
        => services.GetRequiredService<StorageRoutingPlan>().Resolve(Profile, null).Route.Provider;

    protected override void Configure(KoanIntegrationHost.Builder host) => Point(host, 0, "");

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
    {
        var profile = $"Koan:Storage:Profiles:{Profile}";
        var durable = Path.Combine(_root, "durable");
        host.WithSetting($"{LocalStorageConstants.Configuration.Section}:{LocalStorageConstants.Configuration.Keys.BasePath}", Path.Combine(_root, "cache"))
            .WithSetting($"{profile}:Mode", "Replicated")
            .WithSetting($"{profile}:LocalCache:StatePath", Path.Combine(_root, "state"))
            .ConfigureServices(services => services.AddSingleton<IBlobStore>(provider => new LocalDurable(
                new LocalStorageProvider(
                    Microsoft.Extensions.Options.Options.Create(new LocalStorageOptions { BasePath = durable }),
                    provider.GetService<TimeProvider>()))));
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}

/// <summary>A Local store standing as a remote one: the durable tier of a replicated profile over Local and Local.</summary>
internal sealed class LocalDurable(LocalStorageProvider inner) : IBlobStore, IRangedRead, IListOperations
{
    public const string StoreName = "local-durable";

    public LocalStorageProvider Inner => inner;

    public string Name => StoreName;
    public StorageProviderPlacement Placement => StorageProviderPlacement.Remote;
    public StorageNames Names => inner.Names;
    public FailureMap Failures => inner.Failures;

    public NodeDeclaration Node => ((IBlobStore)inner).Node with { Id = $"storage:{StoreName}", Owner = this };

    public Task<WrittenObject> Write(ContainerName container, ObjectKey key, HashedContent content, string? contentType, CancellationToken ct = default)
        => inner.Write(container, key, content, contentType, ct);

    public Task<Stream> OpenRead(ContainerName container, ObjectKey key, CancellationToken ct = default)
        => inner.OpenRead(container, key, ct);

    public Task<(Stream Stream, long? Length)> OpenReadRange(ContainerName container, ObjectKey key, long from, long? to, CancellationToken ct = default)
        => inner.OpenReadRange(container, key, from, to, ct);

    public Task<ObjectStat?> Head(ContainerName container, ObjectKey key, CancellationToken ct = default)
        => inner.Head(container, key, ct);

    public Task<bool> Delete(ContainerName container, ObjectKey key, CancellationToken ct = default)
        => inner.Delete(container, key, ct);

    public IAsyncEnumerable<ListedBlob> ListObjects(ContainerName container, string? prefix = null, CancellationToken ct = default)
        => inner.ListObjects(container, prefix, ct);
}
