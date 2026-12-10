using System.Text.Json;
using Koan.Core.Context;
using Koan.Core.Json;
using Koan.Data.Core;
using Koan.Data.Core.Outbox;

namespace Koan.Jobs.Outbox;

internal sealed record JobsOutboxPayload(
    string WorkType,
    string JobJson,
    string Action,
    long? AfterTicks,
    string? CorrelationId,
    Dictionary<string, string>? CapturedCarriers);

internal sealed class JobsOutboxHandler(
    IJobCoordinator coordinator,
    JobTypeRegistry registry,
    IServiceProvider services,
    KoanContextCarrierRegistry? contextCarriers = null) : IKoanOutboxHandler
{
    public const string KindName = "jobs.enqueue";

    public string Kind => KindName;

    public async Task Dispatch(KoanOutboxEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var payload = JsonSerializer.Deserialize<JobsOutboxPayload>(entry.PayloadJson, KoanJson.WireOptions)
            ?? throw new InvalidDataException($"Outbox entry '{entry.Id}' had empty jobs payload.");

        var binding = registry.Require(payload.WorkType);
        TimeSpan? after = payload.AfterTicks is { } ticks ? TimeSpan.FromTicks(ticks) : null;

        IDisposable? carrierScope = null;
        if (entry.CapturedCarriers is null && payload.CapturedCarriers is { Count: > 0 } && contextCarriers is not null)
        {
            carrierScope = contextCarriers.Restore(payload.CapturedCarriers, ContextIngressTrust.HostTrusted);
        }

        try
        {
            // SEC-0045 §4: the job travels in its message form; read back under the context it was enqueued in, so a
            // classified member is restored through the host's transform before the job is submitted and saved again.
            var job = EntityMessageForm.Deserialize(payload.JobJson, binding.ClrType, services)
                ?? throw new InvalidDataException($"Outbox entry '{entry.Id}' could not deserialize job '{payload.WorkType}'.");

            // DATA-0184: the outbox delivers at-least-once (a crash between dispatch and settle replays the entry), so the
            // submission is keyed by the entry id and a replay finds the job the first dispatch appended.
            if (coordinator is JobCoordinator owned)
                await owned.SubmitFromOutbox(job, payload.Action, after, entry.Id, ct).ConfigureAwait(false);
            else
                await coordinator.Submit(job, payload.Action, after, ct).ConfigureAwait(false);
        }
        finally
        {
            carrierScope?.Dispose();
        }
    }
}
