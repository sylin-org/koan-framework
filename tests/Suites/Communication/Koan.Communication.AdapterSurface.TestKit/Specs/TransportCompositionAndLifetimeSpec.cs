using Koan.Communication.AdapterSurface.Support;
using Koan.Communication.Runtime;
using Koan.Core.Diagnostics;
using Microsoft.Extensions.Options;
using static Koan.Communication.AdapterSurface.Support.TransportReceiverFixtures;

namespace Koan.Communication.AdapterSurface;

public abstract partial class CommunicationAdapterConformance
{
    [Fact]
    public async Task Foundation_AddKoan_composes_local_transport_and_reports_its_decisions()
    {
        var ct = TestContext.Current.CancellationToken;
        var state = new TransportTestState();
        await using var host = await Start(state, ct);
        RequireLane(host, CommunicationLane.Transport);

        var route = host.Services.GetRequiredService<CommunicationRouter>().For(CommunicationLane.Transport);
        var builtIn = route.Adapter.Profile.Election == CommunicationElection.BuiltIn;
        var facts = host.Services.GetRequiredService<IKoanRuntimeFacts>().Current;
        facts.Complete.Should().BeTrue();
        facts.Facts.Should().Contain(fact =>
            fact.Code == "koan.communication.transport.selected"
            && fact.Subject == "communication:transport:default"
            && fact.ReasonCode == (builtIn ? "built-in-floor" : route.Reason));
        facts.Facts.Should().Contain(fact =>
            fact.Code == "koan.communication.transport.receivers.discovered");
        facts.Facts.Should().Contain(fact =>
            fact.Code == "koan.communication.context.carriage"
            && fact.Subject == "communication:context");
        facts.Facts.Should().Contain(fact =>
            fact.Code == "koan.communication.context.guarantees"
            && fact.Subject == "communication:transport:default:context"
            && fact.Kind == KoanFactKind.Guarantee
            && fact.Summary.Contains(builtIn ? "host-trusted" : route.IngressTrust, StringComparison.Ordinal)
            && fact.Summary.Contains("provider-shared", StringComparison.Ordinal)
            && fact.Summary.Contains("does not provide payload confidentiality", StringComparison.Ordinal));
        facts.Facts.Should().Contain(fact =>
            fact.Code == "koan.scope.realization.active"
            && fact.Subject == "scope:communication"
            && fact.Kind == KoanFactKind.Guarantee
            && fact.Summary.Contains("typed-context-carriage", StringComparison.Ordinal));
        var payloadLimit = route.MaxPayloadBytes is { } limit
            ? $"a {limit}-byte transport payload limit"
            : "no transport payload limit";
        if (builtIn)
            facts.Facts.Should().Contain(fact =>
                fact.Code == "koan.communication.transport.bounds"
                && fact.Subject == "communication:transport:bounds"
                && fact.Summary.Contains(AssuranceName, StringComparison.Ordinal)
                && fact.Summary.Contains("67108864-byte backlog budget and one sequential consumer per receiver group", StringComparison.Ordinal)
                && fact.Summary.Contains("no transport payload limit", StringComparison.Ordinal));
        else
            facts.Facts.Should().Contain(fact =>
                fact.Code == "koan.communication.transport.bounds"
                && fact.Subject == "communication:transport:bounds"
                && fact.Summary.Contains($"'{AdapterId}' with {AssuranceName} publisher acceptance", StringComparison.Ordinal)
                && fact.Summary.Contains(payloadLimit, StringComparison.Ordinal)
                && fact.Summary.Contains(
                    $"handler settlement is {(route.Adapter.Profile.SettlementObservable ? "observable" : "not observable")}",
                    StringComparison.Ordinal));
    }

    [Fact]
    public async Task Graceful_host_stop_drains_an_accepted_delivery()
    {
        var ct = TestContext.Current.CancellationToken;
        var state = new TransportTestState();
        await using var host = await Start(state, ct);
        RequireLane(host, CommunicationLane.Transport);
        using var hostScope = AppHost.PushScope(host.Services);

        var observable = Observable(host);
        var acceptance = await new DrainOrder().Transport.Send(ct);
        await state.DrainStarted.Task.WaitAsync(Patience, ct);
        var stop = host.Stop(ct);
        var early = await Task.WhenAny(stop, Task.Delay(TimeSpan.FromMilliseconds(100), ct));
        early.Should().NotBe(stop);

        state.DrainRelease.TrySetResult(true);
        await stop.WaitAsync(Patience, ct);

        state.DrainHandled.Should().Be(1, "the stop waited for the accepted delivery");
        if (observable) (await acceptance.WaitForSettlement(ct)).Delivered.Should().Be(1);
    }

    [Fact]
    public async Task Repeated_hosts_keep_receiver_dependencies_and_delivery_counts_isolated()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = new TransportTestState();
        await using (var host = await Start(first, ct))
        {
            RequireLane(host, CommunicationLane.Transport);
            using var hostScope = AppHost.PushScope(host.Services);
            var acceptance = await new IsolationOrder().Transport.Send(ct);
            await Until(() => Volatile.Read(ref first.IsolationHandled) == 1, ct);
            if (Observable(host)) await acceptance.WaitForSettlement(ct);
        }

        var second = new TransportTestState();
        await using (var host = await Start(second, ct))
        {
            using var hostScope = AppHost.PushScope(host.Services);
            var acceptance = await new IsolationOrder().Transport.Send(ct);
            await Until(() => Volatile.Read(ref second.IsolationHandled) == 1, ct);
            if (Observable(host)) await acceptance.WaitForSettlement(ct);
        }

        await Task.Delay(Quiet, ct);
        first.IsolationHandled.Should().Be(1);
        second.IsolationHandled.Should().Be(1);
    }
}
