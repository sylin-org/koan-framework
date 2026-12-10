using Koan.Communication.Adapters;
using Koan.Communication.Infrastructure;
using Koan.Communication.Signals;
using Koan.Core;
using Koan.Core.Composition;
using Koan.Core.Context;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Hosting.App;
using Koan.Core.Providers;
using Koan.Communication.Semantics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Communication.Runtime;

internal sealed class CommunicationRouter
{
    private readonly IReadOnlyDictionary<(CommunicationLane Lane, string Channel), CommunicationRouteDecision>
        _routes;
    private readonly CommunicationRouteDecision[] _orderedRoutes;
    private readonly IReadOnlyDictionary<string, BoundTarget> _bindings;
    private readonly IReadOnlyDictionary<ICommunicationAdapter, CommunicationBindingHost> _hosts;
    private readonly CommunicationIngress _ingress;
    private readonly ILogger<CommunicationRouter> _logger;
    private readonly string _meshId;
    private readonly ProviderCatalog<ICommunicationAdapter> _providers;
    private readonly TimeSpan _handlerTimeout;
    private readonly MeshSignature _signature;

    public CommunicationRouter(
        IEnumerable<ICommunicationAdapter> adapters,
        KoanApplicationReferenceManifest references,
        ApplicationIdentitySnapshot application,
        CommunicationHandlerCatalog handlers,
        IEnumerable<FrameworkMessageTargetBinding> frameworkSignals,
        CommunicationIngress ingress,
        CommunicationContextPlan contextPlan,
        MeshSignature signature,
        AdapterGraph graph,
        IOptions<CommunicationOptions> options,
        ILogger<CommunicationRouter> logger)
    {
        _ingress = ingress;
        _signature = signature;
        _logger = logger;
        _handlerTimeout = options.Value.HandlerTimeout;
        _providers = ProviderCatalog<ICommunicationAdapter>.Compile(adapters, DescribeAdapter);
        var candidates = _providers.Candidates
            .Select(static candidate => candidate.Value)
            .ToArray();
        IReadOnlySet<ICommunicationAdapter> directCandidates = references.IsPresent
            ? new HashSet<ICommunicationAdapter>(
                _providers.Direct(references),
                ReferenceEqualityComparer.Instance)
            : [];

        var routeList = new List<CommunicationRouteDecision>();
        foreach (var channel in PublicChannels(options.Value))
        {
            routeList.Add(Elect(
                CommunicationLane.Transport,
                channel.Name,
                channel.TransportProvider,
                contextPlan.MinimumIngressTrust,
                candidates,
                directCandidates,
                _providers,
                signature));
            routeList.Add(Elect(
                CommunicationLane.Events,
                channel.Name,
                channel.EventsProvider,
                contextPlan.MinimumIngressTrust,
                candidates,
                directCandidates,
                _providers,
                signature));
        }
        routeList.Add(Elect(
            CommunicationLane.FrameworkSignals,
            Constants.Channels.Default,
            options.Value.FrameworkSignalsProvider,
            ContextIngressTrust.Unverified,
            candidates,
            directCandidates,
            _providers,
            signature));
        routeList.Add(Elect(
            CommunicationLane.FrameworkBroadcasts,
            Constants.Channels.Default,
            options.Value.FrameworkBroadcastsProvider,
            ContextIngressTrust.Unverified,
            candidates,
            directCandidates,
            _providers,
            signature));

        _orderedRoutes = routeList
            .OrderBy(static route => route.Lane)
            .ThenBy(static route => route.Channel, StringComparer.Ordinal)
            .ToArray();
        signature.RequireKey(_orderedRoutes);
        _routes = _orderedRoutes.ToDictionary(static route => (route.Lane, route.Channel));
        _meshId = application.Code;
        _bindings = BuildBindings(_meshId, handlers, frameworkSignals, _orderedRoutes);
        _hosts = _orderedRoutes
            .GroupBy(static route => route.Adapter)
            .OrderBy(static group => group.Key.Profile.Id, StringComparer.Ordinal)
            .ToDictionary(
                static group => group.Key,
                group => CommunicationBindingHost.Declare(
                    graph,
                    group.Key,
                    _meshId,
                    group.ToArray(),
                    _bindings.Values
                        .Where(binding => _routes[(binding.Queue.Lane, binding.Queue.Channel)] is var route
                                          && !route.Unavailable
                                          && ReferenceEquals(route.Adapter, group.Key))
                        .Select(static binding => binding.Queue)
                        .OrderBy(static queue => queue.Id, StringComparer.Ordinal)
                        .ToArray(),
                    Dispatch,
                    _handlerTimeout,
                    logger));
        foreach (var route in _orderedRoutes)
        {
            _logger.LogInformation(
                "Koan Communication {Lane}/{Channel}: provider={Provider}, assurance={Assurance}, " +
                "directIntent={DirectIntent}, priority={Priority}, reason={Reason}",
                route.Lane,
                route.Channel,
                route.AdapterId,
                route.Assurance,
                route.DirectIntent,
                route.Priority,
                route.Reason);
        }
    }

