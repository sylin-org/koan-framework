using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;

namespace Koan.Tests.Integration.Bootstrap.UntouchedApplication;

/// <summary>
/// A service-discovery adapter declared in an application assembly that no code has touched before its host is composed.
/// </summary>
public sealed class UntouchedWorker : IServiceDiscoveryAdapter
{
    public string ServiceName => "untouched";

    public string[] Aliases => [];

    public int Priority => 100;

    public Task<AdapterDiscoveryResult> Discover(DiscoveryContext context, CancellationToken cancellationToken = default)
        => Task.FromResult(AdapterDiscoveryResult.Failed(ServiceName, "untouched"));
}
