using Koan.Core.Orchestration;
using Koan.Core.Routes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Constants = Koan.Communication.Connector.RabbitMq.Infrastructure.Constants;

namespace Koan.Communication.Connector.RabbitMq.Discovery;

/// <summary>
/// Where an <c>auto</c> RabbitMQ route comes from: <c>ConnectionStrings:RabbitMq</c>, Aspire's service entry, or the
/// orchestrated container. A candidate is admitted by the node's probe (one AMQP handshake); credentials are the node's,
/// never added here.
/// </summary>
internal sealed class RabbitMqDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<RabbitMqDiscoveryAdapter> logger)
    : ServiceDiscoveryAdapterBase(configuration, logger)
{
    public override string ServiceName => Constants.Broker.ServiceName;

    protected override Type GetFactoryType() => typeof(RabbitMqServiceDescriptor);

    /// <inheritdoc />
    public override ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
        => RabbitMqCommunicationAdapter.Ask(route, ct);

    protected override string? ReadExplicitConfiguration()
        => _configuration.GetConnectionString(Constants.Configuration.ConnectionStringName);

    protected override string? ReadAspireServiceDiscovery()
        => _configuration["services:rabbitmq:default:0"];
}
