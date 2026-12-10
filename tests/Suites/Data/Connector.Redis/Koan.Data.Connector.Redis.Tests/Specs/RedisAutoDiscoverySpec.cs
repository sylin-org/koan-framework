using Koan.Core;
using Koan.Core.Orchestration;
using Koan.Redis.Discovery;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Koan.Data.Connector.Redis.Tests.Specs;

/// <summary>
/// <c>auto</c> on a developer machine (C4 ruling): with the Redis fallback to an unprobed localhost deleted, the
/// well-known local address is still a discovery candidate, and it is probed. Redis answering there resolves to it;
/// nothing answering fails with a correction that names it. Neither outcome returns an address nobody answered at.
/// </summary>
public sealed class RedisAutoDiscoverySpec
{
    private sealed class DevelopmentHost : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "RedisAutoDiscoverySpec";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    [Fact]
    public async Task Auto_probes_the_well_known_local_address()
    {
        using var adapter = new RedisDiscoveryAdapter(
            new ConfigurationBuilder().Build(), NullLogger<RedisDiscoveryAdapter>.Instance);
        var context = new DiscoveryContext
        {
            OrchestrationMode = OrchestrationMode.Standalone,
            // The well-known local address is adopted without consent only outside Production; a host names its environment.
            Environment = new DevelopmentHost(),
            HealthCheckTimeout = TimeSpan.FromSeconds(2)
        };

        var result = await adapter.Discover(context, TestContext.Current.CancellationToken);

        if (result.IsSuccessful)
        {
            // A Redis answers on this machine; what auto resolved to is an address that answered.
            Assert.False(string.IsNullOrWhiteSpace(result.ServiceUrl));
            Assert.NotNull(result.Probe);
            Assert.True(result.Probe.Reachable);
        }
        else
        {
            Assert.True(string.IsNullOrEmpty(result.ServiceUrl));
            Assert.Contains("localhost:6379", result.ErrorMessage);
            Assert.Contains("Unreachable", result.ErrorMessage);
            Assert.False(string.IsNullOrWhiteSpace(result.Correction));
        }
    }
}
