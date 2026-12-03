using System.Text;
using AwesomeAssertions;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Storage.Abstractions;
using Koan.Storage.Connector.Local.Infrastructure;
using Koan.Storage.Replication;
using Koan.Storage.Streams;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Koan.Storage.Connector.Local.Tests;

/// <summary>
/// ReplicaConvergence (ARCH-0151, storage layer 7): a replicated store over Local and Local, on the host's clock. Once
/// its worker has drained the journal, the durable tier holds every write, with its content type, and nothing deleted;
/// a durable tier that refuses changes degrades the node by how many until it takes them; and the journal outlives the
/// process, so a change the durable tier never saw is pushed after a restart.
/// </summary>
public sealed class ReplicaConvergenceSpec : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "koan-replica-converge", Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly List<AdapterGraph> _graphs = [];
    private readonly LocalStorageProvider _durableStore;
    private readonly Refusing _durable;

    public ReplicaConvergenceSpec()
    {
        _durableStore = Local("durable");
        _durable = new Refusing(new LocalDurable(_durableStore));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var graph in _graphs) graph.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task After_the_worker_drains_the_durable_tier_holds_every_write_and_no_delete()
    {
        var (replica, graph) = Replica();
        for (var i = 0; i < 12; i++) await Put(replica, $"set/item-{i:D2}.txt", $"payload {i}", i % 2 == 0 ? "text/plain" : "application/json");
        await Put(replica, "set/item-03.txt", "rewritten", "text/markdown");
        await replica.Delete(Docs(replica), replica.Names.Key("set/item-05.txt"), Ct);
        await replica.Delete(Docs(replica), replica.Names.Key("set/item-07.txt"), Ct);

        using var worker = new ReplicaSync(graph, _time, NullLogger<ReplicaSync>.Instance);
        await worker.StartAsync(Ct);
        try
        {
            // Whenever the worker reaches its wait, the clock moves on until the durable tier has converged; nothing here
            // depends on when the worker's loop starts.
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            bound.CancelAfter(TimeSpan.FromSeconds(10));
            while (DurableKeys().Count != 10 || File.Exists(Journal()) && new FileInfo(Journal()).Length > 0)
            {
                _time.Advance(ReplicatedStorageProvider.Interval);
                await Task.Yield();
                bound.Token.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            await worker.StopAsync(Ct);
        }

        DurableKeys().Should().BeEquivalentTo(
            Enumerable.Range(0, 12).Where(static i => i is not (5 or 7)).Select(static i => $"set/item-{i:D2}.txt"));
        (await DurableText("set/item-03.txt")).Should().Be("rewritten");
        (await _durableStore.Head(DurableDocs, _durableStore.Names.Key("set/item-03.txt"), Ct))!.ContentType.Should().Be("text/markdown");
        (await _durableStore.Head(DurableDocs, _durableStore.Names.Key("set/item-01.txt"), Ct))!.ContentType.Should().Be("application/json");
    }

    [Fact]
    public async Task A_durable_tier_that_refuses_changes_degrades_the_node_by_how_many_until_it_takes_them()
    {
        var (replica, graph) = Replica();
        var node = graph.Node(replica.NodeId);
        _durable.Refuse = true;
        await Put(replica, "a.txt", "a", "text/plain");
        await Put(replica, "b.txt", "b", "text/plain");

        (await replica.Sync(Ct)).Should().BeTrue("the store fell behind");
        await node.Recheck(Ct);
        node.Status.State.Should().Be(NodeState.Degraded);
        node.Status.Reason.Should().Be(AdapterReason.MissingDependency);
        node.Status.Message.Should().Contain("Behind by 2");
        (await replica.Head(Docs(replica), replica.Names.Key("a.txt"), Ct)).Should().NotBeNull("a degraded node still serves");

        // Nothing is retried before the schedule's first delay on the host's clock.
        _durable.Refuse = false;
        (await replica.Sync(Ct)).Should().BeFalse();
        DurableKeys().Should().BeEmpty();

        _time.Advance(ReplicatedStorageProvider.Retry.FirstDelay);
        (await replica.Sync(Ct)).Should().BeTrue("the store caught up");
        await node.Recheck(Ct);
        node.Status.State.Should().Be(NodeState.Ready);
        DurableKeys().Should().BeEquivalentTo(["a.txt", "b.txt"]);
    }

    [Fact]
    public async Task A_change_the_durable_tier_never_saw_is_pushed_after_a_restart()
    {
        var (before, _) = Replica();
        await Put(before, "kept.txt", "written before the restart", "text/plain");
        await before.Save(Ct);

        var (after, _) = Replica();
        (await after.Head(Docs(after), after.Names.Key("kept.txt"), Ct)).Should().NotBeNull();
        await after.Sync(Ct);

        (await DurableText("kept.txt")).Should().Be("written before the restart");
    }

    // ---- composition ----

    private (ReplicatedStorageProvider Replica, AdapterGraph Graph) Replica()
    {
        var cache = Local("cache");
        var graph = new AdapterGraph(_time);
        _graphs.Add(graph);
        graph.Declare(((IBlobStore)cache).Node);
        graph.Declare(((IBlobStore)_durable).Node);
        var replica = new ReplicatedStorageProvider(
            cache, _durable, "converge", new LocalCacheOptions { StatePath = Path.Combine(_root, "state") }, graph);
        graph.Declare(replica.Node with { Required = true });
        return (replica, graph);
    }

    private LocalStorageProvider Local(string name)
        => new(Microsoft.Extensions.Options.Options.Create(new LocalStorageOptions { BasePath = Path.Combine(_root, name) }), _time);

    private static ContainerName Docs(IBlobStore store) => store.Names.Container("docs");

    private ContainerName DurableDocs => Docs(_durableStore);

    private string Journal() => Path.Combine(_root, "state", "journal.jsonl");

    private static async Task Put(IBlobStore store, string key, string text, string contentType)
    {
        await using var content = new HashedContent(new MemoryStream(Encoding.UTF8.GetBytes(text)));
        await store.Write(Docs(store), store.Names.Key(key), content, contentType, Ct);
    }

    private List<string> DurableKeys()
    {
        if (!Directory.Exists(Path.Combine(_root, "durable"))) return [];
        return _durableStore.ListObjects(DurableDocs, null, Ct).ToBlockingEnumerable(Ct).Select(static blob => blob.Key).ToList();
    }

    private async Task<string> DurableText(string key)
    {
        await using var stream = await _durableStore.OpenRead(DurableDocs, _durableStore.Names.Key(key), Ct);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(Ct);
    }

    /// <summary>The durable tier, refusing every change while <see cref="Refuse"/> is set.</summary>
    private sealed class Refusing(LocalDurable inner) : IBlobStore, IListOperations
    {
        public bool Refuse { get; set; }

        public string Name => inner.Name;
        public StorageProviderPlacement Placement => inner.Placement;
        public StorageNames Names => inner.Names;
        public FailureMap Failures => inner.Failures;
        public NodeDeclaration Node => inner.Node with { Owner = this };

        public Task Write(ContainerName container, ObjectKey key, HashedContent content, string? contentType, CancellationToken ct = default)
            => Refuse ? throw new IOException("The durable tier refuses changes.") : inner.Write(container, key, content, contentType, ct);

        public Task<Stream> OpenRead(ContainerName container, ObjectKey key, CancellationToken ct = default)
            => inner.OpenRead(container, key, ct);

        public Task<ObjectStat?> Head(ContainerName container, ObjectKey key, CancellationToken ct = default)
            => inner.Head(container, key, ct);

        public Task<bool> Delete(ContainerName container, ObjectKey key, CancellationToken ct = default)
            => Refuse ? throw new IOException("The durable tier refuses changes.") : inner.Delete(container, key, ct);

        public IAsyncEnumerable<ListedBlob> ListObjects(ContainerName container, string? prefix = null, CancellationToken ct = default)
            => inner.ListObjects(container, prefix, ct);
    }
}
