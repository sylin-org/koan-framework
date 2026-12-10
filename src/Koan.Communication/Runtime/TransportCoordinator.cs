using System.Text.Json;
using Koan.Communication.Adapters;
using Koan.Communication.Outbox;
using Koan.Communication.Semantics;
using Koan.Core.Json;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Outbox;

namespace Koan.Communication.Runtime;

internal sealed class TransportCoordinator(
    CommunicationContextPlan contextPlan,
    CommunicationRouter router,
    IServiceProvider services,
    KoanOutboxWriter? outboxWriter = null)
{
    // SEC-0045 §4: a snapshot travels in its message form, a classified member as its stored ciphertext.
    private string Encode<TEntity>(TEntity entity) => EntityMessageForm.Serialize(entity, services);

    private TEntity Decode<TEntity>(string copy)
        => EntityMessageForm.Deserialize<TEntity>(copy, services)
           ?? throw new InvalidOperationException($"A committed Transport copy of '{typeof(TEntity).Name}' deserialized to null.");

    public async Task<TransportAcceptance> Send<TEntity>(
        IAsyncEnumerable<TEntity> source,
        string? channel,
        CancellationToken ct)
        where TEntity : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(source);

        var route = router.For(CommunicationLane.Transport, channel);
        var contract = CommunicationContractIdentity.Transport(typeof(TEntity));
        var operation = new CommunicationOperation(route);
        if (router.KnownTargetGroups(route, contract) == 0)
        {
            operation.Seal(false);
            throw NoReceivers<TEntity>(operation);
        }

        return await Publish(source, route, contract, operation, contextPlan.Capture(typeof(TEntity), CommunicationLane.Transport), ct).ConfigureAwait(false);
    }

    private async Task<TransportAcceptance> Publish<TEntity>(
        IAsyncEnumerable<TEntity> source,
        CommunicationRouteDecision route,
        string contract,
        CommunicationOperation operation,
        IReadOnlyDictionary<string, string>? capturedContext,
        CancellationToken ct)
        where TEntity : class, IEntity
    {
        var ordinal = 0L;
        try
        {
            // A write in a scope has not landed until the scope commits, and a rollback means it never did. It publishes under the context it was sent in.
            if (EntityContext.UncommittedScope is { } scope)
            {
                var copies = await operation.AwaitCommit(source, Encode<TEntity>, ct).ConfigureAwait(false);
                if (copies.Count == 0)
                    return new TransportAcceptance(operation.Snapshot());

                if (outboxWriter?.ShouldUseOutbox(scope) == true)
                {
                    for (var i = 0; i < copies.Count; i++)
                    {
                        var publication = CommunicationWireCodec.Encode(new CommunicationWireEnvelope(
                            CommunicationWireCodec.SchemaVersion,
                            router.MeshId,
                            CommunicationLane.Transport,
                            route.Channel,
                            contract,
                            operation.OperationId,
                            i,
                            copies[i],
                            capturedContext));
                        if (route.ExceedsLimit(publication.Length, out var published, out var limit))
                        {
                            operation.MarkRejected();
                            operation.Seal(false);
                            throw new TransportException(
                                TransportException.FailureKind.PayloadTooLarge,
                                $"Entity Transport rejected '{typeof(TEntity).Name}' at ordinal {i} because its " +
                                $"{published}-byte publication exceeds the {limit}-byte transport limit that provider " +
                                $"'{route.AdapterId}' declares. Send a smaller snapshot, or elect a provider whose transport " +
                                "carries it.",
                                new TransportAcceptance(operation.Snapshot()));
                        }

                        var outboxPayload = JsonSerializer.Serialize(
                            new CommunicationOutboxPayload(
                                CommunicationLane.Transport,
                                route.Channel,
                                contract,
                                MessageId(operation.OperationId, i),
                                Convert.ToBase64String(publication.Span)),
                            KoanJson.WireOptions);
                        await outboxWriter.Enqueue(scope, CommunicationOutboxHandler.TransportKind, outboxPayload, ct).ConfigureAwait(false);
                    }

                    return new TransportAcceptance(operation.Snapshot());
                }

                scope.AfterCommit(token => Publish(CommunicationOperation.Copies<TEntity>(copies, Decode<TEntity>), route, contract, new CommunicationOperation(route), capturedContext, token));
                return new TransportAcceptance(operation.Snapshot());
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
                    throw new TransportException(
                        TransportException.FailureKind.Serialization,
                        $"Entity Transport could not serialize '{typeof(TEntity).Name}' at ordinal {ordinal}. " +
                        "Use a finite JSON snapshot without reference cycles or unsupported values.",
                        new TransportAcceptance(operation.Snapshot()),
                        error);
                }

                var publication = CommunicationWireCodec.Encode(new CommunicationWireEnvelope(
                    CommunicationWireCodec.SchemaVersion,
                    router.MeshId,
                    CommunicationLane.Transport,
                    route.Channel,
                    contract,
                    operation.OperationId,
                    ordinal,
                    entityPayload,
                    capturedContext));
                if (route.ExceedsLimit(publication.Length, out var published, out var limit))
                {
                    operation.MarkRejected();
                    operation.Seal(false);
                    throw new TransportException(
                        TransportException.FailureKind.PayloadTooLarge,
                        $"Entity Transport rejected '{typeof(TEntity).Name}' at ordinal {ordinal} because its " +
                        $"{published}-byte publication exceeds the {limit}-byte transport limit that provider " +
                        $"'{route.AdapterId}' declares. Send a smaller snapshot, or elect a provider whose transport " +
                        "carries it.",
                        new TransportAcceptance(operation.Snapshot()));
                }

                try
                {
                    var accepted = await router.Publish(
                            route,
                            contract,
                            MessageId(operation.OperationId, ordinal),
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
                    if (error.Meaning.FamilyKind is CommunicationFailureKind.NoRoute)
                        throw NoReceivers<TEntity>(operation, error);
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
            return new TransportAcceptance(operation.Snapshot());
        }
        catch (TransportException) { throw; }
        catch (TransportCanceledException) { throw; }
        catch (OperationCanceledException error) when (ct.IsCancellationRequested)
        {
            operation.Seal(false);
            throw Canceled(operation, error, ct);
        }
        catch (Exception error)
        {
            operation.Seal(false);
            throw new TransportException(
                TransportException.FailureKind.SourceFailed,
                $"Entity Transport source '{typeof(TEntity).Name}' failed after {ordinal} accepted snapshot(s).",
                new TransportAcceptance(operation.Snapshot()),
                error);
        }
    }

    private static string MessageId(Guid operationId, long ordinal) => $"{operationId:N}:{ordinal}";

    private static TransportException NoReceivers<TEntity>(
        CommunicationOperation operation,
        Exception? error = null)
        => new(
            TransportException.FailureKind.NoReceivers,
            $"Entity Transport has no route to an IReceiveEntity<{typeof(TEntity).Name}> receiver group. " +
            "Start a receiver on the elected mesh, add a business-named local receiver, or remove this Send call.",
            new TransportAcceptance(operation.Snapshot()),
            error);

    private static TransportException ProviderUnavailable(
        CommunicationOperation operation,
        CommunicationRouteDecision route,
        Exception error)
        => new(
            TransportException.FailureKind.ProviderUnavailable,
            $"Entity Transport provider '{route.AdapterId}' could not accept the snapshot. " +
            "Inspect Communication readiness and provider facts; Koan will not fall back to process-local reach.",
            new TransportAcceptance(operation.Snapshot()),
            error);

    private static TransportCanceledException Canceled(
        CommunicationOperation operation,
        OperationCanceledException error,
        CancellationToken ct)
        => new(
            "Entity Transport publication was canceled; the acceptance reports the already accepted prefix.",
            new TransportAcceptance(operation.Snapshot()),
            error,
            ct);
}
