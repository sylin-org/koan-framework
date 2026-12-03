using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Storage.Abstractions;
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
/// Resurrected this suite from a husk (it referenced the phantom <c>Koan.TestPipeline</c> package and was
/// excluded from the sln). <see cref="ReplicatedStorageProvider"/> is composition-based, so a tiny in-memory
/// <see cref="IBlobStore"/> fake suffices — no storage backend. Each test uses a unique container so the
/// provider's on-disk manifest (`.Koan/storage-manifest/{container}.jsonl`) starts empty and never cross-pollutes.
/// </remarks>
public sealed class ReplicatedStorageProviderFailurePathSpec
{
    private static string FreshContainer() => "f2probe-" + Guid.NewGuid().ToString("N");

    private static readonly StorageNames Names = StorageNames.Default;

    [Fact]
    public async Task Head_degrades_to_durable_when_cache_throws()
    {
        // A NON-IOException on purpose: the catch must be broad, so ANY cache fault degrades to durable.
        var cache = new FakeProvider("cache") { HeadThrow = () => new InvalidOperationException("flaky cache") };
        var durable = new FakeProvider("durable") { HeadResult = Stat };
        using var sut = new ReplicatedStorageProvider(cache, durable, FreshContainer());

        var stat = await sut.Head(Names.Container("c"), Names.Key("missing-in-cache"));

        stat.Should().NotBeNull();                    // degraded to durable's answer, not thrown
        durable.HeadCalls.Should().BeGreaterThan(0);  // durable was actually consulted
    }

    [Fact]
    public async Task Head_is_absent_when_neither_cache_nor_durable_has_it()
    {
        var cache = new FakeProvider("cache");
        var durable = new FakeProvider("durable");
        using var sut = new ReplicatedStorageProvider(cache, durable, FreshContainer());

        (await sut.Head(Names.Container("c"), Names.Key("nope"))).Should().BeNull();
    }

    [Fact]
    public async Task Head_short_circuits_on_cache_hit_without_consulting_durable()
    {
        // Positive control: a healthy cache hit must NOT fall through to durable.
        var cache = new FakeProvider("cache") { HeadResult = Stat };
        var durable = new FakeProvider("durable");
        using var sut = new ReplicatedStorageProvider(cache, durable, FreshContainer());

        var stat = await sut.Head(Names.Container("c"), Names.Key("in-cache"));

        stat.Should().NotBeNull();
        durable.HeadCalls.Should().Be(0);
    }

    private static readonly ObjectStat Stat = new(1, "text/plain", DateTimeOffset.UnixEpoch, "\"e\"");

    /// <summary>Minimal in-memory <see cref="IBlobStore"/>: configurable Head (throw or result),
    /// benign defaults for everything else so the background sync loop never faults on a real call.</summary>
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

        public Task Write(ContainerName container, ObjectKey key, Stream content, string? contentType, CancellationToken ct = default) => Task.CompletedTask;
        public Task<Stream> OpenRead(ContainerName container, ObjectKey key, CancellationToken ct = default) => Task.FromResult<Stream>(new MemoryStream());
        public Task<(Stream Stream, long? Length)> OpenReadRange(ContainerName container, ObjectKey key, long from, long? to, CancellationToken ct = default) => Task.FromResult<(Stream, long?)>((new MemoryStream(), (long?)null));
        public Task<bool> Delete(ContainerName container, ObjectKey key, CancellationToken ct = default) => Task.FromResult(true);
    }
}
