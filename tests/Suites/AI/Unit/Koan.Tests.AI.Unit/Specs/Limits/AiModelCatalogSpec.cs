using Koan.AI;
using Koan.Core.Failures;
using Koan.Core.Hosting.App;
using Koan.Core.Nodes;
using Koan.AI.Catalog;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Limits;
using Koan.Tests.AI.Unit.Support;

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
    public async Task Calls_accept_the_implicit_source_alias_and_refresh_once_for_explicit_models()
    {
        var provider = new Listing(secondModel: "new-model");
        await using var host = await AiTestSources.Compose([provider], ct: Ct);
        using var scope = AppHost.PushScope(host);

        (await Ai.Chat("hello", Ct)).Should().Be("configured-alias");
        provider.Calls.Should().Be(1);
        (await Ai.Chat("hello", new ChatOptions { Model = " new-model " }, Ct)).Should().Be("new-model");
        provider.Calls.Should().Be(2);

        var refused = () => Ai.Chat("hello", new ChatOptions { Model = "missing" }, Ct);
        var failure = (await refused.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        failure.NodeId.Should().Be("ai:listing");
        provider.Calls.Should().Be(3);
        provider.Inferences.Should().Be(2);
    }

    [Fact]
    public async Task A_refresh_failure_and_cancellation_do_not_turn_into_a_model_refusal()
    {
        var provider = new Listing(refreshFails: true);
        var catalog = new AiModelCatalog(provider);
        var snapshot = await catalog.Read(Ct);

        var unavailable = () => catalog.Require("missing", Ct).AsTask();
        await unavailable.Should().ThrowAsync<IOException>().WithMessage("Catalog unavailable.");
        catalog.Last.Should().BeSameAs(snapshot);
        provider.Calls.Should().Be(2);

        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await cancelled.CancelAsync();
        var cancellation = () => catalog.Require("missing", cancelled.Token).AsTask();
        await cancellation.Should().ThrowAsync<OperationCanceledException>();
        provider.Calls.Should().Be(2);
    }

    [Fact]
    public void An_exact_model_id_takes_precedence_and_ambiguous_aliases_do_not_match()
    {
        var first = new AiModelDescriptor { Name = "first", Aliases = ["shared", "second", "unique"] };
        var second = new AiModelDescriptor { Name = "second", Aliases = ["shared"] };
        var snapshot = new AiModelSnapshot { Authoritative = true, Models = [first, second] };

        snapshot.Find(" SECOND ").Should().BeSameAs(second);
        snapshot.Find(" UNIQUE ").Should().BeSameAs(first);
        snapshot.Find("shared").Should().BeNull();
    }

    [Fact]
    public async Task A_cancelled_refresh_that_returns_an_empty_list_preserves_the_good_snapshot()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new Listing
        {
            RefreshListing = async () =>
            {
                entered.SetResult();
                await release.Task;
                return [];
            }
        };
        var catalog = new AiModelCatalog(provider);
        var first = await catalog.Read(Ct);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var refresh = catalog.Require("missing", cancellation.Token).AsTask();
        await entered.Task.WaitAsync(Ct);
        await cancellation.CancelAsync();
        release.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
        catalog.Last.Should().BeSameAs(first);
    }

    [Fact]
    public async Task Limits_answer_from_the_last_snapshot_entry_else_from_the_profile()
    {
        var provider = new Listing();
        using var graph = new AdapterGraph(TimeProvider.System);
        var node = graph.Declare(new NodeDeclaration(AiSourceSlot.NodeId(provider.Id), "ai"));
        var source = AiSourceSlot.Attach(node, provider, new AiModelCatalog(provider));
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

    private sealed class Listing(string? secondModel = null, bool refreshFails = false) : IAiModelCatalog, IChat
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public int Inferences { get; private set; }
        public Func<Task<IReadOnlyList<AiModelDescriptor>>>? RefreshListing { get; init; }
        public string Id => "listing";
        public string Name => "listing";
        public string Type => "listing";
        public AiProfile Ai { get; } = AiTestSources.Profile(42, (AiVerb.Chat, "configured-alias"));

        public async Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
        {
            var call = Interlocked.Increment(ref _calls);
            await Task.Delay(20, ct);
            if (call > 1 && refreshFails) throw new IOException("Catalog unavailable.");
            if (call > 1 && RefreshListing is not null) return await RefreshListing();
            return
            [
                new AiModelDescriptor { Name = "text-1", AdapterId = Id },
                new AiModelDescriptor { Name = call > 1 ? secondModel ?? "vision-1" : "vision-1", AdapterId = Id, Limits = new AiModelLimits { Sees = true } }
            ];
        }

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
        {
            Inferences++;
            return Task.FromResult(new AiChatResponse { Text = request.Model ?? "", Model = request.Model, AdapterId = Id });
        }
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
