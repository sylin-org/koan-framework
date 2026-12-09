using Koan.Core.Routes;

namespace Koan.Core.Orchestration;

/// <summary>Adapter discovery result returned by <see cref="Abstractions.IServiceDiscoveryAdapter"/>.</summary>
public sealed record AdapterDiscoveryResult
{
    public string ServiceName { get; init; } = "";
    public string ServiceUrl { get; init; } = "";
    public bool IsSuccessful { get; init; }
    public bool IsHealthy { get; init; }
    public string DiscoveryMethod { get; init; } = "";
    public string? ErrorMessage { get; init; }
    /// <summary>What to change when discovery found nothing.</summary>
    public string? Correction { get; init; }
    /// <summary>What the selected route answered to its probe: reachable, or unauthenticated (the server is there and
    /// refused the credential). Null when the caller asked for no probe.</summary>
    public ProbeResult? Probe { get; init; }
    /// <summary>True when a failed explicit intent cannot be satisfied by waiting (no discovery source for its scheme, or an
    /// invalid intent): only a change of configuration or of the host's sources helps. False for a cause that may pass, such
    /// as a source or offering not yet ready.</summary>
    public bool UntilChanged { get; init; }
    public IDictionary<string, object>? Metadata { get; init; }
    public DateTime DiscoveredAt { get; init; } = DateTime.UtcNow;

    public static AdapterDiscoveryResult Success(string serviceName, string serviceUrl, string method, ProbeResult? probe = null) =>
        new()
        {
            ServiceName = serviceName, ServiceUrl = serviceUrl, DiscoveryMethod = method, IsSuccessful = true,
            IsHealthy = probe is null || probe.Reachable, Probe = probe
        };

    public static AdapterDiscoveryResult Failed(string serviceName, string error, string? correction = null) =>
        new() { ServiceName = serviceName, IsSuccessful = false, ErrorMessage = error, Correction = correction };

    public static AdapterDiscoveryResult NoAdapter(string serviceName) =>
        Failed(serviceName, $"No discovery adapter registered for service '{serviceName}'");
}