    public IReadOnlyList<CommunicationRouteDecision> Routes => _orderedRoutes;
    public IReadOnlyList<BoundQueue> Bindings => _bindings.Values
        .Select(static binding => binding.Queue)
        .OrderBy(static queue => queue.Id, StringComparer.Ordinal)
        .ToArray();
    public string MeshId => _meshId;

    /// <summary>Each elected adapter's binding host, in provider order.</summary>
    public IReadOnlyList<CommunicationBindingHost> Hosts => _hosts.Values.ToArray();

    public CommunicationRouteDecision For(CommunicationLane lane, string? channel = null)
    {
        var normalized = channel is null
            ? Constants.Channels.Default
            : NormalizeChannel(channel);
        if (_routes.TryGetValue((lane, normalized), out var route)) return route;

        var configured = string.Join(", ", _orderedRoutes
            .Where(route => route.Lane == lane)
            .Select(static route => route.Channel));
        throw new InvalidOperationException(
            $"Communication channel '{normalized}' is not configured for {lane}. " +
            $"Declare '{Constants.Configuration.Channels}:{normalized}' before host startup or use '{Constants.Channels.Default}'. " +
            $"Configured {lane} channels: {configured}.");
    }

    public int? KnownTargetGroups(CommunicationRouteDecision route, string contractId)
        => route.Adapter.Profile.Election == CommunicationElection.BuiltIn
            ? _bindings.Values.Count(binding =>
                binding.Queue.Lane == route.Lane
                && string.Equals(binding.Queue.Channel, route.Channel, StringComparison.Ordinal)
                && string.Equals(binding.Queue.ContractId, contractId, StringComparison.Ordinal))
            : null;

