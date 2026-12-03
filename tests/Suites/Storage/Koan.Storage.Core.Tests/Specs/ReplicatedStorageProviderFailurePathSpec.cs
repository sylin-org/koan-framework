using Koan.Storage.Streams;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Storage.Abstractions;
using Koan.Core.Nodes;
using Koan.Storage.Replication;
using Xunit;

namespace Koan.Storage.Core.Tests.Specs;

/// <summary>
/// (X-f2-failure-coverage) Failure-path coverage for the F2-storage burn-down (44eea2b6) in
/// <see cref="ReplicatedStorageProvider"/>: a cache fault must DEGRADE to the durable store (the
/// authoritative source) and never surface to the caller. The F2 change narrowed the silent swallow to a
/// LOGGED catch but deliberately kept it BROAD ("any cache fault must fall through to durable"), so these
/// pin that a NON-IOException cache fault still degrades — guarding against a later over-narrowing of the
/// catch that would let a flaky cache crash reads.
/// </summary>
/// <remarks>
/// <see cref="ReplicatedStorageProvider"/> is composition-based, so a tiny in-memory <see cref="IBlobStore"/> fake
/// suffices: no storage backend. Each spec composes its own graph and keeps the replica's state under its own
/// temporary route, removed after.
/// </remarks>
public sealed class ReplicatedStorageProviderFailurePathSpec : IDisposable
{
    private readonly string _state = Path.Combine(Path.GetTempPath(), "koan-replica-" + Guid.NewGuid().ToString("N"));
    private readonly AdapterGraph _graph = new(TimeProvider.System);

    private static readonly StorageNames Names = StorageNames.Default;

    public void Dispose()
    {
        _graph.Dispose();
        if (Directory.Exists(_state)) Directory.Delete(_state, recursive: true);
    }

    private ReplicatedStorageProvider Replica(FakeProvider cache, FakeProvider durable)
    {
        _graph.Declare(((IBlobStore)cache).Node);
        _graph.Declare(((IBlobStore)durable).Node);
        var replica = new ReplicatedStorageProvider(
            cache, durable, "p", new LocalCacheOptions { StatePath = _state }, _graph);
        _graph.Declare(replica.Node);
        return replica;
    }

    [Fact]
    public async Task Head_degrades_to_durable_when_cache_throws()
    {
        // A NON-IOException on purpose: the catch must be broad, so ANY cache fault degrades to durable.
        var cache = new FakeProvider("cache") { HeadThrow = () => new InvalidOperationException("flaky cache") };
        var durable = new FakeProvider("durable") { HeadResult = Stat };
        var sut = Replica(cache, durable);

        var stat = await sut.Head(Names.Container("c"), Names.Key("missing-in-cache"));

        stat.Should().NotBeNull();                    // degraded to durable's answer, not thrown
        durable.HeadCalls.Should().BeGreaterThan(0);  // durable was actually consulted
    }

    [Fact]
    public async Task Head_is_absent_when_neither_cache_nor_durable_has_it()
    {
        var sut = Replica(new FakeProvider("cache"), new FakeProvider("durable"));

        (await sut.Head(Names.Container("c"), Names.Key("nope"))).Should().BeNull();
    }

    [Fact]
    public async Task Head_short_circuits_on_cache_hit_without_consulting_durable()
    {
        // Positive control: a healthy cache hit must NOT fall through to durable.
        var cache = new FakeProvider("cache") { HeadResult = Stat };
        var durable = new FakeProvider("durable");
        var sut = Replica(cache, durable);

        var stat = await sut.Head(Names.Container("c"), Names.Key("in-cache"));

        stat.Should().NotBeNull();
        durable.HeadCalls.Should().Be(0);
    }

    [Fact]
    public async Task A_replicated_store_outside_a_graph_refuses_every_call()
    {
        var sut = new ReplicatedStorageProvider(new FakeProvider("cache"), new FakeProvider("durable"), "p", null, graph: null);

        var head = () => sut.Head(Names.Container("c"), Names.Key("k"));

        (await head.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*AddKoan()*");
    }

    private static readonly ObjectStat Stat = new(1, "text/plain", DateTimeOffset.UnixEpoch, "\"e\"");

    /// <summary>Minimal in-memory <see cref="IBlobStore"/>: configurable Head (throw or result),
    /// benign defaults for everything else.</summary>
    private sealed class FakeProvider : IBlobStore, IRangedRead
    {
        public FakeProvider(string name) => Name = name;

        public string Name { get; }
        public StorageProviderPlacement Placement => Name == "cache"
            ? StorageProviderPlacement.Local
            : StorageProviderPlacement.Remote;

        public Func<Exception>? HeadThrow { get; set; }
        public ObjectStat? HeadResult { get; set; }
        public int HeadCalls;

        public Task<ObjectStat?> Head(ContainerName container, ObjectKey key, CancellationToken ct = default)
        {
            Interlocked.Increment(ref HeadCalls);
            if (HeadThrow is not null) throw HeadThrow();
            return Task.FromResult(HeadResult);
        }

        public async Task<WrittenObject> Write(ContainerName container, ObjectKey key, HashedContent content, string? contentType, CancellationToken ct = default)
        {
            await content.CopyToAsync(Stream.Null, ct);
            return WrittenObject.Unstated;
        }
        public Task<Stream> OpenRead(ContainerName container, ObjectKey key, CancellationToken ct = default) => Task.FromResult<Stream>(new MemoryStream());
        public Task<(Stream Stream, long? Length)> OpenReadRange(ContainerName container, ObjectKey key, long from, long? to, CancellationToken ct = default) => Task.FromResult<(Stream, long?)>((new MemoryStream(), (long?)null));
        public Task<bool> Delete(ContainerName container, ObjectKey key, CancellationToken ct = default) => Task.FromResult(true);
    }
}
