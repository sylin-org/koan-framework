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
    Dictionary<string, string>? CapturedCarriers,
    string? RouteSource,
    string? RouteAdapter,
    string? RoutePartition);

internal sealed class JobsOutboxHandler(
    IJobCoordinator coordinator,
    JobTypeRegistry registry,
    KoanContextCarrierRegistry? contextCarriers = null) : IKoanOutboxHandler
{
    public const string KindName = "jobs.enqueue";

    public string Kind => KindName;

    public async Task DispatchAsync(KoanOutboxEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var payload = JsonSerializer.Deserialize<JobsOutboxPayload>(entry.PayloadJson, KoanJson.WireOptions)
            ?? throw new InvalidDataException($"Outbox entry '{entry.Id}' had empty jobs payload.");

        var binding = registry.Require(payload.WorkType);
        var job = JsonSerializer.Deserialize(payload.JobJson, binding.ClrType, KoanJson.WireOptions)
            ?? throw new InvalidDataException($"Outbox entry '{entry.Id}' could not deserialize job '{payload.WorkType}'.");

        TimeSpan? after = payload.AfterTicks is { } ticks ? TimeSpan.FromTicks(ticks) : null;

        IDisposable? carrierScope = null;
        if (entry.CapturedCarriers is null && payload.CapturedCarriers is { Count: > 0 } && contextCarriers is not null)
        {
            carrierScope = contextCarriers.Restore(payload.CapturedCarriers, ContextIngressTrust.HostTrusted);
        }

        IDisposable? routeScope = null;
        if (!string.Equals(entry.RouteSource, payload.RouteSource, StringComparison.Ordinal) ||
            !string.Equals(entry.RouteAdapter, payload.RouteAdapter, StringComparison.Ordinal) ||
            !string.Equals(entry.RoutePartition, payload.RoutePartition, StringComparison.Ordinal))
        {
            routeScope = EntityContext.With(
                source: payload.RouteSource ?? "",
                adapter: payload.RouteAdapter ?? "",
                partition: payload.RoutePartition ?? "",
                preserveTransaction: false,
                clearCacheBehavior: true);
        }

        try
        {
            // DATA-0184: the outbox delivers at-least-once (a crash between dispatch and settle replays the entry), so the
            // submission is keyed by the entry id and a replay finds the job the first dispatch appended.
            if (coordinator is JobCoordinator owned)
                await owned.SubmitFromOutbox(job, payload.Action, after, entry.Id, ct).ConfigureAwait(false);
            else
                await coordinator.SubmitAsync(job, payload.Action, after, ct).ConfigureAwait(false);
        }
        finally
        {
            try { routeScope?.Dispose(); }
            finally { carrierScope?.Dispose(); }
        }
    }
}
