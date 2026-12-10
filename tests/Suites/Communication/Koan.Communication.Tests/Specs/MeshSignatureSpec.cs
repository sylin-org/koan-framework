using System.Collections.Concurrent;
using Koan.Core.Context;
using Koan.Core.Diagnostics;
using Koan.Data.Abstractions;
using Microsoft.Extensions.Logging;

using Koan.Core.Nodes;

namespace Koan.Communication.Tests.Specs;

/// <summary>
/// Envelope signing (messaging layer T5): Koan signs what an unverified adapter carries and verifies it at ingress; the
/// adapter never declares <see cref="ContextIngressTrust.Authenticated"/>.
/// </summary>
public sealed class MeshSignatureSpec
{
    private const string Key = "Koan:Communication:MeshKey";

    [Fact]
    public async Task A_configured_key_signs_each_envelope_and_a_verified_delivery_reaches_the_receiver()
    {
        var ct = TestContext.Current.CancellationToken;
        var loopback = new LoopbackAdapter();
        var seen = new MeshSeen();
        await using var host = await Start(seen, loopback, "Test", ct, key: "mesh-secret-for-spec");
        using var scope = AppHost.PushScope(host.Services);

        var acceptance = await new MeshOrder { Name = "signed" }.Transport.Send(ct);

        (await seen.Received.Task.WaitAsync(ct)).Should().Be("signed");
        acceptance.Adapter.Should().Be(LoopbackAdapter.Id);
        loopback.FirstBytes.Should().AllSatisfy(static first => first.Should().Be(2),
            "an envelope through an unverified adapter travels inside the stamped signature frame, not as bare JSON");
        (await loopback.Outcomes.Reader.ReadAsync(ct)).Should().Be(Settlement.Ack);
    }

    [Fact]
    public async Task A_tampered_envelope_is_rejected_at_ingress_and_never_reaches_the_receiver()
    {
        var ct = TestContext.Current.CancellationToken;
        var loopback = new LoopbackAdapter { Tamper = true };
        var seen = new MeshSeen();
        await using var host = await Start(seen, loopback, "Test", ct, key: "mesh-secret-for-spec");
        using var scope = AppHost.PushScope(host.Services);

        await new MeshOrder { Name = "tampered" }.Transport.Send(ct);

        (await loopback.Outcomes.Reader.ReadAsync(ct)).Should().Be(Settlement.DeadLetter);
        seen.Received.Task.IsCompleted.Should().BeFalse();
    }

    [Fact]
    public async Task Outside_production_the_development_key_signs_and_its_value_is_never_logged()
    {
        var ct = TestContext.Current.CancellationToken;
        var loopback = new LoopbackAdapter();
        var seen = new MeshSeen();
        var logs = new Lines();
        await using var host = await Start(seen, loopback, "Test", ct, logs: logs);
        using var scope = AppHost.PushScope(host.Services);

        await new MeshOrder { Name = "development" }.Transport.Send(ct);

        (await seen.Received.Task.WaitAsync(ct)).Should().Be("development");
        logs.All.Should().ContainSingle(static line => line.Contains("development mesh key", StringComparison.Ordinal));
        logs.All.Should().NotContain(static line => line.Contains("koan-communication-development-mesh-key", StringComparison.Ordinal));
        KoanFactJson.Serialize(host.Services.GetRequiredService<IKoanRuntimeFacts>().Current)
            .Should().NotContain("koan-communication-development-mesh-key");
    }

    [Fact]
    public async Task In_production_with_no_key_the_host_runs_and_the_route_says_why_it_carries_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var loopback = new LoopbackAdapter();
        var seen = new MeshSeen();
        var logs = new Lines();
        await using var host = await Start(seen, loopback, "Production", ct, logs: logs);
        using var scope = AppHost.PushScope(host.Services);

        var send = () => new MeshOrder { Name = "unsigned" }.Transport.Send(ct);

