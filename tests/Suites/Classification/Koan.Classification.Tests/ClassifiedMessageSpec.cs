using System.Collections.Concurrent;
using System.Text;
using AwesomeAssertions;
using Koan.Communication;
using Koan.Communication.Adapters;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Tenancy;
using Koan.Classification.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Classification.Tests;

/// <summary>
/// SEC-0045 §4: a message carries a classified member in its stored form. A transported snapshot and a raised event's
/// snapshot hold the member as ciphertext, never its plaintext, while an unclassified member travels as it is. The
/// receiving side is assumed to share the key provider (the ADR's stated assumption).
/// </summary>
public sealed class ClassifiedMessageSpec
{
    [HostScoped]
    public sealed class Courier : Entity
    {
        [Pii] public string Name { get; set; } = "";
        public string Route { get; set; } = "";
    }

    public sealed class CourierDispatched;

    [Fact]
    public async Task A_transported_snapshot_carries_a_classified_member_as_ciphertext()
    {
        var ct = TestContext.Current.CancellationToken;
        var capture = new CapturingAdapter();
        await using var host = await Start(capture);
        using var scope = AppHost.PushScope(host.Services);

        await new Courier { Name = "Ada Lovelace", Route = "North-7" }.Transport.Send(ct);

        var published = capture.Published.Should().ContainSingle().Subject;
        published.Should().Contain("North-7", "an unclassified member travels as it is");
        published.Should().NotContain("Ada Lovelace", "a classified member travels in its stored form");
    }

    [Fact]
    public async Task A_raised_event_snapshot_carries_a_classified_member_as_ciphertext()
    {
        var ct = TestContext.Current.CancellationToken;
        var capture = new CapturingAdapter();
        await using var host = await Start(capture);
        using var scope = AppHost.PushScope(host.Services);

        await new Courier { Name = "Ada Lovelace", Route = "North-7" }.Events.Raise<CourierDispatched>(ct);

        var published = capture.Published.Should().ContainSingle().Subject;
        published.Should().Contain("North-7");
        published.Should().NotContain("Ada Lovelace");
    }

    private static Task<ClassificationRuntimeFixture> Start(CapturingAdapter capture)
        => ClassificationRuntimeFixture.Create(configureServices: services =>
        {
            services.AddSingleton<ICommunicationAdapter>(capture);
            services.Configure<CommunicationOptions>(options =>
            {
                options.TransportProvider = CapturingAdapter.Id;
                options.EventsProvider = CapturingAdapter.Id;
            });
        });

    /// <summary>An external provider that keeps each publication's bytes.</summary>
    private sealed class CapturingAdapter : ICommunicationAdapter
    {
        public const string Id = "capture";

        private readonly ConcurrentQueue<string> _published = new();

        public IReadOnlyList<string> Published => _published.ToArray();

        public CommunicationProfile Profile { get; } = new(
            Id,
            [CommunicationLane.Transport, CommunicationLane.Events],
            CommunicationDeliveryAssurance.Acknowledged,
            Koan.Core.Context.ContextIngressTrust.Authenticated)
        {
            References = ["Sylin.Koan.Communication.Connector.Capture"],
        };

        public Task Open(CommunicationNames names, Koan.Core.Nodes.AdapterNode node, CancellationToken ct) => Task.CompletedTask;

        public Task Bind(BoundQueue queue, DeliverySink sink, CancellationToken ct) => Task.CompletedTask;

        public ValueTask Settle(Delivery delivery, Settlement settlement, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask<CommunicationAdapterAcceptance> Publish(CommunicationAdapterPublication publication, CancellationToken ct)
        {
            _published.Enqueue(Encoding.UTF8.GetString(publication.Payload.Span));
            return ValueTask.FromResult(new CommunicationAdapterAcceptance(null, SettlementObservable: false));
        }

        public Task Close(CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
