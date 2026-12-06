using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Routes;
using Koan.Mongo.Initialization;
using Koan.Mongo.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Mongo.Discovery;

/// <summary>Discovers the shared MongoDB backend and delegates probing to <see cref="MongoAdapter.Ask"/> (R31).</summary>
internal sealed class MongoBackendDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<MongoBackendDiscoveryAdapter> logger)
    : ServiceDiscoveryAdapterBase(configuration, logger)
{
    public override string ServiceName => Infrastructure.Constants.Discovery.ServiceName;
    public override string[] Aliases => [Infrastructure.Constants.Discovery.WellKnownServiceName];

    protected override Type GetFactoryType() => typeof(MongoModule);

    public override ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
        => MongoAdapter.Ask(route, ct);

    protected override string? ReadExplicitConfiguration()
        => MongoBackendOptionsConfigurator.ReadExplicitConnection(_configuration);

    protected override IEnumerable<DiscoveryCandidate> GetEnvironmentCandidates()
    {
        var values = Environment.GetEnvironmentVariable(Infrastructure.Constants.Discovery.MongoUrls) ??
                     Environment.GetEnvironmentVariable(Infrastructure.Constants.Discovery.MongoDbUrls);
        return string.IsNullOrWhiteSpace(values)
            ? []
            : values.Split([';', ','], StringSplitOptions.RemoveEmptyEntries)
                .Select(static value => new DiscoveryCandidate(
                    value.Trim(),
                    "environment-mongo-urls",
                    DiscoveryCandidatePriority.Environment));
    }

    protected override string? ReadAspireServiceDiscovery()
        => _configuration["services:mongodb:default:0"] ??
           _configuration["services:mongo:default:0"];
}
