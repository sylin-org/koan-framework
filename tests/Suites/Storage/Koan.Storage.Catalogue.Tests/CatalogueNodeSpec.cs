using System.Security.Cryptography;
using System.Text;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Core;
using Koan.Storage.Abstractions;
using Koan.Storage.Connector.Local;
using Koan.Storage.Connector.Local.Infrastructure;
using Koan.Storage.Streams;
using Koan.Testing;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Koan.Storage.Catalogue.Tests;

/// <summary>
/// What a store's node shows of the catalogue (ARCH-0151, storage section 13; card ST9): while a container is rebuilt the
/// node stays Ready and says the store answers its listings, and says nothing once it is current; a store that cannot be
/// listed is forward-only, Ready with that message, its rows coming from the writes through the layer.
/// </summary>
public sealed class CatalogueNodeSpec : IAsyncDisposable
{
    private const string Docs = "docs";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "koan-catalogue-node-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly Gated _gated;
    private readonly Unlisted _unlisted;
    private IntegrationHost? _host;

    public CatalogueNodeSpec()
    {
        _gated = new Gated(Local("gated"));
        _unlisted = new Unlisted(Local("unlisted"));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        _gated.Release();
        if (_host is not null) await _host.DisposeAsync();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task A_store_whose_container_is_rebuilt_stays_ready_and_says_the_store_answers_its_listings()
    {
        var host = await Host();
        using var _ = host.Enter();
        await Put(Gated.ProviderName, "a.txt", "alpha");
        var node = Graph(host).Node(_gated.NodeId);

        _gated.Hold();
        (await Keys(Gated.ProviderName)).Should().Equal("a.txt");
        await _time.AdvanceUntil(
            () => node.Status.Message?.Contains("Catalogue rebuilding for", StringComparison.Ordinal) == true,
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromMinutes(1),
            Ct);
        node.Status.State.Should().Be(NodeState.Ready, "the store serves fully while its catalogue is rebuilt");
        node.Status.Reason.Should().BeNull();
        node.Status.Message.Should().Contain("listings come from the store");

        _gated.Release();
        await _time.AdvanceUntil(
            () => node.Status.Message == "Ready.",
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromMinutes(1),
            Ct);
        node.Status.State.Should().Be(NodeState.Ready);
    }

    [Fact]
    public async Task A_store_that_cannot_be_listed_is_forward_only_and_keeps_the_rows_the_layer_writes()
    {
        var host = await Host();
        using var _ = host.Enter();
        await Put(Unlisted.ProviderName, "kept.txt", "kept");
        await Put(Unlisted.ProviderName, "gone.txt", "gone");
        (await Storage().Delete(Unlisted.ProviderName, Docs, "gone.txt", Ct)).Should().BeTrue();

        var node = Graph(host).Node(_unlisted.NodeId);
        await node.Recheck(Ct);
        node.Status.State.Should().Be(NodeState.Ready);
        node.Status.Message.Should().Contain("forward-only");

        var listing = async () => await Storage().ListObjects(Unlisted.ProviderName, Docs, null, StorageListing.Complete, Ct).ToListAsync(Ct);
        await listing.Should().ThrowAsync<NotSupportedException>("the catalogue never fakes a listing the store cannot give");

        var rows = await StoredInstance.Query(row => row.Store == _unlisted.NodeId, Ct);
        rows.Should().ContainSingle().Which.Key.Should().Be("kept.txt");
        rows[0].ContentType.Should().Be("text/plain");
        rows[0].ContentHash.Should().Be(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("kept"))));
    }

    // ---- host ----

    private async Task<IntegrationHost> Host()
    {
        var builder = KoanIntegrationHost.Configure()
            .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .WithSetting("Koan:Storage:DefaultProfile", Gated.ProviderName)
            .WithSetting($"{LocalStorageConstants.Configuration.Section}:{LocalStorageConstants.Configuration.Keys.BasePath}", Path.Combine(_root, "local"));
        foreach (var profile in new[] { Gated.ProviderName, Unlisted.ProviderName })
        {
            builder = builder
                .WithSetting($"Koan:Storage:Profiles:{profile}:Provider", profile)
                .WithSetting($"Koan:Storage:Profiles:{profile}:Container", Docs);
        }

        _host = await builder
            .ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(_time);
                services.AddSingleton<IBlobStore>(_gated);
                services.AddSingleton<IBlobStore>(_unlisted);
                services.AddKoan();
            })
            .Start(Ct);
        await Serving(_host);
        return _host;
    }

    // The catalogue keeps rows only while data's default source serves; a write that arrives before that is missed by
    // design and recovered by a rebuild a forward-only store cannot have. Wait for the source on the wall clock (the
    // fake clock drives the catalogue, not the host's start), so a loaded runner starts the spec at the same point.
    private static async Task Serving(IntegrationHost host)
    {
        var catalogue = host.Services.GetRequiredService<StorageCatalogue>();
        var until = Environment.TickCount64 + 60_000;
        while (!catalogue.Active)
        {
            if (Environment.TickCount64 > until) throw new TimeoutException("Data's default source did not serve within a minute.");
            await Task.Delay(25, Ct);
        }
    }

    private IStorageService Storage() => _host!.Services.GetRequiredService<IStorageService>();

    private static AdapterGraph Graph(IntegrationHost host) => host.Services.GetRequiredService<AdapterGraph>();

    private Task<StorageObject> Put(string profile, string key, string text)
        => Storage().Put(profile, Docs, key, new MemoryStream(Encoding.UTF8.GetBytes(text)), "text/plain", Ct);

    // A fast listing reads no object, so only the rebuild waits at the gate.
    private async Task<List<string>> Keys(string profile)
    {
        var keys = new List<string>();
        await foreach (var item in Storage().ListObjects(profile, Docs, null, StorageListing.Fast, Ct)) keys.Add(item.Key);
        return keys;
    }

    private LocalStorageProvider Local(string name)
        => new(Microsoft.Extensions.Options.Options.Create(new LocalStorageOptions { BasePath = Path.Combine(_root, name) }), _time);

    /// <summary>A listable store whose reads of one object wait while it is held: a rebuild in progress stays so.</summary>
    private sealed class Gated(LocalStorageProvider inner) : IBlobStore, IListOperations
    {
        public const string ProviderName = "gated";

        private TaskCompletionSource _open = Opened();

        public string NodeId => $"storage:{ProviderName}";
        public string Name => ProviderName;
        public StorageProviderPlacement Placement => inner.Placement;
        public StorageNames Names => inner.Names;
        public FailureMap Failures => inner.Failures;
        public NodeDeclaration Node => ((IBlobStore)inner).Node with { Id = NodeId, Owner = this };

        public void Hold() => _open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _open.TrySetResult();

        public Task<WrittenObject> Write(ContainerName container, ObjectKey key, HashedContent content, string? contentType, CancellationToken ct = default)
            => inner.Write(container, key, content, contentType, ct);

        public Task<Stream> OpenRead(ContainerName container, ObjectKey key, CancellationToken ct = default)
            => inner.OpenRead(container, key, ct);

        public async Task<ObjectStat?> Head(ContainerName container, ObjectKey key, CancellationToken ct = default)
        {
            await _open.Task.WaitAsync(ct);
            return await inner.Head(container, key, ct);
        }

        public Task<bool> Delete(ContainerName container, ObjectKey key, CancellationToken ct = default)
            => inner.Delete(container, key, ct);

        public IAsyncEnumerable<ListedBlob> ListObjects(ContainerName container, string? prefix = null, CancellationToken ct = default)
            => inner.ListObjects(container, prefix, ct);

        private static TaskCompletionSource Opened()
        {
            var open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            open.SetResult();
            return open;
        }
    }

    /// <summary>A store with no listing.</summary>
    private sealed class Unlisted(LocalStorageProvider inner) : IBlobStore
    {
        public const string ProviderName = "unlisted";

        public string NodeId => $"storage:{ProviderName}";
        public string Name => ProviderName;
        public StorageProviderPlacement Placement => inner.Placement;
        public StorageNames Names => inner.Names;
        public FailureMap Failures => inner.Failures;
        public NodeDeclaration Node => ((IBlobStore)inner).Node with { Id = NodeId, Owner = this };

        public Task<WrittenObject> Write(ContainerName container, ObjectKey key, HashedContent content, string? contentType, CancellationToken ct = default)
            => inner.Write(container, key, content, contentType, ct);

        public Task<Stream> OpenRead(ContainerName container, ObjectKey key, CancellationToken ct = default)
            => inner.OpenRead(container, key, ct);

        public Task<ObjectStat?> Head(ContainerName container, ObjectKey key, CancellationToken ct = default)
            => inner.Head(container, key, ct);

        public Task<bool> Delete(ContainerName container, ObjectKey key, CancellationToken ct = default)
            => inner.Delete(container, key, ct);
    }
}