        var error = (await send.Should().ThrowAsync<Exception>()).Which;
        error.ToString().Should().Contain(Key);
        var node = host.Services.GetRequiredService<AdapterGraph>().Node("communication:" + LoopbackAdapter.Id);
        await node.Ready(ct);
        node.Status.State.Should().Be(NodeState.Degraded);
        node.Status.Correction.Should().Contain(Key);
        loopback.Started.Should().BeFalse("an adapter with no route it can carry is not started");
        logs.All.Should().ContainSingle(static line => line.Contains("no mesh key", StringComparison.Ordinal));
        KoanFactJson.Serialize(host.Services.GetRequiredService<IKoanRuntimeFacts>().Current)
            .Should().Contain("unavailable-no-mesh-key");
    }

    private static Task<IntegrationHost> Start(
        MeshSeen seen,
        LoopbackAdapter loopback,
        string environment,
        CancellationToken ct,
        string? key = null,
        Lines? logs = null)
        => KoanIntegrationHost.Configure()
            .WithEnvironment(environment)
            .WithSetting(Key, key)
            .WithSetting("Koan:Communication:TransportProvider", LoopbackAdapter.Id)
            .ConfigureServices(services =>
            {
                services.AddSingleton(seen);
                if (logs is not null) services.AddLogging(logging => logging.AddProvider(logs));
                services.AddKoan();
                services.AddSingleton<ICommunicationAdapter>(loopback);
            })
            .Start(ct);

    public sealed class MeshOrder : Entity, IAmbientExempt
    {
        public string Name { get; set; } = "";
    }

    public sealed class MeshSeen
    {
        public TaskCompletionSource<string> Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class MeshOrderReceiver(MeshSeen seen) : IReceiveEntity<MeshOrder>
    {
        public Task Receive(MeshOrder entity, CancellationToken ct)
        {
            seen.Received.TrySetResult(entity.Name);
            return Task.CompletedTask;
        }
    }

    /// <summary>An unverified transport that hands each publication straight back to the host's ingress.</summary>
    private sealed class LoopbackAdapter : ICommunicationAdapter
    {
        public const string Id = "loopback";
        private readonly ConcurrentQueue<(BoundQueue Queue, DeliverySink Sink)> _bound = new();
        private bool _open;

        public CommunicationProfile Profile { get; } = new(
            Id,
            [CommunicationLane.Transport],
            CommunicationDeliveryAssurance.Acknowledged,
            ContextIngressTrust.Unverified)
        {
            References = ["Sylin.Koan.Communication.Connector.Loopback"]
        };

        public bool Tamper { get; init; }
        public bool Started => _open;
        public ConcurrentQueue<byte> FirstBytes { get; } = new();
        public System.Threading.Channels.Channel<Settlement> Outcomes { get; } =
            System.Threading.Channels.Channel.CreateUnbounded<Settlement>();

        public Task Open(CommunicationNames names, Koan.Core.Nodes.AdapterNode node, CancellationToken ct)
        {
            _open = true;
            return Task.CompletedTask;
        }

        public Task Bind(BoundQueue queue, DeliverySink sink, CancellationToken ct)
        {
            _bound.Enqueue((queue, sink));
            return Task.CompletedTask;
        }

        public ValueTask Settle(Delivery delivery, Settlement settlement, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask<CommunicationAdapterAcceptance> Publish(CommunicationAdapterPublication publication, CancellationToken ct)
        {
            var bytes = publication.Payload.ToArray();
            FirstBytes.Enqueue(bytes[0]);
            if (Tamper) bytes[^1] ^= 0x20;
            var targets = _bound
                .Where(bound => bound.Queue.Lane == publication.Lane && bound.Queue.ContractId == publication.ContractId)
                .ToArray();
            foreach (var (queue, sink) in targets)
            {
                _ = Task.Run(async () => Outcomes.Writer.TryWrite(await sink.Deliver(new Delivery(queue, bytes))));
            }

            return ValueTask.FromResult(new CommunicationAdapterAcceptance(targets.Length, SettlementObservable: false));
        }

        public Task Close(CancellationToken ct)
        {
            _open = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public sealed class Lines : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _lines = new();
        public IReadOnlyList<string> All => _lines.ToArray();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) _lines.Enqueue(formatter(state, exception));
        }

        public void Dispose() { }
    }
}
