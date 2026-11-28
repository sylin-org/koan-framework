using System.Text.Json;
using Koan.Communication.Adapters;
using Koan.Communication.Runtime;
using Koan.Core.Json;
using Koan.Data.Core.Outbox;

namespace Koan.Communication.Outbox;

internal sealed record CommunicationOutboxPayload(
    CommunicationLane Lane,
    string Channel,
    string Contract,
    string MessageId,
    string WirePayloadBase64);

internal static class CommunicationOutboxHandler
{
    public const string EventKind = "communication.event";
    public const string TransportKind = "communication.transport";

    public static async Task DispatchAsync(CommunicationRouter router, KoanOutboxEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(entry);

        var payload = JsonSerializer.Deserialize<CommunicationOutboxPayload>(entry.PayloadJson, KoanJson.WireOptions)
            ?? throw new InvalidDataException($"Outbox entry '{entry.Id}' had empty communication payload.");

        var route = router.For(payload.Lane, payload.Channel);
        var operation = new CommunicationOperation(route);
        var wireBytes = Convert.FromBase64String(payload.WirePayloadBase64);

        await router.Publish(
                route,
                payload.Contract,
                payload.MessageId,
                wireBytes,
                operation,
                ct)
            .ConfigureAwait(false);
    }
}

internal sealed class CommunicationEventOutboxHandler(CommunicationRouter router) : IKoanOutboxHandler
{
    public string Kind => CommunicationOutboxHandler.EventKind;

    public Task DispatchAsync(KoanOutboxEntry entry, CancellationToken ct)
        => CommunicationOutboxHandler.DispatchAsync(router, entry, ct);
}

internal sealed class CommunicationTransportOutboxHandler(CommunicationRouter router) : IKoanOutboxHandler
{
    public string Kind => CommunicationOutboxHandler.TransportKind;

    public Task DispatchAsync(KoanOutboxEntry entry, CancellationToken ct)
        => CommunicationOutboxHandler.DispatchAsync(router, entry, ct);
}
