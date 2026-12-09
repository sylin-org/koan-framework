using Koan.Communication.Adapters;
using Koan.Core.Providers;
using Koan.Core.Context;

namespace Koan.Communication.Runtime;

internal sealed record CommunicationRouteDecision(
    CommunicationLane Lane,
    string Channel,
    ICommunicationAdapter Adapter,
    ContextIngressTrust Trust,
    bool Signed,
    ProviderSelectionReceipt Receipt)
{
    public string AdapterId => Receipt.ProviderId;
    public string Reason => Receipt.Reason;
    public bool DirectIntent => Receipt.DirectIntent;
    public int Priority => Receipt.Priority;

    /// <summary>The reason of a route that carries nothing for want of a mesh key.</summary>
    internal const string NoMeshKey = "unavailable-no-mesh-key";

    /// <summary>Whether the route carries nothing for want of a mesh key.</summary>
    public bool Unavailable => Reason == NoMeshKey;

    /// <summary>The elected adapter's declared transport limit for one publication, or null when it has none.</summary>
    public int? MaxPayloadBytes => Adapter.Profile.MaxPayloadBytes;

    /// <summary>The bytes the adapter carries for an encoded envelope of <paramref name="envelopeBytes"/>: with the signature frame when the route signs.</summary>
    public int Published(int envelopeBytes) => Signed ? envelopeBytes + MeshSignature.Overhead : envelopeBytes;

    /// <summary>Whether an encoded envelope of <paramref name="envelopeBytes"/> exceeds the adapter's transport limit once published; the one owner of the payload-limit test.</summary>
    public bool ExceedsLimit(int envelopeBytes, out int published, out int limit)
    {
        published = Published(envelopeBytes);
        limit = MaxPayloadBytes ?? int.MaxValue;
        return MaxPayloadBytes is not null && published > limit;
    }
    public string Assurance => Adapter.Profile.Assurance switch
    {
        CommunicationDeliveryAssurance.ProcessMemory => "process-memory",
        CommunicationDeliveryAssurance.BestEffort => "best-effort",
        CommunicationDeliveryAssurance.Acknowledged => "acknowledged",
        CommunicationDeliveryAssurance.DurablyAcknowledged => "durably-acknowledged",
        _ => "unknown"
    };

    public string IngressTrust => Trust switch
    {
        ContextIngressTrust.Unverified => "unverified",
        ContextIngressTrust.Authenticated => "authenticated",
        ContextIngressTrust.HostTrusted => "host-trusted",
        _ => "unknown"
    };
}
