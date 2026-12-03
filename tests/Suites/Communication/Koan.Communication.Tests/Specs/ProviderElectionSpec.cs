using Koan.Communication.AdapterSurface.Support;
using Koan.Core.Nodes;
using Koan.Communication.Tests.Support;

namespace Koan.Communication.Tests.Specs;

public sealed class ProviderElectionSpec
{
    [Fact]
    public async Task Available_but_unintended_external_provider_does_not_replace_the_local_floor()
    {
        var ct = TestContext.Current.CancellationToken;
        var fake = new FakeExternalAdapter(failStart: false);
        var state = new TransportTestState();
        await using var host = await CommunicationTestHost.Start(
            state,
            ct,
            services => services.AddSingleton<ICommunicationAdapter>(fake));
        using var hostScope = AppHost.PushScope(host.Services);

        var acceptance = await new TransportReceiverFixtures.IsolationOrder().Transport.Send(ct);
        await acceptance.WaitForSettlement(ct);

        acceptance.Adapter.Should().Be("in-process");
        fake.StartCount.Should().Be(0);
    }

    [Fact]
    public async Task Unavailable_explicit_provider_leaves_the_host_running_its_node_unavailable_and_never_falls_back()
    {
        var ct = TestContext.Current.CancellationToken;
        var fake = new FakeExternalAdapter(failStart: true);
        var state = new TransportTestState();
        await using var host = await CommunicationTestHost.Start(
            state,
            ct,
            services =>
            {
                services.AddSingleton<ICommunicationAdapter>(fake);
                services.Configure<CommunicationOptions>(options => options.TransportProvider = "fake-external");
            });
        using var hostScope = AppHost.PushScope(host.Services);
        var node = host.Services.GetRequiredService<AdapterGraph>().Node("communication:fake-external");

        var send = () => new TransportReceiverFixtures.IsolationOrder().Transport.Send(ct);

        await send.Should().ThrowAsync<TransportException>();
        node.Status.State.Should().Be(NodeState.Unavailable);
        node.Status.Message.Should().Contain("expected unavailable provider");
        state.IsolationHandled.Should().Be(0);
        fake.StartCount.Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Unverified_provider_carries_composed_authenticated_context_only_through_the_layer_signature()
    {
        var ct = TestContext.Current.CancellationToken;
        var fake = new FakeExternalAdapter(
            failStart: false,
            ingressTrust: Koan.Core.Context.ContextIngressTrust.Unverified);
        var state = new TransportTestState();
        await using var host = await CommunicationTestHost.Start(
            state,
            ct,
            services =>
            {
                services.AddSingleton<ICommunicationAdapter>(fake);
                services.Configure<CommunicationOptions>(options => options.TransportProvider = "fake-external");
            });

        // The adapter declares Unverified; the layer signs its envelopes (the development key outside Production), so
        // the route carries the composed Authenticated context. With no key in Production, MeshSignatureSpec shows the
        // route unavailable instead.
        var route = host.Services.GetRequiredService<Koan.Communication.Runtime.CommunicationRouter>()
            .For(CommunicationLane.Transport);
        route.IngressTrust.Should().Be("authenticated");
        route.Signed.Should().BeTrue();
        await host.Services.GetRequiredService<AdapterGraph>().Node("communication:fake-external").Ready(ct);
        fake.StartCount.Should().Be(1);
    }

    [Fact]
    public async Task Provider_with_an_unknown_ingress_trust_declaration_is_refused_before_start()
    {
        var ct = TestContext.Current.CancellationToken;
        var fake = new FakeExternalAdapter(
            failStart: false,
            ingressTrust: (Koan.Core.Context.ContextIngressTrust)99);
        var state = new TransportTestState();
        var start = () => CommunicationTestHost.Start(
            state,
            ct,
            services =>
            {
                services.AddSingleton<ICommunicationAdapter>(fake);
                services.Configure<CommunicationOptions>(options => options.TransportProvider = "fake-external");
            });

        var failure = (await start.Should().ThrowAsync<InvalidOperationException>()).Which;

        failure.Message.Should().Contain("ingress trust is unknown");
        fake.StartCount.Should().Be(0);
    }

    [Fact]
    public async Task External_transport_cannot_accept_a_known_zero_receiver_route()
    {
        var ct = TestContext.Current.CancellationToken;
        var fake = new FakeExternalAdapter(failStart: false, targetGroups: 0);
        var state = new TransportTestState();
        await using var host = await CommunicationTestHost.Start(
            state,
            ct,
            services =>
            {
                services.AddSingleton<ICommunicationAdapter>(fake);
                services.Configure<CommunicationOptions>(options => options.TransportProvider = "fake-external");
            });
        using var hostScope = AppHost.PushScope(host.Services);

        var send = () => new TransportReceiverFixtures.IsolationOrder().Transport.Send(ct);
        var failure = (await send.Should().ThrowAsync<TransportException>()).Which;

        failure.Failure.Should().Be(TransportException.FailureKind.NoReceivers);
        failure.Acceptance.Adapter.Should().Be("fake-external");
        fake.PublishCount.Should().Be(1);
    }

    [Fact]
    public async Task Named_channel_elects_its_provider_and_scopes_that_adapters_bindings()
    {
        var ct = TestContext.Current.CancellationToken;
        var fake = new FakeExternalAdapter(failStart: false, targetGroups: 1);
        var state = new TransportTestState();
        await using var host = await CommunicationTestHost.Start(
            state,
            ct,
            services =>
            {
                services.AddSingleton<ICommunicationAdapter>(fake);
                services.Configure<CommunicationOptions>(options =>
                {
                    options.TransportProvider = "in-process";
                    options.Channels["external"] = new CommunicationChannelOptions
                    {
                        TransportProvider = "fake-external"
                    };
                });
            });
        using var hostScope = AppHost.PushScope(host.Services);

        var local = await new TransportReceiverFixtures.IsolationOrder().Transport.Send(ct);
        await local.WaitForSettlement(ct);
        var external = await new TransportReceiverFixtures.IsolationOrder()
            .Transport.Send(ct, channel: "external");

        local.Adapter.Should().Be("in-process");
        external.Adapter.Should().Be("fake-external");
        fake.PublishChannels.Should().Equal("external");
        fake.Bindings.Should().OnlyContain(binding =>
            binding.Lane != CommunicationLane.Transport || binding.Channel == "external");
        fake.Bindings.Should().Contain(binding =>
            binding.Lane == CommunicationLane.Transport && binding.Channel == "external");
    }

    [Fact]
    public async Task Communication_assurance_outranks_generic_provider_priority()
    {
        var ct = TestContext.Current.CancellationToken;
        var state = new TransportTestState();
        await using var host = await CommunicationTestHost.Start(
            state,
            ct,
            services =>
            {
                services.AddSingleton<ICommunicationAdapter>(new HighPriorityBestEffortAdapter());
                services.AddSingleton<ICommunicationAdapter>(new LowPriorityAcknowledgedAdapter());
            });
        using var hostScope = AppHost.PushScope(host.Services);

        var acceptance = await new TransportReceiverFixtures.IsolationOrder().Transport.Send(ct);

        acceptance.Adapter.Should().Be("acknowledged");
    }

    [Fact]
    public async Task Explicit_provider_alias_resolves_to_the_canonical_adapter()
    {
        var ct = TestContext.Current.CancellationToken;
        var fake = new FakeExternalAdapter(failStart: false, targetGroups: 1);
        var state = new TransportTestState();
        await using var host = await CommunicationTestHost.Start(
            state,
            ct,
            services =>
            {
                services.AddSingleton<ICommunicationAdapter>(fake);
                services.Configure<CommunicationOptions>(options => options.TransportProvider = "external-alias");
            });
        using var hostScope = AppHost.PushScope(host.Services);

        var acceptance = await new TransportReceiverFixtures.IsolationOrder().Transport.Send(ct);

        acceptance.Adapter.Should().Be("fake-external");
    }

    private sealed class FakeExternalAdapter(
        bool failStart,
        int? targetGroups = null,
        Koan.Core.Context.ContextIngressTrust ingressTrust = Koan.Core.Context.ContextIngressTrust.Authenticated)
        : ICommunicationAdapter
    {
        public CommunicationProfile Profile { get; } = new(
            "fake-external",
            [CommunicationLane.Transport],
            CommunicationDeliveryAssurance.Acknowledged,
            ingressTrust)
        {
            References = ["Sylin.Koan.Communication.Connector.Fake"],
            Aliases = ["external-alias"]
        };

        public int StartCount { get; private set; }
        public int PublishCount { get; private set; }
        public List<BoundQueue> Bindings { get; } = [];
        public List<string> PublishChannels { get; } = [];

        public Task Open(CommunicationNames names, Koan.Core.Nodes.AdapterNode node, CancellationToken ct)
        {
            StartCount++;
            if (failStart) throw new InvalidOperationException("expected unavailable provider");
            return Task.CompletedTask;
        }

        public Task Bind(BoundQueue queue, DeliverySink sink, CancellationToken ct)
        {
            Bindings.Add(queue);
            return Task.CompletedTask;
        }

        public ValueTask Settle(Delivery delivery, Settlement settlement, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask<CommunicationAdapterAcceptance> Publish(
            CommunicationAdapterPublication publication,
            CancellationToken ct)
        {
            PublishCount++;
            PublishChannels.Add(publication.Channel);
            return ValueTask.FromResult(new CommunicationAdapterAcceptance(targetGroups, false));
        }

        public Task Close(CancellationToken ct)
        {
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private abstract class RankedLayeredAdapter(
        string id,
        CommunicationDeliveryAssurance assurance) : ICommunicationAdapter
    {
        public CommunicationProfile Profile { get; } = new(
            id,
            [CommunicationLane.Transport],
            assurance,
            Koan.Core.Context.ContextIngressTrust.Authenticated)
        {
            Election = CommunicationElection.Layered
        };


        public Task Open(CommunicationNames names, Koan.Core.Nodes.AdapterNode node, CancellationToken ct)
        {
            return Task.CompletedTask;
        }

        public Task Bind(BoundQueue queue, DeliverySink sink, CancellationToken ct) => Task.CompletedTask;

        public ValueTask Settle(Delivery delivery, Settlement settlement, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask<CommunicationAdapterAcceptance> Publish(
            CommunicationAdapterPublication publication,
            CancellationToken ct)
            => ValueTask.FromResult(new CommunicationAdapterAcceptance(1, false));

        public Task Close(CancellationToken ct)
        {
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [ProviderPriority(int.MaxValue)]
    private sealed class HighPriorityBestEffortAdapter()
        : RankedLayeredAdapter("best-effort", CommunicationDeliveryAssurance.BestEffort);

    [ProviderPriority(int.MinValue + 1)]
    private sealed class LowPriorityAcknowledgedAdapter()
        : RankedLayeredAdapter("acknowledged", CommunicationDeliveryAssurance.Acknowledged);
}
