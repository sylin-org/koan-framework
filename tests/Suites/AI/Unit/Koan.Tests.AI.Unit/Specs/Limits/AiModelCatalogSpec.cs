using Koan.Core.Nodes;
using Koan.AI.Catalog;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Limits;

namespace Koan.Tests.AI.Unit.Specs.Limits;

/// <summary>
/// Ai§4 and T3: a source's catalog lists once and serves a snapshot until it expires; concurrent readers share one
/// list call, and so do refreshes asked about the same snapshot. A provider without a model route is catalogued from
/// its default models, not authoritatively. Limits answer from the snapshot's entry, else from the profile.
/// </summary>
public sealed class AiModelCatalogSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Concurrent_reads_share_one_list_call_and_the_snapshot_is_authoritative()
    {
        var provider = new Listing();
        var catalog = new AiModelCatalog(provider);

        var reads = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => catalog.Read(Ct).AsTask()));

        provider.Calls.Should().Be(1);
        reads.Should().OnlyContain(read => ReferenceEquals(read, reads[0]));
        reads[0].Authoritative.Should().BeTrue();
        catalog.Last.Should().BeSameAs(reads[0]);
    }

    [Fact]
    public async Task A_snapshot_is_served_until_it_expires_then_listed_again()
    {
        var provider = new Listing();
        var clock = new ManualClock();
        var catalog = new AiModelCatalog(provider, clock);

        await catalog.Read(Ct);
        clock.Advance(AiModelCatalog.Expiry - TimeSpan.FromSeconds(1));
        await catalog.Read(Ct);
        provider.Calls.Should().Be(1);

        clock.Advance(TimeSpan.FromSeconds(2));
        await catalog.Read(Ct);
        provider.Calls.Should().Be(2);
    }

    [Fact]
    public async Task Refreshes_asked_about_the_same_snapshot_list_once_and_an_older_one_lists_none()
    {
        var provider = new Listing();
        var catalog = new AiModelCatalog(provider);
        var first = await catalog.Read(Ct);

        var refreshed = await Task.WhenAll(catalog.Refresh(first, Ct).AsTask(), catalog.Refresh(first, Ct).AsTask());
        provider.Calls.Should().Be(2);
        refreshed[1].Should().BeSameAs(refreshed[0]);

        (await catalog.Refresh(first, Ct)).Should().BeSameAs(refreshed[0], "a caller that saw an older snapshot reads the newer one");
        provider.Calls.Should().Be(2);
    }

    [Fact]
    public async Task A_provider_without_a_model_route_is_catalogued_from_its_default_models()
    {
        var snapshot = await new AiModelCatalog(new Unlisted()).Read(Ct);

        snapshot.Authoritative.Should().BeFalse();
        snapshot.Models.Select(static model => model.Name).Should().Equal("chat-1");
        snapshot.Models.Should().OnlyContain(static model => model.AdapterId == "unlisted");
    }

    [Fact]
    public async Task Limits_answer_from_the_last_snapshot_entry_else_from_the_profile()
    {
        var provider = new Listing();
        using var graph = new AdapterGraph(TimeProvider.System);
        var node = graph.Declare(new NodeDeclaration(AiSourceSlot.NodeId(provider.Id), "ai"));
        var source = AiSourceSlot.Attach(node, provider, new AiModelCatalog(provider), allowed: true, elected: new HashSet<AiVerb>());
        AiSourceSlot.Of(graph, provider.Id).Should().BeSameAs(source);
        AiLimits.Of(source, "vision-1").Sees.Should().BeFalse("nothing has been read yet");

        await source.Catalog.Read(Ct);

        AiLimits.Of(source, "vision-1").Sees.Should().BeTrue();
        AiLimits.Of(source, "VISION-1").Sees.Should().BeTrue("model names match without case");
        AiLimits.Of(source, "text-1").Should().BeSameAs(provider.Ai.DefaultLimits, "an entry without limits takes the profile's");
        AiLimits.Of(source, "unknown").Should().BeSameAs(provider.Ai.DefaultLimits);
        AiCapabilities.Of(source, "vision-1").Should().Contain(AiCapability.Vision);
        AiCapabilities.Of(provider).Should().NotContain(AiCapability.Vision);
    }

    private sealed class Listing : IAiModelCatalog, IChat
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public string Id => "listing";
        public string Name => "listing";
        public string Type => "listing";
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Local };

        public async Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
        {
            Interlocked.Increment(ref _calls);
            await Task.Delay(20, ct);
            return
            [
                new AiModelDescriptor { Name = "text-1", AdapterId = Id },
                new AiModelDescriptor { Name = "vision-1", AdapterId = Id, Limits = new AiModelLimits { Sees = true } }
            ];
        }

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class Unlisted : IChat
    {
        public string Id => "unlisted";
        public string Name => "unlisted";
        public string Type => "unlisted";
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Local, DefaultModels = new Dictionary<AiVerb, string> { [AiVerb.Chat] = " chat-1 " } };

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
    }
}