    public async ValueTask<CommunicationAdapterAcceptance> Publish(
        CommunicationRouteDecision route,
        string contractId,
        string messageId,
        ReadOnlyMemory<byte> payload,
        CommunicationOperation operation,
        CancellationToken ct)
    {
        var node = _hosts[route.Adapter].Node;
        if (route.Unavailable)
            throw new AdapterFailureException(
                AdapterFailureKind.Unauthenticated,
                nativeCode: null,
                retrySafe: false,
                $"Communication provider '{route.AdapterId}' cannot carry {route.Lane} here: the composed context requires " +
                $"authenticated ingress, and there is no mesh key to sign envelopes with. Set {Constants.Configuration.MeshKey} " +
                "to a secret shared by every host of the mesh.",
                nodeId: node.Id);

        await node.Ready(ct).ConfigureAwait(false);
        var publication = new CommunicationAdapterPublication(
            route.Lane,
            route.Channel,
            contractId,
            messageId,
            route.Signed ? _signature.Seal(payload) : payload,
            operation);
        CommunicationAdapterAcceptance acceptance;
        try
        {
            acceptance = await route.Adapter.Publish(publication, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is not AdapterFailureException)
        {
            var meaning = route.Adapter.Profile.Failures.Classify(error, out var nativeCode);
            throw new AdapterFailureException(
                meaning,
                nativeCode,
                retrySafe: false,
                $"Communication provider '{route.AdapterId}' could not publish {route.Lane} ({meaning.Kind}): " +
                Koan.Core.Redactor.DeIdentify(error.Message),
                innerException: error,
                nodeId: node.Id);
        }

        if (acceptance.SettlementObservable != route.Adapter.Profile.SettlementObservable
            || acceptance.TargetGroups is < 0
            || acceptance.SettlementObservable && !acceptance.TargetGroups.HasValue)
        {
            throw new AdapterFailureException(
                AdapterFailureKind.Unknown,
                nativeCode: null,
                retrySafe: false,
                $"Communication provider '{route.AdapterId}' returned an invalid publication acceptance.",
                nodeId: node.Id);
        }

        if (route.Lane != CommunicationLane.Events && acceptance.TargetGroups == 0)
        {
            throw new AdapterFailureException(
                CommunicationFailure.NoRoute,
                nativeCode: null,
                retrySafe: false,
                $"Communication provider '{route.AdapterId}' reported no {route.Lane} receiver group for '{contractId}'.",
                nodeId: node.Id);
        }

        return acceptance;
    }

    private async Task<CommunicationDispatch> Dispatch(
        ICommunicationAdapter adapter,
        Delivery delivery,
        CancellationToken ct)
    {
        var payload = delivery.Payload;
        var ingressTrust = adapter.Profile.IngressTrust;
        var bindingId = delivery.Queue.Id;
        if (!_bindings.TryGetValue(bindingId, out var binding))
        {
            _logger.LogError("Communication ingress rejected unknown binding {BindingId}.", bindingId);
            return new(CommunicationDeliveryOutcome.Failed);
        }

        string? seen = null;
        if (_signature.Applies(ingressTrust))
        {
            var opening = _signature.Open(payload, bindingId);
            if (!opening.Opened)
            {
                _logger.LogError(
                    "Communication ingress rejected an envelope for binding {BindingId} ({Failure}): {Reason}; it is dead-lettered.",
                    bindingId,
                    CommunicationFailureKind.IngressRejected,
                    opening.Reason);
                return new(CommunicationDeliveryOutcome.IngressRejected);
            }

            payload = opening.Envelope;
            seen = opening.Seen;
            ingressTrust = ContextIngressTrust.Authenticated;
        }

        string? messageId = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_handlerTimeout);
        try
        {
            var wire = CommunicationWireCodec.Decode(payload);
            ValidateWire(binding.Queue, wire, _meshId);
            messageId = $"{wire.OperationId:N}:{wire.Ordinal}";
            CommunicationEnvelope envelope = binding.Target switch
            {
                EventHandlerBinding eventBinding => new EventEnvelope(
                    wire.OperationId,
                    wire.Ordinal,
                    eventBinding.EntityType,
                    wire.Payload,
                    wire.Context,
                    eventBinding.EventType,
                    wire.OccurrenceId ?? throw new InvalidDataException("An Event envelope has no occurrence identity."),
                    wire.OccurredAt ?? throw new InvalidDataException("An Event envelope has no occurrence timestamp."),
                    wire.HasDetails,
                    wire.DetailsPayload),
                TransportReceiverBinding transportBinding => new TransportEnvelope(
                    wire.OperationId,
                    wire.Ordinal,
                    transportBinding.EntityType,
                    wire.Payload,
                    wire.Context),
                FrameworkMessageTargetBinding signalBinding => new FrameworkSignalEnvelope(
                    wire.OperationId,
                    wire.Lane,
                    signalBinding.SignalType,
                    wire.Payload),
                _ => throw new InvalidDataException("The Communication binding has an unsupported target type.")
            };

            var outcome = await _ingress.Dispatch(binding.Target, envelope, ingressTrust, deadline.Token)
                .ConfigureAwait(false);
            return new(
                outcome == CommunicationTargetOutcome.Filtered
                    ? CommunicationDeliveryOutcome.Filtered
                    : CommunicationDeliveryOutcome.Delivered,
                messageId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _signature.Forget(seen);
            return new(CommunicationDeliveryOutcome.Failed, messageId);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            _signature.Forget(seen);
            _logger.LogWarning(
                "Communication handler for binding {BindingId} exceeded the {HandlerTimeout} handler timeout " +
                "({Setting}); its delivery failed.",
                bindingId,
                _handlerTimeout,
                Constants.Configuration.HandlerTimeout);
            return new(CommunicationDeliveryOutcome.Failed, messageId);
        }
        catch (Exception error)
        {
            _signature.Forget(seen);
            _logger.LogError(
                error,
                "Communication ingress failed binding {BindingId}; the provider will apply its declared failure policy.",
                bindingId);
            return new(CommunicationDeliveryOutcome.Failed, messageId);
        }
    }

    private static CommunicationRouteDecision Elect(
        CommunicationLane lane,
        string channel,
        string? explicitProvider,
        ContextIngressTrust minimumIngressTrust,
        IReadOnlyList<ICommunicationAdapter> candidates,
        IReadOnlySet<ICommunicationAdapter> directCandidates,
        ProviderCatalog<ICommunicationAdapter> providers,
        MeshSignature signature)
    {
        var laneCandidates = candidates
            .Where(candidate => candidate.Profile.Lanes.Contains(lane))
            .ToArray();

        if (!string.IsNullOrWhiteSpace(explicitProvider))
        {
            var pinned = providers.Find(explicitProvider);
            if (pinned is not null && !laneCandidates.Contains(pinned)) pinned = null;
            if (pinned is null)
                throw ElectionFailure(
                    lane,
                    channel,
                    $"explicit provider '{explicitProvider}' is not registered",
                    laneCandidates);
            EnsureEligible(lane, pinned, minimumIngressTrust, signature);
            return Decision(
                lane,
                channel,
                pinned,
                Unkeyed(pinned, minimumIngressTrust, signature) ? UnavailableReason : "explicit-binding",
                directIntent: directCandidates.Contains(pinned),
                intent: ProviderIntentPosture.Required,
                providers: providers,
                signature: signature);
        }

        var direct = directCandidates.Where(laneCandidates.Contains).ToArray();
        var automatic = direct.Length > 0
            ? direct
            : laneCandidates
                .Where(static candidate => candidate.Profile.Election == CommunicationElection.BuiltIn || candidate.Profile.Election == CommunicationElection.Layered)
                .ToArray();
        var eligible = automatic
            .Where(candidate => IsEligible(candidate, minimumIngressTrust, signature))
            .Select(providers.Describe)
            .ToArray();

        if (eligible.Length == 0 && !signature.Present)
        {
            var unkeyed = automatic
                .Where(candidate => IsEligible(candidate, ContextIngressTrust.Unverified, signature))
                .Select(providers.Describe)
                .ToArray();
            if (providers.Best(unkeyed, CompareCandidates) is { } waiting)
                return Decision(
                    lane,
                    channel,
                    waiting,
                    UnavailableReason,
                    directIntent: direct.Length > 0,
                    intent: ProviderIntentPosture.Automatic,
                    providers: providers,
                    signature: signature);
        }

        if (eligible.Length == 0)
        {
            var reason = direct.Length > 0
                ? "directly intended providers do not meet the composed context's ingress trust"
                : "the built-in provider floor is unavailable or ineligible";
            throw ElectionFailure(lane, channel, reason, automatic);
        }

        var selected = providers.Best(eligible, CompareCandidates)
            ?? throw ElectionFailure(lane, channel, "no eligible provider remained after ranking", automatic);
        return Decision(
            lane,
            channel,
            selected,
            direct.Length > 0
                ? "direct-reference-intent"
                : selected.Profile.Election == CommunicationElection.Layered
                    ? "layered-capability"
                    : "built-in-floor",
            directIntent: direct.Length > 0,
            intent: ProviderIntentPosture.Automatic,
            providers: providers,
            signature: signature);
    }

    private static CommunicationRouteDecision Decision(
        CommunicationLane lane,
        string channel,
        ICommunicationAdapter adapter,
        string reason,
        bool directIntent,
        ProviderIntentPosture intent,
        ProviderCatalog<ICommunicationAdapter> providers,
        MeshSignature signature)
    {
        var candidate = providers.Describe(adapter);
        return new CommunicationRouteDecision(
            lane,
            channel,
            adapter,
            signature.Lift(adapter.Profile.IngressTrust),
            signature.Applies(adapter.Profile.IngressTrust),
            new ProviderSelectionReceipt(
                RouteSubject(lane, channel),
                candidate.Id,
                intent,
                candidate.Priority,
                reason,
                directIntent));
    }

    private static string RouteSubject(CommunicationLane lane, string channel) => lane switch
    {
        CommunicationLane.Transport => Constants.Diagnostics.Subjects.TransportFor(channel),
        CommunicationLane.Events => Constants.Diagnostics.Subjects.EventsFor(channel),
        CommunicationLane.FrameworkSignals => Constants.Diagnostics.Subjects.FrameworkSignals,
        CommunicationLane.FrameworkBroadcasts => Constants.Diagnostics.Subjects.FrameworkBroadcasts,
        _ => throw new ArgumentOutOfRangeException(nameof(lane), lane, null)
    };

    private static ProviderCandidateDescriptor DescribeAdapter(ICommunicationAdapter adapter)
        => new(
            adapter.Profile.Id,
            adapter.Profile.Aliases,
            adapter.Profile.References
                .Concat(ProviderMetadata.References(adapter.GetType()))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            ProviderMetadata.Priority(adapter.GetType()));

    private static int CompareCandidates(
        ProviderCandidate<ICommunicationAdapter> left,
        ProviderCandidate<ICommunicationAdapter> right)
    {
        var assurance = right.Value.Profile.Assurance.CompareTo(left.Value.Profile.Assurance);
        return assurance != 0 ? assurance : right.Priority.CompareTo(left.Priority);
    }

    private static void EnsureEligible(
        CommunicationLane lane,
        ICommunicationAdapter adapter,
        ContextIngressTrust minimumIngressTrust,
        MeshSignature signature)
    {
        if (!Enum.IsDefined(adapter.Profile.IngressTrust))
            throw new InvalidOperationException(
                $"Communication provider '{adapter.Profile.Id}' cannot carry {lane}: its declared ingress trust " +
                "is unknown. Declare one of Koan's supported context-ingress trust levels.");

        var trust = signature.Lift(adapter.Profile.IngressTrust);
        if (!Meets(trust, minimumIngressTrust) && signature.Present)
            throw new InvalidOperationException(
                $"Communication provider '{adapter.Profile.Id}' cannot carry {lane}: its ingress trust " +
                $"is {trust}, but the composed context requires {minimumIngressTrust}. " +
                (signature.Present
                    ? "Choose a provider that authenticates the required application context."
                    : $"Set {Constants.Configuration.MeshKey} to a secret shared by every host of the mesh, so Koan signs " +
                      "its envelopes, or choose a provider that authenticates the required application context."));
    }

    private static bool IsEligible(
        ICommunicationAdapter adapter,
        ContextIngressTrust minimumIngressTrust,
        MeshSignature signature)
        => Enum.IsDefined(adapter.Profile.IngressTrust)
           && Meets(signature.Lift(adapter.Profile.IngressTrust), minimumIngressTrust);

    /// <summary>
    /// The reason an elected route carries nothing: its adapter would meet the composed context's trust once Koan signs
    /// its envelopes, and there is no mesh key. The host runs; a publication on the route fails with this correction.
    /// </summary>
    private const string UnavailableReason = CommunicationRouteDecision.NoMeshKey;

    private static bool Unkeyed(
        ICommunicationAdapter adapter,
        ContextIngressTrust minimumIngressTrust,
        MeshSignature signature)
        => !signature.Present && !Meets(signature.Lift(adapter.Profile.IngressTrust), minimumIngressTrust);

    private static bool Meets(ContextIngressTrust provided, ContextIngressTrust required)
        => required switch
        {
            ContextIngressTrust.Unverified => true,
            ContextIngressTrust.Authenticated => provided is ContextIngressTrust.Authenticated or ContextIngressTrust.HostTrusted,
            ContextIngressTrust.HostTrusted => provided is ContextIngressTrust.HostTrusted,
            _ => false
        };

    private static InvalidOperationException ElectionFailure(
        CommunicationLane lane,
        string channel,
        string reason,
        IReadOnlyCollection<ICommunicationAdapter> candidates)
    {
        var choices = candidates.Count == 0
            ? "none"
            : string.Join(", ", candidates.Select(static candidate => candidate.Profile.Id));
        return new InvalidOperationException(
            $"Koan Communication could not elect {lane}/{channel} because {reason}. Candidates: {choices}. " +
            "Correct the explicit binding or direct connector references; Koan will not weaken the route silently.");
    }

    private static IReadOnlyList<ChannelProviders> PublicChannels(CommunicationOptions options)
    {
        var defaultTransport = !string.IsNullOrWhiteSpace(options.TransportProvider)
            ? options.TransportProvider
            : options.Provider;
        var result = new List<ChannelProviders>
        {
            new(Constants.Channels.Default, defaultTransport, options.EventsProvider)
        };
        var names = new HashSet<string>(StringComparer.Ordinal) { Constants.Channels.Default };
        foreach (var (rawName, binding) in (options.Channels
                     ?? throw new InvalidOperationException(
                         $"{nameof(CommunicationOptions.Channels)} cannot be null."))
                 .OrderBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (binding is null)
            {
                throw new InvalidOperationException(
                    $"Communication channel '{rawName}' has no options value. Configure an object at " +
                    $"'{Constants.Configuration.Channels}:{rawName}'.");
            }

            var name = NormalizeChannel(rawName);
            if (string.Equals(name, Constants.Channels.Default, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"'{Constants.Channels.Default}' is the inferred Communication channel and cannot be redeclared under " +
                    $"'{Constants.Configuration.Channels}'. Use the top-level provider options instead.");
            }

            if (!names.Add(name))
            {
                throw new InvalidOperationException(
                    $"Communication channel '{name}' is declared more than once after case normalization.");
            }

            result.Add(new ChannelProviders(name, binding.TransportProvider, binding.EventsProvider));
        }

        return result;
    }

    private static string NormalizeChannel(string rawName)
    {
        var name = rawName.Trim().ToLowerInvariant();
        var valid = name.Length is > 0 and <= Constants.Channels.MaximumNameLength
                    && char.IsAsciiLetterOrDigit(name[0])
                    && name.All(static character =>
                        char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-');
        if (!valid)
        {
            throw new InvalidOperationException(
                $"Communication channel '{rawName}' is invalid. Channel names must start with a letter or digit, " +
                $"contain only letters, digits, '.', '_', or '-', and be at most " +
                $"{Constants.Channels.MaximumNameLength} characters.");
        }

        return name;
    }

    private static IReadOnlyDictionary<string, BoundTarget> BuildBindings(
        string mesh,
        CommunicationHandlerCatalog handlers,
        IEnumerable<FrameworkMessageTargetBinding> frameworkSignals,
        IReadOnlyList<CommunicationRouteDecision> routes)
    {
        var result = new Dictionary<string, BoundTarget>(StringComparer.Ordinal);
        var transportChannels = routes
            .Where(static route => route.Lane == CommunicationLane.Transport)
            .Select(static route => route.Channel)
            .ToArray();
        var eventChannels = routes
            .Where(static route => route.Lane == CommunicationLane.Events)
            .Select(static route => route.Channel)
            .ToArray();
        foreach (var target in handlers.TransportReceivers)
        {
            var contract = CommunicationContractIdentity.Transport(target.EntityType);
            foreach (var channel in transportChannels)
                Add(result, mesh, target, CommunicationLane.Transport, channel, contract);
        }

        foreach (var target in handlers.EventSubscriptions)
        {
            var contract = CommunicationContractIdentity.Events(target.EntityType, target.EventType);
            foreach (var channel in eventChannels)
                Add(result, mesh, target, CommunicationLane.Events, channel, contract);
        }

        foreach (var target in frameworkSignals
                     .OrderBy(static target => target.Lane)
                     .ThenBy(static target => target.ContractId, StringComparer.Ordinal))
        {
            Add(result, mesh, target, target.Lane, Constants.Channels.Default, target.ContractId, target.Scope);
        }

        return result;
    }

    private static void Add(
        IDictionary<string, BoundTarget> result,
        string mesh,
        CommunicationTargetBinding target,
        CommunicationLane lane,
        string channel,
        string contract,
        CommunicationBindingScope scope = CommunicationBindingScope.ConsumerGroup)
    {
        var id = $"{lane.ToString().ToLowerInvariant()}|{channel}|{contract}|{target.GroupIdentity}";
        var queue = new BoundQueue(
            mesh,
            id,
            lane,
            channel,
            contract,
            target.GroupIdentity,
            scope);
        result.Add(id, new BoundTarget(queue, target));
    }

    private static void ValidateWire(
        BoundQueue binding,
        CommunicationWireEnvelope wire,
        string meshId)
    {
        if (wire.Schema != CommunicationWireCodec.SchemaVersion
            || !string.Equals(wire.Mesh, meshId, StringComparison.Ordinal)
            || wire.Lane != binding.Lane
            || !string.Equals(wire.Channel, binding.Channel, StringComparison.Ordinal)
            || !string.Equals(wire.Contract, binding.ContractId, StringComparison.Ordinal)
            || wire.OperationId == Guid.Empty
            || wire.Ordinal < 0
            || wire.Payload is null)
        {
            throw new InvalidDataException(
                "The Communication envelope does not match the elected mesh, lane, channel, contract, or schema.");
        }
    }

    private sealed record BoundTarget(
        BoundQueue Queue,
        CommunicationTargetBinding Target);

    private sealed record ChannelProviders(
        string Name,
        string? TransportProvider,
        string? EventsProvider);
}
