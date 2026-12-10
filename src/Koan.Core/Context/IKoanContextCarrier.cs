namespace Koan.Core.Context;

/// <summary>
/// A module-owned serializer for one opaque Koan context axis. A host registers carriers through DI so durable work
/// can capture logical-flow state and later restore or explicitly suppress it without the transport naming the axis.
/// </summary>
public interface IKoanContextCarrier
{
    /// <summary>
    /// Stable lowercase ASCII identity used as the persisted carrier-bag key. It must be unique within one host.
    /// </summary>
    string AxisKey { get; }

    /// <summary>The weakest ingress provenance from which this axis may be restored.</summary>
    ContextIngressTrust MinimumIngressTrust { get; }

    /// <summary>
    /// Scope isolation dimensions faithfully represented by this carrier. Most ambient axes are informative and
    /// leave this empty; a hard axis declares its stable dimension identity so Core can prove that async work can
    /// preserve every isolation obligation applicable to its subject.
    /// </summary>
    IReadOnlyList<string> ScopeDimensions => [];

    /// <summary>
    /// Captures the current value as an opaque, carrier-versioned string, or <c>null</c> when the axis is absent.
    /// </summary>
    string? Capture();

    /// <summary>
    /// Materializes a required hard dimension when its resolved operation value does not already have an explicit
    /// ambient carrier payload. The default retries ordinary capture; capabilities with a development fallback or
    /// another deterministic resolver may encode <paramref name="value"/> in their own opaque wire format.
    /// </summary>
    string? CaptureRequired(string dimensionId, string value) => Capture();

    /// <summary>
    /// Validates and restores <paramref name="captured"/> for the lifetime of the returned scope. Reject malformed or
    /// unsupported formats with the safe factories on <see cref="KoanContextCarrierException"/> before pushing state.
    /// </summary>
    IDisposable Restore(string captured);

    /// <summary>
    /// Admits <paramref name="captured"/> before it is restored from an ingress below
    /// <see cref="ContextIngressTrust.HostTrusted"/>, for a check that needs I/O, such as whether the value it names
    /// exists on this host. The registry calls it only for a value present in a bag that already passed identity and
    /// trust validation, and never for a host-trusted restore. Refuse with
    /// <see cref="KoanContextCarrierException.AdmissionRefused"/> (or the malformed and version factories); never put
    /// the captured value in an exception or a log. The default admits everything, so existing carriers are unchanged.
    /// </summary>
    ValueTask Admit(string captured, CancellationToken ct) => default;

    /// <summary>
    /// Explicitly removes this axis for the returned scope so durable work cannot inherit a worker thread's context.
    /// </summary>
    IDisposable Suppress();
}
