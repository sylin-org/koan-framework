using System.Text.Json;
using Koan.Communication.Adapters;
using Koan.Communication.Outbox;
using Koan.Communication.Semantics;
using Koan.Core.Json;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Outbox;
using Koan.Data.Core.Transactions;

namespace Koan.Communication.Runtime;

internal sealed class EventCoordinator(
    CommunicationContextPlan contextPlan,
    CommunicationRouter router,
    IServiceProvider services,
    KoanOutboxWriter? outboxWriter = null,
    TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    // SEC-0045 §4: a snapshot travels in its message form, a classified member as its stored ciphertext.
    private string Encode<TValue>(TValue value) => EntityMessageForm.Serialize(value, services);

    private TEntity Decode<TEntity>(string copy)
        => EntityMessageForm.Deserialize<TEntity>(copy, services)
           ?? throw new InvalidOperationException($"A committed Event copy of '{typeof(TEntity).Name}' deserialized to null.");

    public async Task<EventAcceptance> Raise<TEntity, TEvent>(
        IAsyncEnumerable<TEntity> source,
        TEvent? details,
        bool hasDetails,
        string? channel,
        CancellationToken ct)
        where TEntity : class, IEntity
        where TEvent : class
    {
        ArgumentNullException.ThrowIfNull(source);

        var route = router.For(CommunicationLane.Events, channel);
        var contract = CommunicationContractIdentity.Events(typeof(TEntity), typeof(TEvent));
        var operation = new CommunicationOperation(route);
        if (!hasDetails && Attribute.IsDefined(typeof(TEvent), typeof(EventDetailsRequiredAttribute), inherit: false))
        {
            operation.Seal(false);
            throw new EventException(
                EventException.FailureKind.DetailsRequired,
                $"Entity Event '{typeof(TEvent).Name}' requires explicit details. " +
                $"Call Events.Raise(new {typeof(TEvent).Name}(...), ct).",
                new EventAcceptance(operation.Snapshot()));
        }

        string? detailsPayload = null;
        if (hasDetails)
        {
            try
            {
                detailsPayload = Encode(details!);
            }
            catch (Exception error)
            {
                operation.Seal(false);
                throw new EventException(
                    EventException.FailureKind.Serialization,
                    $"Entity Event could not serialize details for '{typeof(TEvent).Name}'. " +
                    "Use finite JSON details without reference cycles or unsupported values.",
                    new EventAcceptance(operation.Snapshot()),
                    error);
            }
        }

        return await Publish<TEntity, TEvent>(
            source, hasDetails, detailsPayload, route, contract, operation, contextPlan.Capture(typeof(TEntity), CommunicationLane.Events), ct).ConfigureAwait(false);
    }

    private async Task<EventAcceptance> Publish<TEntity, TEvent>(
        IAsyncEnumerable<TEntity> source,
        bool hasDetails,
        string? detailsPayload,
        CommunicationRouteDecision route,
        string contract,
        CommunicationOperation operation,
        IReadOnlyDictionary<string, string>? capturedContext,
        CancellationToken ct)
        where TEntity : class, IEntity
        where TEvent : class
    {
        var ordinal = 0L;
        try
        {
            // What a write in a scope did has not happened until the scope commits, and a rollback means it never did. It publishes under the context it was raised in.
            if (EntityContext.UncommittedScope is { } scope)
            {
                var copies = await operation.AwaitCommit(source, Encode<TEntity>, ct).ConfigureAwait(false);
                if (copies.Count == 0)
                    return new EventAcceptance(operation.Snapshot());

                if (outboxWriter?.ShouldUseOutbox(scope) == true)
                {
                    for (var i = 0; i < copies.Count; i++)
                    {
                        var occurrenceId = Guid.CreateVersion7();
                        var publication = CommunicationWireCodec.Encode(new CommunicationWireEnvelope(
                            CommunicationWireCodec.SchemaVersion,
                            router.MeshId,
                            CommunicationLane.Events,
                            route.Channel,
                            contract,
                            operation.OperationId,
                            i,
                            copies[i],
                            capturedContext,
                            occurrenceId,
                            _time.GetUtcNow(),
                            hasDetails,
                            detailsPayload));
                        if (route.ExceedsLimit(publication.Length, out var published, out var limit))
                        {
                            operation.MarkRejected();
                            operation.Seal(false);
                            throw new EventException(
                                EventException.FailureKind.PayloadTooLarge,
                                $"Entity Event rejected '{typeof(TEntity).Name}/{typeof(TEvent).Name}' at ordinal {i} " +
                                $"because its {published}-byte publication exceeds the {limit}-byte transport limit " +
                                $"that provider '{route.AdapterId}' declares. Raise a smaller snapshot or details, or elect a " +
                                "provider whose transport carries it.",
                                new EventAcceptance(operation.Snapshot()));
                        }

                        var outboxPayload = JsonSerializer.Serialize(
                            new CommunicationOutboxPayload(
                                CommunicationLane.Events,
                                route.Channel,
                                contract,
                                $"{occurrenceId:N}",
                                Convert.ToBase64String(publication.Span)),
                            KoanJson.WireOptions);
                        await outboxWriter.Enqueue(scope, CommunicationOutboxHandler.EventKind, outboxPayload, ct).ConfigureAwait(false);
                    }

                    return new EventAcceptance(operation.Snapshot());
                }

                EventCommitOutbox.For(scope).Enqueue(token => Publish<TEntity, TEvent>(
                    CommunicationOperation.Copies<TEntity>(copies, Decode<TEntity>), hasDetails, detailsPayload, route, contract, new CommunicationOperation(route), capturedContext, token));
                return new EventAcceptance(operation.Snapshot());
            }

            await foreach (var entity in source.WithCancellation(ct).ConfigureAwait(false))
            {
                operation.MarkEnumerated();
                string entityPayload;
                try
                {
                    entityPayload = Encode(entity);
                }
                catch (Exception error)
                {
                    operation.MarkRejected();
                    operation.Seal(false);
                    throw new EventException(
                        EventException.FailureKind.Serialization,
                        $"Entity Event could not serialize '{typeof(TEntity).Name}' at ordinal {ordinal}. " +
                        "Use a finite JSON snapshot without reference cycles or unsupported values.",
                        new EventAcceptance(operation.Snapshot()),
                        error);
                }

                var occurrenceId = Guid.CreateVersion7();
                var publication = CommunicationWireCodec.Encode(new CommunicationWireEnvelope(
                    CommunicationWireCodec.SchemaVersion,
                    router.MeshId,
                    CommunicationLane.Events,
                    route.Channel,
                    contract,
                    operation.OperationId,
                    ordinal,
                    entityPayload,
                    capturedContext,
                    occurrenceId,
                    _time.GetUtcNow(),
                    hasDetails,
                    detailsPayload));
                if (route.ExceedsLimit(publication.Length, out var published, out var limit))
                {
                    operation.MarkRejected();
                    operation.Seal(false);
                    throw new EventException(
                        EventException.FailureKind.PayloadTooLarge,
                        $"Entity Event rejected '{typeof(TEntity).Name}/{typeof(TEvent).Name}' at ordinal {ordinal} " +
                        $"because its {published}-byte publication exceeds the {limit}-byte transport limit " +
                        $"that provider '{route.AdapterId}' declares. Raise a smaller snapshot or details, or elect a " +
                        "provider whose transport carries it.",
                        new EventAcceptance(operation.Snapshot()));
                }

                try
                {
                    var accepted = await router.Publish(
                            route,
                            contract,
                            $"{occurrenceId:N}",
                            publication,
                            operation,
                            ct)
                        .ConfigureAwait(false);
                    operation.ReserveAcceptance(accepted.TargetGroups, accepted.SettlementObservable);
                }
                catch (OperationCanceledException error) when (ct.IsCancellationRequested)
                {
                    operation.MarkRejected();
                    operation.Seal(false);
                    throw Canceled(operation, error, ct);
                }
                catch (Koan.Core.Failures.AdapterFailureException error)
                {
                    operation.MarkRejected();
                    operation.Seal(false);
                    throw ProviderUnavailable(operation, route, error);
                }
                catch (Exception error)
                {
                    operation.MarkRejected();
                    operation.Seal(false);
                    throw ProviderUnavailable(operation, route, error);
                }

                ordinal++;
            }

            operation.Seal(true);
            return new EventAcceptance(operation.Snapshot());
        }
        catch (EventException) { throw; }
        catch (EventCanceledException) { throw; }
        catch (OperationCanceledException error) when (ct.IsCancellationRequested)
        {
            operation.Seal(false);
            throw Canceled(operation, error, ct);
        }
        catch (Exception error)
        {
            operation.Seal(false);
            throw new EventException(
                EventException.FailureKind.SourceFailed,
                $"Entity Event source '{typeof(TEntity).Name}' failed after {ordinal} accepted occurrence(s).",
                new EventAcceptance(operation.Snapshot()),
                error);
        }
    }

    private static EventException ProviderUnavailable(
        CommunicationOperation operation,
        CommunicationRouteDecision route,
        Exception error)
        => new(
            EventException.FailureKind.ProviderUnavailable,
            $"Entity Event provider '{route.AdapterId}' could not accept the occurrence. " +
            "Inspect Communication readiness and provider facts; Koan will not fall back to process-local reach.",
            new EventAcceptance(operation.Snapshot()),
            error);

    private static EventCanceledException Canceled(
        CommunicationOperation operation,
        OperationCanceledException error,
        CancellationToken ct)
        => new(
            "Entity Event publication was canceled; the acceptance reports the already accepted prefix.",
            new EventAcceptance(operation.Snapshot()),
            error,
            ct);

    private sealed class EventCommitOutbox
    {
        private static readonly object ResourceKey = new();

        private readonly object _gate = new();
        private readonly List<Func<CancellationToken, Task>> _pending = new();

        private EventCommitOutbox() { }

        public static EventCommitOutbox For(ITransactionCoordinator scope)
            => scope.GetOrAddCommitResource(ResourceKey, static coordinator =>
            {
                var outbox = new EventCommitOutbox();
                coordinator.AfterCommit(outbox.Flush);
                return outbox;
            });

        public void Enqueue(Func<CancellationToken, Task> publish)
        {
            lock (_gate)
            {
                _pending.Add(publish);
            }
        }

        private async Task Flush(CancellationToken ct)
        {
            Func<CancellationToken, Task>[] batch;
            lock (_gate)
            {
                batch = [.. _pending];
                _pending.Clear();
            }

            foreach (var publish in batch)
            {
                await publish(ct).ConfigureAwait(false);
            }
        }
    }
}
