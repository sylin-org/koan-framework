using Koan.Communication.Signals;
using Koan.Core.Nodes;

namespace Koan.Communication.AdapterSurface;

public abstract partial class CommunicationAdapterConformance
{
    [Fact]
    public async Task Process_local_floor_delivers_a_framework_broadcast_to_the_local_node()
    {
        var ct = TestContext.Current.CancellationToken;
        var state = new KitBroadcastState();
        await using var host = await Start(
            state,
            ct,
            services =>
            {
                services.AddSingleton<KitBroadcastHandler>();
                services.AddFrameworkBroadcast<KitProbeBroadcast, KitBroadcastHandler>();
            });
        RequireLane(host, CommunicationLane.FrameworkBroadcasts);
        // A broadcast is best effort: it reaches only a node whose binding is already in place.
        await host.Services.GetRequiredService<AdapterGraph>().Node(Node).Ready(ct).AsTask().WaitAsync(Patience, ct);

        var signals = host.Services.GetRequiredService<IFrameworkSignalPublisher>();
        signals.BroadcastProviderId.Should().Be(AdapterId);
        signals.TryBroadcast(new KitProbeBroadcast("hello")).Should().BeTrue();

        (await state.Received.Task.WaitAsync(Patience, ct)).Should().Be("hello");
    }

    internal readonly record struct KitProbeBroadcast(string Value) : IFrameworkBroadcast<KitProbeBroadcast>
    {
        public static string ContractId => "koan.tests.kit.framework-broadcast@1";
    }

    internal sealed class KitBroadcastHandler(KitBroadcastState state) : IHandleFrameworkBroadcast<KitProbeBroadcast>
    {
        public ValueTask Handle(KitProbeBroadcast signal, CancellationToken ct)
        {
            state.Received.TrySetResult(signal.Value);
            return ValueTask.CompletedTask;
        }
    }

    internal sealed class KitBroadcastState
    {
        public TaskCompletionSource<string> Received { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
