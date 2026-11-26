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
    public IDictionary<string, object>? Metadata { get; init; }
    public DateTime DiscoveredAt { get; init; } = DateTime.UtcNow;

    public static AdapterDiscoveryResult Success(string serviceName, string serviceUrl, string method, bool isHealthy = true) =>
        new() { ServiceName = serviceName, ServiceUrl = serviceUrl, DiscoveryMethod = method, IsSuccessful = true, IsHealthy = isHealthy };

    public static AdapterDiscoveryResult Failed(string serviceName, string error) =>
        new() { ServiceName = serviceName, IsSuccessful = false, ErrorMessage = error };

    public static AdapterDiscoveryResult NoAdapter(string serviceName) =>
        Failed(serviceName, $"No discovery adapter registered for service '{serviceName}'");
}
