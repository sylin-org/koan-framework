using Koan.Communication.Adapters;
using Koan.Communication.Runtime;
using Koan.Core.Diagnostics;
using Koan.Core.Nodes;
using RabbitMQ.Client;

namespace Koan.Communication.Connector.RabbitMq.Tests;

/// <summary>
/// The capability specs (messaging 9): RabbitMQ is an <see cref="IBrokerRedelivery"/>, so a message's failure count
/// survives a consumer restart, and an <see cref="IBrokerDeadLetter"/>, so a poison message is kept on its group's
/// dead-letter queue. With both hidden the layer counts in memory and keeps no dead letter, and its facts say so.
/// </summary>
public sealed class RabbitMqCapabilitySpec(RabbitMqFixture rabbit) : IClassFixture<RabbitMqFixture>
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task IBrokerRedelivery_a_message_failure_count_survives_a_consumer_restart()
    {
        var ct = TestContext.Current.CancellationToken;
        var mesh = "rabbit-restart-" + Guid.NewGuid().ToString("N");
        var first = new RestartState { BlockOn = 4 };
        var host = await Start(first, mesh, ct);
        using (AppHost.PushScope(host.Services))
            await new RestartOrder { Name = "poison" }.Transport.Send(ct);
        await WaitUntil(() => Volatile.Read(ref first.Attempts) >= 4, ct);
        await host.DisposeAsync();

        var second = new RestartState();
        await using var restarted = await Start(second, mesh, ct);
        var binding = restarted.Services.GetRequiredService<CommunicationRouter>().Bindings
            .Single(candidate => candidate.GroupId.Contains(nameof(RestartReceiver), StringComparison.Ordinal));
        var deadLetter = await NextDeadLetter(Names(mesh).DeadLetter(binding), ct);

        Volatile.Read(ref first.Attempts).Should().BeGreaterThanOrEqualTo(4);
        Volatile.Read(ref second.Attempts).Should().BeInRange(1, CommunicationRedelivery.Limit + 1 - 3,
            "the quorum queue's count of the three failures before the restart carries over; counted again from zero, " +
            "the restarted consumer would handle it six times");
        System.Text.Encoding.UTF8.GetString(deadLetter.Body.Span).Should().Contain("poison");
    }

    [Fact]
    public async Task Hidden_capabilities_fall_back_to_the_layer_count_and_a_logged_dead_letter()
    {
        var ct = TestContext.Current.CancellationToken;
        var mesh = "rabbit-hidden-" + Guid.NewGuid().ToString("N");
        var state = new RestartState();
        await using var host = await Start(state, mesh, ct, hidden: true);
        await host.Services.GetRequiredService<AdapterGraph>().Node("communication:rabbitmq").Ready(ct);
        using var scope = AppHost.PushScope(host.Services);

        await new RestartOrder { Name = "poison" }.Transport.Send(ct);
        await WaitUntil(() => Volatile.Read(ref state.Attempts) >= CommunicationRedelivery.Limit + 1, ct);
        await Task.Delay(TimeSpan.FromMilliseconds(500), ct);

        Volatile.Read(ref state.Attempts).Should().Be(CommunicationRedelivery.Limit + 1);
        KoanFactJson.Serialize(host.Services.GetRequiredService<IKoanRuntimeFacts>().Current)
            .Should().Contain("a count lost on restart")
            .And.Contain("the provider has no dead-letter place");
    }

    private Task<IntegrationHost> Start(RestartState state, string mesh, CancellationToken ct, bool hidden = false)
        => KoanIntegrationHost.Configure()
            .WithEnvironment("Test")
            .WithSetting("Koan:Application:Code", mesh)
            .WithSetting("ConnectionStrings:RabbitMq", rabbit.ConnectionString)
            .ConfigureServices(services =>
            {
                services.AddSingleton(state);
                services.AddKoan();
                services.Configure<CommunicationOptions>(options => options.HandlerTimeout = TimeSpan.FromSeconds(5));
                if (!hidden) return;
                services.Remove(services.Single(static descriptor =>
                    descriptor.ServiceType == typeof(ICommunicationAdapter) &&
                    descriptor.ImplementationType == typeof(RabbitMqCommunicationAdapter)));
                services.AddSingleton<ICommunicationAdapter>(provider =>
                    new Hidden(ActivatorUtilities.CreateInstance<RabbitMqCommunicationAdapter>(provider)));
            })
            .Start(ct);

    private static CommunicationNames Names(string mesh) => new(mesh, new Koan.Core.Naming.NameGrammar { MaxBytes = 255 });

    private async Task<BasicGetResult> NextDeadLetter(string queue, CancellationToken ct)
    {
        var factory = new ConnectionFactory { Uri = new Uri(rabbit.ConnectionString) };
        await using var connection = await factory.CreateConnectionAsync(ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bound.CancelAfter(Bound);
        while (true)
        {
            var message = await channel.BasicGetAsync(queue, autoAck: true, bound.Token);
            if (message is not null) return message;
            await Task.Delay(TimeSpan.FromMilliseconds(100), bound.Token);
        }
    }

    private static async Task WaitUntil(Func<bool> condition, CancellationToken ct)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bound.CancelAfter(Bound);
        while (!condition()) await Task.Delay(TimeSpan.FromMilliseconds(50), bound.Token);
    }

    /// <summary>RabbitMQ with its capabilities hidden: only the contract shows.</summary>
    private sealed class Hidden(ICommunicationAdapter inner) : ICommunicationAdapter
    {
        public CommunicationProfile Profile => inner.Profile;

        public Task Open(CommunicationNames names, AdapterNode node, CancellationToken ct) => inner.Open(names, node, ct);

        public Task Bind(BoundQueue queue, DeliverySink sink, CancellationToken ct) => inner.Bind(queue, sink, ct);

        public ValueTask<CommunicationAdapterAcceptance> Publish(CommunicationAdapterPublication publication, CancellationToken ct)
            => inner.Publish(publication, ct);

        public ValueTask Settle(Delivery delivery, Settlement settlement, CancellationToken ct)
            => inner.Settle(delivery, settlement, ct);

        public Task Close(CancellationToken ct) => inner.Close(ct);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    public sealed class RestartOrder : Entity, IAmbientExempt
    {
        public string Name { get; set; } = "";
    }

    /// <summary>Always fails; with <see cref="RestartState.BlockOn"/> set, that attempt waits until it is cancelled.</summary>
    public sealed class RestartReceiver(RestartState state) : IReceiveEntity<RestartOrder>
    {
        public async Task Receive(RestartOrder entity, CancellationToken ct)
        {
            var attempt = Interlocked.Increment(ref state.Attempts);
            if (attempt == state.BlockOn) await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("expected poison failure");
        }
    }

    public sealed class RestartState
    {
        public int Attempts;
        public int BlockOn { get; init; }
    }
}
